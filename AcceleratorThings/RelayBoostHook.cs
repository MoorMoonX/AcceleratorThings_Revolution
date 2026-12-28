using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppKinematicCharacterController;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using Il2CppMonomiPark.SlimeRancher.World;
using LycoreiaSdk;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Records item trigger entries on every relay-capable accelerator. The entry serial lets
    // the launch hook reject a stale queue entry that predates another device's launch and
    // would otherwise overwrite the relay record at 1x with a near-zero velocity.
    [HarmonyPatch(typeof(Accelerator), "OnTriggerEnter")]
    internal static class RelayBoostAcceleratorTriggerPatch
    {
        private static void Postfix(Accelerator __instance, Collider other)
        {
            try
            {
                if (__instance == null || other == null)
                    return;
                Rigidbody body = other.attachedRigidbody;
                if (body == null)
                    return;
                bool queued = __instance._objectsToLaunch != null && __instance._objectsToLaunch.Contains(body);
                RelayBoostRuntime.OnAcceleratorTriggerEnter(__instance, body, queued, Time.time);
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("item trigger trace", e);
            }
        }
    }

    // Catch-up must run before any Accelerator.FixedUpdate drains its queue so a higher device
    // queued in the same physics step cannot launch before an earlier centre-plane crossing.
    [HarmonyPatch(typeof(Accelerator), "FixedUpdate")]
    internal static class RelayBoostAcceleratorFixedUpdatePatch
    {
        private static void Prefix()
        {
            RelayBoostRuntime.FixedStep(Time.fixedDeltaTime, Time.time, Time.fixedTimeAsDouble);
        }
    }

    // Shared accelerator launch hook. Every launch (vanilla Accelerator, modded rings, vacuum
    // launches and PlayerAccelerator for players) resolves its relay multiplier through the same
    // pure rule. Native Accelerator.LaunchObject reads _accelerationForce after the body velocity
    // is cleared, so the prefix reads the entry velocity first and temporarily scales the force.
    // The finalizer restores the original force even when LaunchObject throws.
    [HarmonyPatch]
    internal static class RelayBoostLaunchPatch
    {
        private sealed class LaunchState
        {
            public Vector3 OriginalForce;
            public bool Modified;
            public SECTR_AudioCue OriginalCue;
            public bool CueModified;
            public SECTR_AudioCue OverlayCue;
            public bool ClearRelayRecord;
            public int DeviceId;
            public bool IsLarge;
            public float Multiplier;
            public Vector3 LaunchDirection;
            public bool HasRecordSnapshot;
            public RelayBoostRuntime.RelayRecordSnapshot RecordSnapshot;
        }

        [HarmonyPatch(typeof(Accelerator), "LaunchObject")]
        [HarmonyPrefix]
        private static bool Prefix(Accelerator __instance, Rigidbody body, out LaunchState __state)
        {
            __state = null;
            try
            {
                if (__instance == null || body == null)
                    return true;

                // A closed (or not yet synced) Vaccelerator launches through its vanilla entry
                // trigger at plain 1x and forgets the item's relay record after a successful
                // launch. Open vacuums and every other accelerator keep the normal relay rules.
                VacceleratorSwitch vacuumSwitch = __instance.GetComponentInParent<VacceleratorSwitch>();
                bool openVacuum = false;
                if (vacuumSwitch != null)
                {
                    bool closedForRules = VacuumSwitchRules.TreatAsClosed(
                        vacuumSwitch.IsClosedForRules, vacuumSwitch.HasSynced);
                    if (closedForRules)
                    {
                        __state = new LaunchState { ClearRelayRecord = true };
                        RelayBoostRuntime.TraceSkip(__instance, body, RelaySkipReason.ClosedVacuum, "vacuum");
                        return true;
                    }
                    openVacuum = true;
                }

                Vector3 force = __instance._accelerationForce;
                if (!RelayBoostRules.IsFiniteVector(force.x, force.y, force.z))
                {
                    RelayBoostRuntime.WarnOnceSkipped("item launch", "non-finite acceleration force");
                    RelayBoostRuntime.TraceSkip(__instance, body, RelaySkipReason.NonFinite, "force");
                    return true;
                }
                // The facility's original launch speed equals its force magnitude
                // (Bigccelerator 50, vanilla non-large 25) in _accelerationForce units.
                float originalSpeed = RelayBoostRuntime.Magnitude(force);

                // Native direction is transform.rotation * _accelerationForce, not transform.forward.
                Vector3 launchDirection = __instance.transform.rotation * force;
                if (!RelayBoostRules.IsFiniteVector(launchDirection.x, launchDirection.y, launchDirection.z))
                {
                    RelayBoostRuntime.WarnOnceSkipped("item launch", "non-finite launch direction");
                    RelayBoostRuntime.TraceSkip(__instance, body, RelaySkipReason.NonFinite, "direction");
                    return true;
                }

                int deviceId;
                bool isLarge;
                RelayBoostRuntime.GetDevice(__instance, out deviceId, out isLarge);
                DoubleAccelerator tri = RelayBoostRuntime.ResolveLaunchTri(__instance, deviceId);
                bool isUpccelerator = RelayBoostRuntime.IsUpcceleratorLaunch(__instance, deviceId);

                float now = Time.time;
                RelayBoostRuntime.RelayRecordSnapshot recordSnapshot = RelayBoostRuntime.CaptureItemSnapshot(body);
                RelayBoostRuntime.ItemRecord record = RelayBoostRuntime.EnsureItemRecord(body, now);
#if RELAY_TRACE
                if (record != null)
                {
                    record.LaunchTraceFacility = RelayBoostRuntime.TraceFacilityName(deviceId);
                    record.LaunchTraceExit = RelayBoostRuntime.TraceExitName(deviceId, __instance);
                }
#endif
                bool catchUp = RelayBoostRuntime.IsCatchUpCall(__instance, body, out Vector3 catchUpVelocity, out float catchUpDot);
                Vector3 entryVelocity;
                float entryDot;
                bool usedLastDirection = false;
                string source;
                string upccCtxSource = null;
                bool hasUpccEvaluation = false;
                double upccAngle = UpccAngleRules.DefaultAngle;
                UpccAngleRules.UpccEntryEvaluation upccEval = default(UpccAngleRules.UpccEntryEvaluation);
                if (isUpccelerator && RelayBoostRuntime.TryGetUpccContext(__instance, body,
                        out string ctxSource, out double ctxAngle,
                        out UpccAngleRules.UpccEntryEvaluation ctxEval))
                {
                    hasUpccEvaluation = true;
                    upccCtxSource = ctxSource;
                    upccAngle = ctxAngle;
                    upccEval = ctxEval;
                }
#if RELAY_TRACE
                float traceVelocityDot = -1f;
                float traceLargeDirDot = -1f;
#endif

                if (catchUp)
                {
                    entryVelocity = catchUpVelocity;
                    entryDot = catchUpDot;
#if RELAY_TRACE
                    Vector3 traceEntryVelocity = entryVelocity;
#endif
                    if (isUpccelerator)
                    {
                        Vector3 catchUpAxis = RelayBoostRuntime.ResolveItemEntryAxis(__instance, launchDirection);
                        Vector3 upccPre = RelayBoostRuntime.ResolveUpccPreVelocity(record, entryVelocity);
                        float preDot = RelayBoostRules.ComputeRearDot(
                            upccPre.x, upccPre.y, upccPre.z,
                            catchUpAxis.x, catchUpAxis.y, catchUpAxis.z);
                        if (RelayBoostRules.IsFinite(preDot))
                            entryDot = preDot;
#if RELAY_TRACE
                        traceEntryVelocity = upccPre;
#endif
                        entryDot = RelayBoostRules.ResolveUpcceleratorEntryDot(
                            record.State, deviceId, now, entryDot, false,
                            catchUpAxis.x, catchUpAxis.y, catchUpAxis.z,
                            out usedLastDirection);
                    }
#if RELAY_TRACE
                    Vector3 traceCatchUpAxis = RelayBoostRuntime.ResolveItemEntryAxis(__instance, launchDirection);
                    traceVelocityDot = RelayBoostRules.ComputeRearDot(
                        traceEntryVelocity.x, traceEntryVelocity.y, traceEntryVelocity.z,
                        traceCatchUpAxis.x, traceCatchUpAxis.y, traceCatchUpAxis.z);
                    traceLargeDirDot = RelayBoostRuntime.PreviousLargeDirectionDot(record.State, traceCatchUpAxis);
#endif
                    source = "catch-up";
                }
                else
                {
                    entryVelocity = body.linearVelocity;
                    Vector3 decisionVelocity = isUpccelerator
                        ? RelayBoostRuntime.ResolveUpccPreVelocity(record, entryVelocity)
                        : entryVelocity;
                    Vector3 currentDeviceCenter = RelayBoostRuntime.GetTriggerCenter(__instance);
                    Vector3 foundPreviousCenter = currentDeviceCenter;
                    bool hasPreviousCenter = record.State.HasRecord &&
                        RelayBoostRuntime.TryGetDeviceCenter(record.State.LastDeviceId, out foundPreviousCenter);
                    RelayBoostRules.ResolvePreviousDeviceCenter(
                        hasPreviousCenter,
                        foundPreviousCenter.x, foundPreviousCenter.y, foundPreviousCenter.z,
                        currentDeviceCenter.x, currentDeviceCenter.y, currentDeviceCenter.z,
                        out float previousCenterX, out float previousCenterY, out float previousCenterZ);
                    // Resolve the queue entry slot captured by OnTriggerEnter. If there is no
                    // slot (direct LaunchObject call), treat it as current and never stale.
                    long queuedSerial = record.LaunchSerial;
                    bool hasSlot = RelayBoostRuntime.TryPeekQueueSerial(record, deviceId, out queuedSerial);
                    // Non-large facilities take part in catch-up too, so a residual vanilla queue
                    // entry must go through the same duplicate/stale decision or the item would
                    // launch twice.
                    if (hasSlot)
                    {
                        float entrySpeed = entryVelocity.magnitude;
                        bool ahead = RelayBoostRules.IsDeviceAheadOfPreviousLaunch(
                            record.State,
                            previousCenterX, previousCenterY, previousCenterZ,
                            currentDeviceCenter.x, currentDeviceCenter.y, currentDeviceCenter.z);
                        RelayQueuedLaunchAction action = RelayBoostRules.DecideQueuedLaunch(
                            record.State, deviceId, entrySpeed, queuedSerial, record.LaunchSerial, now, ahead);
                        if (action != RelayQueuedLaunchAction.Launch)
                        {
                            RelayBoostRuntime.ConsumeQueueSlot(record, deviceId);
                            // The skipped queued launch returns the exit allocation a three-way
                            // accelerator made when the item was enqueued.
                            if (tri != null)
                                tri.NotifyLaunchSkipped();
                            RelaySkipReason reason = action == RelayQueuedLaunchAction.SkipDuplicate
                                ? RelaySkipReason.DuplicateQueued
                                : RelaySkipReason.StaleQueued;
                            RelayBoostRuntime.TraceSkip(__instance, body, reason, "queued");
                            // Returning false skips LaunchObject; vanilla Accelerator.FixedUpdate
                            // continues and clears its queue, so the body is not left stuck.
                            return false;
                        }
                    }

                    // Consume the captured entry slot whether the queued launch proceeds or was
                    // skipped above, so the next re-entry of this device records a fresh serial.
                    if (hasSlot)
                        RelayBoostRuntime.ConsumeQueueSlot(record, deviceId);

                    // Item rear-entry uses the facility entry axis; the actual launch
                    // direction and stored LastDir stay unchanged.
                    Vector3 entryAxis = RelayBoostRuntime.ResolveItemEntryAxis(__instance, launchDirection);
                    entryDot = RelayBoostRules.ResolveEntryDot(
                        record.State, deviceId, now,
                        previousCenterX, previousCenterY, previousCenterZ,
                        currentDeviceCenter.x, currentDeviceCenter.y, currentDeviceCenter.z,
                        decisionVelocity.x, decisionVelocity.y, decisionVelocity.z,
                        entryAxis.x, entryAxis.y, entryAxis.z,
                        out usedLastDirection);
                    if (isUpccelerator)
                    {
                        entryDot = RelayBoostRules.ResolveUpcceleratorEntryDot(
                            record.State, deviceId, now, entryDot, usedLastDirection,
                            entryAxis.x, entryAxis.y, entryAxis.z,
                            out usedLastDirection);
                    }
#if RELAY_TRACE
                    traceVelocityDot = RelayBoostRules.ComputeRearDot(
                        decisionVelocity.x, decisionVelocity.y, decisionVelocity.z,
                        entryAxis.x, entryAxis.y, entryAxis.z);
                    traceLargeDirDot = RelayBoostRuntime.PreviousLargeDirectionDot(record.State, entryAxis);
#endif
                    // An open vacuum's suction launch counts as a rear entry when the item just
                    // came from a large launch still inside the relay window.
                    if (RelayBoostRules.TreatOpenVacuumAsRearEntry(openVacuum, record.State, now))
                    {
                        entryDot = 1f;
                        usedLastDirection = false;
                    }
                    source = "vanilla-trigger";
                }

                if (catchUp)
                    RelayBoostRuntime.ConsumeQueueSlot(record, deviceId);

#if RELAY_TRACE
                if (record != null)
                {
                    record.LaunchTraceVelocityDot = traceVelocityDot;
                    record.LaunchTraceLargeDirDot = traceLargeDirDot;
                }
#endif
                if (hasUpccEvaluation && upccCtxSource == "recheck")
                    source = "recheck";

                if (isUpccelerator && !hasUpccEvaluation)
                {
                    if (RelayBoostRuntime.TryResolveUpccGeometry(__instance, deviceId,
                            out Transform upccModel, out double resolvedAngle, out _) &&
                        RelayBoostRuntime.TryGetItemCenterWorld(body, record, out Vector3 centerWorld))
                    {
                        float fixedDt = Time.fixedDeltaTime;
                        if (!(fixedDt > 0f) || float.IsNaN(fixedDt) || float.IsInfinity(fixedDt))
                            fixedDt = 0f;
                        Vector3 preVelocity = RelayBoostRuntime.ResolveUpccPreVelocity(record, entryVelocity);
                        Vector3 previousCenter = RelayBoostRuntime.ResolveUpccPreviousCenter(
                            record, body, centerWorld, entryVelocity, fixedDt);
                        float entrySpeed = entryVelocity.magnitude;
                        float entityRadius = RelayBoostRuntime.ResolveItemRadius(record);
                        upccEval = RelayBoostRuntime.EvaluateUpccLocal(
                            upccModel, resolvedAngle, previousCenter, centerWorld, entrySpeed,
                            preVelocity, entryVelocity, entityRadius, fixedDt, true);
                        upccAngle = resolvedAngle;
                        hasUpccEvaluation = true;
                        if (!upccEval.Accept)
                        {
                            RelayBoostRuntime.MarkUpccDeferred(record, deviceId, now, centerWorld);
                            RelayBoostRuntime.TraceUpccRejected(record, deviceId, resolvedAngle,
                                upccEval, "vanilla", entrySpeed, now);
                            if (tri != null)
                                tri.NotifyLaunchSkipped();
                            return false;
                        }
                        Vector3 acceptWorld = upccModel.TransformPoint(new Vector3(
                            upccEval.LocalX, upccEval.LocalY, upccEval.LocalZ));
                        if (RelayBoostRuntime.IsPathBlocked(previousCenter, acceptWorld,
                                body.gameObject.layer, out Collider upccBlocker))
                        {
                            RelayBoostRuntime.EndUpccCandidate(record, "blocked", now);
                            RelayBoostTrace.SkipItem(body, deviceId, false, RelaySkipReason.Blocked,
                                "upcc blocked=" + RelayBoostRuntime.ColliderLabel(upccBlocker),
                                record.State, now);
                            if (tri != null)
                                tri.NotifyLaunchSkipped();
                            return false;
                        }
                    }
                }
#if RELAY_TRACE
                if (isUpccelerator && hasUpccEvaluation && record != null)
                {
                    record.LaunchTraceUpccAngle = (float)upccAngle;
                    record.LaunchTraceUpccSource = source == "vanilla-trigger" ? "vanilla" : source;
                    record.LaunchTraceUpccZone = (int)upccEval.Zone;
                    record.LaunchTraceUpccLateral = upccEval.LateralOffset;
                    record.LaunchTraceUpccAxial = upccEval.Axial;
                    record.LaunchTraceUpccUsedPrePath = upccEval.UsedPrePath;
                    record.LaunchTraceUpccLocal = new Vector3(upccEval.LocalX, upccEval.LocalY, upccEval.LocalZ);
                    record.LaunchTraceUpccPreVel = new Vector3(upccEval.PreVx, upccEval.PreVy, upccEval.PreVz);
                    record.LaunchTraceUpccCurVel = new Vector3(upccEval.CurVx, upccEval.CurVy, upccEval.CurVz);
                    record.LaunchTracePrePosition = body.transform.position;
                }
#endif
                float multiplier = RelayBoostRuntime.ResolveItem(
                    record, body, deviceId, isLarge, now, entryDot, usedLastDirection,
                    entryVelocity, launchDirection, source, originalSpeed);

                LaunchState state = new LaunchState
                {
                    DeviceId = deviceId,
                    IsLarge = isLarge,
                    Multiplier = multiplier,
                    LaunchDirection = launchDirection,
                    HasRecordSnapshot = true,
                    RecordSnapshot = recordSnapshot
                };
                // Expose state before mutating the instance so the finalizer always restores
                // both the force and the cue even if a later step throws.
                __state = state;
                // Bigccelerator sound: temporarily swap this accelerator's item cue for the
                // level-appropriate clone (level 1 is a valid sound even at multiplier 1x).
                if (isLarge)
                {
                    SECTR_AudioCue originalCue = __instance._itemAcceleratedCue;
                    SECTR_AudioCue primary;
                    SECTR_AudioCue overlay;
                    DeviceSoundRuntime.ResolveBigSounds(
                        originalCue, multiplier, DeviceSoundRole.Item, out primary, out overlay);
                    if (primary != null && primary != originalCue)
                    {
                        state.OriginalCue = originalCue;
                        state.CueModified = true;
                        __instance._itemAcceleratedCue = primary;
                        state.OverlayCue = overlay;
                    }
                }

                if (multiplier > 1f)
                {
                    float scaledX;
                    float scaledY;
                    float scaledZ;
                    if (RelayBoostRules.TryScaleLaunchVector(
                            force.x, force.y, force.z, multiplier, RelayBoostRules.ItemMaxLaunchSpeed,
                            out scaledX, out scaledY, out scaledZ))
                    {
                        state.OriginalForce = force;
                        __instance._accelerationForce = new Vector3(scaledX, scaledY, scaledZ);
                        state.Modified = true;
                    }
                    else
                    {
                        RelayBoostRuntime.WarnOnceSkipped("item launch", "non-finite scaled launch vector");
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("launch prefix", e);
                return true;
            }
        }

        [HarmonyPatch(typeof(Accelerator), "LaunchObject")]
        [HarmonyFinalizer]
        private static Exception Finalizer(Accelerator __instance, Rigidbody body, LaunchState __state, Exception __exception)
        {
            try
            {
                if (__state != null && __state.Modified && __instance != null)
                    __instance._accelerationForce = __state.OriginalForce;

                if (__state != null && __state.CueModified && __instance != null)
                    __instance._itemAcceleratedCue = __state.OriginalCue;

                if (__state != null && __state.OverlayCue != null && __exception == null && __instance != null)
                    DeviceSoundRuntime.PlayOverlay(__state.OverlayCue, __instance.transform.position);

                // A throwing LaunchObject must leave the item's pre-launch relay record intact.
                if (__state != null && __state.HasRecordSnapshot && __exception != null)
                    RelayBoostRuntime.RestoreItemSnapshot(body, __state.RecordSnapshot);

                if (__state != null && body != null && __exception == null && __state.ClearRelayRecord)
                    RelayBoostRuntime.ForgetItem(body);

                if (__state != null && body != null && __exception == null && !__state.ClearRelayRecord)
                    RelayBoostRuntime.AfterItemLaunch(__instance, body, __state.DeviceId, __state.IsLarge,
                        __state.Multiplier, __state.LaunchDirection);

                // Shared post-launch hook: once flight-velocity saving exists, call
                // AcceleratorFlightSave.OnLaunched(body) here (same pattern as the quota branch).
                // No flight-save feature is added in this step.
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("launch finalizer", e);
            }
            return __exception;
        }
    }

    // In-memory relay records only: nothing is written to saves, and losing the state (co-op
    // remote launches, reloads, scene changes) naturally falls back to 1x on the launching side.
    [HarmonyPatch]
    internal static class RelayBoostLifecyclePatch
    {
        [HarmonyPatch(typeof(AutoSaveDirector), "BeginLoad")]
        [HarmonyPrefix]
        private static void BeginLoadPrefix()
        {
            RelayBoostRuntime.Clear();
        }

        [HarmonyPatch(typeof(AutoSaveDirector), "StartNewGame")]
        [HarmonyPostfix]
        private static void StartNewGamePostfix()
        {
            RelayBoostRuntime.Clear();
        }

        [HarmonyPatch(typeof(SceneLoader), "LoadMainMenuSceneGroup")]
        [HarmonyPrefix]
        private static void LoadMainMenuPrefix()
        {
            RelayBoostRuntime.Clear();
        }
    }

    // Covers placed gadgets whose registration component enabled before the gadget model
    // existed (save load, placement) and cleans up when a gadget is picked up. The prefab
    // template and placement previews are rejected by the runtime's placed check.
    [HarmonyPatch]
    internal static class RelayBoostGadgetLifecyclePatch
    {
        [HarmonyPatch(typeof(Gadget), "Start")]
        [HarmonyPostfix]
        private static void GadgetStartPostfix(Gadget __instance)
        {
            RelayBoostRuntime.TryRegisterGadget(__instance);
        }

        [HarmonyPatch(typeof(Gadget), "OnPlaced")]
        [HarmonyPostfix]
        private static void GadgetPlacedPostfix(Gadget __instance)
        {
            RelayBoostRuntime.TryRegisterGadget(__instance);
        }

        // Gadget.GetModel() only becomes non-null after SetModel; saved gadgets can have their
        // lifecycle component enabled before that, so register again once the model arrives.
        [HarmonyPatch(typeof(Gadget), "SetModel")]
        [HarmonyPostfix]
        private static void GadgetSetModelPostfix(Gadget __instance)
        {
            RelayBoostRuntime.TryRegisterGadget(__instance);
        }

        [HarmonyPatch(typeof(Gadget), "OnDestroy")]
        [HarmonyPostfix]
        private static void GadgetDestroyPostfix(Gadget __instance)
        {
            RelayBoostRuntime.UnregisterGadget(__instance);
        }

        [HarmonyPatch(typeof(Gadget), nameof(Gadget.GadgetPickedUpOrStored))]
        [HarmonyPrefix]
        private static void GadgetPickedUpPrefix(Gadget __instance)
        {
            RelayBoostRuntime.UnregisterGadget(__instance);
        }
    }

    internal static class RelayBoostRuntime
    {
        private const float PruneInterval = 0.5f;
        // Bounded retry for placed gadgets whose model or components were not ready when their
        // lifecycle callbacks ran (one attempt per PruneInterval tick).
        private const int PendingRegistrationMaxAttempts = 20;
        private const float PendingRegistrationTimeoutSeconds = 10f;
        private const int QueueSlots = 6;
        private const float DefaultTriggerRadius = 1.0f;
        private const float DefaultItemRadius = 0.5f;
        private const float DefaultPlayerRadius = 0.6f;
        private const float DefaultPlayerHeight = 2.0f;
        private const float DefaultPlayerCenterOffset = 1.0f;

        internal struct QueueSlot
        {
            public int DeviceId;
            public long Serial;
        }

        internal sealed class ItemRecord
        {
            public Rigidbody Body;
            public RelayBoostState State;
            public Vector3 PrevPosition;
            public bool HasTrackedPosition;
            public long LaunchSerial;
            public float TrackExpiryTime;
            public float EntityRadius;
            public bool RadiusInitialized;
            public IdentifiableActor Actor;
            public QueueSlot[] Slots;
            // Speed of the previous movement step, or the launch velocity right after a launch
            // until the first non-zero displacement has been processed (the launch force can
            // take effect one physics step later).
            public Vector3 LastVelocity;
            public bool LaunchVelocityPending;
            // Upccelerator deferred entry re-check: item centre was near the ring but had not
            // entered the inner opening (or was too fast in the 60 degree ground box / front
            // zone). DeferredDeviceId is the release candidate state; the trace-only fields
            // keep the last candidate centre and sampled velocity for UPCC_END.
            public int DeferredDeviceId;
#if RELAY_TRACE
            public Vector3 DeferredPrevCenter;
            public Vector3 DeferredLastVelocity;
#endif
            public Collider CenterCollider;
#if RELAY_TRACE
            // Launch trace metadata is stored at resolve time and only emitted from
            // AfterItemLaunch once LaunchObject completed without throwing.
            public bool HasLaunchTrace;
            public string LaunchTraceSource;
            public Vector3 LaunchTraceEntryVelocity;
            public float LaunchTraceVelocityDot;
            public float LaunchTraceLargeDirDot;
            public float LaunchTraceEntryDot;
            public bool LaunchTraceUsedLastDirection;
            public float LaunchTraceSinceLast;
            public float LaunchTraceOriginalSpeed;
            public float LaunchTraceInheritedSpeed;
            public float LaunchTraceFinalSpeed;
            public string LaunchTraceFacility;
            public string LaunchTraceExit;
            public string LaunchTraceInheritReason;
            public float LaunchTraceUpccAngle;
            public string LaunchTraceUpccSource;
            public int LaunchTraceUpccZone;
            public float LaunchTraceUpccLateral;
            public float LaunchTraceUpccAxial;
            public bool LaunchTraceUpccUsedPrePath;
            public Vector3 LaunchTraceUpccLocal;
            public Vector3 LaunchTraceUpccPreVel;
            public Vector3 LaunchTraceUpccCurVel;
            public Vector3 LaunchTracePrePosition;
            public string UpccTraceRejectKey;
            public bool UpccFirstHitPending;
            public int UpccFirstHitDeviceId;
            public float UpccFirstHitAngle;
            public float UpccFirstHitExpire;
            // One entry per successful launch so several launches in the same physics step do
            // not overwrite each other's NEXTVEL record.
            public List<PendingNextStep> PendingNextSteps;
#endif
        }

        internal sealed class PlayerRecord
        {
            public SRCharacterController Controller;
            public RelayBoostState State;
            public Vector3 PrevPosition;
            public bool HasTrackedPosition;
            public float CapsuleRadius;
            public float CenterOffset;
            public float HalfAxis;
            public bool ShapeInitialized;
            // Same meaning as ItemRecord.LastVelocity.
            public Vector3 LastVelocity;
            public bool LaunchVelocityPending;
#if RELAY_TRACE
            public bool HasLaunchTrace;
            public string LaunchTraceSource;
            public Vector3 LaunchTraceEntryVelocity;
            public float LaunchTraceEntryDot;
            public bool LaunchTraceUsedLastDirection;
            public float LaunchTraceSinceLast;
            public List<PendingNextStep> PendingNextSteps;
#endif
        }

#if RELAY_TRACE
        internal sealed class PendingNextStep
        {
            public int DeviceId;
            public bool IsLarge;
            public float Multiplier;
            public Vector3 Direction;
            public float LaunchTime;
        }
#endif

        // One entry per placed relay-capable facility (one gadget), with one or two exits.
        // Filter and three-way facilities are one device with a primary and an optional
        // secondary exit accelerator.
        internal sealed class RelayDevice
        {
            public int Id;
            public RelayDeviceKind Kind;
            public bool IsLarge;
            public Component Owner;
            public Accelerator Accelerator;
            public Accelerator SecondaryAccelerator;
            public PlayerAccelerator Player;
            public FilterAccelerator Filter;
            public DoubleAccelerator Tri;
            public VacceleratorSwitch Vacuum;
            public Transform Root;
            public Vector3 Center;
            // Actual launch direction; used for launches, stored LastDir and the player flow.
            public Vector3 Direction;
            // Item entry axis: Direction projected onto the plane perpendicular to Root.up.
            public Vector3 EntryDirection;
            public float TriggerRadius;
            public bool GeometryValid;
            // Fixed components cached when the device is registered so per-step geometry
            // refresh does not call GetComponent again.
            public SphereCollider TriggerSphere;
            public UpccAngleSwitch UpccSwitch;
            public Transform UpccModel;
            public double UpccAngle;
        }

        private sealed class PendingRegistration
        {
            public Gadget Gadget;
            public string Facility;
            public string LastReason;
            public int Attempts;
            public float FirstTime;
        }

        private static readonly Dictionary<int, PendingRegistration> pendingRegistrations =
            new Dictionary<int, PendingRegistration>();
        private static readonly List<int> pendingRegistrationKeys = new List<int>();
        // Gadgets whose reference id could not be read yet but which were found to carry an
        // Accelerator component. Keeps the fallback child search to one per gadget.
        private static readonly Dictionary<int, Accelerator> inferredAccelerators =
            new Dictionary<int, Accelerator>();
#if RELAY_TRACE
        private static readonly Dictionary<int, string> registerTraceStatus = new Dictionary<int, string>();
#endif

        private static readonly Dictionary<int, ItemRecord> itemRecords = new Dictionary<int, ItemRecord>();
        private static readonly Dictionary<int, PlayerRecord> playerRecords = new Dictionary<int, PlayerRecord>();
        private static readonly Dictionary<int, RelayDevice> devicesById = new Dictionary<int, RelayDevice>();
        private static readonly List<RelayDevice> devices = new List<RelayDevice>();
        private static readonly List<int> pruneKeys = new List<int>();
        // A launch finalizer can forget the item record while ProcessItemRecords is iterating
        // the dictionary; queued keys are removed after the loop instead.
        private static readonly List<int> deferredForgetKeys = new List<int>();
        private static bool iteratingItemRecords;

        private struct RelayCandidate
        {
            public RelayDevice Device;
            public float T;
            public Vector3 Hit;
            // Item centre the accepted path starts from (Upccelerator candidates judge
            // centre paths, so their wall check must use the centre, not the body root).
            public Vector3 WallFrom;
            public bool HasUpccEvaluation;
            public double UpccAngle;
            public UpccAngleRules.UpccEntryEvaluation UpccEvaluation;
        }

        private static readonly List<RelayCandidate> itemCandidates = new List<RelayCandidate>();
        private static readonly List<RelayCandidate> playerCandidates = new List<RelayCandidate>();
        private static readonly Comparison<RelayCandidate> CandidateOrder = CompareCandidates;

        private static int CompareCandidates(RelayCandidate a, RelayCandidate b)
        {
            if (a.T < b.T)
                return -1;
            if (a.T > b.T)
                return 1;
            return a.Device.Id.CompareTo(b.Device.Id);
        }
        private static float nextPruneTime;
        private static double lastFixedTime = -1.0;
        private static SRCharacterController cachedLocalPlayer;
        private static float nextLocalPlayerResolveTime;
        private static readonly HashSet<string> warnedPlaces = new HashSet<string>(StringComparer.Ordinal);

        private static bool catchUpContextActive;
        private static int catchUpBodyId;
        private static int catchUpAcceleratorId;
        private static Vector3 catchUpVelocity;
        private static float catchUpDot;

        private static bool upccContextActive;
        private static int upccContextBodyId;
        private static int upccContextAcceleratorId;
        private static string upccContextSource;
        private static double upccContextAngle;
        private static UpccAngleRules.UpccEntryEvaluation upccContextEvaluation;
#if RELAY_TRACE
        private static readonly Il2CppStructArray<RaycastHit> firstHitHits =
            new Il2CppStructArray<RaycastHit>(32);
#endif

        internal static void GetDevice(Component device, out int deviceId, out bool isLarge)
        {
            Gadget gadget = device != null ? device.GetComponentInParent<Gadget>() : null;
            if (gadget == null)
            {
                deviceId = device != null ? device.GetInstanceID() : 0;
                isLarge = false;
                return;
            }

            deviceId = gadget.GetInstanceID();
            IdentifiableType type = gadget.identType;
            isLarge = type != null && type.ReferenceId == GadgetReferenceIds.Bigccelerator;
        }

        private static bool IsUnderPrefabParent(Transform target)
        {
            return target != null && EntryPoint.prefabParent != null &&
                (target == EntryPoint.prefabParent || target.IsChildOf(EntryPoint.prefabParent));
        }

        // True only for a placed gadget: not under the template root, active, with a gadget
        // model and not marked inactive. Placement previews and prefab templates have no model.
        private static bool IsPlacedGadget(Gadget gadget, out string reason)
        {
            reason = "ok";
            try
            {
                if (gadget == null)
                {
                    reason = "no-gadget";
                    return false;
                }
                if (!gadget.gameObject.activeInHierarchy)
                {
                    reason = "inactive-object";
                    return false;
                }
                if (IsUnderPrefabParent(gadget.transform))
                {
                    reason = "prefab-template";
                    return false;
                }
                var model = gadget.GetModel();
                if (model == null)
                {
                    reason = "no-model";
                    return false;
                }
                if (gadget.IsGadgetInactive())
                {
                    reason = "gadget-inactive";
                    return false;
                }
                return true;
            }
            catch
            {
                reason = "exception";
                return false;
            }
        }

        // gadget is returned whenever the component belongs to a gadget, even when the placed
        // check fails, so the failure can be traced and retried by gadget id.
        private static bool TryGetPlacedGadget(Component component, out Gadget gadget, out string reason)
        {
            gadget = null;
            reason = "no-component";
            try
            {
                if (component == null)
                    return false;
                if (!component.gameObject.activeInHierarchy)
                {
                    reason = "inactive-object";
                    return false;
                }
                if (IsUnderPrefabParent(component.transform))
                {
                    reason = "prefab-template";
                    return false;
                }
                gadget = component.GetComponentInParent<Gadget>();
                if (gadget == null)
                {
                    reason = "no-gadget";
                    return false;
                }
                if (!IsPlacedGadget(gadget, out reason))
                    return false;
                reason = "ok";
                return true;
            }
            catch
            {
                gadget = null;
                reason = "exception";
                return false;
            }
        }

        private static bool IsRetryableRegistrationReason(string reason)
        {
            return reason == "no-model" || reason == "inactive-object" || reason == "gadget-inactive" ||
                reason == "no-accelerator";
        }

        private static void QueuePendingRegistration(Gadget gadget, string facility, string reason)
        {
            if (gadget == null || !IsRetryableRegistrationReason(reason))
                return;
            if (IsUnderPrefabParent(gadget.transform))
                return;
            int gadgetId = gadget.GetInstanceID();
            PendingRegistration pending;
            if (pendingRegistrations.TryGetValue(gadgetId, out pending) && pending != null)
            {
                pending.Gadget = gadget;
                if (!string.IsNullOrEmpty(facility))
                    pending.Facility = facility;
                pending.LastReason = reason;
                return;
            }
            pendingRegistrations[gadgetId] = new PendingRegistration
            {
                Gadget = gadget,
                Facility = string.IsNullOrEmpty(facility) ? "Gadget" : facility,
                LastReason = reason,
                Attempts = 0,
                FirstTime = Time.time
            };
        }

        private static void FailRegistration(Gadget gadget, string facility, string reason, int deviceId)
        {
            QueuePendingRegistration(gadget, facility, reason);
            TraceRegister(gadget, deviceId, facility, false, reason);
        }

        [Conditional("RELAY_TRACE")]
        private static void TraceRegister(Gadget gadget, int deviceId, string facility, bool ok, string reason)
        {
#if RELAY_TRACE
            try
            {
                if (gadget == null)
                    return;
                int gadgetId = gadget.GetInstanceID();
                string status = facility + "|" + (ok ? "ok" : reason);
                string last;
                if (registerTraceStatus.TryGetValue(gadgetId, out last) && last == status)
                    return;
                registerTraceStatus[gadgetId] = status;
                RelayBoostTrace.Register(gadget, gadgetId, deviceId, facility, ok, reason, Time.time);
            }
            catch { }
#endif
        }

        private static bool TryGetRegistrationGadget(Component component, string facility, out Gadget gadget,
            out string reason)
        {
            if (!TryGetPlacedGadget(component, out gadget, out reason))
            {
                QueuePendingRegistration(gadget, facility, reason);
                TraceRegister(gadget, component != null ? component.GetInstanceID() : 0, facility, false, reason);
                return false;
            }
            reason = "ok";
            return true;
        }

        // Relay-device registry: one entry per placed gadget. Lifecycle components register
        // while active; the gadget Start/OnPlaced/SetModel hooks cover components that enabled
        // before the gadget model existed. Gadgets whose model is still missing are retried a
        // bounded number of times from Tick (no per-frame FindObjects or scene scans).
        private static bool TryGetRelayRegistration(Component owner, string facility,
            out Gadget gadget, out int deviceId, out bool isLarge)
        {
            gadget = null;
            deviceId = 0;
            isLarge = false;
            string reason;
            if (owner == null || !TryGetRegistrationGadget(owner, facility, out gadget, out reason))
                return false;
            GetDevice(owner, out deviceId, out isLarge);
            return true;
        }

        private static bool CheckRelayDefinition(Gadget gadget, string facility, int deviceId,
            bool isLarge, bool expectLarge)
        {
            if (isLarge == expectLarge)
                return true;
            FailRegistration(gadget, facility, "wrong-definition", deviceId);
            return false;
        }

        private static void CompleteRelayRegistration(Gadget gadget, string facility, int deviceId, bool added)
        {
            if (!added)
            {
                FailRegistration(gadget, facility, "add-failed", deviceId);
                return;
            }
            TraceRegister(gadget, deviceId, facility, true, "ok");
        }

        internal static void RegisterRelayDevice(PlayerAccelerator player)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(player, "Large", out gadget, out deviceId, out isLarge))
                    return;
                Accelerator accelerator = player.GetComponent<Accelerator>();
                if (accelerator == null)
                {
                    FailRegistration(gadget, "Large", "no-accelerator", deviceId);
                    return;
                }
                if (!CheckRelayDefinition(gadget, "Large", deviceId, isLarge, true))
                    return;
                CompleteRelayRegistration(gadget, "Large", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Large, true, player, accelerator, null, player,
                        null, null, null, gadget.transform, accelerator.GetComponent<SphereCollider>()));
            }
            catch (Exception e)
            {
                WarnOnce("register-large-device", e);
            }
        }

        internal static void RegisterRelayDevice(UpccAngleSwitch angleSwitch)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(angleSwitch, "Upccelerator", out gadget, out deviceId, out isLarge))
                    return;
                Accelerator accelerator = angleSwitch.GetComponentInChildren<Accelerator>(true);
                if (accelerator == null)
                {
                    FailRegistration(gadget, "Upccelerator", "no-accelerator", deviceId);
                    return;
                }
                if (!CheckRelayDefinition(gadget, "Upccelerator", deviceId, isLarge, false))
                    return;
                CompleteRelayRegistration(gadget, "Upccelerator", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Upccelerator, false, angleSwitch, accelerator, null, null,
                        null, null, null, gadget.transform, accelerator.GetComponent<SphereCollider>()));
            }
            catch (Exception e)
            {
                WarnOnce("register-angle-device", e);
            }
        }

        internal static void RegisterRelayDevice(FilterAccelerator filter)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(filter, "Filter", out gadget, out deviceId, out isLarge))
                    return;
                if (!CheckRelayDefinition(gadget, "Filter", deviceId, isLarge, false))
                    return;
                Accelerator primary = filter.StraightAccelerator;
                if (primary == null)
                    primary = gadget.GetComponentInChildren<Accelerator>(true);
                if (primary == null)
                {
                    FailRegistration(gadget, "Filter", "no-accelerator", deviceId);
                    return;
                }
                CompleteRelayRegistration(gadget, "Filter", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Filter, false, filter, primary, filter.SideAccelerator,
                        null, filter, null, null, gadget.transform, filter.GetComponent<SphereCollider>()));
            }
            catch (Exception e)
            {
                WarnOnce("register-filter-device", e);
            }
        }

        internal static void RegisterRelayDevice(DoubleAccelerator tri)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(tri, "Triaccelerator", out gadget, out deviceId, out isLarge))
                    return;
                if (!CheckRelayDefinition(gadget, "Triaccelerator", deviceId, isLarge, false))
                    return;
                Accelerator primary = tri.FirstAccelerator;
                if (primary == null)
                    primary = gadget.GetComponentInChildren<Accelerator>(true);
                if (primary == null)
                {
                    FailRegistration(gadget, "Triaccelerator", "no-accelerator", deviceId);
                    return;
                }
                CompleteRelayRegistration(gadget, "Triaccelerator", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Triaccelerator, false, tri, primary, tri.SecondAccelerator,
                        null, null, tri, null, gadget.transform, tri.GetComponent<SphereCollider>()));
            }
            catch (Exception e)
            {
                WarnOnce("register-tri-device", e);
            }
        }

        internal static void RegisterRelayDevice(VacceleratorSwitch vacuum)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(vacuum, "Vaccelerator", out gadget, out deviceId, out isLarge))
                    return;
                if (!CheckRelayDefinition(gadget, "Vaccelerator", deviceId, isLarge, false))
                    return;
                Accelerator primary = vacuum.EntryAccelerator;
                if (primary == null)
                    primary = gadget.GetComponentInChildren<Accelerator>(true);
                if (primary == null)
                {
                    FailRegistration(gadget, "Vaccelerator", "no-accelerator", deviceId);
                    return;
                }
                CompleteRelayRegistration(gadget, "Vaccelerator", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Vaccelerator, false, vacuum, primary, null, null,
                        null, null, vacuum, gadget.transform, vacuum.EntrySphere));
            }
            catch (Exception e)
            {
                WarnOnce("register-vacuum-device", e);
            }
        }

        internal static void RegisterRelayDevice(RelayAcceleratorLifecycle lifecycle)
        {
            try
            {
                Gadget gadget;
                int deviceId;
                bool isLarge;
                if (!TryGetRelayRegistration(lifecycle, "Normal", out gadget, out deviceId, out isLarge))
                    return;
                if (!CheckRelayDefinition(gadget, "Normal", deviceId, isLarge, false))
                    return;
                Accelerator accelerator = lifecycle.GetComponent<Accelerator>();
                if (accelerator == null)
                    accelerator = lifecycle.GetComponentInParent<Accelerator>();
                if (accelerator == null)
                    accelerator = gadget.GetComponentInChildren<Accelerator>(true);
                if (accelerator == null)
                {
                    FailRegistration(gadget, "Normal", "no-accelerator", deviceId);
                    return;
                }
                CompleteRelayRegistration(gadget, "Normal", deviceId,
                    AddRelayDevice(deviceId, RelayDeviceKind.Normal, false, lifecycle, accelerator, null, null,
                        null, null, null, gadget.transform, accelerator.GetComponent<SphereCollider>()));
            }
            catch (Exception e)
            {
                WarnOnce("register-normal-device", e);
            }
        }

        // True when the gadget's reference id identifies an accelerator facility (vanilla
        // Accelerator or one of the mod facilities). known is false when the id cannot be read
        // yet; the caller may then fall back to checking for an Accelerator component once.
        private static bool IsAcceleratorFacilityGadget(Gadget gadget, out bool known)
        {
            known = false;
            try
            {
                IdentifiableType type = gadget != null ? gadget.identType : null;
                string referenceId = type != null ? type.ReferenceId : null;
                if (string.IsNullOrEmpty(referenceId))
                    return false;
                known = true;
                return referenceId == GadgetReferenceIds.Accelerator ||
                    RanchKeepAwakeRules.IsModGadget(referenceId);
            }
            catch
            {
                known = false;
                return false;
            }
        }

        // Called by the Gadget Start/OnPlaced/SetModel hooks for every placed gadget. Facilities
        // with their own component register through that component; an ordinary accelerator gets
        // the small lifecycle component so enable/disable/destroy follow the gadget.
        internal static void TryRegisterGadget(Gadget gadget)
        {
            try
            {
                if (gadget == null)
                    return;
                Accelerator fallbackAccelerator = null;
                if (!IsAcceleratorFacilityGadget(gadget, out bool knownReference))
                {
                    // Known non-accelerator decorations stop before any child search or
                    // pending registration. An unreadable id falls back to one child search so
                    // a real accelerator is not dropped; SetModel calls this hook again if the
                    // model (and its components) were not ready yet.
                    if (knownReference || IsUnderPrefabParent(gadget.transform))
                        return;
                    int inferredId = gadget.GetInstanceID();
                    if (!inferredAccelerators.TryGetValue(inferredId, out fallbackAccelerator) ||
                        fallbackAccelerator == null)
                    {
                        fallbackAccelerator = gadget.GetComponentInChildren<Accelerator>(true);
                        if (fallbackAccelerator == null)
                        {
                            inferredAccelerators.Remove(inferredId);
                            return;
                        }
                        inferredAccelerators[inferredId] = fallbackAccelerator;
                    }
                }
                string reason;
                if (!IsPlacedGadget(gadget, out reason))
                {
                    QueuePendingRegistration(gadget, "Gadget", reason);
                    TraceRegister(gadget, 0, "Gadget", false, reason);
                    return;
                }
                FilterAccelerator filter = gadget.GetComponentInChildren<FilterAccelerator>(true);
                if (filter != null)
                {
                    RegisterRelayDevice(filter);
                    return;
                }
                DoubleAccelerator tri = gadget.GetComponentInChildren<DoubleAccelerator>(true);
                if (tri != null)
                {
                    RegisterRelayDevice(tri);
                    return;
                }
                VacceleratorSwitch vacuum = gadget.GetComponentInChildren<VacceleratorSwitch>(true);
                if (vacuum != null)
                {
                    RegisterRelayDevice(vacuum);
                    return;
                }
                PlayerAccelerator player = gadget.GetComponentInChildren<PlayerAccelerator>(true);
                if (player != null)
                {
                    RegisterRelayDevice(player);
                    return;
                }
                UpccAngleSwitch angleSwitch = gadget.GetComponentInChildren<UpccAngleSwitch>(true);
                if (angleSwitch != null)
                {
                    RegisterRelayDevice(angleSwitch);
                    return;
                }
                Accelerator accelerator = fallbackAccelerator;
                if (accelerator == null)
                    accelerator = gadget.GetComponentInChildren<Accelerator>(true);
                if (accelerator == null)
                {
                    FailRegistration(gadget, "Gadget", "no-accelerator", 0);
                    return;
                }
                RelayAcceleratorLifecycle lifecycle = accelerator.GetComponent<RelayAcceleratorLifecycle>();
                if (lifecycle == null)
                    lifecycle = accelerator.gameObject.AddComponent<RelayAcceleratorLifecycle>();
                else
                    RegisterRelayDevice(lifecycle);
            }
            catch (Exception e)
            {
                WarnOnce("register-gadget", e);
            }
        }

        internal static void UnregisterGadget(Gadget gadget)
        {
            try
            {
                if (gadget == null)
                    return;
                int deviceId = gadget.GetInstanceID();
                pendingRegistrations.Remove(deviceId);
                inferredAccelerators.Remove(deviceId);
#if RELAY_TRACE
                registerTraceStatus.Remove(deviceId);
#endif
                RelayDevice device;
                if (devicesById.TryGetValue(deviceId, out device) && device != null)
                {
                    devicesById.Remove(deviceId);
                    for (int i = devices.Count - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(devices[i], device))
                        {
                            devices.RemoveAt(i);
                            break;
                        }
                    }
                    return;
                }
                for (int i = devices.Count - 1; i >= 0; i--)
                {
                    RelayDevice entry = devices[i];
                    if (entry != null && entry.Id == deviceId)
                        devices.RemoveAt(i);
                }
            }
            catch (Exception e)
            {
                WarnOnce("unregister-gadget", e);
            }
        }

        private static bool AddRelayDevice(int deviceId, RelayDeviceKind kind, bool isLarge, Component owner,
            Accelerator accelerator, Accelerator secondary, PlayerAccelerator player,
            FilterAccelerator filter, DoubleAccelerator tri, VacceleratorSwitch vacuum,
            Transform root, SphereCollider triggerSphere)
        {
            if (deviceId == 0 || owner == null || accelerator == null)
                return false;
            RelayDevice device;
            if (!devicesById.TryGetValue(deviceId, out device) || device == null)
            {
                device = new RelayDevice { Id = deviceId };
                devicesById[deviceId] = device;
                devices.Add(device);
            }
            device.Kind = kind;
            device.IsLarge = isLarge;
            device.Owner = owner;
            device.Accelerator = accelerator;
            device.SecondaryAccelerator = secondary;
            device.Player = player;
            device.Filter = filter;
            device.Tri = tri;
            device.Vacuum = vacuum;
            device.Root = root;
            device.TriggerSphere = triggerSphere;
            RefreshGeometry(device);
            return true;
        }

        internal static void UnregisterRelayDevice(Component owner)
        {
            try
            {
                if (owner == null)
                    return;
                for (int i = devices.Count - 1; i >= 0; i--)
                {
                    RelayDevice device = devices[i];
                    if (device != null && device.Owner == owner)
                    {
                        devices.RemoveAt(i);
                        RelayDevice byId;
                        if (devicesById.TryGetValue(device.Id, out byId) && ReferenceEquals(byId, device))
                            devicesById.Remove(device.Id);
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("unregister-relay-device", e);
            }
        }

        private static void RefreshGeometry(RelayDevice device)
        {
            if (device == null)
                return;
            device.GeometryValid = false;
            if (device.Accelerator == null)
                return;
            try
            {
                Accelerator accelerator = device.Accelerator;
                SphereCollider sphere = device.TriggerSphere;
                if (sphere != null)
                {
                    Vector3 scale = sphere.transform.lossyScale;
                    float scaled = RelayBoostRules.ScaleRadius(sphere.radius, scale.x, scale.y, scale.z);
                    device.TriggerRadius = scaled > 0f ? scaled : DefaultTriggerRadius;
                    device.Center = sphere.transform.TransformPoint(sphere.center);
                }
                else
                {
                    device.TriggerRadius = DefaultTriggerRadius;
                    device.Center = accelerator.transform.position;
                }

                if (device.Kind == RelayDeviceKind.Upccelerator)
                {
                    UpccAngleSwitch upccSwitch = device.UpccSwitch;
                    if (upccSwitch == null)
                    {
                        upccSwitch = device.Owner as UpccAngleSwitch;
                        if (upccSwitch == null)
                            upccSwitch = accelerator.GetComponentInParent<UpccAngleSwitch>();
                        device.UpccSwitch = upccSwitch;
                    }
                    if (upccSwitch != null)
                    {
                        device.UpccModel = upccSwitch.ModelTransform;
                        device.UpccAngle = upccSwitch.AppliedAngle;
                    }
                    if (device.UpccModel == null && sphere != null)
                        device.UpccModel = sphere.transform.parent;
                    if (device.UpccModel == null)
                        device.UpccModel = accelerator.transform.parent;
                }

                Vector3 direction;
                if (!TryGetAcceleratorDirection(accelerator, out direction))
                    return;
                device.Direction = direction;
                // Item entry axis is decided by the facility (filter straight path, three-way
                // exit midline, or the launch direction projected onto the root-up plane).
                Vector3 up = Vector3.up;
                if (device.Root != null)
                {
                    Vector3 rootUp = device.Root.up;
                    if (RelayBoostRules.IsValidDirection(rootUp.x, rootUp.y, rootUp.z))
                        up = rootUp;
                }
                if (!ComputeFacilityEntryAxis(device.Owner, device.Direction, up, out Vector3 entryDirection))
                    return;
                device.EntryDirection = entryDirection;
                if (!RelayBoostRules.IsFiniteVector(device.Center.x, device.Center.y, device.Center.z))
                    return;
                device.GeometryValid = true;
            }
            catch
            {
                device.GeometryValid = false;
            }
        }

        // Angle switches update the trigger sphere outside the per-step refresh; update the
        // cached radius and collider-world centre immediately for catch-up checks.
        internal static void RefreshDeviceGeometry(Gadget gadget)
        {
            try
            {
                if (gadget == null)
                    return;
                int deviceId = gadget.GetInstanceID();
                RelayDevice device;
                if (devicesById.TryGetValue(deviceId, out device) && device != null)
                    RefreshGeometry(device);
            }
            catch (Exception e)
            {
                WarnOnce("refresh-gadget-geometry", e);
            }
        }

        internal static bool TryGetUpccModel(RelayDevice device, Accelerator accelerator,
            out Transform model, out double angle)
        {
            model = null;
            angle = UpccAngleRules.DefaultAngle;
            UpccAngleSwitch upccSwitch = device != null ? device.UpccSwitch : null;
            if (upccSwitch == null && accelerator != null)
            {
                try
                {
                    upccSwitch = accelerator.GetComponentInParent<UpccAngleSwitch>();
                    if (upccSwitch == null)
                    {
                        Gadget gadget = accelerator.GetComponentInParent<Gadget>();
                        if (gadget != null)
                            upccSwitch = gadget.GetComponentInChildren<UpccAngleSwitch>(true);
                    }
                }
                catch
                {
                    upccSwitch = null;
                }
            }
            if (upccSwitch != null)
            {
                model = upccSwitch.ModelTransform;
                angle = upccSwitch.AppliedAngle;
            }
            if (model == null && device != null)
            {
                model = device.UpccModel;
                if (upccSwitch == null)
                    angle = device.UpccAngle;
            }
            if (model == null && accelerator != null)
                model = accelerator.transform.parent;
            return model != null;
        }

        internal static bool TryResolveUpccGeometry(Accelerator accelerator, int deviceId,
            out Transform model, out double angle, out RelayDevice device)
        {
            device = null;
            devicesById.TryGetValue(deviceId, out device);
            return TryGetUpccModel(device, accelerator, out model, out angle);
        }

        internal static bool TryGetItemCenterWorld(Rigidbody body, ItemRecord record, out Vector3 center)
        {
            center = Vector3.zero;
            if (body == null)
                return false;
            try
            {
                Collider collider = record != null ? record.CenterCollider : null;
                if (collider == null || collider.gameObject == null || collider.attachedRigidbody != body)
                {
                    collider = null;
                    Collider[] colliders = body.GetComponentsInChildren<Collider>(true);
                    for (int i = 0; colliders != null && i < colliders.Length; i++)
                    {
                        Collider candidate = colliders[i];
                        if (candidate == null || candidate.isTrigger || candidate.attachedRigidbody != body)
                            continue;
                        collider = candidate;
                        break;
                    }
                    if (record != null)
                        record.CenterCollider = collider;
                }
                if (collider != null)
                {
                    Bounds bounds = collider.bounds;
                    center = bounds.center;
                    if (RelayBoostRules.IsFiniteVector(center.x, center.y, center.z))
                        return true;
                }
            }
            catch
            {
            }
            center = body.position;
            return RelayBoostRules.IsFiniteVector(center.x, center.y, center.z);
        }

        internal static UpccAngleRules.UpccEntryEvaluation EvaluateUpccLocal(Transform model, double angle,
            Vector3 prevWorld, Vector3 currentWorld, float speed,
            Vector3 preVelocity, Vector3 currentVelocity, float entityRadius, float deltaTime,
            bool vanillaTriggered)
        {
            if (model == null)
                return default(UpccAngleRules.UpccEntryEvaluation);
            Vector3 prev = model.InverseTransformPoint(prevWorld);
            Vector3 current = model.InverseTransformPoint(currentWorld);
            Vector3 preLocal = model.InverseTransformVector(preVelocity);
            Vector3 curLocal = model.InverseTransformVector(currentVelocity);
            return UpccAngleRules.EvaluateEntry(angle,
                prev.x, prev.y, prev.z, current.x, current.y, current.z, speed,
                preLocal.x, preLocal.y, preLocal.z,
                curLocal.x, curLocal.y, curLocal.z,
                entityRadius, deltaTime, vanillaTriggered);
        }

        // Pre-impact item velocity for Upccelerator entry and inheritance decisions: the
        // previous tracked step's velocity once the item is tracked, else the given velocity.
        internal static Vector3 ResolveUpccPreVelocity(ItemRecord record, Vector3 fallback)
        {
            if (record != null && record.HasTrackedPosition &&
                RelayBoostRules.IsFiniteVector(record.LastVelocity.x, record.LastVelocity.y, record.LastVelocity.z))
                return record.LastVelocity;
            return fallback;
        }

        // Previous item centre for the vanilla trigger path: tracked items replay the same
        // root displacement as this step; untracked first triggers use the sampled velocity.
        internal static Vector3 ResolveUpccPreviousCenter(ItemRecord record, Rigidbody body,
            Vector3 currentCenter, Vector3 fallbackVelocity, float deltaTime)
        {
            if (record != null && record.HasTrackedPosition && body != null)
            {
                Vector3 currentRoot = body.position;
                Vector3 delta = currentRoot - record.PrevPosition;
                if (RelayBoostRules.IsFiniteVector(delta.x, delta.y, delta.z))
                    return currentCenter - delta;
            }
            return currentCenter - fallbackVelocity * deltaTime;
        }

        internal static void MarkUpccDeferred(ItemRecord record, int deviceId, float now, Vector3 currentCenter)
        {
            if (record == null)
                return;
            if (record.DeferredDeviceId != 0 && record.DeferredDeviceId != deviceId)
                EndUpccCandidate(record, "left-range", now);
            record.DeferredDeviceId = deviceId;
#if RELAY_TRACE
            record.DeferredPrevCenter = currentCenter;
#endif
            record.TrackExpiryTime = now + RelayBoostRules.RelayWindowSeconds;
            Rigidbody body = record.Body;
            Vector3 sampledVelocity = Vector3.zero;
            if (body != null)
            {
                Vector3 velocity = body.linearVelocity;
                if (RelayBoostRules.IsFiniteVector(velocity.x, velocity.y, velocity.z))
                    sampledVelocity = velocity;
            }
#if RELAY_TRACE
            record.DeferredLastVelocity = sampledVelocity;
#endif
            if (!record.HasTrackedPosition && body != null)
            {
                // A rejected first trigger was not tracked before; start tracking now so the
                // deferred candidate is re-judged on subsequent physics steps.
                Vector3 position = body.position;
                if (RelayBoostRules.IsFiniteVector(position.x, position.y, position.z))
                {
                    record.PrevPosition = position;
                    record.HasTrackedPosition = true;
                }
                record.LastVelocity = sampledVelocity;
                record.LaunchVelocityPending = false;
            }
        }

        // Ends the active Upccelerator deferred candidate once and clears it. The trace line is
        // emitted only for the single transition out of the candidate state.
        internal static void EndUpccCandidate(ItemRecord record, string reason, float now)
        {
            if (record == null || record.DeferredDeviceId == 0)
                return;
#if RELAY_TRACE
            int deviceId = record.DeferredDeviceId;
            record.UpccTraceRejectKey = null;
            if (record.Body != null)
            {
                RelayBoostTrace.UpccEnd(record.Body, deviceId, reason,
                    record.DeferredPrevCenter, record.DeferredLastVelocity, now);
            }
            record.DeferredPrevCenter = default(Vector3);
            record.DeferredLastVelocity = default(Vector3);
#endif
            record.DeferredDeviceId = 0;
        }

        private static bool IsInsideUpccRange(RelayDevice device, Transform model, double angle,
            Vector3 centerWorld, float entityRadius)
        {
            if (device != null)
            {
                float combined = RelayBoostRules.ComputeEffectiveRadius(device.TriggerRadius, entityRadius);
                if (combined >= 0f)
                {
                    float dx = centerWorld.x - device.Center.x;
                    float dy = centerWorld.y - device.Center.y;
                    float dz = centerWorld.z - device.Center.z;
                    if ((double)dx * dx + (double)dy * dy + (double)dz * dz <= (double)combined * combined)
                        return true;
                }
            }
            if (model != null && UpccAngleRules.IsGroundZoneAngle(angle))
            {
                Vector3 local = model.InverseTransformPoint(centerWorld);
                if (UpccAngleRules.IsInsideGroundBox(angle, local.x, local.y, local.z))
                    return true;
            }
            return false;
        }

        private static void SetUpccContext(Accelerator accelerator, Rigidbody body, double angle,
            UpccAngleRules.UpccEntryEvaluation evaluation, string source)
        {
            upccContextActive = true;
            upccContextAcceleratorId = accelerator != null ? accelerator.GetInstanceID() : 0;
            upccContextBodyId = body != null ? body.GetInstanceID() : 0;
            upccContextSource = source;
            upccContextAngle = angle;
            upccContextEvaluation = evaluation;
        }

        private static void ClearUpccContext()
        {
            upccContextActive = false;
            upccContextAcceleratorId = 0;
            upccContextBodyId = 0;
            upccContextSource = null;
            upccContextAngle = 0.0;
            upccContextEvaluation = default(UpccAngleRules.UpccEntryEvaluation);
        }

        internal static bool TryGetUpccContext(Accelerator accelerator, Rigidbody body,
            out string source, out double angle, out UpccAngleRules.UpccEntryEvaluation evaluation)
        {
            source = upccContextSource;
            angle = upccContextAngle;
            evaluation = upccContextEvaluation;
            return upccContextActive && accelerator != null && body != null &&
                accelerator.GetInstanceID() == upccContextAcceleratorId &&
                body.GetInstanceID() == upccContextBodyId;
        }

        [Conditional("RELAY_TRACE")]
        internal static void TraceUpccRejected(ItemRecord record, int deviceId, double angle,
            UpccAngleRules.UpccEntryEvaluation evaluation, string source, float speed, float now)
        {
#if RELAY_TRACE
            if (record == null || record.Body == null)
                return;
            string key = deviceId.ToString(CultureInfo.InvariantCulture) + "|" +
                angle.ToString("0.##", CultureInfo.InvariantCulture) + "|" +
                evaluation.Zone + "|" + evaluation.Reject + "|" + source;
            if (record.UpccTraceRejectKey == key)
                return;
            record.UpccTraceRejectKey = key;
            string detail = "upcc-reject src=" + source + " angle=" +
                angle.ToString("0.##", CultureInfo.InvariantCulture) +
                " reason=" + UpccAngleRules.DescribeReject(evaluation.Reject) +
                " zone=" + evaluation.Zone +
                " lateral=" + Format3(evaluation.LateralOffset) +
                " axial=" + Format3(evaluation.Axial) +
                " speed=" + Format3(speed);
            RelayBoostTrace.SkipItem(record.Body, deviceId, false, RelaySkipReason.UpccRejected,
                detail, record.State, now);
#endif
        }

        private static string Format3(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        internal static void ReevaluateRestingUpccelerator(UpccAngleSwitch angleSwitch)
        {
            try
            {
                if (angleSwitch == null)
                    return;
                Accelerator accelerator = angleSwitch.Accelerator;
                SphereCollider triggerSphere = angleSwitch.TriggerSphere;
                Transform model = angleSwitch.ModelTransform;
                if (accelerator == null || triggerSphere == null || model == null ||
                    accelerator._objectsToLaunch == null)
                    return;
                double angle = angleSwitch.AppliedAngle;
                Vector3 center = triggerSphere.transform.TransformPoint(triggerSphere.center);
                Vector3 scale = triggerSphere.transform.lossyScale;
                float radius = RelayBoostRules.ScaleRadius(
                    triggerSphere.radius, scale.x, scale.y, scale.z);
                if (!(radius > 0f))
                    return;
                int deviceId;
                bool isLarge;
                GetDevice(accelerator, out deviceId, out isLarge);
                HashSet<int> seen = new HashSet<int>();
                float now = Time.time;
                Collider[] sphereHits = Physics.OverlapSphere(
                    center, radius, ~0, QueryTriggerInteraction.Collide);
                ReevaluateRestingHits(accelerator, deviceId, model, angle, sphereHits, seen, now);
                if (UpccAngleRules.IsGroundZoneAngle(angle))
                {
                    BoxCollider groundBox = angleSwitch.GroundTriggerBox;
                    if (groundBox != null && groundBox.gameObject.activeInHierarchy)
                    {
                        Bounds bounds = groundBox.bounds;
                        Collider[] boxHits = Physics.OverlapBox(
                            bounds.center, bounds.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
                        ReevaluateRestingHits(accelerator, deviceId, model, angle, boxHits, seen, now);
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("upcc resting recheck", e);
            }
        }

        private static void ReevaluateRestingHits(Accelerator accelerator, int deviceId, Transform model,
            double angle, Collider[] hits, HashSet<int> seen, float now)
        {
            if (hits == null || hits.Length == 0)
                return;
            float maxSpeedSq = UpccAngleRules.RestingItemMaxSpeed * UpccAngleRules.RestingItemMaxSpeed;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider hit = hits[i];
                if (hit == null)
                    continue;
                Rigidbody body = hit.attachedRigidbody;
                if (body == null)
                    continue;
                if (!seen.Add(body.GetInstanceID()))
                    continue;
                if (IsQueuedForLaunch(accelerator, body))
                    continue;
                if (!IsItemEligibleForCatchUp(accelerator, body))
                    continue;
                Vector3 velocity = body.linearVelocity;
                if (!RelayBoostRules.IsFiniteVector(velocity.x, velocity.y, velocity.z))
                    continue;
                float speed = velocity.magnitude;
                if (speed * speed > maxSpeedSq)
                    continue;
                ItemRecord record = EnsureItemRecord(body, now);
                if (record == null)
                    continue;
                if (!TryGetItemCenterWorld(body, record, out Vector3 centerWorld))
                    continue;
                float entityRadius = ResolveItemRadius(record);
                UpccAngleRules.UpccEntryEvaluation evaluation =
                    EvaluateUpccLocal(model, angle, centerWorld, centerWorld, speed,
                        velocity, velocity, entityRadius, 0f, false);
                if (!evaluation.Accept)
                {
                    TraceUpccRejected(record, deviceId, angle, evaluation, "recheck", speed, now);
                    continue;
                }
                RemoveQueuedBody(accelerator, body);
                ConsumeQueueSlot(record, deviceId);
                SetUpccContext(accelerator, body, angle, evaluation, "recheck");
                RelayRecordSnapshot before = CaptureItemSnapshot(body);
                try
                {
                    accelerator.LaunchObject(body);
                }
                catch (Exception e)
                {
                    WarnOnce("upcc resting launch", e);
                    RestoreItemSnapshot(body, before);
                    RelayBoostTrace.SkipItem(body, deviceId, false, RelaySkipReason.LaunchFailed,
                        "recheck", before.State, now);
                }
                finally
                {
                    ClearUpccContext();
                }
            }
        }

        private static bool TryTraceFirstHit(ItemRecord record, Vector3 previousRoot, Vector3 currentRoot,
            float distance, float now)
        {
#if RELAY_TRACE
            if (record == null || record.Body == null || !record.UpccFirstHitPending)
                return false;
            if (now > record.UpccFirstHitExpire)
            {
                record.UpccFirstHitPending = false;
                return true;
            }
            if (distance <= 1e-5f)
                return false;
            if (!TryGetItemCenterWorld(record.Body, record, out Vector3 currentCenter))
                return false;
            Vector3 previousCenter = currentCenter - (currentRoot - previousRoot);
            Vector3 delta = currentCenter - previousCenter;
            float length = delta.magnitude;
            if (!(length > 1e-5f) || float.IsNaN(length) || float.IsInfinity(length))
                return false;
            int count;
            try
            {
                count = Physics.RaycastNonAlloc(previousCenter, delta / length, firstHitHits, length, ~0,
                    QueryTriggerInteraction.Ignore);
            }
            catch
            {
                return false;
            }
            float best = float.MaxValue;
            Collider bestCollider = null;
            for (int i = 0; i < count && i < firstHitHits.Length; i++)
            {
                Collider collider = firstHitHits[i].collider;
                if (collider == null || collider.isTrigger)
                    continue;
                Rigidbody attached = collider.attachedRigidbody;
                if (attached == record.Body)
                    continue;
                if (collider.transform != null && record.Body.transform != null &&
                    collider.transform.IsChildOf(record.Body.transform))
                    continue;
                if (firstHitHits[i].distance < best)
                {
                    best = firstHitHits[i].distance;
                    bestCollider = collider;
                }
            }
            if (bestCollider == null)
                return false;
            record.UpccFirstHitPending = false;
            RelayBoostTrace.UpccFirstHit(record.Body, record.UpccFirstHitDeviceId,
                record.UpccFirstHitAngle, bestCollider, currentCenter, now);
            return true;
#else
            return false;
#endif
        }

        private static float Clamp01(float value)
        {
            if (value < 0f)
                return 0f;
            if (value > 1f)
                return 1f;
            return value;
        }

        internal static float Magnitude(Vector3 value)
        {
            double lengthSq = (double)value.x * value.x + (double)value.y * value.y + (double)value.z * value.z;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq) || lengthSq <= 0.0)
                return double.IsPositiveInfinity(lengthSq) ? float.PositiveInfinity : 0f;
            return (float)Math.Sqrt(lengthSq);
        }

        private static Vector3 Normalize(Vector3 value)
        {
            double lengthSq = (double)value.x * value.x + (double)value.y * value.y + (double)value.z * value.z;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq) || lengthSq <= 1e-12)
                return Vector3.zero;
            double scale = 1.0 / Math.Sqrt(lengthSq);
            return new Vector3((float)(value.x * scale), (float)(value.y * scale), (float)(value.z * scale));
        }

        // Real launch direction of one exit accelerator (transform rotation * force), normalized.
        private static bool TryGetAcceleratorDirection(Accelerator accelerator, out Vector3 direction)
        {
            direction = Vector3.zero;
            if (accelerator == null)
                return false;
            Vector3 force = accelerator._accelerationForce;
            Vector3 raw = accelerator.transform.rotation * force;
            if (!RelayBoostRules.IsValidDirection(raw.x, raw.y, raw.z))
                raw = accelerator.transform.forward;
            if (!RelayBoostRules.IsValidDirection(raw.x, raw.y, raw.z))
                return false;
            Vector3 normalized = Normalize(raw);
            if (!RelayBoostRules.IsValidDirection(normalized.x, normalized.y, normalized.z))
                return false;
            direction = normalized;
            return true;
        }

        // Shared facility entry-axis resolver used by both the normal trigger launch path and
        // the catch-up path. owner is the facility component (FilterAccelerator /
        // DoubleAccelerator) or null for ordinary, Upccelerator and large accelerators.
        private static bool ComputeFacilityEntryAxis(Component owner, Vector3 launchDirection, Vector3 up, out Vector3 axis)
        {
            axis = launchDirection;
            RelayBoostRules.RelayEntryAxisKind kind = RelayBoostRules.RelayEntryAxisKind.Default;
            Vector3 straight = launchDirection;
            Vector3 exitA = launchDirection;
            Vector3 exitB = Vector3.zero;
            FilterAccelerator filter = owner as FilterAccelerator;
            DoubleAccelerator tri = owner as DoubleAccelerator;
            if (filter != null)
            {
                if (TryGetAcceleratorDirection(filter.StraightAccelerator, out straight))
                    kind = RelayBoostRules.RelayEntryAxisKind.Straight;
            }
            else if (tri != null)
            {
                if (TryGetAcceleratorDirection(tri.FirstAccelerator, out exitA) &&
                    TryGetAcceleratorDirection(tri.SecondAccelerator, out exitB))
                    kind = RelayBoostRules.RelayEntryAxisKind.Midline;
            }

            RelayBoostRules.ComputeFacilityEntryAxis(
                kind,
                launchDirection.x, launchDirection.y, launchDirection.z,
                straight.x, straight.y, straight.z,
                exitA.x, exitA.y, exitA.z,
                exitB.x, exitB.y, exitB.z,
                up.x, up.y, up.z,
                out float axisX, out float axisY, out float axisZ);
            Vector3 result = new Vector3(axisX, axisY, axisZ);
            if (!RelayBoostRules.IsValidDirection(result.x, result.y, result.z))
                return false;
            axis = result;
            return true;
        }

        internal static Vector3 GetTriggerCenter(Accelerator accelerator)
        {
            if (accelerator == null)
                return Vector3.zero;
            int deviceId;
            bool isLarge;
            GetDevice(accelerator, out deviceId, out isLarge);
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device != null)
            {
                if (device.TriggerSphere != null)
                    return device.TriggerSphere.transform.TransformPoint(device.TriggerSphere.center);
                if (device.GeometryValid)
                    return device.Center;
            }
            SphereCollider sphere = accelerator.GetComponent<SphereCollider>();
            if (sphere != null)
                return sphere.transform.TransformPoint(sphere.center);
            try
            {
                // Filter and three-way trigger containers are siblings of the exits under the
                // gadget model, not parents of the exit accelerators.
                Gadget gadget = accelerator.GetComponentInParent<Gadget>();
                if (gadget != null)
                {
                    FilterAccelerator filter = gadget.GetComponentInChildren<FilterAccelerator>(true);
                    if (filter != null)
                    {
                        sphere = filter.GetComponent<SphereCollider>();
                        if (sphere != null)
                            return sphere.transform.TransformPoint(sphere.center);
                    }
                    DoubleAccelerator tri = gadget.GetComponentInChildren<DoubleAccelerator>(true);
                    if (tri != null)
                    {
                        sphere = tri.GetComponent<SphereCollider>();
                        if (sphere != null)
                            return sphere.transform.TransformPoint(sphere.center);
                    }
                }
            }
            catch
            {
            }
            return accelerator.transform.position;
        }

        // True for an Upccelerator launch: registered kind, or before registration the angle
        // switch on the same gadget. Used only for the item entry-dot direction rule.
        internal static bool IsUpcceleratorLaunch(Accelerator accelerator, int deviceId)
        {
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device != null)
                return device.Kind == RelayDeviceKind.Upccelerator;
            if (accelerator == null)
                return false;
            try
            {
                return accelerator.GetComponentInParent<UpccAngleSwitch>() != null;
            }
            catch
            {
                return false;
            }
        }

        // Three-way exit currently selected for a launch. Registered facilities reuse their
        // cached component; an unregistered prefab launch resolves the parent once.
        internal static DoubleAccelerator ResolveLaunchTri(Accelerator accelerator, int deviceId)
        {
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device != null)
                return device.Tri;
            if (accelerator == null)
                return null;
            try
            {
                Gadget gadget = accelerator.GetComponentInParent<Gadget>();
                if (gadget != null)
                {
                    DoubleAccelerator facility = gadget.GetComponentInChildren<DoubleAccelerator>(true);
                    if (facility != null)
                        return facility;
                }
                return accelerator.GetComponentInParent<DoubleAccelerator>();
            }
            catch
            {
                return null;
            }
        }

        // Entry axis for an item launch. A registered facility reuses its cached owner; an
        // unregistered launch (prefab/hot path before registration) resolves the facility
        // components once here. Never changes the actual launch direction or the stored LastDir.
        internal static Vector3 ResolveItemEntryAxis(Accelerator accelerator, Vector3 launchDirection)
        {
            if (accelerator != null)
            {
                int deviceId;
                bool isLarge;
                GetDevice(accelerator, out deviceId, out isLarge);
                RelayDevice device;
                if (devicesById.TryGetValue(deviceId, out device) && device != null)
                {
                    Vector3 deviceUp = Vector3.up;
                    if (device.Root != null)
                    {
                        Vector3 rootUp = device.Root.up;
                        if (RelayBoostRules.IsValidDirection(rootUp.x, rootUp.y, rootUp.z))
                            deviceUp = rootUp;
                    }
                    if (ComputeFacilityEntryAxis(device.Owner, launchDirection, deviceUp, out Vector3 cachedAxis))
                    {
                        device.EntryDirection = cachedAxis;
                        return cachedAxis;
                    }
                }
            }
            Vector3 up = Vector3.up;
            Component owner = null;
            try
            {
                Gadget gadget = accelerator != null && accelerator._gadget != null
                    ? accelerator._gadget
                    : (accelerator != null ? accelerator.GetComponentInParent<Gadget>() : null);
                if (gadget != null && gadget.transform != null)
                    up = gadget.transform.up;
                if (accelerator != null)
                {
                    if (gadget != null)
                    {
                        FilterAccelerator filter = gadget.GetComponentInChildren<FilterAccelerator>(true);
                        if (filter != null)
                            owner = filter;
                        else
                        {
                            DoubleAccelerator tri = gadget.GetComponentInChildren<DoubleAccelerator>(true);
                            if (tri != null)
                                owner = tri;
                        }
                    }
                    if (owner == null)
                    {
                        FilterAccelerator filter = accelerator.GetComponentInParent<FilterAccelerator>();
                        if (filter != null)
                            owner = filter;
                        else
                        {
                            DoubleAccelerator tri = accelerator.GetComponentInParent<DoubleAccelerator>();
                            if (tri != null)
                                owner = tri;
                        }
                    }
                }
            }
            catch
            {
                up = Vector3.up;
                owner = null;
            }
            if (ComputeFacilityEntryAxis(owner, launchDirection, up, out Vector3 entry))
                return entry;
            return launchDirection;
        }

        internal static bool TryGetDeviceCenter(int deviceId, out Vector3 center)
        {
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device.GeometryValid)
            {
                RefreshGeometry(device);
                if (device.GeometryValid)
                {
                    center = device.Center;
                    return true;
                }
            }
            center = Vector3.zero;
            return false;
        }

        internal static bool HasFiniteItemPosition(Rigidbody body)
        {
            if (body == null)
                return false;
            Vector3 position = body.position;
            return RelayBoostRules.IsFiniteVector(position.x, position.y, position.z);
        }

        internal static bool HasFinitePlayerPosition(SRCharacterController controller)
        {
            if (controller == null)
                return false;
            Vector3 position = controller.transform.position;
            return RelayBoostRules.IsFiniteVector(position.x, position.y, position.z);
        }

        internal static ItemRecord EnsureItemRecord(Rigidbody body, float now)
        {
            if (body == null)
                return null;
            int key = body.GetInstanceID();
            ItemRecord record;
            if (itemRecords.TryGetValue(key, out record) && record.Body == body)
                return record;
            // Position tracking starts only after a successful launch (AfterItemLaunch); a
            // record created by a rejected trigger entry is not tracked yet.
            record = new ItemRecord
            {
                Body = body,
                Actor = FilterAccelerator.ResolveActor(body),
                Slots = new QueueSlot[QueueSlots],
                TrackExpiryTime = now + RelayBoostRules.RelayWindowSeconds,
                EntityRadius = DefaultItemRadius,
                RadiusInitialized = false
            };
            itemRecords[key] = record;
            return record;
        }

        private static bool TryGetItemRecord(Rigidbody body, out ItemRecord record)
        {
            record = null;
            if (body == null)
                return false;
            if (!itemRecords.TryGetValue(body.GetInstanceID(), out record) || record == null || record.Body != body)
            {
                record = null;
                return false;
            }
            return true;
        }

        internal static PlayerRecord EnsurePlayerRecord(SRCharacterController controller)
        {
            if (controller == null)
                return null;
            int key = controller.GetInstanceID();
            PlayerRecord record;
            if (playerRecords.TryGetValue(key, out record) && record.Controller == controller)
                return record;
            record = new PlayerRecord
            {
                Controller = controller,
                CapsuleRadius = DefaultPlayerRadius,
                CenterOffset = DefaultPlayerCenterOffset,
                HalfAxis = Math.Max(0f, DefaultPlayerHeight * 0.5f - DefaultPlayerRadius),
                ShapeInitialized = false
            };
            Vector3 center = PlayerCenter(controller, record);
            if (RelayBoostRules.IsFiniteVector(center.x, center.y, center.z))
            {
                record.PrevPosition = center;
                record.HasTrackedPosition = true;
            }
            playerRecords[key] = record;
            return record;
        }

        internal static bool TryGetPlayerRecord(SRCharacterController controller, out PlayerRecord record)
        {
            record = null;
            if (controller == null)
                return false;
            if (!playerRecords.TryGetValue(controller.GetInstanceID(), out record) ||
                record == null || record.Controller != controller)
            {
                record = null;
                return false;
            }
            return true;
        }

        private static void InitializePlayerShape(PlayerRecord record)
        {
            if (record == null || record.ShapeInitialized || record.Controller == null)
                return;
            float radius = DefaultPlayerRadius;
            float height = DefaultPlayerHeight;
            try
            {
                KinematicCharacterMotor motor = record.Controller.Motor;
                if (motor != null)
                {
                    if (RelayBoostRules.IsFinite(motor.CapsuleRadius) && motor.CapsuleRadius > 0.01f)
                        radius = motor.CapsuleRadius;
                    if (RelayBoostRules.IsFinite(motor.CapsuleHeight) && motor.CapsuleHeight > 0.01f)
                        height = motor.CapsuleHeight;
                }
            }
            catch
            {
            }
            record.CapsuleRadius = radius;
            record.CenterOffset = height * 0.5f;
            record.HalfAxis = Math.Max(0f, height * 0.5f - radius);
            record.ShapeInitialized = true;
        }

        private static Vector3 PlayerCenter(SRCharacterController controller, PlayerRecord record)
        {
            InitializePlayerShape(record);
            Vector3 feet = controller.transform.position;
            return new Vector3(feet.x, feet.y + record.CenterOffset, feet.z);
        }

        internal static Vector3 GetPlayerCapsuleCenter(SRCharacterController controller, float now)
        {
            if (controller == null)
                return Vector3.zero;
            PlayerRecord record = EnsurePlayerRecord(controller);
            if (record == null)
                return Vector3.zero;
            return PlayerCenter(controller, record);
        }

        internal static float ResolveItemRadius(ItemRecord record)
        {
            if (record == null)
                return DefaultItemRadius;
            if (record.RadiusInitialized)
                return record.EntityRadius;
            record.RadiusInitialized = true;
            record.EntityRadius = DefaultItemRadius;
            try
            {
                if (record.Body != null)
                {
                    Collider collider = record.Body.GetComponentInChildren<Collider>();
                    if (collider != null)
                    {
                        Vector3 size = collider.bounds.size;
                        float half = Math.Max(Math.Abs(size.x), Math.Max(Math.Abs(size.y), Math.Abs(size.z))) * 0.5f;
                        if (RelayBoostRules.IsFinite(half) && half > 0.01f && half < 100f)
                            record.EntityRadius = half;
                    }
                }
            }
            catch
            {
                record.EntityRadius = DefaultItemRadius;
            }
            return record.EntityRadius;
        }

        internal static void OnAcceleratorTriggerEnter(Accelerator accelerator, Rigidbody body, bool queued, float now)
        {
            try
            {
                if (accelerator == null || body == null)
                    return;
                int deviceId;
                bool isLarge;
                GetDevice(accelerator, out deviceId, out isLarge);
                if (!isLarge && !devicesById.ContainsKey(deviceId))
                    return;

                // Only an item that vanilla actually accepted into the launch queue gets a
                // tracking/queue record. Rejected trigger entries (held, captive, wrong type
                // group, inactive gadget or duplicate) leave no record behind.
                ItemRecord record = null;
#if RELAY_TRACE
                long serial = 0;
                RelayBoostState state = default(RelayBoostState);
#endif
                if (queued)
                {
                    record = EnsureItemRecord(body, now);
                    if (record == null)
                        return;
#if RELAY_TRACE
                    serial = record.LaunchSerial;
                    state = record.State;
#endif
                    if (record.Slots == null)
                        record.Slots = new QueueSlot[QueueSlots];
                    int slot = FindQueueSlot(record, deviceId);
                    if (slot < 0)
                    {
                        for (int i = 0; i < record.Slots.Length; i++)
                        {
                            if (record.Slots[i].DeviceId == 0)
                            {
                                slot = i;
                                break;
                            }
                        }
                    }
                    if (slot >= 0 && record.Slots[slot].DeviceId == 0)
                    {
                        record.Slots[slot] = new QueueSlot
                        {
                            DeviceId = deviceId,
                            Serial = record.LaunchSerial
                        };
#if RELAY_TRACE
                        serial = record.Slots[slot].Serial;
#endif
                    }
                }
                else if (TryGetItemRecord(body, out record))
                {
#if RELAY_TRACE
                    serial = record.LaunchSerial;
                    state = record.State;
#endif
                }

#if RELAY_TRACE
                RelayBoostTrace.EntryItem(accelerator, body, deviceId, isLarge, queued, serial,
                    state, now);
#endif
            }
            catch (Exception e)
            {
                WarnOnce("item-trigger-entry", e);
            }
        }

        private static int FindQueueSlot(ItemRecord record, int deviceId)
        {
            if (record == null || record.Slots == null)
                return -1;
            for (int i = 0; i < record.Slots.Length; i++)
            {
                if (record.Slots[i].DeviceId == deviceId)
                    return i;
            }
            return -1;
        }

        internal static bool TryPeekQueueSerial(ItemRecord record, int deviceId, out long serial)
        {
            int slot = FindQueueSlot(record, deviceId);
            if (slot >= 0)
            {
                serial = record.Slots[slot].Serial;
                return true;
            }
            serial = record != null ? record.LaunchSerial : 0;
            return false;
        }

        internal static void ConsumeQueueSlot(ItemRecord record, int deviceId)
        {
            int slot = FindQueueSlot(record, deviceId);
            if (slot >= 0)
                record.Slots[slot] = default(QueueSlot);
        }

        [Conditional("RELAY_TRACE")]
        internal static void TraceSkip(Accelerator accelerator, Rigidbody body, RelaySkipReason reason, string detail)
        {
#if RELAY_TRACE
            if (accelerator == null || body == null)
                return;
            int deviceId;
            bool isLarge;
            GetDevice(accelerator, out deviceId, out isLarge);
            if (!isLarge && !devicesById.ContainsKey(deviceId))
                return;
            ItemRecord record;
            itemRecords.TryGetValue(body.GetInstanceID(), out record);
            RelayBoostTrace.SkipItem(body, deviceId, isLarge, reason, detail,
                record != null ? record.State : default(RelayBoostState), Time.time);
#endif
        }

        internal static bool IsCatchUpCall(Accelerator accelerator, Rigidbody body, out Vector3 velocity, out float dot)
        {
            velocity = catchUpVelocity;
            dot = catchUpDot;
            return catchUpContextActive && accelerator != null && body != null &&
                   accelerator.GetInstanceID() == catchUpAcceleratorId &&
                   body.GetInstanceID() == catchUpBodyId;
        }

        private static void SetCatchUpContext(Accelerator accelerator, Rigidbody body, Vector3 velocity, float dot)
        {
            catchUpContextActive = true;
            catchUpAcceleratorId = accelerator.GetInstanceID();
            catchUpBodyId = body.GetInstanceID();
            catchUpVelocity = velocity;
            catchUpDot = dot;
        }

        private static void ClearCatchUpContext()
        {
            catchUpContextActive = false;
            catchUpAcceleratorId = 0;
            catchUpBodyId = 0;
            catchUpVelocity = default(Vector3);
            catchUpDot = 0f;
        }

        internal static float ResolveItem(
            ItemRecord record,
            Rigidbody body,
            int deviceId,
            bool isLarge,
            float now,
            float entryDot,
            bool usedLastDirection,
            Vector3 entryVelocity,
            Vector3 launchDirection,
            string source,
            float originalSpeed)
        {
            if (!HasFiniteItemPosition(body) || record == null)
            {
                WarnOnceSkipped("item launch", "non-finite body position");
                RelayBoostTrace.SkipItem(body, deviceId, isLarge, RelaySkipReason.NonFinite, "position", record != null ? record.State : default(RelayBoostState), now);
                return 1f;
            }

            RelayBoostState previous = record.State;
#if RELAY_TRACE
            float sinceLast = previous.HasRecord && RelayBoostRules.IsFinite(previous.LastLaunchTime)
                ? now - previous.LastLaunchTime
                : -1f;
#endif
            RelayBoostDecision decision = RelayBoostRules.Evaluate(
                previous, deviceId, isLarge, true, now, entryDot, RelayBoostRules.MaxItemMultiplier, originalSpeed);
            decision.State = RelayBoostRules.WithLastDirection(decision.State, launchDirection.x, launchDirection.y, launchDirection.z);
            record.State = decision.State;
            record.LaunchSerial++;
            record.TrackExpiryTime = now + RelayBoostRules.RelayWindowSeconds;
#if RELAY_TRACE
            // Emitted by AfterItemLaunch only after LaunchObject completed without throwing.
            record.HasLaunchTrace = true;
            record.LaunchTraceSource = source;
            record.LaunchTraceEntryVelocity = entryVelocity;
            record.LaunchTraceEntryDot = entryDot;
            record.LaunchTraceUsedLastDirection = usedLastDirection;
            record.LaunchTraceSinceLast = sinceLast;
            record.LaunchTraceOriginalSpeed = decision.OriginalSpeed;
            record.LaunchTraceInheritedSpeed = decision.InheritedSpeed;
            record.LaunchTraceFinalSpeed = decision.FinalSpeed;
            record.LaunchTraceInheritReason = DescribeItemInheritReason(
                previous, decision, deviceId, isLarge, now, entryDot, originalSpeed);
#endif
            return decision.Multiplier;
        }

        internal static void AfterItemLaunch(
            Accelerator accelerator, Rigidbody body, int deviceId, bool isLarge,
            float multiplier, Vector3 launchDirection)
        {
            if (body == null)
                return;
            int key = body.GetInstanceID();
            ItemRecord record;
            if (!itemRecords.TryGetValue(key, out record) || record.Body != body)
                return;
            // Vanilla LaunchObject teleports the item with Transform.set_position (to the
            // trigger centre); Rigidbody.position is only synced by the physics step, so it
            // still holds the pre-launch position here. Track the transform position instead,
            // otherwise the next physics step looks like a teleport and discards the record.
            Vector3 position = body.transform.position;
            if (RelayBoostRules.IsFiniteVector(position.x, position.y, position.z))
            {
                record.PrevPosition = position;
                record.HasTrackedPosition = true;
            }
            float launchVx;
            float launchVy;
            float launchVz;
            if (RelayBoostRules.TryScaleLaunchVector(
                    launchDirection.x, launchDirection.y, launchDirection.z, multiplier,
                    RelayBoostRules.ItemMaxLaunchSpeed,
                    out launchVx, out launchVy, out launchVz))
            {
                record.LastVelocity = new Vector3(launchVx, launchVy, launchVz);
                record.LaunchVelocityPending = true;
            }
            else
            {
                record.LaunchVelocityPending = false;
            }
#if RELAY_TRACE
            if (record.HasLaunchTrace)
            {
                record.HasLaunchTrace = false;
                bool upccLaunch = RelayBoostRuntime.IsUpcceleratorLaunch(accelerator, deviceId);
                RelayBoostTrace.LaunchItem(body, deviceId, isLarge, record.LaunchTraceSource,
                    record.LaunchTraceFacility, record.LaunchTraceExit, record.LaunchTraceInheritReason,
                    record.LaunchTraceEntryVelocity, launchDirection, record.LaunchTraceVelocityDot,
                    record.LaunchTraceLargeDirDot, record.LaunchTraceEntryDot,
                    record.LaunchTraceUsedLastDirection, record.LaunchTraceSinceLast, multiplier,
                    record.LaunchTraceOriginalSpeed, record.LaunchTraceInheritedSpeed,
                    record.LaunchTraceFinalSpeed, Time.time);
                if (upccLaunch)
                {
                    RelayBoostTrace.UpccLaunch(body, deviceId, record.LaunchTraceUpccAngle,
                        record.LaunchTraceUpccSource, record.LaunchTraceUpccZone,
                        record.LaunchTraceUpccLateral, record.LaunchTraceUpccAxial,
                        record.LaunchTraceUpccUsedPrePath, record.LaunchTraceUpccLocal,
                        record.LaunchTraceUpccPreVel, record.LaunchTraceUpccCurVel,
                        record.LaunchTracePrePosition, position, multiplier, Time.time);
                    record.UpccFirstHitPending = true;
                    record.UpccFirstHitDeviceId = deviceId;
                    record.UpccFirstHitAngle = record.LaunchTraceUpccAngle;
                    record.UpccFirstHitExpire = Time.time + 3f;
                }
                else
                {
                    record.UpccFirstHitPending = false;
                }
            }
            if (isLarge || RelayBoostRuntime.IsUpcceleratorLaunch(accelerator, deviceId))
            {
                if (record.PendingNextSteps == null)
                    record.PendingNextSteps = new List<PendingNextStep>();
                record.PendingNextSteps.Add(new PendingNextStep
                {
                    DeviceId = deviceId,
                    IsLarge = isLarge,
                    Multiplier = multiplier,
                    Direction = Normalize(launchDirection),
                    LaunchTime = Time.time
                });
            }
#endif
            EndUpccCandidate(record, "launched", Time.time);
        }

        internal static void ForgetItem(Rigidbody body)
        {
            try
            {
                if (body == null)
                    return;
                int key = body.GetInstanceID();
                ItemRecord record;
                bool found = itemRecords.TryGetValue(key, out record);
                if (VacuumSwitchRules.ShouldForgetRelayRecord(found, found && record.Body == body))
                {
                    if (iteratingItemRecords)
                    {
                        if (!deferredForgetKeys.Contains(key))
                            deferredForgetKeys.Add(key);
                    }
                    else
                    {
                        itemRecords.Remove(key);
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("forget-item", e);
            }
        }

        internal static float ResolvePlayerEntryDot(
            SRCharacterController controller,
            int deviceId,
            Vector3 currentDeviceCenter,
            Vector3 entryVelocity,
            Vector3 launchDirection,
            float now,
            out bool usedLastDirection)
        {
            usedLastDirection = false;
            PlayerRecord record = EnsurePlayerRecord(controller);
            if (record == null)
                return -1f;
            PlayerRecord existing = record;
            Vector3 foundPreviousCenter = currentDeviceCenter;
            bool hasPreviousCenter = existing.State.HasRecord &&
                TryGetDeviceCenter(existing.State.LastDeviceId, out foundPreviousCenter);
            RelayBoostRules.ResolvePreviousDeviceCenter(
                hasPreviousCenter,
                foundPreviousCenter.x, foundPreviousCenter.y, foundPreviousCenter.z,
                currentDeviceCenter.x, currentDeviceCenter.y, currentDeviceCenter.z,
                out float previousCenterX, out float previousCenterY, out float previousCenterZ);
            return RelayBoostRules.ResolveEntryDot(
                existing.State, deviceId, now,
                previousCenterX, previousCenterY, previousCenterZ,
                currentDeviceCenter.x, currentDeviceCenter.y, currentDeviceCenter.z,
                entryVelocity.x, entryVelocity.y, entryVelocity.z,
                launchDirection.x, launchDirection.y, launchDirection.z,
                out usedLastDirection);
        }

        internal static float ResolvePlayer(
            SRCharacterController controller,
            int deviceId,
            bool isLarge,
            float now,
            float entryDot,
            bool usedLastDirection,
            Vector3 entryVelocity,
            Vector3 launchDirection,
            string source)
        {
            if (!HasFinitePlayerPosition(controller))
            {
                WarnOnceSkipped("player launch", "non-finite player position");
                return 1f;
            }
            PlayerRecord record = EnsurePlayerRecord(controller);
            if (record == null)
                return 1f;
            RelayBoostState previous = record.State;
#if RELAY_TRACE
            float sinceLast = previous.HasRecord && RelayBoostRules.IsFinite(previous.LastLaunchTime)
                ? now - previous.LastLaunchTime
                : -1f;
#endif
            // Players only stack through consecutive large accelerators (no speed inheritance).
            RelayBoostDecision decision = RelayBoostRules.Evaluate(
                previous, deviceId, isLarge, false, now, entryDot, RelayBoostRules.MaxPlayerMultiplier, 0f);
            decision.State = RelayBoostRules.WithLastDirection(decision.State, launchDirection.x, launchDirection.y, launchDirection.z);
            record.State = decision.State;
#if RELAY_TRACE
            // Emitted by AfterPlayerLaunch only after the launch velocity was applied.
            record.HasLaunchTrace = true;
            record.LaunchTraceSource = source;
            record.LaunchTraceEntryVelocity = entryVelocity;
            record.LaunchTraceEntryDot = entryDot;
            record.LaunchTraceUsedLastDirection = usedLastDirection;
            record.LaunchTraceSinceLast = sinceLast;
#endif
            return decision.Multiplier;
        }

        internal static void AfterPlayerLaunch(
            SRCharacterController controller, Vector3 capsuleCenter, Vector3 launchVelocity,
            int deviceId, bool isLarge, float multiplier, Vector3 launchDirection, float now)
        {
            PlayerRecord record = EnsurePlayerRecord(controller);
            if (record == null)
            {
                PlayerLaunchCarryRuntime.OnPlayerLaunched(controller, launchDirection, multiplier, isLarge, now);
                return;
            }
            if (RelayBoostRules.IsFiniteVector(capsuleCenter.x, capsuleCenter.y, capsuleCenter.z))
            {
                record.PrevPosition = capsuleCenter;
                record.HasTrackedPosition = true;
            }
            record.LastVelocity = launchVelocity;
            record.LaunchVelocityPending = true;
#if RELAY_TRACE
            if (record.HasLaunchTrace)
            {
                record.HasLaunchTrace = false;
                RelayBoostTrace.LaunchPlayer(controller, deviceId, isLarge, record.LaunchTraceSource,
                    record.LaunchTraceEntryVelocity, launchDirection, launchVelocity,
                    record.LaunchTraceEntryDot, record.LaunchTraceUsedLastDirection,
                    record.LaunchTraceSinceLast, multiplier, now);
            }
            if (isLarge)
            {
                if (record.PendingNextSteps == null)
                    record.PendingNextSteps = new List<PendingNextStep>();
                record.PendingNextSteps.Add(new PendingNextStep
                {
                    DeviceId = deviceId,
                    IsLarge = isLarge,
                    Multiplier = multiplier,
                    Direction = Normalize(launchDirection),
                    LaunchTime = now
                });
            }
#endif
            PlayerLaunchCarryRuntime.OnPlayerLaunched(controller, launchDirection, multiplier, isLarge, now);
        }

        // One snapshot shape and restore path shared by item launches (finalizer and
        // catch-up) and player catch-up launches, so a failed launch always puts the record
        // back exactly as it was before the attempt.
        internal struct RelayRecordSnapshot
        {
            public bool HadRecord;
            public RelayBoostState State;
            public long LaunchSerial;
            public float TrackExpiryTime;
            public Vector3 PrevPosition;
            public bool HasTrackedPosition;
            public Vector3 LastVelocity;
            public bool LaunchVelocityPending;
        }

        internal struct PlayerLaunchSnapshot
        {
            public Vector3 Position;
            public Vector3 BaseVelocity;
            public RelayRecordSnapshot Record;
        }

        internal static RelayRecordSnapshot CaptureItemSnapshot(Rigidbody body)
        {
            ItemRecord record;
            if (!TryGetItemRecord(body, out record))
                return default(RelayRecordSnapshot);
            return new RelayRecordSnapshot
            {
                HadRecord = true,
                State = record.State,
                LaunchSerial = record.LaunchSerial,
                TrackExpiryTime = record.TrackExpiryTime,
                PrevPosition = record.PrevPosition,
                HasTrackedPosition = record.HasTrackedPosition,
                LastVelocity = record.LastVelocity,
                LaunchVelocityPending = record.LaunchVelocityPending
            };
        }

        internal static void RestoreItemSnapshot(Rigidbody body, RelayRecordSnapshot snapshot)
        {
            ItemRecord record;
            if (!TryGetItemRecord(body, out record))
                return;
            if (!snapshot.HadRecord)
            {
                itemRecords.Remove(body.GetInstanceID());
                return;
            }
            record.State = snapshot.State;
            record.LaunchSerial = snapshot.LaunchSerial;
            record.TrackExpiryTime = snapshot.TrackExpiryTime;
            record.PrevPosition = snapshot.PrevPosition;
            record.HasTrackedPosition = snapshot.HasTrackedPosition;
            record.LastVelocity = snapshot.LastVelocity;
            record.LaunchVelocityPending = snapshot.LaunchVelocityPending;
#if RELAY_TRACE
            record.HasLaunchTrace = false;
#endif
        }

        internal static PlayerLaunchSnapshot CapturePlayerLaunch(SRCharacterController controller)
        {
            PlayerLaunchSnapshot snapshot = default(PlayerLaunchSnapshot);
            if (controller == null)
                return snapshot;
            try { snapshot.Position = controller.transform.position; } catch { }
            try { snapshot.BaseVelocity = controller.BaseVelocity; } catch { }
            PlayerRecord record;
            if (TryGetPlayerRecord(controller, out record))
            {
                snapshot.Record = new RelayRecordSnapshot
                {
                    HadRecord = true,
                    State = record.State,
                    PrevPosition = record.PrevPosition,
                    HasTrackedPosition = record.HasTrackedPosition,
                    LastVelocity = record.LastVelocity,
                    LaunchVelocityPending = record.LaunchVelocityPending
                };
            }
            return snapshot;
        }

        internal static void RestorePlayerLaunch(SRCharacterController controller, PlayerLaunchSnapshot snapshot)
        {
            if (controller == null)
                return;
            TrySetPlayerPosition(controller, snapshot.Position);
            try { controller.BaseVelocity = snapshot.BaseVelocity; } catch { }
            PlayerRecord record;
            if (!TryGetPlayerRecord(controller, out record))
                return;
            if (!snapshot.Record.HadRecord)
            {
                playerRecords.Remove(controller.GetInstanceID());
                return;
            }
            record.State = snapshot.Record.State;
            record.PrevPosition = snapshot.Record.PrevPosition;
            record.HasTrackedPosition = snapshot.Record.HasTrackedPosition;
            record.LastVelocity = snapshot.Record.LastVelocity;
            record.LaunchVelocityPending = snapshot.Record.LaunchVelocityPending;
#if RELAY_TRACE
            record.HasLaunchTrace = false;
#endif
        }

        internal static bool TrySetPlayerPosition(SRCharacterController controller, Vector3 feet)
        {
            if (controller == null)
                return false;
            bool moved = false;
            try
            {
                var motor = controller.Motor;
                if (motor != null)
                {
                    motor.SetPosition(feet, true);
                    moved = true;
                }
            }
            catch
            {
                moved = false;
            }
            if (!moved)
            {
                try
                {
                    controller.Position = feet;
                    moved = true;
                }
                catch (Exception e)
                {
                    WarnOnce("player catch-up reposition", e);
                    moved = false;
                }
            }
            return moved;
        }

        // Called once per physics step (guarded by fixedTime) before any Accelerator.FixedUpdate
        // drains its queue, and also from EntryPoint.OnFixedUpdate as a fallback tick.
        internal static void FixedStep(float deltaTime, float now, double fixedTime)
        {
            try
            {
                // No relay-capable accelerator (large or non-large) placed: leave immediately,
                // before the player lookup and any geometry or record work.
                if (devices.Count == 0)
                    return;
                if (!RelayBoostRules.IsFinite(deltaTime) || deltaTime <= 0f ||
                    !RelayBoostRules.IsFinite(now) || double.IsNaN(fixedTime) || double.IsInfinity(fixedTime))
                    return;
                if (lastFixedTime >= 0.0 && fixedTime == lastFixedTime)
                    return;
                lastFixedTime = fixedTime;

                FlushPendingTrace(now);

                // Track the local player every physics step while any large device exists, so
                // a high-speed player crossing the first device is seen without a prior trigger.
                // Non-large devices have no PlayerAccelerator and never enter the player flow.
                if (HasLargeDevice())
                {
                    SRCharacterController localPlayer = ResolveLocalPlayer(now);
                    if (localPlayer != null)
                        EnsurePlayerRecord(localPlayer);
                }
                if (itemRecords.Count == 0 && playerRecords.Count == 0)
                    return;

                for (int i = 0; i < devices.Count; i++)
                    RefreshGeometry(devices[i]);

                ProcessItemRecords(deltaTime, now);
                ProcessPlayerRecords(deltaTime, now);
            }
            catch (Exception e)
            {
                WarnOnce("fixed-step", e);
            }
        }

        // Mirrors the vanilla Accelerator.OnTriggerEnter filters before a catch-up launch:
        // CanLaunchObject covers Vacuumable, Identifiable, the launch type group and the
        // excluded type; the gadget inactive check and the held/captive/active states are
        // checked here so a rejected or held item is left to vanilla instead of being forced
        // through LaunchObject.
        private static bool IsItemEligibleForCatchUp(Accelerator accelerator, Rigidbody body)
        {
            if (accelerator == null || body == null)
                return false;
            bool deviceActive = false;
            bool itemActive = false;
            bool vanillaAccepts = false;
            bool held = false;
            bool captive = false;
            try
            {
                deviceActive = accelerator.isActiveAndEnabled;
                GameObject go = body.gameObject;
                if (go != null)
                {
                    itemActive = go.activeInHierarchy;
                    vanillaAccepts = accelerator.CanLaunchObject(go);
                }
                if (vanillaAccepts && Vacuumable.TryGetVacuumable(go, out Vacuumable vacuumable) && vacuumable != null)
                {
                    held = vacuumable.IsHeld();
                    captive = vacuumable.IsCaptive();
                }
                Gadget gadget = accelerator._gadget;
                if (deviceActive && gadget != null && gadget.IsGadgetInactive())
                    deviceActive = false;
            }
            catch
            {
                return false;
            }
            return RelayBoostRules.IsItemCatchUpEligible(deviceActive, itemActive, vanillaAccepts, held, captive);
        }

        private const int OcclusionBufferSize = 32;
        private static readonly Il2CppStructArray<RaycastHit> occlusionHits =
            new Il2CppStructArray<RaycastHit>(OcclusionBufferSize);

        internal static string ColliderLabel(Collider collider)
        {
            try
            {
                return collider != null && collider.gameObject != null ? collider.name : "?";
            }
            catch
            {
                return "?";
            }
        }

        // Occlusion check for a confirmed item catch-up candidate only. Triggers, colliders
        // belonging to a rigidbody, any collider under a Gadget (accelerator parts) and
        // objects whose layer ignores the item's layer are skipped; any other solid collider
        // (wall, terrain) blocks the catch-up. A full result buffer is treated as blocked
        // because further hits could not be inspected.
        internal static bool IsPathBlocked(Vector3 from, Vector3 to, int itemLayer, out Collider blocker)
        {
            blocker = null;
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (!RelayBoostRules.IsFinite(distance) || distance <= 1e-5f)
                return false;
            int count;
            try
            {
                count = Physics.RaycastNonAlloc(from, delta / distance, occlusionHits, distance, ~0,
                    QueryTriggerInteraction.Ignore);
            }
            catch
            {
                return false;
            }
            if (count >= occlusionHits.Length)
                return true;
            for (int i = 0; i < count; i++)
            {
                Collider collider = occlusionHits[i].collider;
                if (collider == null || collider.isTrigger || collider.attachedRigidbody != null)
                    continue;
                if (collider.GetComponentInParent<Gadget>() != null)
                    continue;
                if (Physics.GetIgnoreLayerCollision(itemLayer, collider.gameObject.layer))
                    continue;
                blocker = collider;
                return true;
            }
            return false;
        }

        [Conditional("RELAY_TRACE")]
        internal static void TracePlayerSkip(SRCharacterController controller, int deviceId, bool isLarge,
            RelaySkipReason reason, string detail, float now)
        {
#if RELAY_TRACE
            if (controller == null || !isLarge)
                return;
            PlayerRecord record;
            TryGetPlayerRecord(controller, out record);
            RelayBoostTrace.SkipPlayer(controller, deviceId, reason, detail,
                record != null ? record.State : default(RelayBoostState), now);
#endif
        }

        // Single player: SceneContext.Player is the local player. Co-op: Lycoreia's SDK is the
        // only reliable local-player source; its Players list is rebuilt on every read, so the
        // resolved controller is cached briefly and re-resolved when destroyed or on Clear.
        private static SRCharacterController ResolveLocalPlayer(float now)
        {
            if (cachedLocalPlayer != null && now < nextLocalPlayerResolveTime)
                return cachedLocalPlayer;
            nextLocalPlayerResolveTime = now + 0.5f;
            cachedLocalPlayer = null;
            try
            {
                if (CoopGuard.InSession)
                {
                    List<LycoreiaPlayerInfo> players = LycoreiaClient.Players;
                    if (players != null)
                    {
                        for (int i = 0; i < players.Count; i++)
                        {
                            LycoreiaPlayerInfo player = players[i];
                            if (player == null || !player.IsLocal || player.Transform == null)
                                continue;
                            SRCharacterController controller = player.Transform.GetComponentInParent<SRCharacterController>();
                            if (controller == null)
                                controller = player.Transform.GetComponentInChildren<SRCharacterController>(true);
                            if (controller != null)
                            {
                                cachedLocalPlayer = controller;
                                break;
                            }
                        }
                    }
                }
                else
                {
                    SceneContext context = SceneContext.Instance;
                    GameObject player = context != null ? context.Player : null;
                    if (player != null)
                    {
                        SRCharacterController controller = player.GetComponent<SRCharacterController>();
                        if (controller == null)
                            controller = player.GetComponentInChildren<SRCharacterController>(true);
                        cachedLocalPlayer = controller;
                    }
                }
            }
            catch
            {
                cachedLocalPlayer = null;
            }
            return cachedLocalPlayer;
        }

        private static void ProcessItemRecords(float deltaTime, float now)
        {
            if (itemRecords.Count == 0)
                return;
            pruneKeys.Clear();
            deferredForgetKeys.Clear();
            iteratingItemRecords = true;
            try
            {
                // Dictionary values are classes; launches mutate existing records only, never
                // the dictionary structure, so iterating values directly allocates nothing.
                foreach (KeyValuePair<int, ItemRecord> pair in itemRecords)
                {
                    ItemRecord record = pair.Value;
                    if (record == null || record.Body == null)
                    {
                        pruneKeys.Add(pair.Key);
                        continue;
                    }
                    try
                    {
                        ProcessItemRecord(record, deltaTime, now);
                    }
                    catch (Exception e)
                    {
                        // One broken entity must not stop the others: warn once and drop its record.
                        WarnOnce("item-record", e);
                        pruneKeys.Add(pair.Key);
                    }
                }
            }
            finally
            {
                iteratingItemRecords = false;
            }
            RemovePrunedItemRecords();
            RemoveDeferredForgetItems();
        }

        private static void RemoveDeferredForgetItems()
        {
            if (deferredForgetKeys.Count == 0)
                return;
            for (int i = 0; i < deferredForgetKeys.Count; i++)
                itemRecords.Remove(deferredForgetKeys[i]);
            deferredForgetKeys.Clear();
        }

        private static void RemovePrunedItemRecords()
        {
            if (pruneKeys.Count == 0)
                return;
            for (int i = 0; i < pruneKeys.Count; i++)
                itemRecords.Remove(pruneKeys[i]);
            pruneKeys.Clear();
        }

        private static void ProcessItemRecord(ItemRecord record, float deltaTime, float now)
        {
            Rigidbody body = record.Body;
            if (!record.HasTrackedPosition)
            {
                if (record.DeferredDeviceId != 0)
                    EndUpccCandidate(record, "ineligible", now);
                return;
            }
            if (record.DeferredDeviceId != 0 && now > record.TrackExpiryTime)
                EndUpccCandidate(record, "left-range", now);
            if (!RelayBoostRules.IsLive(record.State, now) && now > record.TrackExpiryTime)
                return;
            Vector3 current = body.position;
            if (!RelayBoostRules.IsFiniteVector(current.x, current.y, current.z))
                return;

            Vector3 previous = record.PrevPosition;
            float dx = current.x - previous.x;
            float dy = current.y - previous.y;
            float dz = current.z - previous.z;
            float distance = (float)Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
#if RELAY_TRACE
            TryTraceFirstHit(record, previous, current, distance, now);
#endif
            Vector3 velocity = body.linearVelocity;
            bool discontinuous = RelayBoostRules.IsDiscontinuousSegment(
                dx, dy, dz,
                record.LastVelocity.x, record.LastVelocity.y, record.LastVelocity.z,
                velocity.x, velocity.y, velocity.z,
                deltaTime);
            if (discontinuous)
            {
                // Teleport / discontinuity: end the candidate before clearing the record.
                EndUpccCandidate(record, "teleport", now);
                RelayBoostTrace.SkipItemAt(record, RelaySkipReason.TeleportDiscard, "item-position", now);
#if RELAY_TRACE
                record.UpccFirstHitPending = false;
#endif
                record.State = default(RelayBoostState);
                record.LaunchSerial++;
                record.LastVelocity = RelayBoostRules.IsFiniteVector(velocity.x, velocity.y, velocity.z)
                    ? velocity
                    : Vector3.zero;
                record.LaunchVelocityPending = false;
                record.PrevPosition = current;
                return;
            }

            bool stationary = distance <= 1e-5f;
            if (stationary)
            {
                // Before the first move after a launch the physics step may not have applied
                // the launch yet; keep the pending launch velocity until the item moves.
                if (!record.LaunchVelocityPending &&
                    RelayBoostRules.IsFiniteVector(velocity.x, velocity.y, velocity.z))
                    record.LastVelocity = velocity;
                // Without a deferred candidate there is nothing to re-judge this step.
                if (record.DeferredDeviceId == 0)
                {
                    record.PrevPosition = current;
                    return;
                }
            }

            itemCandidates.Clear();
            float entityRadius = ResolveItemRadius(record);
            float segmentSpeed = deltaTime > 0f
                ? (float)(Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz) / deltaTime)
                : Magnitude(velocity);

            // The active deferred Upccelerator candidate is re-judged every step while it is
            // in range, including low-speed and stationary steps. Its device must still exist
            // as a valid Upccelerator.
            if (record.DeferredDeviceId != 0)
            {
                RelayDevice activeDevice;
                if (!devicesById.TryGetValue(record.DeferredDeviceId, out activeDevice) ||
                    activeDevice == null || activeDevice.Accelerator == null ||
                    activeDevice.Kind != RelayDeviceKind.Upccelerator ||
                    !activeDevice.GeometryValid)
                {
                    EndUpccCandidate(record, "ineligible", now);
                }
            }
            Vector3 preVelocity = ResolveUpccPreVelocity(record, velocity);

            for (int i = 0; i < devices.Count; i++)
            {
                RelayDevice device = devices[i];
                if (device == null || !device.GeometryValid || device.Accelerator == null)
                    continue;
                // A filter switch capture owns the item until its flush; no relay device may
                // launch it during that capture window.
                if (device.Filter != null && device.Filter.IsCapturingBody(body))
                {
                    RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.NotEligible,
                        "filter-capture", record.State, now);
                    itemCandidates.Clear();
                    EndUpccCandidate(record, "ineligible", now);
                    break;
                }
                bool activeUpcc = device.Kind == RelayDeviceKind.Upccelerator &&
                    record.DeferredDeviceId == device.Id;
                if (!activeUpcc && !RelayBoostRules.CanCatchUpLaunchDevice(record.State, device.Id))
                    continue;
                if (device.Kind == RelayDeviceKind.Upccelerator)
                {
                    if (!TryGetUpccModel(device, device.Accelerator,
                            out Transform upccModel, out double upccAngle))
                    {
                        if (activeUpcc)
                            EndUpccCandidate(record, "ineligible", now);
                        continue;
                    }
                    if (!TryGetItemCenterWorld(body, record, out Vector3 currentCenter))
                        continue;
                    Vector3 previousCenter = currentCenter - (current - previous);
                    if (!activeUpcc)
                    {
                        float predictedDt = deltaTime > 0f ? deltaTime : 0f;
                        Vector3 predictedEnd = previousCenter + preVelocity * predictedDt;
                        float upccCombined = RelayBoostRules.ComputeEffectiveRadius(
                            device.TriggerRadius, entityRadius);
                        bool nearSphere = upccCombined >= 0f &&
                            (RelayBoostRules.SegmentMayOverlapSphere(
                                previousCenter.x, previousCenter.y, previousCenter.z,
                                currentCenter.x, currentCenter.y, currentCenter.z,
                                device.Center.x, device.Center.y, device.Center.z, upccCombined) ||
                             RelayBoostRules.SegmentMayOverlapSphere(
                                previousCenter.x, previousCenter.y, previousCenter.z,
                                predictedEnd.x, predictedEnd.y, predictedEnd.z,
                                device.Center.x, device.Center.y, device.Center.z, upccCombined));
                        bool nearGround = false;
                        if (UpccAngleRules.IsGroundZoneAngle(upccAngle))
                        {
                            Vector3 localCurrent = upccModel.InverseTransformPoint(currentCenter);
                            nearGround = UpccAngleRules.IsInsideGroundBox(
                                upccAngle, localCurrent.x, localCurrent.y, localCurrent.z);
                        }
                        if (!nearSphere && !nearGround)
                            continue;
                    }
                    float upccSpeed = segmentSpeed;
                    if (!(distance > 1e-5f))
                    {
                        // Near-stationary step: use the sampled velocity for the ground speed cap.
                        upccSpeed = Magnitude(velocity);
                    }
                    UpccAngleRules.UpccEntryEvaluation upccEvaluation =
                        EvaluateUpccLocal(upccModel, upccAngle, previousCenter, currentCenter,
                            upccSpeed, preVelocity, velocity, entityRadius, deltaTime, false);
                    if (!upccEvaluation.Accept)
                    {
                        if (IsInsideUpccRange(device, upccModel, upccAngle, currentCenter, entityRadius))
                        {
                            MarkUpccDeferred(record, device.Id, now, currentCenter);
                            TraceUpccRejected(record, device.Id, upccAngle, upccEvaluation,
                                activeUpcc ? "recheck" : "catch-up", upccSpeed, now);
                        }
                        else if (activeUpcc)
                        {
                            EndUpccCandidate(record, "left-range", now);
                        }
                        continue;
                    }
                    Vector3 acceptWorld = upccModel.TransformPoint(new Vector3(
                        upccEvaluation.LocalX, upccEvaluation.LocalY, upccEvaluation.LocalZ));
                    MarkUpccDeferred(record, device.Id, now, currentCenter);
                    itemCandidates.Add(new RelayCandidate
                    {
                        Device = device,
                        T = Clamp01(upccEvaluation.PathT),
                        Hit = acceptWorld,
                        WallFrom = previousCenter,
                        HasUpccEvaluation = true,
                        UpccAngle = upccAngle,
                        UpccEvaluation = upccEvaluation
                    });
                    continue;
                }
                float combined = RelayBoostRules.ComputeEffectiveRadius(device.TriggerRadius, entityRadius);
                if (combined < 0f)
                    continue;
                // Cheap broadphase before the exact centre-plane test: every point on the
                // segment is within half its length of the midpoint.
                if (!RelayBoostRules.SegmentMayOverlapSphere(
                        previous.x, previous.y, previous.z,
                        current.x, current.y, current.z,
                        device.Center.x, device.Center.y, device.Center.z,
                        combined))
                    continue;
                float t, hitX, hitY, hitZ, lateral;
                if (!RelayBoostRules.TryCenterPlaneCrossing(
                        previous.x, previous.y, previous.z,
                        current.x, current.y, current.z,
                        device.Center.x, device.Center.y, device.Center.z,
                        device.EntryDirection.x, device.EntryDirection.y, device.EntryDirection.z,
                        0f, 0f, 0f, combined,
                        out t, out hitX, out hitY, out hitZ, out lateral))
                    continue;
                // While a filter switch is capturing entries, catch-up must not bypass the
                // capture buffer; vanilla capture/flush owns the item through the switch.
                if (device.Filter != null && device.Filter.IsSwitchCapturing)
                {
                    RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.NotEligible,
                        "filter-capture", record.State, now);
                    continue;
                }
                // A closed vacuum only takes part through its enabled entry trigger. An open
                // vacuum launches by suction instead of the centre-plane path.
                if (device.Vacuum != null)
                {
                    bool closedForRules = VacuumSwitchRules.TreatAsClosed(
                        device.Vacuum.IsClosedForRules, device.Vacuum.HasSynced);
                    if (!RelayBoostRules.CanCatchUpClosedVacuum(closedForRules, device.Vacuum.IsEntryTriggerEnabled))
                    {
                        RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.NotEligible,
                            closedForRules ? "vacuum-entry" : "vacuum-open", record.State, now);
                        continue;
                    }
                }
                itemCandidates.Add(new RelayCandidate
                {
                    Device = device,
                    T = t,
                    Hit = new Vector3(hitX, hitY, hitZ)
                });
            }
            if (itemCandidates.Count > 1)
                itemCandidates.Sort(CandidateOrder);

            Vector3 segmentVelocity = new Vector3(
                deltaTime > 0f ? dx / deltaTime : 0f,
                deltaTime > 0f ? dy / deltaTime : 0f,
                deltaTime > 0f ? dz / deltaTime : 0f);
            bool launched = false;
            for (int i = 0; i < itemCandidates.Count; i++)
            {
                RelayCandidate candidate = itemCandidates[i];
                RelayDevice device = candidate.Device;
                // Exit selection matches the vanilla trigger path: filter by the item type,
                // three-way by the queued exit or swapping, and the single entry accelerator
                // otherwise. Whether the item is already queued is recorded before the queues
                // are cleared below.
                Accelerator selected = device.Accelerator;
                bool triWasQueued = false;
                if (device.Filter != null)
                {
                    IdentifiableActor actor = record.Actor;
                    if (actor == null)
                    {
                        actor = FilterAccelerator.ResolveActor(body);
                        record.Actor = actor;
                    }
                    selected = device.Filter.SelectAccelerator(actor);
                }
                else if (device.Tri != null)
                {
                    bool queuedOnFirst = IsQueuedForLaunch(device.Tri.FirstAccelerator, body);
                    bool queuedOnSecond = !queuedOnFirst && IsQueuedForLaunch(device.Tri.SecondAccelerator, body);
                    triWasQueued = queuedOnFirst || queuedOnSecond;
                    selected = device.Tri.SelectCatchUpAccelerator(queuedOnFirst, queuedOnSecond);
                }
                if (selected == null)
                {
                    if (candidate.HasUpccEvaluation && record.DeferredDeviceId == device.Id)
                        EndUpccCandidate(record, "ineligible", now);
                    continue;
                }
                if (!IsItemEligibleForCatchUp(selected, body))
                {
                    RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.NotEligible,
                        "catch-up", record.State, now);
                    if (candidate.HasUpccEvaluation && record.DeferredDeviceId == device.Id)
                        EndUpccCandidate(record, "ineligible", now);
                    continue;
                }
                Vector3 wallFrom = candidate.HasUpccEvaluation ? candidate.WallFrom : previous;
                if (IsPathBlocked(wallFrom, candidate.Hit, body.gameObject.layer, out Collider blocker))
                {
                    RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.Blocked,
                        "catch-up blocked=" + ColliderLabel(blocker), record.State, now);
                    if (record.DeferredDeviceId == device.Id)
                        EndUpccCandidate(record, "blocked", now);
                    // A real wall blocks every candidate beyond it in this segment.
                    break;
                }
                Vector3 contextVelocity = candidate.HasUpccEvaluation ? preVelocity : segmentVelocity;
                float entryDot = RelayBoostRules.ComputeRearDot(
                    contextVelocity.x, contextVelocity.y, contextVelocity.z,
                    device.EntryDirection.x, device.EntryDirection.y, device.EntryDirection.z);
                ConsumeQueueSlot(record, device.Id);
                // One facility slot covers both exits; clear the body from every exit queue so
                // the original queue drain cannot launch it a second time after catch-up.
                RemoveQueuedBody(device.Accelerator, body);
                if (device.SecondaryAccelerator != null && device.SecondaryAccelerator != device.Accelerator)
                    RemoveQueuedBody(device.SecondaryAccelerator, body);
                SetCatchUpContext(selected, body, contextVelocity, entryDot);
                if (candidate.HasUpccEvaluation)
                    SetUpccContext(selected, body, candidate.UpccAngle, candidate.UpccEvaluation, "catch-up");
                RelayRecordSnapshot before = CaptureItemSnapshot(body);
                bool catchUpSucceeded = false;
                try
                {
                    selected.LaunchObject(body);
                    launched = true;
                    catchUpSucceeded = true;
                }
                catch (Exception e)
                {
                    WarnOnce("item catch-up launch", e);
                    RestoreItemSnapshot(body, before);
                    RelayBoostTrace.SkipItem(body, device.Id, device.IsLarge, RelaySkipReason.LaunchFailed,
                        "catch-up", before.State, now);
                }
                finally
                {
                    ClearCatchUpContext();
                    ClearUpccContext();
                }
                if (device.Tri != null)
                    device.Tri.NotifyCatchUp(triWasQueued, catchUpSucceeded);
                if (launched)
                    break;
            }

            if (!launched)
            {
                if (!stationary)
                {
                    record.LastVelocity = RelayBoostRules.IsFiniteVector(velocity.x, velocity.y, velocity.z)
                        ? velocity
                        : Vector3.zero;
                    record.LaunchVelocityPending = false;
                }
                record.PrevPosition = current;
            }
        }

        private static bool IsQueuedForLaunch(Accelerator accelerator, Rigidbody body)
        {
            try
            {
                return accelerator != null && body != null && accelerator._objectsToLaunch != null
                    && accelerator._objectsToLaunch.Contains(body);
            }
            catch
            {
                return false;
            }
        }

        private static void RemoveQueuedBody(Accelerator accelerator, Rigidbody body)
        {
            try
            {
                if (accelerator != null && body != null && accelerator._objectsToLaunch != null)
                {
                    while (accelerator._objectsToLaunch.Contains(body))
                        accelerator._objectsToLaunch.Remove(body);
                }
            }
            catch
            {
            }
        }

        // Called from PlayerAccelerator.OnTriggerEnter before the native trigger launch. A
        // fast player can cross an earlier device's centre plane and end a physics step inside
        // a later device's trigger; the trigger callback then runs before the next FixedStep
        // catch-up scan. Launch the earlier crossed device first (ordered relay), and let the
        // current trigger wait for its own crossing/native entry instead of overwriting the chain.
        internal static bool TryCatchUpBeforeTrigger(PlayerAccelerator currentDevice, SRCharacterController controller, float now)
        {
            try
            {
                if (currentDevice == null || controller == null)
                    return false;
                int currentId;
                bool currentLarge;
                GetDevice(currentDevice, out currentId, out currentLarge);
                if (!currentLarge)
                    return false;
                PlayerRecord record;
                if (!TryGetPlayerRecord(controller, out record) || !record.HasTrackedPosition)
                    return false;
                return ProcessPlayerRecordStep(record, Time.fixedDeltaTime, now,
                    currentId, false, false, "player-trigger");
            }
            catch (Exception e)
            {
                WarnOnce("player trigger catch-up", e);
                return false;
            }
        }

        // Shared by the per-step scan and the trigger-time catch-up: sample the step, check
        // continuity, pick the earliest crossed device (excluding the currently triggering
        // device when called from a trigger) and try its catch-up launch. The trigger path
        // leaves PrevPosition untouched when no launch happens; the step path advances it.
        private static bool ProcessPlayerRecordStep(PlayerRecord record, float deltaTime, float now,
            int excludeDeviceId, bool advanceWhenNoLaunch, bool traceSkippedCandidates,
            string teleportDetail)
        {
            SRCharacterController controller = record.Controller;
            if (!record.HasTrackedPosition)
                return false;
            // Multiplier state still expires after the relay window, but tracking stays alive so
            // a later high-speed crossing can catch up. Resetting the expired state also clears
            // LastDeviceId so the same device can launch the player again.
            if (record.State.HasRecord && !RelayBoostRules.IsLive(record.State, now))
                record.State = default(RelayBoostState);
            InitializePlayerShape(record);
            Vector3 current = PlayerCenter(controller, record);
            if (!RelayBoostRules.IsFiniteVector(current.x, current.y, current.z))
                return false;
            Vector3 previous = record.PrevPosition;
            float dx = current.x - previous.x;
            float dy = current.y - previous.y;
            float dz = current.z - previous.z;
            float distance = (float)Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
            if (distance <= 1e-5f)
            {
                if (!record.LaunchVelocityPending)
                    record.LastVelocity = SamplePlayerVelocity(controller);
                if (advanceWhenNoLaunch)
                    record.PrevPosition = current;
                return false;
            }

            Vector3 sampleVelocity = SamplePlayerVelocity(controller);
            bool discontinuous = RelayBoostRules.IsDiscontinuousSegment(
                dx, dy, dz,
                record.LastVelocity.x, record.LastVelocity.y, record.LastVelocity.z,
                sampleVelocity.x, sampleVelocity.y, sampleVelocity.z,
                deltaTime);
            if (discontinuous)
            {
                RelayBoostTrace.SkipPlayer(controller, 0, RelaySkipReason.TeleportDiscard, teleportDetail, record.State, now);
                record.State = default(RelayBoostState);
                record.LastVelocity = sampleVelocity;
                record.LaunchVelocityPending = false;
                record.PrevPosition = current;
                return false;
            }

            playerCandidates.Clear();
            Vector3 halfAxisVector = new Vector3(0f, record.HalfAxis, 0f);
            for (int i = 0; i < devices.Count; i++)
            {
                RelayDevice device = devices[i];
                if (device == null || !device.GeometryValid || device.Player == null)
                    continue;
                if (device.Id == excludeDeviceId)
                    continue;
                if (!RelayBoostRules.CanCatchUpLaunchDevice(record.State, device.Id))
                    continue;
                float combined = RelayBoostRules.ComputeEffectiveRadius(device.TriggerRadius, record.CapsuleRadius);
                if (combined < 0f)
                    continue;
                float t, hitX, hitY, hitZ, lateral;
                if (!RelayBoostRules.TryCenterPlaneCrossing(
                        previous.x, previous.y, previous.z,
                        current.x, current.y, current.z,
                        device.Center.x, device.Center.y, device.Center.z,
                        device.Direction.x, device.Direction.y, device.Direction.z,
                        halfAxisVector.x, halfAxisVector.y, halfAxisVector.z, combined,
                        out t, out hitX, out hitY, out hitZ, out lateral))
                    continue;
                playerCandidates.Add(new RelayCandidate
                {
                    Device = device,
                    T = t,
                    Hit = new Vector3(hitX, hitY, hitZ)
                });
            }
            if (playerCandidates.Count > 1)
                playerCandidates.Sort(CandidateOrder);

            Vector3 segmentVelocity = new Vector3(
                deltaTime > 0f ? dx / deltaTime : 0f,
                deltaTime > 0f ? dy / deltaTime : 0f,
                deltaTime > 0f ? dz / deltaTime : 0f);
            bool launched = false;
            for (int i = 0; i < playerCandidates.Count; i++)
            {
                RelayCandidate candidate = playerCandidates[i];
                RelayDevice device = candidate.Device;
                if (device.Player.IsCoolingDown)
                {
                    if (traceSkippedCandidates)
                        RelayBoostTrace.SkipPlayer(controller, device.Id, RelaySkipReason.Cooldown, "catch-up", record.State, now);
                    continue;
                }
                if (!device.Player.CanLaunchPlayerNow(controller))
                {
                    if (traceSkippedCandidates)
                        RelayBoostTrace.SkipPlayer(controller, device.Id, RelaySkipReason.NotLocalPlayer, "catch-up", record.State, now);
                    continue;
                }
                float entryDot = RelayBoostRules.ComputeRearDot(
                    segmentVelocity.x, segmentVelocity.y, segmentVelocity.z,
                    device.Direction.x, device.Direction.y, device.Direction.z);
                if (device.Player.TryCatchUpLaunch(
                        controller, candidate.Hit, segmentVelocity, entryDot, now, record.CenterOffset))
                {
                    launched = true;
                    break;
                }
            }

            if (!launched)
            {
                record.LastVelocity = sampleVelocity;
                record.LaunchVelocityPending = false;
                if (advanceWhenNoLaunch)
                    record.PrevPosition = current;
            }
            return launched;
        }

        private static Vector3 SamplePlayerVelocity(SRCharacterController controller)
        {
            try
            {
                Vector3 velocity = controller.Velocity;
                Vector3 baseVelocity = controller.BaseVelocity;
                return baseVelocity.sqrMagnitude > velocity.sqrMagnitude ? baseVelocity : velocity;
            }
            catch
            {
                return Vector3.zero;
            }
        }

        private static void ProcessPlayerRecords(float deltaTime, float now)
        {
            if (playerRecords.Count == 0)
                return;
            pruneKeys.Clear();
            foreach (KeyValuePair<int, PlayerRecord> pair in playerRecords)
            {
                PlayerRecord record = pair.Value;
                if (record == null || record.Controller == null)
                {
                    pruneKeys.Add(pair.Key);
                    continue;
                }
                try
                {
                    ProcessPlayerRecord(record, deltaTime, now);
                }
                catch (Exception e)
                {
                    // One broken entity must not stop the others: warn once and drop its record.
                    WarnOnce("player-record", e);
                    pruneKeys.Add(pair.Key);
                }
            }
            if (pruneKeys.Count > 0)
            {
                for (int i = 0; i < pruneKeys.Count; i++)
                    playerRecords.Remove(pruneKeys[i]);
                pruneKeys.Clear();
            }
        }

        private static void ProcessPlayerRecord(PlayerRecord record, float deltaTime, float now)
        {
            ProcessPlayerRecordStep(record, deltaTime, now, 0, true, true, "player-position");
        }

        // Called once per frame from EntryPoint.OnUpdate; work is throttled to PruneInterval.
        internal static void Tick(float now)
        {
            try
            {
                if (!RelayBoostRules.IsFinite(now) || now < nextPruneTime)
                    return;
                nextPruneTime = now + PruneInterval;
                CleanDeadDevices();
                ProcessPendingRegistrations(now);
                Prune(now);
            }
            catch (Exception e)
            {
                WarnOnce("prune", e);
            }
        }

        // Retries only the gadgets whose lifecycle callbacks ran before their model was ready.
        // Each pending gadget is attempted once per Tick interval up to the attempt/time limit;
        // nothing is discovered by scanning the scene.
        private static void ProcessPendingRegistrations(float now)
        {
            if (pendingRegistrations.Count == 0)
                return;
            pendingRegistrationKeys.Clear();
            foreach (KeyValuePair<int, PendingRegistration> pair in pendingRegistrations)
                pendingRegistrationKeys.Add(pair.Key);
            for (int i = 0; i < pendingRegistrationKeys.Count; i++)
            {
                int key = pendingRegistrationKeys[i];
                PendingRegistration pending;
                if (!pendingRegistrations.TryGetValue(key, out pending) || pending == null)
                    continue;
                Gadget gadget = pending.Gadget;
                if (gadget == null || IsUnderPrefabParent(gadget.transform))
                {
                    pendingRegistrations.Remove(key);
                    continue;
                }
                RelayDevice existing;
                if (devicesById.TryGetValue(key, out existing) && existing != null)
                {
                    pendingRegistrations.Remove(key);
                    continue;
                }
                pending.Attempts++;
                float elapsed = now - pending.FirstTime;
                if (pending.Attempts > PendingRegistrationMaxAttempts || elapsed > PendingRegistrationTimeoutSeconds)
                {
                    pendingRegistrations.Remove(key);
                    TraceRegister(gadget, 0, pending.Facility, false, pending.LastReason + ":exhausted");
                    continue;
                }
                TryRegisterGadget(gadget);
                if (devicesById.ContainsKey(key))
                    pendingRegistrations.Remove(key);
            }
            pendingRegistrationKeys.Clear();
        }

        private static bool HasLargeDevice()
        {
            for (int i = 0; i < devices.Count; i++)
            {
                RelayDevice device = devices[i];
                if (device != null && device.Player != null)
                    return true;
            }
            return false;
        }

        private static void CleanDeadDevices()
        {
            for (int i = devices.Count - 1; i >= 0; i--)
            {
                RelayDevice device = devices[i];
                if (device == null || device.Owner == null || device.Accelerator == null)
                {
                    if (device != null)
                    {
                        RelayDevice byId;
                        if (devicesById.TryGetValue(device.Id, out byId) && ReferenceEquals(byId, device))
                            devicesById.Remove(device.Id);
                    }
                    devices.RemoveAt(i);
                }
            }
        }

        internal static void Clear()
        {
            devices.Clear();
            devicesById.Clear();
            pendingRegistrations.Clear();
            pendingRegistrationKeys.Clear();
            inferredAccelerators.Clear();
#if RELAY_TRACE
            registerTraceStatus.Clear();
#endif
            itemRecords.Clear();
            playerRecords.Clear();
            itemCandidates.Clear();
            playerCandidates.Clear();
            pruneKeys.Clear();
            deferredForgetKeys.Clear();
            iteratingItemRecords = false;
            nextPruneTime = 0f;
            lastFixedTime = -1.0;
            cachedLocalPlayer = null;
            nextLocalPlayerResolveTime = 0f;
            ClearCatchUpContext();
            ClearUpccContext();
            PlayerLaunchCarryRuntime.Clear();
        }

#if RELAY_TRACE
        internal static string TraceFacilityName(int deviceId)
        {
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device != null)
                return device.Kind.ToString();
            return "Unknown";
        }

        internal static float PreviousLargeDirectionDot(RelayBoostState previous, Vector3 axis)
        {
            if (!previous.HasRecord || !previous.LastWasLarge ||
                !RelayBoostRules.IsValidDirection(previous.LastDirX, previous.LastDirY, previous.LastDirZ))
                return -1f;
            return RelayBoostRules.ComputeRearDot(
                previous.LastDirX, previous.LastDirY, previous.LastDirZ,
                axis.x, axis.y, axis.z);
        }

        internal static string TraceExitName(int deviceId, Accelerator accelerator)
        {
            RelayDevice device;
            if (devicesById.TryGetValue(deviceId, out device) && device != null)
            {
                if (device.Kind == RelayDeviceKind.Filter)
                {
                    if (accelerator == device.Accelerator)
                        return "straight";
                    if (accelerator == device.SecondaryAccelerator)
                        return "side";
                    return "other";
                }
                if (device.Kind == RelayDeviceKind.Triaccelerator)
                {
                    if (accelerator == device.Accelerator)
                        return "first";
                    if (accelerator == device.SecondaryAccelerator)
                        return "second";
                    return "other";
                }
                return "single";
            }
            return accelerator != null ? "unregistered" : "none";
        }

        private static string DescribeItemInheritReason(
            RelayBoostState previous,
            RelayBoostDecision decision,
            int deviceId,
            bool isLarge,
            float now,
            float entryDot,
            float originalSpeed)
        {
            if (isLarge)
                return decision.Multiplier > 1f ? "large-chain" : "large-no-chain";
            if (previous.HasRecord && !previous.LastWasLarge && previous.LastDeviceId == deviceId &&
                decision.Multiplier > 1f)
                return "same-device-repeat";
            if (decision.InheritedSpeed > 0f)
                return "inherited-from-large";
            if (!previous.HasRecord)
                return "no-previous";
            if (!previous.LastWasLarge)
                return "previous-not-large";
            if (!RelayBoostRules.IsLive(previous, now))
                return "window-expired";
            if (previous.LastDeviceId == deviceId)
                return "same-device";
            if (!RelayBoostRules.IsFinite(entryDot) || entryDot < RelayBoostRules.RearEntryMinDot)
                return "not-rear";
            if (!(previous.InheritedSpeed > 0f))
                return "no-inherited-speed";
            if (originalSpeed >= previous.InheritedSpeed)
                return "own-speed-enough";
            return "not-inherited";
        }
#endif

        [Conditional("RELAY_TRACE")]
        private static void FlushPendingTrace(float now)
        {
#if RELAY_TRACE
            if (itemRecords.Count > 0)
            {
                foreach (KeyValuePair<int, ItemRecord> pair in itemRecords)
                {
                    ItemRecord record = pair.Value;
                    if (record == null || record.PendingNextSteps == null || record.PendingNextSteps.Count == 0)
                        continue;
                    if (record.Body != null)
                    {
                        for (int i = 0; i < record.PendingNextSteps.Count; i++)
                        {
                            PendingNextStep step = record.PendingNextSteps[i];
                            if (step == null)
                                continue;
                            RelayBoostTrace.NextStepItem(record.Body, step.DeviceId, step.IsLarge,
                                step.Multiplier, step.Direction, step.LaunchTime, now);
                        }
                    }
                    record.PendingNextSteps.Clear();
                }
            }
            if (playerRecords.Count > 0)
            {
                foreach (KeyValuePair<int, PlayerRecord> pair in playerRecords)
                {
                    PlayerRecord record = pair.Value;
                    if (record == null || record.PendingNextSteps == null || record.PendingNextSteps.Count == 0)
                        continue;
                    if (record.Controller != null)
                    {
                        for (int i = 0; i < record.PendingNextSteps.Count; i++)
                        {
                            PendingNextStep step = record.PendingNextSteps[i];
                            if (step == null)
                                continue;
                            RelayBoostTrace.NextStepPlayer(record.Controller, step.DeviceId, step.IsLarge,
                                step.Multiplier, step.Direction, step.LaunchTime, now);
                        }
                    }
                    record.PendingNextSteps.Clear();
                }
            }
#endif
        }

        // Warnings are deduplicated per call site key so one failing path never silences others.
        internal static void WarnOnce(string where, Exception e)
        {
            if (!warnedPlaces.Add(where ?? string.Empty))
                return;
            MelonLogger.Warning($"[RelayBoost] {where} failed; relay boost falls back to 1x: {e.GetType().Name}: {e.Message}");
        }

        internal static void WarnOnceSkipped(string where, string reason)
        {
            if (!warnedPlaces.Add(where ?? string.Empty))
                return;
            MelonLogger.Warning($"[RelayBoost] {where} skipped; relay boost falls back to 1x: {reason}");
        }

        private static void Prune(float now)
        {
            if (itemRecords.Count > 0)
            {
                pruneKeys.Clear();
                foreach (KeyValuePair<int, ItemRecord> pair in itemRecords)
                {
                    ItemRecord record = pair.Value;
                    if (record == null)
                    {
                        pruneKeys.Add(pair.Key);
                        continue;
                    }
                    bool expired = !RelayBoostRules.IsLive(record.State, now) && now > record.TrackExpiryTime;
                    if (record.Body == null || expired || !HasFiniteItemPosition(record.Body))
                        pruneKeys.Add(pair.Key);
                }
                for (int i = 0; i < pruneKeys.Count; i++)
                    itemRecords.Remove(pruneKeys[i]);
                pruneKeys.Clear();
            }

            if (playerRecords.Count > 0)
            {
                pruneKeys.Clear();
                foreach (KeyValuePair<int, PlayerRecord> pair in playerRecords)
                {
                    PlayerRecord record = pair.Value;
                    if (record == null)
                    {
                        pruneKeys.Add(pair.Key);
                        continue;
                    }
                    // Player records are kept for continuous tracking; only a destroyed
                    // controller or invalid position removes them (scene/load clears all).
                    if (record.Controller == null || !HasFinitePlayerPosition(record.Controller))
                        pruneKeys.Add(pair.Key);
                }
                for (int i = 0; i < pruneKeys.Count; i++)
                    playerRecords.Remove(pruneKeys[i]);
                pruneKeys.Clear();
            }
        }
    }

}
