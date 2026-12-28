using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Runtime-loaded A-style button bracket meshes decoded from an embedded ATM1 payload.
    // Each bracket file is loaded once; its meshes are kept alive for the process lifetime,
    // and any failure is reported once before returning null so the caller keeps the existing
    // primitive stand and the button still works.
    internal static class DeviceButtonArt
    {
        private static readonly Dictionary<string, ModelAsset> cachedModels = new Dictionary<string, ModelAsset>();
        private static readonly List<UnityEngine.Object> keepAlive = new List<UnityEngine.Object>();

        internal static ModelAsset LoadButtonBracket(string fileName, string anchorName)
        {
            ModelAsset cached;
            if (fileName != null && cachedModels.TryGetValue(fileName, out cached))
                return cached;
            try
            {
                if (string.IsNullOrEmpty(fileName))
                    throw new ArgumentException("bracket file name is empty");
                int dot = fileName.LastIndexOf('.');
                string stem = dot > 0 ? fileName.Substring(0, dot) : fileName;
                ModelAsset asset = ModelArt.LoadEmbeddedAsset(fileName, "Button_",
                    new[] { "body", stem + "_COL" }, new[] { anchorName }, keepAlive);
                Mesh body = asset.GetMesh("body");
                if (body == null || !DeviceButtonRules.ExtendsTowardNegativeX(body.bounds.min.x, body.bounds.max.x))
                    throw new InvalidOperationException("bracket body does not extend towards device -X");
                cachedModels[fileName] = asset;
                return asset;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[DeviceButtonArt] Loading embedded button bracket '" + fileName
                    + "' failed; keeping the fallback stand: " + e.GetType().Name + ": " + e.Message);
                if (fileName != null)
                    cachedModels[fileName] = null;
                return null;
            }
        }
    }
}
