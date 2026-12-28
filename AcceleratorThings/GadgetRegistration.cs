using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Generator.Extensions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using Il2CppMonomiPark.SlimeRancher.Player.Component;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.Script.Util;
using Il2CppMonomiPark.SlimeRancher.Util;
using Il2CppMonomiPark.SlimeRancher.World;
using Il2CppSystem.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace AcceleratorThings
{
    internal static class GadgetRegistration
    {
        // Copies of the vanilla Accelerator can inherit its cached reference ID and hash.
        // Reference IDs are written to saves: never change this format.
        public static void SetIdentity(GadgetDefinition definition, string name)
        {
            definition.name = name;
            definition.hideFlags = HideFlags.HideAndDontSave;
            definition.referenceId = GadgetReferenceIds.FromName(name);
            definition.initializedHashId = false;
        }

        internal static GadgetDefinition RegisterDefinition(string name, bool itemDisplay = false)
        {
            GadgetDefinition definition = SRLookup.GetCopy<GadgetDefinition>("Accelerator");
            SetIdentity(definition, name);
            definition._pediaPersistenceSuffix = name.ToLowerInvariant();
            if (itemDisplay)
                definition.Type = GadgetDefinition.Types.ITEM_DISPLAY;
            SRLookup.Get<IdentifiableTypeGroup>("GadgetUtilitiesGroup")._memberTypes.Add(definition);
            return definition;
        }

        internal static void ApplyLocalization(GadgetDefinition definition, string name)
        {
            string key = name.ToLowerInvariant();
            definition.localizedName = LocalizationUtil.CreateByKey("Pedia", "m.gadget.name." + key, false);
            definition._localizedDescription = LocalizationUtil.CreateByKey("Pedia", "m.gadget.desc." + key, false);
        }

        internal static void RegisterPediaEntry(GadgetDefinition definition, PediaCategory blueprintCategory, string name)
        {
            IdentifiablePediaEntry pedia = ScriptableObject.CreateInstance<IdentifiablePediaEntry>();
            pedia.hideFlags = HideFlags.HideAndDontSave;
            pedia.name = name;
            pedia._identifiableType = definition;
            pedia._title = definition.localizedName;
            pedia._description = definition._localizedDescription;
            blueprintCategory._items = blueprintCategory._items.AddItem(pedia).ToArray();
            definition._pediaLink = pedia;
        }

        internal static void ApplyCraftingCosts(GadgetDefinition definition, int newbucks,
            params (int Amount, string IdentType)[] identCosts)
        {
            Il2CppSystem.Collections.Generic.List<IdentCostEntry> costs =
                new Il2CppSystem.Collections.Generic.List<IdentCostEntry>();
            for (int i = 0; i < identCosts.Length; i++)
            {
                costs.Add(new IdentCostEntry()
                {
                    Amount = identCosts[i].Amount,
                    IdentType = SRLookup.Get<IdentifiableType>(identCosts[i].IdentType)
                });
            }
            definition.CraftingCosts = CreateCost(newbucks, costs);
        }

        internal static void ApplyIconAndArt(GadgetDefinition definition, Sprite art, string name)
        {
            definition.SetIconAndArt(art, new AssetReferenceT<Sprite>("MODDED_AcceleratorThings/FullArt/" + name));
        }

        // PurchaseCost is a struct holding a currency list since SR2 1.x. Build it through the full
        // constructor so that no list is left null for the UI to trip over.
        public static PurchaseCost CreateCost(int newbucks, Il2CppSystem.Collections.Generic.List<IdentCostEntry> identCosts = null)
        {
            var currencies = new Il2CppSystem.Collections.Generic.List<CurrencyCostEntry>();
            currencies.Add(CurrencyCostEntry.CreateNewbucks(newbucks));

            return new PurchaseCost(currencies,
                identCosts ?? new Il2CppSystem.Collections.Generic.List<IdentCostEntry>(),
                new Il2CppSystem.Collections.Generic.List<UpgradeComponent>());
        }
    }
}
