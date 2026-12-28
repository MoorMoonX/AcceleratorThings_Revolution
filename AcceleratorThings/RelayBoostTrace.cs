using System;
using System.Diagnostics;
using System.Globalization;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMonomiPark.KFC;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController.Abilities;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Event-only diagnostics for the RELAY_TRACE build. Every method is [Conditional] and its
    // body is compiled only with RELAY_TRACE; the formal Release DLL contains no trace code,
    // strings or per-frame output.
    internal static class RelayBoostTrace
    {
        [Conditional("RELAY_TRACE")]
        internal static void EntryItem(Accelerator accelerator, Rigidbody body, int deviceId, bool isLarge, bool queued,
            long entrySerial, RelayBoostState state, float now)
        {
#if RELAY_TRACE
            try
            {
                Vector3 velocity = body.linearVelocity;
                Vector3 direction = DeviceDirection(accelerator);
                float dot = RelayBoostRules.ComputeRearDot(velocity.x, velocity.y, velocity.z, direction.x, direction.y, direction.z);
                float since = state.HasRecord ? now - state.LastLaunchTime : -1f;
                MelonLogger.Msg(Inv($"ENTRY kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} large={isLarge} queued={queued} entrySerial={entrySerial} lastDevice={state.LastDeviceId} sinceLast={F(since)} vel={V(velocity)} speed={F(velocity.magnitude)} dot={F(dot)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void SkipItem(Rigidbody body, int deviceId, bool isLarge, RelaySkipReason reason, string detail,
            RelayBoostState state, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"SKIP kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} large={isLarge} reason={reason} detail={detail} lastDevice={state.LastDeviceId} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void SkipItemAt(RelayBoostRuntime.ItemRecord record, RelaySkipReason reason, string detail, float now)
        {
#if RELAY_TRACE
            if (record == null || record.Body == null) return;
            SkipItem(record.Body, record.State.LastDeviceId, record.State.LastWasLarge, reason, detail, record.State, now);
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void LaunchItem(Rigidbody body, int deviceId, bool isLarge, string source,
            string facility, string exit, string inheritReason,
            Vector3 entryVelocity, Vector3 launchDirection, float velocityDot, float largeDirectionDot,
            float entryDot, bool usedLastDirection,
            float sinceLast, float multiplier, float originalSpeed, float inheritedSpeed,
            float finalSpeed, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"LAUNCH kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} facility={facility} exit={exit} large={isLarge} source={source} entryVel={V(entryVelocity)} launchDir={V(launchDirection)} velDot={F(velocityDot)} largeDirDot={F(largeDirectionDot)} dot={F(entryDot)} usedLastDir={usedLastDirection} sinceLast={F(sinceLast)} multiplier={F(multiplier)} origSpeed={F(originalSpeed)} inheritSpeed={F(inheritedSpeed)} finalSpeed={F(finalSpeed)} inheritReason={inheritReason} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void UpccLaunch(Rigidbody body, int deviceId, float angle, string source,
            int zone, float lateral, float axial, bool usedPrePath, Vector3 local,
            Vector3 preVelocity, Vector3 currentVelocity,
            Vector3 prePosition, Vector3 postPosition, float multiplier, float now)
        {
#if RELAY_TRACE
            try
            {
                string zoneName = UpccAngleRules.DescribeZone((UpccAngleRules.UpccEntryZone)zone);
                string pathName = usedPrePath ? "pre" : "actual";
                MelonLogger.Msg(Inv($"UPCC_LAUNCH kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} angle={F(angle)} source={source ?? "none"} zone={zoneName} path={pathName} local={V(local)} preVel={V(preVelocity)} curVel={V(currentVelocity)} lateral={F(lateral)} axial={F(axial)} pre={V(prePosition)} post={V(postPosition)} multiplier={F(multiplier)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void UpccEnd(Rigidbody body, int deviceId, string reason, Vector3 position,
            Vector3 velocity, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"UPCC_END kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} reason={reason ?? "none"} pos={V(position)} vel={V(velocity)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void UpccFirstHit(Rigidbody body, int deviceId, float angle, Collider hit,
            Vector3 position, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"UPCC_FIRSTHIT kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} angle={F(angle)} hit={SafeName(hit != null ? hit.gameObject : null)} collider={(hit != null ? hit.GetInstanceID() : 0)} pos={V(position)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void EntryPlayer(SRCharacterController controller, PlayerAccelerator device, int deviceId, bool isLarge,
            RelayBoostState state, float now)
        {
#if RELAY_TRACE
            try
            {
                Vector3 velocity = controller.Velocity;
                Vector3 direction = DeviceDirection(device != null ? device.GetComponent<Accelerator>() : null);
                float dot = RelayBoostRules.ComputeRearDot(velocity.x, velocity.y, velocity.z, direction.x, direction.y, direction.z);
                float since = state.HasRecord ? now - state.LastLaunchTime : -1f;
                MelonLogger.Msg(Inv($"ENTRY kind=player id={controller.GetInstanceID()} name={SafeName(controller.gameObject)} device={deviceId} large={isLarge} queued=True lastDevice={state.LastDeviceId} sinceLast={F(since)} vel={V(velocity)} speed={F(velocity.magnitude)} dot={F(dot)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void SkipPlayer(SRCharacterController controller, int deviceId, RelaySkipReason reason, string detail,
            RelayBoostState state, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"SKIP kind=player id={controller.GetInstanceID()} name={SafeName(controller.gameObject)} device={deviceId} reason={reason} detail={detail} lastDevice={state.LastDeviceId} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void LaunchPlayer(SRCharacterController controller, int deviceId, bool isLarge, string source,
            Vector3 entryVelocity, Vector3 launchDirection, Vector3 launchVelocity, float entryDot,
            bool usedLastDirection, float sinceLast, float multiplier, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"LAUNCH kind=player id={controller.GetInstanceID()} name={SafeName(controller.gameObject)} device={deviceId} large={isLarge} source={source} entryVel={V(entryVelocity)} launchDir={V(launchDirection)} forward={V(launchDirection)} tilt={F(TiltDegrees(launchDirection))} launchVel={V(launchVelocity)} dot={F(entryDot)} usedLastDir={usedLastDirection} sinceLast={F(sinceLast)} multiplier={F(multiplier)} jetpack={JetpackState(controller)} t={F(now)}"));
            }
            catch { }
#endif
        }

        // Post-launch correction diagnostics. Event-only: first and final vertical correction
        // step, each new slope collision correction, and the end of the independent post
        // state with the launch's maximum rise. Never emitted per frame or on every sample.
        [Conditional("RELAY_TRACE")]
        internal static void PostVertical(KFCCharacterController controller, float elapsed,
            float forwardY, float targetVertical, Vector3 before, Vector3 after,
            float remaining, PlayerLaunchVerticalReason reason, float now)
        {
#if RELAY_TRACE
            try
            {
                int id = controller != null ? controller.GetInstanceID() : 0;
                MelonLogger.Msg(Inv($"POST vertical id={id} elapsed={F(elapsed)} forwardY={F(forwardY)} targetV={F(targetVertical)} before={V(before)} after={V(after)} remaining={F(remaining)} reason={reason} jetpack={JetpackState(controller)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void PostSlope(KFCCharacterController controller, Vector3 before, Vector3 entry,
            Vector3 after, PlayerLaunchSlopeResult result, float maxRise, float now)
        {
#if RELAY_TRACE
            try
            {
                int id = controller != null ? controller.GetInstanceID() : 0;
                MelonLogger.Msg(Inv($"POST slope id={id} before={V(before)} entry={V(entry)} after={V(after)} applied={result.Applied} reason={result.Reason} speedBefore={F(result.BeforeSpeed)} speedEntry={F(result.EntrySpeed)} speedAfter={F(result.AfterSpeed)} turnUp={F(result.TurnUp)} refSpeed={F(result.ReferenceSpeed)} maxRise={F(maxRise)} jetpack={JetpackState(controller)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void PostEnd(KFCCharacterController controller, int playerId,
            PlayerLaunchCarryEndReason reason, float elapsed, float maxRise, Vector3 velocity,
            bool verticalActive, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"POST end id={playerId} reason={reason} elapsed={F(elapsed)} maxRise={F(maxRise)} vel={V(velocity)} verticalActive={verticalActive} jetpack={JetpackState(controller)} t={F(now)}"));
            }
            catch { }
#endif
        }

        // Existing KCC collision validity query against the ring just launched from: records the
        // device and the collider when the player touches the ring during the relay cooldown.
        [Conditional("RELAY_TRACE")]
        internal static void RingHit(SRCharacterController controller, int deviceId, bool isLarge,
            Collider collider, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"RINGHIT kind=player id={controller.GetInstanceID()} name={SafeName(controller.gameObject)} device={deviceId} large={isLarge} collider={(collider != null ? collider.GetInstanceID() : 0)} colliderName={SafeName(collider != null ? collider.gameObject : null)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void Register(Gadget gadget, int gadgetId, int deviceId, string facility, bool ok,
            string reason, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"REGISTER facility={facility} gadget={gadgetId} name={SafeName(gadget != null ? gadget.gameObject : null)} device={deviceId} ok={ok} reason={reason} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void NextStepItem(Rigidbody body, int deviceId, bool isLarge, float multiplier,
            Vector3 launchDirection, float launchTime, float now)
        {
#if RELAY_TRACE
            try
            {
                Vector3 velocity = body.linearVelocity;
                Vector3 position = body.position;
                float dot = RelayBoostRules.ComputeRearDot(velocity.x, velocity.y, velocity.z, launchDirection.x, launchDirection.y, launchDirection.z);
                MelonLogger.Msg(Inv($"NEXTVEL kind=item id={body.GetInstanceID()} name={SafeName(body.gameObject)} device={deviceId} large={isLarge} multiplier={F(multiplier)} dtPhysics={F(now - launchTime)} vel={V(velocity)} speed={F(velocity.magnitude)} launchSpeed={F(multiplier * RelayBoostRules.ItemBaseLaunchForce)} dot={F(dot)} pos={V(position)} t={F(now)}"));
            }
            catch { }
#endif
        }

        // Horizontal speed carry diagnostics (large-accelerator player launch). Start, a sample
        // every 0.1 s of game time with actual and target speed, and the end reason.
        [Conditional("RELAY_TRACE")]
        internal static void CarryStart(int playerId, float multiplier, float targetSpeed,
            Vector3 direction, bool restarted, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"CARRY start id={playerId} mult={F(multiplier)} target={F(targetSpeed)} dir={V(direction)} restarted={restarted} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void CarrySample(int playerId, float elapsed, Vector3 velocity, float actualSpeed,
            float targetSpeed, Vector3 direction, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"CARRY sample id={playerId} elapsed={F(elapsed)} vel={V(velocity)} actual={F(actualSpeed)} target={F(targetSpeed)} dir={V(direction)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void CarryEnd(int playerId, PlayerLaunchCarryEndReason reason, float elapsed,
            float targetSpeed, float actualSpeed, Vector3 velocity, float now)
        {
#if RELAY_TRACE
            try
            {
                MelonLogger.Msg(Inv($"CARRY end id={playerId} reason={reason} elapsed={F(elapsed)} actual={F(actualSpeed)} target={F(targetSpeed)} vel={V(velocity)} t={F(now)}"));
            }
            catch { }
#endif
        }

        [Conditional("RELAY_TRACE")]
        internal static void NextStepPlayer(SRCharacterController controller, int deviceId, bool isLarge, float multiplier,
            Vector3 launchDirection, float launchTime, float now)
        {
#if RELAY_TRACE
            try
            {
                Vector3 velocity = controller.Velocity;
                Vector3 baseVelocity = controller.BaseVelocity;
                Vector3 position = controller.transform.position;
                float dot = RelayBoostRules.ComputeRearDot(velocity.x, velocity.y, velocity.z, launchDirection.x, launchDirection.y, launchDirection.z);
                MelonLogger.Msg(Inv($"NEXTVEL kind=player id={controller.GetInstanceID()} name={SafeName(controller.gameObject)} device={deviceId} large={isLarge} multiplier={F(multiplier)} dtPhysics={F(now - launchTime)} vel={V(velocity)} baseVel={V(baseVelocity)} speed={F(velocity.magnitude)} launchSpeed={F(RelayBoostRules.ComputePlayerLaunchSpeed(multiplier))} dot={F(dot)} pos={V(position)} t={F(now)}"));
            }
            catch { }
#endif
        }

#if RELAY_TRACE
        private static Vector3 DeviceDirection(Accelerator accelerator)
        {
            if (accelerator == null)
                return Vector3.zero;
            Vector3 direction = accelerator.transform.rotation * accelerator._accelerationForce;
            if (RelayBoostRules.IsValidDirection(direction.x, direction.y, direction.z))
            {
                double len = Math.Sqrt((double)direction.x * direction.x + (double)direction.y * direction.y + (double)direction.z * direction.z);
                if (len > 1e-9)
                    return new Vector3((float)(direction.x / len), (float)(direction.y / len), (float)(direction.z / len));
            }
            return accelerator.transform.forward;
        }

        private static string SafeName(GameObject go)
        {
            try { return go != null ? go.name : "<null>"; }
            catch { return "<err>"; }
        }

        private static float TiltDegrees(Vector3 direction)
        {
            double lengthSq = (double)direction.x * direction.x +
                (double)direction.y * direction.y +
                (double)direction.z * direction.z;
            if (lengthSq <= 1e-12)
                return 0f;
            double y = direction.y / Math.Sqrt(lengthSq);
            if (y > 1.0)
                y = 1.0;
            else if (y < -1.0)
                y = -1.0;
            return (float)(Math.Asin(y) * 180.0 / Math.PI);
        }

        private static string JetpackState(KFCCharacterController controller)
        {
            try
            {
                if (controller == null)
                    return "unknown";
                Il2CppReferenceArray<IAbilityBehavior> abilities = controller.AbilityBehaviors;
                if (abilities == null)
                    return "unknown";
                for (int i = 0; i < abilities.Length; i++)
                {
                    IAbilityBehavior ability = abilities[i];
                    if (ability == null)
                        continue;
                    if (ability.GetType().Name == "JetpackAbilityBehavior")
                        return ability.IsActive ? "true" : "false";
                }
                return "unknown";
            }
            catch
            {
                return "unknown";
            }
        }

        private static string Inv(FormattableString message)
        {
            return "[RelayTrace] " + message.ToString(CultureInfo.InvariantCulture);
        }

        private static string F(float value)
        {
            if (float.IsNaN(value)) return "NaN";
            if (float.IsPositiveInfinity(value)) return "+Inf";
            if (float.IsNegativeInfinity(value)) return "-Inf";
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static string V(Vector3 value)
        {
            return "(" + F(value.x) + "," + F(value.y) + "," + F(value.z) + ")";
        }
#endif
    }
}
