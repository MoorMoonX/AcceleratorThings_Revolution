using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.KFC;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Single intervention point: KFCCharacterController.UpdateVelocity is called by
    // KinematicCharacterMotor.UpdatePhase2 after the vanilla grounded/airborne handlers and
    // external forces (the prefix captures the velocity entering the step and applies the
    // slope collision correction, the postfix applies the vertical correction and tops up
    // the carry speed) and before InternalCharacterMove's collision projections. The motor
    // writes projected collision velocities back into the same ref BaseVelocity, so the next
    // step's prefix sees the post-collision velocity and can end the carry on a clear cut
    // and correct a launch impact that turns the player sharply upward.
    [HarmonyPatch]
    internal static class PlayerLaunchCarryPatch
    {
        internal struct EntryState
        {
            public bool Tracked;
            public Vector3 Position;
        }

        [HarmonyPatch(typeof(KFCCharacterController), "UpdateVelocity")]
        [HarmonyPrefix]
        private static void Prefix(KFCCharacterController __instance, ref Vector3 currentVelocity,
            float deltaTime, out EntryState __state)
        {
            __state = default(EntryState);
            try
            {
                PlayerLaunchCarryRuntime.CaptureEntry(__instance, ref currentVelocity, deltaTime, out __state);
            }
            catch (Exception e)
            {
                PlayerLaunchCarryRuntime.HandleException("player carry prefix", e);
            }
        }

        [HarmonyPatch(typeof(KFCCharacterController), "UpdateVelocity")]
        [HarmonyPostfix]
        private static void Postfix(KFCCharacterController __instance, ref Vector3 currentVelocity,
            float deltaTime, EntryState __state)
        {
            try
            {
                PlayerLaunchCarryRuntime.ApplyStep(__instance, ref currentVelocity, deltaTime, __state);
            }
            catch (Exception e)
            {
                PlayerLaunchCarryRuntime.HandleException("player carry postfix", e);
            }
        }
    }

    internal static class PlayerLaunchCarryRuntime
    {
        private static PlayerLaunchCarryState state;
        private static PlayerLaunchPostState post;
        private static KFCCharacterController trackedController;
        private static readonly HashSet<string> warnedPlaces = new HashSet<string>();
#if RELAY_TRACE
        private static float nextTraceSample;
        // 0 = no vertical trace yet, 1 = first correction step logged, 2 = end logged.
        private static int verticalTraceStage;
#endif

        // Called from RelayBoostRuntime.AfterPlayerLaunch for both the trigger launch and the
        // catch-up launch, only after the launch actually succeeded. A large launch starts (or
        // restarts) the carry and the independent post-launch corrections; any other
        // accelerator launch ends both.
        internal static void OnPlayerLaunched(SRCharacterController controller, Vector3 launchDirection,
            float multiplier, bool isLarge, float now)
        {
            try
            {
                if (controller == null)
                {
                    ClearAll(PlayerLaunchCarryEndReason.ControllerDisabled, LastVelocity());
                    return;
                }
                if (!isLarge)
                {
                    ClearAll(PlayerLaunchCarryEndReason.NonLargeLaunch, LastVelocity());
                    return;
                }
                PlayerLaunchCarryState nextCarry;
                bool carryStarted = PlayerLaunchCarryRules.TryStart(launchDirection.x,
                    launchDirection.y, launchDirection.z, multiplier, out nextCarry);
                PlayerLaunchPostState nextPost;
                bool postStarted = PlayerLaunchPostRules.TryStart(launchDirection.x,
                    launchDirection.y, launchDirection.z, multiplier, out nextPost);
                if (!carryStarted && !postStarted)
                {
                    ClearAll(PlayerLaunchCarryEndReason.InvalidValue, LastVelocity());
                    return;
                }
                bool restartedCarry = state.Active;
                bool restartedPost = post.Active;
                if (restartedCarry)
                    EndCarry(PlayerLaunchCarryEndReason.Replaced, LastVelocity());
                if (restartedPost)
                    EndPost(PlayerLaunchCarryEndReason.Replaced, LastVelocity());
                state = carryStarted ? nextCarry : default(PlayerLaunchCarryState);
                post = postStarted ? nextPost : default(PlayerLaunchPostState);
                trackedController = controller;
                if (postStarted)
                {
                    try
                    {
                        PlayerLaunchPostRules.RecordStartPosition(ref post,
                            controller.transform.position.y);
                    }
                    catch (Exception e)
                    {
                        if (warnedPlaces.Add("player post start position"))
                        {
                            MelonLogger.Warning(
                                "[RelayBoost] player post start position read failed: " +
                                e.GetType().Name + ": " + e.Message);
                        }
                    }
                }
#if RELAY_TRACE
                nextTraceSample = 0.1f;
                verticalTraceStage = 0;
                if (carryStarted)
                {
                    RelayBoostTrace.CarryStart(controller.GetInstanceID(), multiplier,
                        state.TargetSpeed, new Vector3(state.DirX, 0f, state.DirZ),
                        restartedCarry, now);
                }
#endif
            }
            catch (Exception e)
            {
                HandleException("player carry start", e);
            }
        }

        internal static void CaptureEntry(KFCCharacterController instance, ref Vector3 currentVelocity,
            float deltaTime, out PlayerLaunchCarryPatch.EntryState entry)
        {
            entry = default(PlayerLaunchCarryPatch.EntryState);
            if ((!state.Active && !post.Active) || trackedController == null ||
                instance != trackedController)
                return;
            entry.Tracked = true;
            Vector3 position = Vector3.zero;
            bool hasPosition = false;
            try
            {
                position = instance.transform.position;
                hasPosition = true;
            }
            catch
            {
                hasPosition = false;
            }
            if (!hasPosition ||
                !PlayerLaunchCarryRules.IsFinite(currentVelocity.x) ||
                !PlayerLaunchCarryRules.IsFinite(currentVelocity.y) ||
                !PlayerLaunchCarryRules.IsFinite(currentVelocity.z) ||
                !PlayerLaunchCarryRules.IsFinite(position.x) ||
                !PlayerLaunchCarryRules.IsFinite(position.y) ||
                !PlayerLaunchCarryRules.IsFinite(position.z) ||
                !PlayerLaunchCarryRules.IsFinite(deltaTime))
            {
                entry.Tracked = false;
                ClearAll(PlayerLaunchCarryEndReason.InvalidValue, currentVelocity);
                return;
            }
            entry.Position = position;
            if (!instance.isActiveAndEnabled)
            {
                entry.Tracked = false;
                ClearAll(PlayerLaunchCarryEndReason.ControllerDisabled, currentVelocity);
                return;
            }
            bool teleported = false;
            if (post.Active)
                teleported = PlayerLaunchPostRules.IsTeleport(post, position.x, position.y, position.z);
            else if (state.Active && state.HasSample)
                teleported = PlayerLaunchCarryRules.IsTeleport(state, position.x, position.y, position.z);
            if (teleported)
            {
                entry.Tracked = false;
                ClearAll(PlayerLaunchCarryEndReason.Teleport, currentVelocity);
                return;
            }
            if (post.Active)
                PlayerLaunchPostRules.RecordPositionY(ref post, position.y);
            if (IsPlayerInWater())
            {
                entry.Tracked = false;
                ClearAll(PlayerLaunchCarryEndReason.InWater, currentVelocity);
                return;
            }
            if (IsPlayerDeadOrLocked())
            {
                entry.Tracked = false;
                ClearAll(PlayerLaunchCarryEndReason.DeathOrLocked, currentVelocity);
                return;
            }
            // The horizontal carry may end early on collisions, sudden velocity changes or
            // reverse input; the independent post-launch state stays active for vertical and
            // slope correction until its own window or a shared terminal condition ends it.
            if (state.Active && state.HasSample)
            {
                PlayerLaunchCarryEndReason velocityReason = PlayerLaunchCarryRules.CheckVelocityEntry(
                    state, currentVelocity.x, currentVelocity.y, currentVelocity.z);
                if (velocityReason != PlayerLaunchCarryEndReason.None)
                    EndCarry(velocityReason, currentVelocity);
            }
            if (state.Active)
            {
                Vector3 movement = Vector3.zero;
                try
                {
                    movement = instance.MovementVector;
                }
                catch (Exception e)
                {
                    movement = Vector3.zero;
                    if (warnedPlaces.Add("player carry movement vector"))
                    {
                        MelonLogger.Warning(
                            "[RelayBoost] player carry movement vector read failed: " +
                            e.GetType().Name + ": " + e.Message);
                    }
                }
                if (PlayerLaunchCarryRules.IsExplicitReverseInput(movement.x, movement.z,
                        state.DirX, state.DirZ))
                    EndCarry(PlayerLaunchCarryEndReason.ReverseInput, currentVelocity);
            }
            if (post.Active)
            {
                float ex = currentVelocity.x;
                float ey = currentVelocity.y;
                float ez = currentVelocity.z;
                float ox;
                float oy;
                float oz;
                PlayerLaunchSlopeResult slope;
                if (PlayerLaunchPostRules.TryApplySlope(ref post, ex, ey, ez,
                        out ox, out oy, out oz, out slope))
                {
                    if (slope.Applied)
                        currentVelocity = new Vector3(ox, oy, oz);
#if RELAY_TRACE
                    if (slope.Candidate && slope.NewCollision)
                    {
                        Vector3 beforeSlope = new Vector3(post.OutX, post.OutY, post.OutZ);
                        Vector3 entrySlope = new Vector3(ex, ey, ez);
                        Vector3 afterSlope = new Vector3(ox, oy, oz);
                        RelayBoostTrace.PostSlope(instance, beforeSlope, entrySlope, afterSlope,
                            slope, PlayerLaunchPostRules.MaxRise(post), Time.time);
                    }
#endif
                }
            }
        }

        internal static void ApplyStep(KFCCharacterController instance, ref Vector3 currentVelocity,
            float deltaTime, PlayerLaunchCarryPatch.EntryState entry)
        {
            if (!entry.Tracked || (!state.Active && !post.Active))
                return;
            if (trackedController == null || instance != trackedController)
            {
                ClearAll(PlayerLaunchCarryEndReason.ControllerDisabled, currentVelocity);
                return;
            }
            if (!PlayerLaunchCarryRules.IsFinite(deltaTime) || deltaTime < 0f)
            {
                ClearAll(PlayerLaunchCarryEndReason.InvalidValue, currentVelocity);
                return;
            }
            // Paused frames report a zero delta time; both corrections keep their state and
            // do not advance until game time resumes.
            if (deltaTime == 0f)
                return;

            if (post.Active)
            {
                float postElapsed = post.Elapsed + deltaTime;
                if (!PlayerLaunchCarryRules.IsFinite(postElapsed))
                {
                    EndPost(PlayerLaunchCarryEndReason.InvalidValue, currentVelocity);
                }
                else if (postElapsed > PlayerLaunchPostRules.WindowSeconds +
                    PlayerLaunchPostRules.WindowEpsilon)
                {
                    EndPost(PlayerLaunchCarryEndReason.Expired, currentVelocity);
                }
                else
                {
                    post.Elapsed = postElapsed;
                    if (post.VerticalActive)
                    {
                        Vector3 beforeVertical = currentVelocity;
                        float vx;
                        float vy;
                        float vz;
                        PlayerLaunchVerticalResult vertical;
                        bool valid = PlayerLaunchPostRules.TryApplyVertical(ref post,
                            currentVelocity.x, currentVelocity.y, currentVelocity.z,
                            out vx, out vy, out vz, out vertical);
                        if (valid && vertical.Applied)
                            currentVelocity = new Vector3(vx, vy, vz);
#if RELAY_TRACE
                        if (valid && (vertical.Applied || vertical.Ended) &&
                            verticalTraceStage < 2 &&
                            (verticalTraceStage == 0 || vertical.Ended))
                        {
                            RelayBoostTrace.PostVertical(instance, postElapsed,
                                post.ForwardY, post.VerticalTarget, beforeVertical,
                                currentVelocity, post.VerticalRemaining, vertical.Reason,
                                Time.time);
                            verticalTraceStage = vertical.Ended ? 2 : 1;
                        }
#endif
                    }
                }
            }

            float elapsed = state.Active ? state.Elapsed + deltaTime : 0f;
            if (state.Active)
            {
                if (!PlayerLaunchCarryRules.IsFinite(elapsed))
                {
                    EndCarry(PlayerLaunchCarryEndReason.InvalidValue, currentVelocity);
                }
                else if (elapsed >= PlayerLaunchCarryRules.TotalSeconds)
                {
                    EndCarry(PlayerLaunchCarryEndReason.Expired, currentVelocity);
                }
                else
                {
                    state.Elapsed = elapsed;
                    float vx;
                    float vy;
                    float vz;
                    if (!PlayerLaunchCarryRules.TryApply(ref state, elapsed,
                            currentVelocity.x, currentVelocity.y, currentVelocity.z,
                            out vx, out vy, out vz))
                    {
                        EndCarry(PlayerLaunchCarryEndReason.InvalidValue, currentVelocity);
                    }
                    else
                    {
                        currentVelocity = new Vector3(vx, vy, vz);
                        PlayerLaunchCarryRules.RecordSample(ref state, vx, vy, vz,
                            entry.Position.x, entry.Position.y, entry.Position.z, deltaTime);
#if RELAY_TRACE
                        while (elapsed >= nextTraceSample)
                        {
                            RelayBoostTrace.CarrySample(instance.GetInstanceID(), elapsed,
                                new Vector3(vx, vy, vz), state.LastOutputAlongDir,
                                PlayerLaunchCarryRules.TargetSpeedAt(state, elapsed),
                                new Vector3(state.DirX, 0f, state.DirZ), Time.time);
                            nextTraceSample += 0.1f;
                        }
#endif
                    }
                }
            }
            if (post.Active)
            {
                PlayerLaunchPostRules.RecordOutput(ref post,
                    currentVelocity.x, currentVelocity.y, currentVelocity.z,
                    entry.Position.x, entry.Position.y, entry.Position.z, deltaTime);
            }
        }

        // Cheap per-frame check so a disabled or destroyed controller clears active launch
        // state even if the motor stops calling UpdateVelocity for it.
        internal static void Tick()
        {
            try
            {
                if (!state.Active && !post.Active)
                    return;
                if (trackedController == null || !trackedController.isActiveAndEnabled)
                {
                    ClearAll(PlayerLaunchCarryEndReason.ControllerDisabled, LastVelocity());
                    return;
                }
                if (IsPlayerInWater())
                {
                    ClearAll(PlayerLaunchCarryEndReason.InWater, LastVelocity());
                    return;
                }
                if (IsPlayerDeadOrLocked())
                    ClearAll(PlayerLaunchCarryEndReason.DeathOrLocked, LastVelocity());
            }
            catch (Exception e)
            {
                HandleException("player carry tick", e);
            }
        }

        // Scene load, new game, main menu and reset paths clear any active launch state.
        internal static void Clear()
        {
            if (!state.Active && !post.Active)
                return;
            ClearAll(PlayerLaunchCarryEndReason.Cleared, LastVelocity());
        }

        internal static void HandleException(string where, Exception e)
        {
            try
            {
                ClearAll(PlayerLaunchCarryEndReason.Exception, LastVelocity());
            }
            catch
            {
            }
            string key = where ?? string.Empty;
            if (!warnedPlaces.Add(key))
                return;
            MelonLogger.Warning($"[RelayBoost] {key} failed; player launch corrections cleared: {e.GetType().Name}: {e.Message}");
        }

        private static Vector3 LastVelocity()
        {
            if (post.Active && post.HasOutput)
                return new Vector3(post.OutX, post.OutY, post.OutZ);
            if (!state.HasSample)
                return Vector3.zero;
            return new Vector3(state.LastVelocityX, state.LastVelocityY, state.LastVelocityZ);
        }

        private static void ClearAll(PlayerLaunchCarryEndReason reason, Vector3 velocity)
        {
            if (state.Active)
                EndCarry(reason, velocity);
            if (post.Active)
                EndPost(reason, velocity);
            state = default(PlayerLaunchCarryState);
            post = default(PlayerLaunchPostState);
            trackedController = null;
        }

        private static void EndCarry(PlayerLaunchCarryEndReason reason, Vector3 velocity)
        {
            if (!state.Active)
            {
                state = default(PlayerLaunchCarryState);
                if (!post.Active)
                    trackedController = null;
                return;
            }
#if RELAY_TRACE
            int playerId = 0;
            try
            {
                if (trackedController != null)
                    playerId = trackedController.GetInstanceID();
            }
            catch
            {
                playerId = 0;
            }
            float target = PlayerLaunchCarryRules.TargetSpeedAt(state, state.Elapsed);
            float actual = (float)((double)velocity.x * state.DirX + (double)velocity.z * state.DirZ);
            RelayBoostTrace.CarryEnd(playerId, reason, state.Elapsed, target, actual, velocity, Time.time);
            nextTraceSample = 0.1f;
#endif
            state = default(PlayerLaunchCarryState);
            if (!post.Active)
                trackedController = null;
        }

        private static void EndPost(PlayerLaunchCarryEndReason reason, Vector3 velocity)
        {
            if (!post.Active)
            {
                post = default(PlayerLaunchPostState);
                if (!state.Active)
                    trackedController = null;
                return;
            }
#if RELAY_TRACE
            int playerId = 0;
            KFCCharacterController controller = trackedController;
            try
            {
                if (controller != null)
                    playerId = controller.GetInstanceID();
            }
            catch
            {
                playerId = 0;
            }
            RelayBoostTrace.PostEnd(controller, playerId, reason, post.Elapsed,
                PlayerLaunchPostRules.MaxRise(post), velocity, post.VerticalActive, Time.time);
#endif
            post = default(PlayerLaunchPostState);
            if (!state.Active)
                trackedController = null;
        }

        private static bool IsPlayerInWater()
        {
            SceneContext context = SceneContext.Instance;
            if (context == null)
                return false;
            AmbianceDirector director = context.AmbianceDirector;
            return director != null && director.IsInWater();
        }

        private static bool IsPlayerDeadOrLocked()
        {
            LockOnDeath lockOnDeath = LockOnDeath.Instance;
            if (lockOnDeath != null && lockOnDeath.Locked())
                return true;
            SceneContext context = SceneContext.Instance;
            PlayerState playerState = context != null ? context.PlayerState : null;
            return playerState != null && playerState.GetCurrHealth() <= 0;
        }
    }
}
