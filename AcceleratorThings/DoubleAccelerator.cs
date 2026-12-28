using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace AcceleratorThings
{
    [RegisterTypeInIl2Cpp]
    public class DoubleAccelerator : SRBehaviour
    {
        public DoubleAccelerator(IntPtr ptr) : base(ptr) { }

        private Accelerator accelOne;
        private Accelerator accelTwo;

        private bool swapping = false;

        internal Accelerator FirstAccelerator
        {
            get { return accelOne; }
        }

        internal Accelerator SecondAccelerator
        {
            get { return accelTwo; }
        }

        internal Accelerator SelectAccelerator()
        {
            return RelayBoostRules.SelectTriSecondary(swapping) ? accelTwo : accelOne;
        }

        // Catch-up keeps an exit the item is already queued on; otherwise it uses the current
        // swapping allocation.
        internal Accelerator SelectCatchUpAccelerator(bool queuedOnFirst, bool queuedOnSecond)
        {
            return RelayBoostRules.TriCatchUpSecondary(swapping, queuedOnFirst, queuedOnSecond)
                ? accelTwo
                : accelOne;
        }

        // Called by the launch hook when a queued LaunchObject is skipped as stale or duplicate:
        // give back the exit allocation made when the item was enqueued.
        internal void NotifyLaunchSkipped()
        {
            swapping = RelayBoostRules.TriSwappingAfterSkippedLaunch(swapping);
        }

        // Called after a catch-up LaunchObject attempt. wasQueued records whether the item was
        // already on an exit queue before the hook cleared it.
        internal void NotifyCatchUp(bool wasQueued, bool launchSucceeded)
        {
            swapping = RelayBoostRules.TriSwappingAfterCatchUp(swapping, wasQueued, launchSucceeded);
        }

        public void OnEnable()
        {
            RelayBoostRuntime.RegisterRelayDevice(this);
        }

        public void OnDisable()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
        }

        public void OnDestroy()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
        }

        public void Awake()
        {
            Accelerator[] accels = transform.parent.GetComponentsInChildren<Accelerator>();
            accelOne = accels[0];
            accelTwo = accels[1];
        }

        public void OnTriggerEnter(Collider other)
        {
            if (other == null || other.attachedRigidbody == null || !Vacuumable.TryGetVacuumable(other.gameObject, out _))
                return;
            if (accelOne == null || accelTwo == null)
                return;

            if (accelOne._objectsToLaunch.Contains(other.attachedRigidbody) || accelTwo._objectsToLaunch.Contains(other.attachedRigidbody))
                return;

            Accelerator selected = SelectAccelerator();
            if (selected == null || !selected.CanLaunchObject(other.gameObject))
                return;

            // The exit is allocated only when the item is actually queued for launch.
            selected.OnTriggerEnter(other);
            bool enqueued = selected._objectsToLaunch != null
                && selected._objectsToLaunch.Contains(other.attachedRigidbody);
            swapping = RelayBoostRules.TriSwappingAfterEnqueue(swapping, enqueued);
        }
    }
}
