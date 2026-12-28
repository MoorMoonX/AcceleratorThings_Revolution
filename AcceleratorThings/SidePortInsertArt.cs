using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Runtime-loaded lining for the Accelefilter side port, decoded from the embedded
    // sideport_insert.atm payload. The payload has one visual body mesh and no collision,
    // and uses model coordinates (the model node already carries the game's 180 degree yaw).
    // A failure is reported once and returns null so the original side port is kept.
    internal static class SidePortInsertArt
    {
        private static readonly List<UnityEngine.Object> keepAlive = new List<UnityEngine.Object>();
        private static bool modelAttempted;
        private static ModelAsset cachedModel;

        internal static ModelAsset LoadModel()
        {
            if (modelAttempted)
                return cachedModel;
            modelAttempted = true;
            try
            {
                cachedModel = ModelArt.LoadEmbeddedAsset("sideport_insert.atm", "SidePort_",
                    new[] { "body" }, null, keepAlive);
                return cachedModel;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Accelefilter] Loading the embedded side-port insert failed; keeping the original side port: "
                    + e.GetType().Name + ": " + e.Message);
                cachedModel = null;
                return null;
            }
        }
    }
}
