using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    internal static class SharedUtilities
    {
        internal static Transform FindDeepChild(Transform parent, string name)
        {
            if (parent == null)
                return null;
            Transform direct = parent.FindChild(name);
            if (direct != null)
                return direct;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform found = FindDeepChild(parent.GetChild(i), name);
                if (found != null)
                    return found;
            }
            return null;
        }

        internal static string Describe(Exception e)
        {
            return e.GetType().Name + ": " + e.Message;
        }

        internal static GadgetModel ResolveGadgetModel(Component owner, ref Gadget gadget, out Exception error)
        {
            error = null;
            try
            {
                if (gadget == null)
                    gadget = owner.GetComponent<Gadget>();
                if (gadget == null)
                    return null;
                return gadget.GetModel();
            }
            catch (Exception e)
            {
                error = e;
                return null;
            }
        }

        internal static bool IsGadgetInactive(Component owner, ref Gadget gadget)
        {
            try
            {
                if (gadget == null)
                    gadget = owner.GetComponent<Gadget>();
                if (gadget == null)
                    return true;
                return gadget.IsGadgetInactive();
            }
            catch (Exception)
            {
                return true;
            }
        }

        // Each fixed fault name is logged once per switch instance. Nothing is allocated until
        // a fault actually occurs.
        internal static void WarnOnceFault(ref HashSet<string> warnedFaults, string logTag, string fault, string detail)
        {
            if (warnedFaults == null)
                warnedFaults = new HashSet<string>(StringComparer.Ordinal);
            if (!warnedFaults.Add(fault))
                return;
            try
            {
                MelonLogger.Warning(logTag + " " + fault + " failed: " + detail);
            }
            catch (Exception)
            {
            }
        }
    }
}
