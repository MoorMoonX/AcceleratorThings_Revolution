using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // The player is moved by the kinematic character controller, which ignores Unity's
    // Physics.IgnoreCollision pairs. While the ring's launch cooldown is running, reject the
    // ring's own mesh in the controller's collision validity check so the launched player
    // does not hit the accelerator they just came out of.
    [HarmonyPatch(typeof(SRCharacterController), nameof(SRCharacterController.IsColliderValidForCollisions))]
    internal static class PlayerAcceleratorCollisionPatch
    {
        private static void Postfix(SRCharacterController __instance, Collider coll, ref bool __result)
        {
            if (__result && PlayerAccelerator.ShouldIgnoreRing(__instance, coll))
                __result = false;
        }
    }

    [RegisterTypeInIl2Cpp]
    public class PlayerAccelerator : SRBehaviour
    {
        public PlayerAccelerator(IntPtr ptr) : base(ptr) { }

        public SECTR_AudioCue launchedCue;

        public double timeBetweenLaunches = 1;

        private struct IgnoredRing
        {
            public SRCharacterController controller;
            public MeshCollider collider;
            public PlayerAccelerator owner;
#if RELAY_TRACE
            public bool traced;
#endif
        }

        private static readonly Dictionary<int, IgnoredRing> ignoredRings = new Dictionary<int, IgnoredRing>();

        private double nextLaunch = 0.0;
        private Collider currPlayerCol;

        // Shared with RelayBoostRuntime: a player catch-up launch must respect the same
        // cooldown and the same local-player-only co-op rule as the native trigger.
        internal bool IsCoolingDown
        {
            get { return nextLaunch > 0.0; }
        }

        internal bool CanLaunchPlayerNow(SRCharacterController controller)
        {
            if (controller == null)
                return false;
            return !(CoopGuard.InSession && !CoopGuard.IsLocalPlayer(controller.transform));
        }

        internal static bool ShouldIgnoreRing(SRCharacterController controller, Collider coll)
        {
            if (ignoredRings.Count == 0)
                return false;
            try
            {
                if (controller == null || coll == null)
                    return false;
                int id = controller.GetInstanceID();
                IgnoredRing entry;
                if (!ignoredRings.TryGetValue(id, out entry))
                    return false;
                if (entry.owner == null || entry.owner.nextLaunch <= 0.0 ||
                    entry.controller == null || entry.collider == null)
                {
                    ignoredRings.Remove(id);
                    return false;
                }
                if (coll.GetInstanceID() != entry.collider.GetInstanceID())
                    return false;
#if RELAY_TRACE
                if (!entry.traced)
                {
                    entry.traced = true;
                    ignoredRings[id] = entry;
                    int deviceId;
                    bool isLarge;
                    RelayBoostRuntime.GetDevice(entry.owner, out deviceId, out isLarge);
                    RelayBoostTrace.RingHit(controller, deviceId, isLarge, coll, Time.time);
                }
#endif
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ReleaseRings(PlayerAccelerator owner)
        {
            List<int> keys = null;
            foreach (KeyValuePair<int, IgnoredRing> pair in ignoredRings)
            {
                if (pair.Value.owner == owner)
                {
                    if (keys == null)
                        keys = new List<int>();
                    keys.Add(pair.Key);
                }
            }
            if (keys != null)
                for (int i = 0; i < keys.Count; i++)
                    ignoredRings.Remove(keys[i]);
        }

        private void IgnoreRing(SRCharacterController controller, MeshCollider ring)
        {
            if (controller == null || ring == null)
                return;
            ignoredRings[controller.GetInstanceID()] = new IgnoredRing
            {
                controller = controller,
                collider = ring,
                owner = this
            };
        }

        public void OnEnable()
        {
            RelayBoostRuntime.RegisterRelayDevice(this);
        }

        public void OnDisable()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
            ReleaseRings(this);
            RestorePlayerCollision();
            currPlayerCol = null;
            nextLaunch = 0.0;
        }

        public void OnDestroy()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
            ReleaseRings(this);
        }

        private void RestorePlayerCollision()
        {
            if (currPlayerCol == null)
                return;
            MeshCollider ring = GetComponentInParent<MeshCollider>();
            if (ring != null)
                Physics.IgnoreCollision(currPlayerCol, ring, false);
        }

        public void Update()
        {
            if (nextLaunch > 0.0)
            {
                nextLaunch -= Time.deltaTime;
                if (nextLaunch <= 0.0)
                {
                    nextLaunch = 0.0;
                    ReleaseRings(this);
                    RestorePlayerCollision();
                    currPlayerCol = null;
                }
            }
        }

        public void OnTriggerEnter(Collider other)
        {
            IdentifiableActor ident = other != null ? other.GetComponent<IdentifiableActor>() : null;
            if (ident == null || !ident.identType.IsPlayer)
                return;
            SRCharacterController controller = ident.GetComponent<SRCharacterController>();
            if (controller == null)
                return;
            float now = Time.time;
            int deviceId;
            bool isLarge;
            RelayBoostRuntime.GetDevice(this, out deviceId, out isLarge);
#if RELAY_TRACE
            RelayBoostRuntime.PlayerRecord entryRecord;
            RelayBoostRuntime.TryGetPlayerRecord(controller, out entryRecord);
            RelayBoostTrace.EntryPlayer(controller, this, deviceId, isLarge,
                entryRecord != null ? entryRecord.State : default(RelayBoostState), now);
#endif

            if (nextLaunch > 0.0)
            {
                TraceTriggerSkip(controller, deviceId, isLarge, RelaySkipReason.Cooldown, "trigger");
                return;
            }

            // Co-op: only the local player reported by Lycoreia's SDK may be launched.
            // Any unresolved lookup counts as "cannot confirm" and skips the player.
            if (CoopGuard.InSession && !CoopGuard.IsLocalPlayer(ident.transform))
            {
                TraceTriggerSkip(controller, deviceId, isLarge, RelaySkipReason.NotLocalPlayer, "trigger");
                return;
            }

            // A fast player may have crossed an earlier large device's centre plane before this
            // trigger callback; launch that earlier device first and defer this trigger.
            if (RelayBoostRuntime.TryCatchUpBeforeTrigger(this, controller, now))
            {
                TraceTriggerSkip(controller, deviceId, isLarge, RelaySkipReason.EarlierDevice, "trigger");
                return;
            }

            if (currPlayerCol)
                Physics.IgnoreCollision(currPlayerCol, GetComponentInParent<MeshCollider>(), false);
            currPlayerCol = other;
            Physics.IgnoreCollision(other, GetComponentInParent<MeshCollider>());

            nextLaunch = timeBetweenLaunches;
            IgnoreRing(controller, GetComponentInParent<MeshCollider>());

            Vector3 launchDirection = transform.forward;
            float multiplier = 1f;
            bool usedLastDirection = false;
            try
            {
                Vector3 entryVelocity = controller.Velocity;
                Vector3 deviceCenter = RelayBoostRuntime.GetTriggerCenter(GetComponent<Accelerator>());
                float entryDot = RelayBoostRuntime.ResolvePlayerEntryDot(
                    controller, deviceId, deviceCenter, entryVelocity, launchDirection, now,
                    out usedLastDirection);
                multiplier = RelayBoostRuntime.ResolvePlayer(
                    controller, deviceId, isLarge, now, entryDot, usedLastDirection,
                    entryVelocity, launchDirection, "vanilla-trigger");
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("player launch", e);
                multiplier = 1f;
            }

            ApplyPlayerLaunch(controller, launchDirection, multiplier, deviceId, isLarge, now);
        }

        [Conditional("RELAY_TRACE")]
        private void TraceTriggerSkip(SRCharacterController controller, int deviceId, bool isLarge,
            RelaySkipReason reason, string detail)
        {
#if RELAY_TRACE
            if (controller == null || !isLarge)
                return;
            float now = Time.time;
            RelayBoostRuntime.PlayerRecord record;
            RelayBoostRuntime.TryGetPlayerRecord(controller, out record);
            RelayBoostTrace.SkipPlayer(controller, deviceId, reason, detail,
                record != null ? record.State : default(RelayBoostState), now);
#endif
        }

        // Native trigger launch: velocity direction, ring ignore and cooldown are already set;
        // this only applies the computed velocity, records the relay state and plays the sound.
        private bool ApplyPlayerLaunch(SRCharacterController controller, Vector3 launchDirection,
            float multiplier, int deviceId, bool isLarge, float now)
        {
            float velocityX;
            float velocityY;
            float velocityZ;
            if (!RelayBoostRules.TryComputePlayerLaunchVelocity(
                    launchDirection.x, launchDirection.y, launchDirection.z, multiplier,
                    out velocityX, out velocityY, out velocityZ))
            {
                RelayBoostRuntime.WarnOnceSkipped("player launch", "non-finite launch direction");
                return false;
            }
            Vector3 launchVelocity = new Vector3(velocityX, velocityY, velocityZ);
            controller.BaseVelocity = launchVelocity;
            RelayBoostRuntime.AfterPlayerLaunch(controller,
                RelayBoostRuntime.GetPlayerCapsuleCenter(controller, now),
                launchVelocity, deviceId, isLarge, multiplier, launchDirection, now);
            DeviceSoundRuntime.PlayPlayerLaunch(launchedCue, transform.position, multiplier);
            return true;
        }

        // Centre-plane catch-up launch for one large device. The player is moved to the crossing
        // point on the device's centre plane so the next physics step starts from that device,
        // which is what lets fast players cross several devices in consecutive steps.
        internal bool TryCatchUpLaunch(SRCharacterController controller, Vector3 capsuleCenterHit,
            Vector3 segmentVelocity, float entryDot, float now, float centerOffset)
        {
            if (controller == null || nextLaunch > 0.0 || !CanLaunchPlayerNow(controller))
                return false;

            int deviceId;
            bool isLarge;
            RelayBoostRuntime.GetDevice(this, out deviceId, out isLarge);
            Vector3 launchDirection = transform.forward;
            if (!RelayBoostRules.IsValidDirection(launchDirection.x, launchDirection.y, launchDirection.z))
            {
                RelayBoostRuntime.WarnOnceSkipped("player catch-up", "missing launch direction");
                RelayBoostRuntime.TracePlayerSkip(controller, deviceId, isLarge,
                    RelaySkipReason.MissingDirection, "catch-up", now);
                return false;
            }

            // Every failure after this point restores position, BaseVelocity and the relay
            // record together, so a rejected crossing leaves no partial launch behind.
            RelayBoostRuntime.PlayerLaunchSnapshot snapshot = RelayBoostRuntime.CapturePlayerLaunch(controller);
            Vector3 feet = new Vector3(capsuleCenterHit.x, capsuleCenterHit.y - centerOffset, capsuleCenterHit.z);
            if (!MovePlayerToFeet(controller, feet))
            {
                RelayBoostRuntime.RestorePlayerLaunch(controller, snapshot);
                RelayBoostRuntime.TracePlayerSkip(controller, deviceId, isLarge,
                    RelaySkipReason.LaunchFailed, "placement", now);
                return false;
            }

            float multiplier;
            try
            {
                multiplier = RelayBoostRuntime.ResolvePlayer(
                    controller, deviceId, isLarge, now, entryDot, false,
                    segmentVelocity, launchDirection, "catch-up");
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("player catch-up", e);
                RelayBoostRuntime.RestorePlayerLaunch(controller, snapshot);
                RelayBoostRuntime.TracePlayerSkip(controller, deviceId, isLarge,
                    RelaySkipReason.LaunchFailed, "catch-up", now);
                return false;
            }

            float velocityX;
            float velocityY;
            float velocityZ;
            if (!RelayBoostRules.TryComputePlayerLaunchVelocity(
                    launchDirection.x, launchDirection.y, launchDirection.z, multiplier,
                    out velocityX, out velocityY, out velocityZ))
            {
                RelayBoostRuntime.WarnOnceSkipped("player catch-up", "non-finite launch direction");
                RelayBoostRuntime.RestorePlayerLaunch(controller, snapshot);
                RelayBoostRuntime.TracePlayerSkip(controller, deviceId, isLarge,
                    RelaySkipReason.LaunchFailed, "catch-up", now);
                return false;
            }

            Vector3 launchVelocity = new Vector3(velocityX, velocityY, velocityZ);
            try
            {
                controller.BaseVelocity = launchVelocity;
                RelayBoostRuntime.AfterPlayerLaunch(controller, capsuleCenterHit, launchVelocity,
                    deviceId, isLarge, multiplier, launchDirection, now);
            }
            catch (Exception e)
            {
                RelayBoostRuntime.WarnOnce("player catch-up launch", e);
                RelayBoostRuntime.RestorePlayerLaunch(controller, snapshot);
                RelayBoostRuntime.TracePlayerSkip(controller, deviceId, isLarge,
                    RelaySkipReason.LaunchFailed, "catch-up", now);
                return false;
            }
            nextLaunch = timeBetweenLaunches;
            IgnoreRing(controller, GetComponentInParent<MeshCollider>());
            DeviceSoundRuntime.PlayPlayerLaunch(launchedCue, transform.position, multiplier);
            return true;
        }

        // Only places and verifies the player; the caller restores the snapshot (position,
        // BaseVelocity and relay multiplier) when placement fails.
        private static bool MovePlayerToFeet(SRCharacterController controller, Vector3 feet)
        {
            if (controller == null)
                return false;
            try
            {
                if (!RelayBoostRuntime.TrySetPlayerPosition(controller, feet))
                    return false;
                Vector3 error = controller.transform.position - feet;
                return error.x * error.x + error.y * error.y + error.z * error.z <= 0.02f * 0.02f;
            }
            catch
            {
                return false;
            }
        }
    }
}
