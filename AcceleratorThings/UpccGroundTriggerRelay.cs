using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Forwards 60 degree ground-zone trigger entries to the Accelerator on the main trigger
    // object (a sibling under the model node, not a parent). Unity only sends OnTriggerEnter
    // to scripts on the collider's own GameObject, so this relay bridges the child box.
    [RegisterTypeInIl2Cpp]
    public class UpccGroundTriggerRelay : MonoBehaviour
    {
        public UpccGroundTriggerRelay(IntPtr ptr) : base(ptr) { }

        private static readonly HashSet<string> warned = new HashSet<string>();
        private Accelerator accelerator;

        private void OnTriggerEnter(Collider other)
        {
            try
            {
                if (other == null)
                    return;
                if (accelerator == null)
                {
                    Gadget gadget = GetComponentInParent<Gadget>();
                    if (gadget != null)
                        accelerator = gadget.GetComponentInChildren<Accelerator>(true);
                }
                if (accelerator == null)
                    return;
                Rigidbody body = other.attachedRigidbody;
                if (body == null)
                    return;
                // Avoid adding the same body twice when it also enters the main sphere trigger
                // at the same step; the vanilla queue assumes one entry per object.
                if (accelerator._objectsToLaunch != null && accelerator._objectsToLaunch.Contains(body))
                    return;
                accelerator.OnTriggerEnter(other);
            }
            catch (Exception e)
            {
                string key = "upcc-ground-relay";
                if (warned.Add(key))
                    MelonLogger.Warning("[RelayBoost] ground trigger relay failed: " +
                        e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
