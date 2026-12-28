using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    [RegisterTypeInIl2Cpp]
    public class FilterAccelerator : SRBehaviour
    {
        public FilterAccelerator(IntPtr ptr) : base(ptr) { }

        private Accelerator accelOne;
        private Accelerator accelTwo;

        private TechItemDisplay display;

        private readonly SwitchCaptureBuffer captureBuffer = new SwitchCaptureBuffer();
        private readonly Dictionary<int, Collider> capturedColliders = new Dictionary<int, Collider>();
        private bool warnedFlush;

        public Accelerator StraightAccelerator
        {
            get { return accelOne; }
        }

        internal Accelerator SideAccelerator
        {
            get { return accelTwo; }
        }

        internal bool IsSwitchCapturing
        {
            get { return captureBuffer.Capturing; }
        }

        // True while this filter's switch capture owns the body, so relay catch-up must leave
        // the item to the capture buffer / flush path instead of launching it elsewhere.
        internal bool IsCapturingBody(Rigidbody body)
        {
            if (!captureBuffer.Capturing || body == null || capturedColliders.Count == 0)
                return false;
            foreach (KeyValuePair<int, Collider> pair in capturedColliders)
            {
                Collider other = pair.Value;
                if (other != null && other.attachedRigidbody == body)
                    return true;
            }
            return false;
        }

        // Item identity lookup shared by Route and the relay catch-up exit selection so both
        // paths agree on which exit the filter type selects.
        internal static IdentifiableActor ResolveActor(Component source)
        {
            if (source == null)
                return null;
            try
            {
                IdentifiableActor actor = source.GetComponentInParent<IdentifiableActor>();
                if (actor == null)
                    actor = source.GetComponentInChildren<IdentifiableActor>(true);
                return actor;
            }
            catch
            {
                return null;
            }
        }

        // Same exit choice as Route; shared with the relay catch-up launch. A null actor (or
        // no filter type / no side exit) goes to the straight exit.
        internal Accelerator SelectAccelerator(IdentifiableActor ident)
        {
            IdentifiableType type = GetFilterType();
            bool matches = type != null && ident != null && ident.identType == type;
            bool side = RelayBoostRules.SelectFilterSide(type != null, matches, accelTwo != null);
            return side ? accelTwo : accelOne;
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
            Transform parent = transform.parent;
            if (parent == null)
                return;

            Accelerator[] accels = parent.GetComponentsInChildren<Accelerator>();
            if (accels != null && accels.Length > 0)
                accelOne = accels[0];
            if (accels != null && accels.Length > 1)
                accelTwo = accels[1];

            display = parent.GetComponentInChildren<TechItemDisplay>();
        }

        public bool BeginSwitchCapture()
        {
            if (!captureBuffer.Begin())
                return false;
            capturedColliders.Clear();
            return true;
        }

        public void CompleteSwitchCapture()
        {
            int[] ids = captureBuffer.Finish();
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                if (!capturedColliders.TryGetValue(id, out Collider other))
                    continue;
                capturedColliders.Remove(id);
                try
                {
                    RouteCaptured(other);
                }
                catch (Exception e)
                {
                    WarnFlushOnce(e);
                }
            }
            capturedColliders.Clear();
        }

        public void CancelSwitchCapture()
        {
            captureBuffer.Cancel();
            capturedColliders.Clear();
        }

        public void OnTriggerEnter(Collider other)
        {
            if (!IsEligible(other))
                return;

            if (captureBuffer.Capturing)
            {
                Rigidbody body = other.attachedRigidbody;
                bool alreadyQueued = IsQueued(accelOne, body) || IsQueued(accelTwo, body);
                int id = other.GetInstanceID();
                if (captureBuffer.TryCapture(id, alreadyQueued))
                    capturedColliders[id] = other;
                return;
            }

            Route(other);
        }

        private void RouteCaptured(Collider other)
        {
            if (!IsEligible(other))
                return;

            Rigidbody body = other.attachedRigidbody;
            if (IsQueued(accelOne, body) || IsQueued(accelTwo, body))
                return;

            Route(other);
        }

        private bool IsEligible(Collider other)
        {
            if (other == null || other.attachedRigidbody == null || !Vacuumable.TryGetVacuumable(other.gameObject, out _))
                return false;
            if (accelOne == null)
                return false;
            return accelOne.CanLaunchObject(other.gameObject);
        }

        private static bool IsQueued(Accelerator accelerator, Rigidbody body)
        {
            if (accelerator == null || body == null)
                return false;
            var queued = accelerator._objectsToLaunch;
            return queued != null && queued.Contains(body);
        }

        private void Route(Collider other)
        {
            Accelerator selected = SelectAccelerator(ResolveActor(other));
            if (selected == null)
                return;
            selected.OnTriggerEnter(other);
        }

        private void WarnFlushOnce(Exception e)
        {
            if (warnedFlush)
                return;
            warnedFlush = true;
            try
            {
                MelonLogger.Warning("[FilterAccelerator] Flushing a captured entry failed: " + e.GetType().Name + ": " + e.Message);
            }
            catch (Exception)
            {
            }
        }

        private IdentifiableType GetFilterType()
        {
            if (display == null)
                return null;

            AmmoSlotManager ammo = display.GetRelevantAmmo();
            if (ammo == null)
                return null;

            var slots = ammo.Slots;
            if (slots == null || slots.Length == 0 || slots[0] == null)
                return null;

            return slots[0].Id;
        }
    }
}
