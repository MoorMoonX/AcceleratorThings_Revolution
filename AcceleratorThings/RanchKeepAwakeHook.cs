using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Keeps ranch regions awake while at least one Accelerator Things gadget is placed in them.
    // Exactly one native AddNonHibernateReference is held per ranch region; it is released when
    // the last mod gadget leaves, the region's scene group is deactivated, or a load/menu
    // transition happens. Hibernation and OnDisable are intentionally not treated as removal.
    // Gadget callbacks only record the gadget. They can run while Region is iterating its shared
    // static member array, and changing a reference there overwrites that array and breaks
    // loading, so Tick attaches new gadgets and releases destroyed ones.
    [HarmonyPatch]
    internal static class RanchKeepAwakePatches
    {
        [HarmonyPatch(typeof(Gadget), "Start")]
        [HarmonyPostfix]
        private static void GadgetStartPostfix(Gadget __instance)
        {
            RanchKeepAwakeRuntime.ObserveGadgetSafe(__instance, "gadget start");
        }

        [HarmonyPatch(typeof(Gadget), "OnPlaced")]
        [HarmonyPostfix]
        private static void GadgetPlacedPostfix(Gadget __instance)
        {
            RanchKeepAwakeRuntime.ObserveGadgetSafe(__instance, "gadget placed");
        }

        [HarmonyPatch(typeof(Region), "OnRegionSetDeactivated")]
        [HarmonyPostfix]
        private static void RegionDeactivatedPostfix(Region __instance)
        {
            RanchKeepAwakeRuntime.ReleaseRegionSafe(__instance, "region deactivated");
        }

        [HarmonyPatch(typeof(AutoSaveDirector), "BeginLoad")]
        [HarmonyPrefix]
        private static void BeginLoadPrefix()
        {
            RanchKeepAwakeRuntime.ClearAllSafe("begin load");
        }

        [HarmonyPatch(typeof(AutoSaveDirector), "StartNewGame")]
        [HarmonyPostfix]
        private static void StartNewGamePostfix()
        {
            RanchKeepAwakeRuntime.ClearAllSafe("start new game");
        }

        [HarmonyPatch(typeof(SceneLoader), "LoadMainMenuSceneGroup")]
        [HarmonyPrefix]
        private static void LoadMainMenuPrefix()
        {
            RanchKeepAwakeRuntime.ClearAllSafe("load main menu");
        }
    }

    internal static class RanchKeepAwakeRuntime
    {
        private const float RetryInterval = 0.5f;
        private static readonly RanchKeepAwakeLedger ledger = new RanchKeepAwakeLedger();
        private static readonly Dictionary<int, Gadget> observedGadgets = new Dictionary<int, Gadget>();
        private static readonly Dictionary<int, Region> heldRegions = new Dictionary<int, Region>();
        private static MelonPreferences_Entry<bool> preferenceEntry;
        private static bool initialized;
        private static bool failed;
        private static bool errorLogged;
        private static float nextRetryTime;

        internal static void Initialize()
        {
            try
            {
                if (initialized)
                    return;
                initialized = true;
                MelonPreferences_Category category = MelonPreferences.CreateCategory("AcceleratorThings", "AcceleratorThings Revolution");
                preferenceEntry = category.CreateEntry<bool>(
                    "KeepRanchAwake",
                    true,
                    "Keep Ranch Awake",
                    "Keeps a ranch region awake while at least one Accelerator Things gadget is placed in it.");
            }
            catch (Exception e)
            {
                MarkFailed("initialize", e);
                SafeClearAll();
            }
        }

        internal static void Shutdown()
        {
            try
            {
                ClearAll();
            }
            catch (Exception e)
            {
                HandleError("shutdown", e);
            }
            preferenceEntry = null;
            initialized = false;
            nextRetryTime = 0f;
        }

        internal static void Tick(float now)
        {
            if (failed)
            {
                SafeClearAll();
                return;
            }
            try
            {
                if (!Allowed())
                {
                    if (ledger.HeldRegionCount > 0 || ledger.HeldGadgetCount > 0 || heldRegions.Count > 0)
                        ReleaseAllKeepObserved();
                    if (failed)
                        SafeClearAll();
                    return;
                }
                if (float.IsNaN(now) || float.IsInfinity(now) || now < nextRetryTime)
                    return;
                nextRetryTime = now + RetryInterval;
                RetryPending();
                if (failed)
                    SafeClearAll();
            }
            catch (Exception e)
            {
                HandleError("tick", e);
            }
        }

        internal static void ObserveGadgetSafe(Gadget gadget, string where)
        {
            if (failed)
                return;
            try
            {
                ObserveGadget(gadget);
            }
            catch (Exception e)
            {
                MarkFailed(where, e);
            }
        }

        internal static void ReleaseRegionSafe(Region region, string where)
        {
            if (failed)
                return;
            try
            {
                if (region == null)
                    return;
                ReleaseRegion(region.GetInstanceID());
                if (failed)
                    SafeClearAll();
            }
            catch (Exception e)
            {
                HandleError(where, e);
            }
        }

        internal static void ClearAllSafe(string where)
        {
            if (failed)
            {
                SafeClearAll();
                return;
            }
            try
            {
                ClearAll();
            }
            catch (Exception e)
            {
                HandleError(where, e);
            }
        }

        private static bool Allowed()
        {
            bool preferenceEnabled = preferenceEntry != null && preferenceEntry.Value;
            return initialized && RanchKeepAwakeRules.CanHold(preferenceEnabled, CoopGuard.InSession, failed);
        }

        private static void ObserveGadget(Gadget gadget)
        {
            if (gadget == null || failed)
                return;
            IdentifiableType type = gadget.identType;
            if (type == null || !RanchKeepAwakeRules.IsModGadget(type.ReferenceId))
                return;
            observedGadgets[gadget.GetInstanceID()] = gadget;
        }

        private static void TryAttach(Gadget gadget, int gid)
        {
            if (failed || gadget == null || ledger.IsGadgetHeld(gid))
                return;
            // Include inactive: a previously observed gadget may be hibernated while its region
            // is loaded again; the region readiness check below decides whether to attach.
            RegionMember member = gadget.GetComponentInParent<RegionMember>(true);
            if (member == null)
                return;
            Il2CppSystem.Collections.Generic.List<Region> regions = member.Regions;
            if (regions == null || regions.Count == 0)
                return;

            List<Region> ranchRegions = new List<Region>();
            List<int> regionIds = new List<int>();
            for (int i = 0; i < regions.Count; i++)
            {
                Region region = regions[i];
                if (!IsRanchRegion(region))
                    continue;
                int rid = region.GetInstanceID();
                bool seen = false;
                for (int j = 0; j < regionIds.Count; j++)
                {
                    if (regionIds[j] == rid)
                    {
                        seen = true;
                        break;
                    }
                }
                if (seen)
                    continue;
                ranchRegions.Add(region);
                regionIds.Add(rid);
            }
            if (regionIds.Count == 0)
                return;

            List<int> newRegions = new List<int>();
            ledger.Register(gid, regionIds, newRegions);
            for (int i = 0; i < newRegions.Count; i++)
            {
                if (failed)
                    return;
                int rid = newRegions[i];
                Region region = null;
                for (int j = 0; j < regionIds.Count; j++)
                {
                    if (regionIds[j] == rid)
                    {
                        region = ranchRegions[j];
                        break;
                    }
                }
                if (region == null || heldRegions.ContainsKey(rid))
                    continue;
                region.AddNonHibernateReference();
                if (failed)
                {
                    // A callback during the native call disabled the feature. This reference is not
                    // recorded yet, so remove it here; Tick releases the recorded ones.
                    try
                    {
                        region.RemoveNonHibernateReference();
                    }
                    catch
                    {
                    }
                    return;
                }
                heldRegions[rid] = region;
            }
        }

        private static bool IsRanchRegion(Region region)
        {
            if (region == null)
                return false;
            GameObject go = region.gameObject;
            if (go == null || !go.activeInHierarchy)
                return false;
            GameObject root = region.Root;
            if (root != null && !root.activeInHierarchy)
                return false;
            ZoneDefinition zone = region.GetZoneId();
            return zone != null && zone.IsRanchZone;
        }

        private static void RetryPending()
        {
            PruneDeadRegions();

            List<int> gone = null;
            foreach (KeyValuePair<int, Gadget> pair in observedGadgets)
            {
                if (pair.Value == null)
                {
                    if (gone == null)
                        gone = new List<int>();
                    gone.Add(pair.Key);
                }
            }
            if (gone != null)
            {
                for (int i = 0; i < gone.Count; i++)
                    ForgetGadgetById(gone[i]);
            }
            if (failed)
                return;

            List<int> pendingIds = new List<int>();
            List<Gadget> pendingGadgets = new List<Gadget>();
            foreach (KeyValuePair<int, Gadget> pair in observedGadgets)
            {
                if (pair.Value == null || ledger.IsGadgetHeld(pair.Key))
                    continue;
                pendingIds.Add(pair.Key);
                pendingGadgets.Add(pair.Value);
            }
            for (int i = 0; i < pendingIds.Count; i++)
            {
                if (failed || !Allowed())
                    return;
                int gid = pendingIds[i];
                Gadget gadget = pendingGadgets[i];
                Gadget current;
                if (gadget == null || !observedGadgets.TryGetValue(gid, out current) || current != gadget)
                    continue;
                TryAttach(gadget, gid);
            }
        }

        private static void PruneDeadRegions()
        {
            List<int> dead = null;
            foreach (KeyValuePair<int, Region> pair in heldRegions)
            {
                if (pair.Value == null)
                {
                    if (dead == null)
                        dead = new List<int>();
                    dead.Add(pair.Key);
                }
            }
            if (dead == null)
                return;
            for (int i = 0; i < dead.Count; i++)
            {
                int rid = dead[i];
                heldRegions.Remove(rid);
                ledger.RemoveRegion(rid, null);
            }
        }

        private static void ForgetGadgetById(int gid)
        {
            observedGadgets.Remove(gid);
            if (!ledger.IsGadgetHeld(gid))
                return;
            List<int> released = new List<int>();
            ledger.Unregister(gid, released);
            for (int i = 0; i < released.Count; i++)
                ReleaseHeldRegion(released[i]);
        }

        private static void ReleaseRegion(int rid)
        {
            List<int> detached = new List<int>();
            ledger.RemoveRegion(rid, detached);
            // Detached gadgets remain observed and reattach when their region is loaded again.
            if (heldRegions.ContainsKey(rid))
                ReleaseHeldRegion(rid);
        }

        private static void ReleaseHeldRegion(int rid)
        {
            Region region;
            if (!heldRegions.TryGetValue(rid, out region))
                return;
            heldRegions.Remove(rid);
            if (region == null)
                return;
            try
            {
                region.RemoveNonHibernateReference();
            }
            catch (Exception e)
            {
                MarkFailed("release region", e);
            }
        }

        private static void ReleaseAllRefs()
        {
            List<int> released = new List<int>();
            ledger.Clear(released);
            for (int i = 0; i < released.Count; i++)
                ReleaseHeldRegion(released[i]);
            if (heldRegions.Count > 0)
            {
                List<int> keys = new List<int>(heldRegions.Keys);
                for (int i = 0; i < keys.Count; i++)
                    ReleaseHeldRegion(keys[i]);
            }
        }

        private static void ReleaseAllKeepObserved()
        {
            ReleaseAllRefs();
        }

        private static void ClearAll()
        {
            ReleaseAllRefs();
            observedGadgets.Clear();
            nextRetryTime = 0f;
        }

        private static void SafeClearAll()
        {
            try
            {
                ReleaseAllRefs();
            }
            catch
            {
            }
            try
            {
                observedGadgets.Clear();
            }
            catch
            {
            }
            nextRetryTime = 0f;
        }

        private static void HandleError(string where, Exception e)
        {
            MarkFailed(where, e);
            SafeClearAll();
        }

        private static void MarkFailed(string where, Exception e)
        {
            failed = true;
            LogErrorOnce(where, e);
        }

        private static void LogErrorOnce(string where, Exception e)
        {
            if (errorLogged)
                return;
            errorLogged = true;
            try
            {
                MelonLogger.Warning($"[KeepRanchAwake] {where} failed; keeping ranch regions awake disabled: {e.GetType().Name}: {e.Message}");
            }
            catch
            {
            }
        }
    }
}
