using System;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Attached at runtime to placed ordinary accelerator gadgets (which have no mod
    // component) so the relay registry follows the same enable/disable/destroy pairing as
    // the modded facilities.
    [RegisterTypeInIl2Cpp]
    public class RelayAcceleratorLifecycle : MonoBehaviour
    {
        public RelayAcceleratorLifecycle(IntPtr ptr) : base(ptr) { }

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
    }
}
