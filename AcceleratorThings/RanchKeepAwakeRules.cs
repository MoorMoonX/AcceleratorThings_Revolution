using System;
using System.Collections.Generic;

namespace AcceleratorThings
{
    // Pure rules and bookkeeping for keeping ranch regions awake. This file has no Unity
    // dependency so it can be compiled into a standalone console test project.
    public static class RanchKeepAwakeRules
    {
        private static readonly HashSet<string> ModGadgetReferenceIds = new HashSet<string>(StringComparer.Ordinal)
        {
            GadgetReferenceIds.Vaccelerator,
            GadgetReferenceIds.Triaccelerator,
            GadgetReferenceIds.Upccelerator,
            GadgetReferenceIds.Accelefilter,
            GadgetReferenceIds.Bigccelerator,
        };

        public static bool IsModGadget(string referenceId)
        {
            return !string.IsNullOrEmpty(referenceId) && ModGadgetReferenceIds.Contains(referenceId);
        }

        public static int ModGadgetReferenceIdCount
        {
            get { return ModGadgetReferenceIds.Count; }
        }

        public static bool CanHold(bool preferenceEnabled, bool inCoopSession, bool failed)
        {
            return preferenceEnabled && !inCoopSession && !failed;
        }
    }

    // Tracks which gadgets depend on each held region. Each region needs exactly one
    // AddNonHibernateReference while at least one gadget is attached, and one release when
    // the last gadget leaves or the region/load/scene is cleared.
    public sealed class RanchKeepAwakeLedger
    {
        private readonly Dictionary<int, HashSet<int>> regionGadgets = new Dictionary<int, HashSet<int>>();
        private readonly Dictionary<int, HashSet<int>> gadgetRegions = new Dictionary<int, HashSet<int>>();

        public int HeldRegionCount
        {
            get { return regionGadgets.Count; }
        }

        public int HeldGadgetCount
        {
            get { return gadgetRegions.Count; }
        }

        public bool IsHoldingRegion(int regionId)
        {
            return regionGadgets.ContainsKey(regionId);
        }

        public bool IsGadgetHeld(int gadgetId)
        {
            return gadgetRegions.ContainsKey(gadgetId);
        }

        // Attaches gadgetId to every distinct region id. newRegions receives only the regions
        // that were not held before this call; the caller must add one native reference for each.
        public void Register(int gadgetId, IReadOnlyList<int> regionIds, List<int> newRegions)
        {
            if (newRegions == null)
                throw new ArgumentNullException(nameof(newRegions));
            newRegions.Clear();
            if (regionIds == null || regionIds.Count == 0)
                return;

            HashSet<int> gadgetSet;
            if (!gadgetRegions.TryGetValue(gadgetId, out gadgetSet))
            {
                gadgetSet = new HashSet<int>();
                gadgetRegions[gadgetId] = gadgetSet;
            }

            for (int i = 0; i < regionIds.Count; i++)
            {
                int regionId = regionIds[i];
                if (!gadgetSet.Add(regionId))
                    continue;

                HashSet<int> regionSet;
                if (!regionGadgets.TryGetValue(regionId, out regionSet))
                {
                    regionSet = new HashSet<int>();
                    regionGadgets[regionId] = regionSet;
                }
                if (regionSet.Add(gadgetId) && regionSet.Count == 1)
                    newRegions.Add(regionId);
            }

            if (gadgetSet.Count == 0)
                gadgetRegions.Remove(gadgetId);
        }

        // Detaches gadgetId from all its regions. releasedRegions receives the regions that
        // no longer have any attached gadget; the caller must remove one native reference for each.
        public void Unregister(int gadgetId, List<int> releasedRegions)
        {
            if (releasedRegions == null)
                throw new ArgumentNullException(nameof(releasedRegions));
            releasedRegions.Clear();

            HashSet<int> regions;
            if (!gadgetRegions.TryGetValue(gadgetId, out regions))
                return;
            gadgetRegions.Remove(gadgetId);

            foreach (int regionId in regions)
            {
                HashSet<int> gadgets;
                if (!regionGadgets.TryGetValue(regionId, out gadgets))
                    continue;
                gadgets.Remove(gadgetId);
                if (gadgets.Count == 0)
                {
                    regionGadgets.Remove(regionId);
                    releasedRegions.Add(regionId);
                }
            }
        }

        // Releases one region immediately (scene group deactivation). Attached gadgets are
        // detached and returned so they can reattach when their region becomes active again.
        public bool RemoveRegion(int regionId, List<int> detachedGadgets)
        {
            if (detachedGadgets != null)
                detachedGadgets.Clear();

            HashSet<int> gadgets;
            if (!regionGadgets.TryGetValue(regionId, out gadgets))
                return false;
            regionGadgets.Remove(regionId);

            foreach (int gadgetId in gadgets)
            {
                HashSet<int> regions;
                if (gadgetRegions.TryGetValue(gadgetId, out regions))
                {
                    regions.Remove(regionId);
                    if (regions.Count == 0)
                        gadgetRegions.Remove(gadgetId);
                }
                if (detachedGadgets != null)
                    detachedGadgets.Add(gadgetId);
            }
            return true;
        }

        // Clears all bookkeeping and returns every held region once so the caller can remove
        // exactly the native references it previously added.
        public void Clear(List<int> releasedRegions)
        {
            if (releasedRegions == null)
                throw new ArgumentNullException(nameof(releasedRegions));
            releasedRegions.Clear();
            foreach (KeyValuePair<int, HashSet<int>> pair in regionGadgets)
                releasedRegions.Add(pair.Key);
            regionGadgets.Clear();
            gadgetRegions.Clear();
        }
    }
}
