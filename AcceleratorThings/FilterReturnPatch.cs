using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Vanilla TechItemDisplay keeps its stored item in Ammo and has no pickup/destroy drop hook
    // (unlike SiloCatcher). Return the stored items when the Accelefilter is picked up or stored,
    // before Gadget.DestroyGadget removes the gadget and its ItemDisplayModel/Ammo.
    [HarmonyPatch]
    internal static class FilterReturnPatch
    {
        private static bool coopSkippedLogged;

        [HarmonyPatch(typeof(Gadget), nameof(Gadget.GadgetPickedUpOrStored))]
        [HarmonyPrefix]
        private static void ReturnStoredItemsPrefix(Gadget __instance)
        {
            try
            {
                if (__instance == null)
                    return;

                IdentifiableType ident = __instance.identType;
                if (ident == null || ident.ReferenceId != GadgetReferenceIds.Accelefilter)
                    return;

                if (CoopGuard.InSession)
                {
                    if (!coopSkippedLogged)
                    {
                        coopSkippedLogged = true;
                        MelonLogger.Msg("[Accelefilter] Co-op session active; keeping vanilla pickup behaviour (stored items not returned).");
                    }
                    return;
                }

                ReturnStoredItems(__instance);
            }
            catch (Exception e)
            {
                MelonLogger.Warning($"[Accelefilter] Pickup return failed: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void ReturnStoredItems(Gadget gadget)
        {
            TechItemDisplay display = gadget.GetComponentInChildren<TechItemDisplay>(true);
            if (display == null)
                return;

            AmmoSlotManager ammo = display.GetRelevantAmmo();
            if (ammo == null)
                return;

            var slots = ammo.Slots;
            if (slots == null || slots.Length == 0)
                return;

            SceneGroup sceneGroup = null;
            RegionMember region = gadget.GetComponentInParent<RegionMember>();
            if (region != null)
                sceneGroup = region.SceneGroup;
            if (sceneGroup == null)
            {
                var model = gadget.GetModel();
                if (model != null)
                    sceneGroup = model.SceneGroup;
            }

            Vector3 dropCenter = gadget.transform.position + Vector3.up * 1.0f;
            int returned = 0;
            int failed = 0;

            for (int i = 0; i < slots.Length; i++)
            {
                // Bound the work to the count present when returning starts.
                AmmoSlot initialSlot = ammo.Slots[i];
                if (initialSlot == null || initialSlot.Id == null || initialSlot.Count <= 0)
                    continue;
                int initialCount = initialSlot.Count;

                for (int n = 0; n < initialCount; n++)
                {
                    // Re-read the slot each round: Decrement clears the slot when its count reaches 0.
                    AmmoSlot slot = ammo.Slots[i];
                    if (slot == null || slot.Id == null || slot.Count <= 0)
                        break;

                    IdentifiableType id = slot.Id;
                    GameObject prefab = id.prefab;
                    if (prefab == null)
                    {
                        failed++;
                        MelonLogger.Warning($"[Accelefilter] Cannot return '{id.ReferenceId}': prefab is null; kept {slot.Count} in Ammo.");
                        break;
                    }
                    if (sceneGroup == null)
                    {
                        failed++;
                        MelonLogger.Warning($"[Accelefilter] Cannot return '{id.ReferenceId}': SceneGroup is null; kept {slot.Count} in Ammo.");
                        break;
                    }

                    GameObject spawned = null;
                    try
                    {
                        var metadata = new Il2CppSystem.Nullable<AmmoSlot.AmmoMetadata>(slot.Metadata);
                        Vector3 position = dropCenter + UnityEngine.Random.insideUnitSphere * 0.75f;
                        spawned = InstantiationHelpers.InstantiateActor(prefab, sceneGroup, position, UnityEngine.Random.rotation, metadata: metadata);
                    }
                    catch (Exception e)
                    {
                        MelonLogger.Warning($"[Accelefilter] InstantiateActor threw for '{id.ReferenceId}': {e.GetType().Name}: {e.Message}");
                        spawned = null;
                    }

                    if (spawned == null)
                    {
                        failed++;
                        MelonLogger.Warning($"[Accelefilter] Failed to return '{id.ReferenceId}'; kept {slot.Count} in Ammo.");
                        break;
                    }

                    int beforeCount = slot.Count;
                    ammo.Decrement(i, 1);
                    returned++;

                    AmmoSlot afterSlot = ammo.Slots[i];
                    int afterCount = afterSlot == null || afterSlot.Id == null ? 0 : afterSlot.Count;
                    if (afterCount >= beforeCount)
                    {
                        failed++;
                        MelonLogger.Warning($"[Accelefilter] Ammo.Decrement did not reduce slot {i} ('{id.ReferenceId}': {beforeCount} -> {afterCount}); stopped returning this slot.");
                        break;
                    }
                }
            }

            if (returned > 0 || failed > 0)
                MelonLogger.Msg($"[Accelefilter] Pickup return: returned={returned} failed={failed}");
        }
    }
}
