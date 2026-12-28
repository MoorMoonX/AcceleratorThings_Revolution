using AcceleratorThings;
using AcceleratorThings.Devices;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Generator.Extensions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.Injection;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Event;
using Il2CppMonomiPark.SlimeRancher.Event.Query;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2CppMonomiPark.SlimeRancher.Shop;
using Il2CppMonomiPark.SlimeRancher.UI;
using Il2CppMonomiPark.SlimeRancher.Util;
using Il2CppSystem.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

[assembly: MelonInfo(typeof(EntryPoint), "AcceleratorThings Revolution", EntryPoint.ModVersion, "MoorMoonX", "https://github.com/MoorMoonX/AcceleratorThings_Revolution")]
[assembly: MelonAdditionalCredits("Originally by Lionmeow")]
[assembly: MelonAuthorColor(255, 135, 215, 255)]

namespace AcceleratorThings
{
    [HarmonyPatch]
    public class EntryPoint : MelonMod
    {
        // Keep in sync with <Version> in AcceleratorThings.csproj.
        internal const string ModVersion = "1.7.0";

        public static Transform prefabParent;
        // Unity 6: the generated UnityEngine.AssetBundle.LoadFromMemory path goes through a broken
        // Il2CppSystem.Span<byte> wrapper. Use MelonLoader's Unity 6 aware loader instead.
        internal static Il2CppAssetBundle bundle = Il2CppAssetBundleManager.LoadFromMemory(GetAsset("accelthings"));

        internal sealed class DeviceSpec
        {
            internal readonly string Name;
            internal readonly int BlueprintCost;
            internal readonly int CraftingNewbucks;
            internal readonly bool ItemDisplay;
            internal readonly (int Amount, string IdentType)[] CraftingItems;
            internal GadgetDefinition Definition;
            internal Sprite Art;

            internal DeviceSpec(string name, int blueprintCost, int craftingNewbucks, bool itemDisplay,
                params (int Amount, string IdentType)[] craftingItems)
            {
                Name = name;
                BlueprintCost = blueprintCost;
                CraftingNewbucks = craftingNewbucks;
                ItemDisplay = itemDisplay;
                CraftingItems = craftingItems;
            }
        }

        private static readonly DeviceSpec vacceleratorSpec = new DeviceSpec("Vaccelerator", 750, 50, false, (15, "PinkPlort"), (5, "JellystoneCraft"), (1, "RingtailPlort"));
        private static readonly DeviceSpec triacceleratorSpec = new DeviceSpec("Triaccelerator", 500, 200, false, (6, "RockPlort"), (4, "DeepBrineCraft"), (1, "RingtailPlort"));
        private static readonly DeviceSpec upcceleratorSpec = new DeviceSpec("Upccelerator", 250, 150, false, (4, "PhosphorPlort"), (4, "CottonPlort"), (2, "SilkySandCraft"), (1, "RingtailPlort"));
        private static readonly DeviceSpec accelefilterSpec = new DeviceSpec("Accelefilter", 1000, 380, true, (6, "TabbyPlort"), (3, "BuzzWaxCraft"), (2, "RadiantOreCraft"), (1, "RingtailPlort"));
        private static readonly DeviceSpec bigcceleratorSpec = new DeviceSpec("Bigccelerator", 500, 600, false, (5, "BoomPlort"), (2, "PrimordyOilCraft"), (2, "LavaDustCraft"), (1, "RingtailPlort"));

        // Definition/localization/pedia/crafting/shop order.
        internal static readonly DeviceSpec[] ModDevices =
        {
            vacceleratorSpec, triacceleratorSpec, upcceleratorSpec, accelefilterSpec, bigcceleratorSpec
        };

        // Full-art lookup/addressable/icon order preserved from the original registration.
        private static readonly DeviceSpec[] ArtDevices =
        {
            vacceleratorSpec, triacceleratorSpec, accelefilterSpec, upcceleratorSpec, bigcceleratorSpec
        };

        public static GadgetDefinition vacceleratorDef;
        public static GadgetDefinition triacceleratorDef;
        public static GadgetDefinition upcceleratorDef;
        public static GadgetDefinition accelefilterDef;
        public static GadgetDefinition bigcceleratorDef;

        public static ShopCategorySourceRuleSet acceleratorsRuleset;
        public static ShopFixedItemsTable acceleratorsTable;
        public static ShopCategorySourceLink acceleratorsLink;

        public static GenericVacuum vac;
        public static GameObject destroyOnVacFX;
        public static GameObject vacJointPrefab;

        public static bool gcinitialized = false;
        public static bool autosaveinitialized = false;

        public static byte[] GetAsset(string path)
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.{path}");
            byte[] data = new byte[stream.Length];
            stream.Read(data, 0, data.Length);
            return data;
        }

        public override void OnInitializeMelon()
        {
            CoopGuard.Initialize(ModVersion);
            DeviceSoundRuntime.Initialize();
            RanchKeepAwakeRuntime.Initialize();
        }

        public override void OnDeinitializeMelon()
        {
            DeviceSoundRuntime.StopAllRunLoops("deinitialize");
            RanchKeepAwakeRuntime.Shutdown();
            CoopGuard.Shutdown();
        }

        [HarmonyPatch(typeof(LookupDirector), "Awake")]
        [HarmonyPrefix]
        public static void OnLookupDirector(LookupDirector __instance)
        {
            if (autosaveinitialized)
                return;

            autosaveinitialized = true;

            foreach (DeviceSpec device in ModDevices)
                device.Definition = GadgetRegistration.RegisterDefinition(device.Name, device.ItemDisplay);

            vacceleratorDef = vacceleratorSpec.Definition;
            triacceleratorDef = triacceleratorSpec.Definition;
            upcceleratorDef = upcceleratorSpec.Definition;
            accelefilterDef = accelefilterSpec.Definition;
            bigcceleratorDef = bigcceleratorSpec.Definition;

            ModLocalization.EnsureLocalizationEntries();

            foreach (DeviceSpec device in ModDevices)
                GadgetRegistration.ApplyLocalization(device.Definition, device.Name);

            PediaCategory blueprintCategory = SRLookup.Get<PediaCategory>("Blueprints");

            foreach (DeviceSpec device in ModDevices)
                GadgetRegistration.RegisterPediaEntry(device.Definition, blueprintCategory, device.Name);
        }

        private static void AddCustomLocation(ResourceLocationMap map, string key, Il2CppSystem.Type resourceType)
        {
            map.Add(key, new ResourceLocationBase(key, key, typeof(BundledAssetProvider).FullName, resourceType).Cast<IResourceLocation>());
        }

        [HarmonyPatch(typeof(GameContext), "Start")]
        [HarmonyPostfix]
        public static void OnGameContext(GameContext __instance)
        {
            if (gcinitialized)
                return;

            gcinitialized = true;

            ResourceLocationMap locationMap;
            Il2CppReferenceArray<UnityEngine.Object> objs;
            RegisterResourcesAndAddresses(out locationMap, out objs);
            RegisterShop(locationMap);
            ConfigureDevicesAndPrefabs(objs);
        }

        private static DeviceSpec FindDevice(string name)
        {
            foreach (DeviceSpec device in ModDevices)
            {
                if (device.Name == name)
                    return device;
            }
            throw new System.ArgumentException("Unknown device: " + name);
        }

        private static void RegisterResourcesAndAddresses(
            out ResourceLocationMap locationMap,
            out Il2CppReferenceArray<UnityEngine.Object> objs)
        {
            ClassInjector.RegisterTypeInIl2Cpp<DeviceButtonInteractable>(new RegisterTypeOptions()
            {
                Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IUIInteractable) })
            });

            objs = bundle.LoadAllAssets();

            foreach (DeviceSpec device in ArtDevices)
                device.Art = objs.First(x => x.name == "iconGadget" + device.Name && x.GetIl2CppType() == Il2CppType.Of<Sprite>()).Cast<Sprite>();

            foreach (DeviceSpec device in ModDevices)
                CustomAddressablesPatch.customAddressablePaths["MODDED_AcceleratorThings/" + device.Name] = device.Definition;
            foreach (DeviceSpec device in ArtDevices)
                CustomAddressablesPatch.customAddressablePaths["MODDED_AcceleratorThings/FullArt/" + device.Name] = device.Art;

            // Use the game's own ResourceLocationMap instead of an injected IResourceLocator:
            // injected il2cpp methods with byref collection parameters crash inside Creator Toolkit's
            // locator scan (InvalidProgramException). The native map filters by ResourceType with
            // Type.IsAssignableFrom, so each location must carry the concrete asset type.
            locationMap = new ResourceLocationMap("MODDED_AcceleratorThings", 16);
            foreach (DeviceSpec device in ModDevices)
                AddCustomLocation(locationMap, "MODDED_AcceleratorThings/" + device.Name, Il2CppType.Of<GadgetDefinition>());
            foreach (DeviceSpec device in ArtDevices)
                AddCustomLocation(locationMap, "MODDED_AcceleratorThings/FullArt/" + device.Name, Il2CppType.Of<Sprite>());
            Addressables.AddResourceLocator(locationMap.Cast<IResourceLocator>());
        }

        private static void RegisterShop(ResourceLocationMap locationMap)
        {
            // add blueprints to shop

            acceleratorsRuleset = ScriptableObject.CreateInstance<ShopCategorySourceRuleSet>();
            acceleratorsRuleset.hideFlags = HideFlags.HideAndDontSave;
            acceleratorsRuleset.name = "RangeExchange_AcceleratorThingsRuleSet";

            Il2CppSystem.Collections.Generic.List<IGameQueryComponent> queryComponents = new Il2CppSystem.Collections.Generic.List<IGameQueryComponent>();
            queryComponents.Add(GadgetEventQueryComponent.CreateQueryComponent(new AssetReferenceT<GadgetEventProducer>("fb4d5e5097d315d4cbc6e8f6d7fd7a3a") // GadgetBluePrintObtained
                .LoadAssetAsync<GadgetEventProducer>().WaitForCompletion(), SRLookup.Get<GadgetDefinition>("Accelerator"), 1).Cast<IGameQueryComponent>());
            acceleratorsRuleset._allItemsAvailableCondition = CompositeQueryComponent.CreateCompositeQueryComponent(CompositeQueryComponent.BoolOperation.ALL_OF,
            queryComponents.Cast<Il2CppSystem.Collections.Generic.IEnumerable<IGameQueryComponent>>());

            acceleratorsRuleset._assetGuid = "MODDED_AcceleratorThings/RuleSet";
            acceleratorsRuleset._categoryLink = new AssetReferenceT<ShopItemCategoryDescription>("b99fdf9ac7d2f2d4c842bd747045ea73"); // RangeExchange (fixed shop category)
            acceleratorsRuleset._countLimit = new Optional<int>();
            acceleratorsRuleset._randomItemRestockFrequency = ShopRandomRestockFrequency.NEVER_RESET;
            acceleratorsRuleset._sortIndex = 4;

            CustomAddressablesPatch.customAddressablePaths["MODDED_AcceleratorThings/RuleSet"] = acceleratorsRuleset;
            AddCustomLocation(locationMap, "MODDED_AcceleratorThings/RuleSet", Il2CppType.Of<ShopCategorySourceRuleSet>());

            acceleratorsTable = ScriptableObject.CreateInstance<ShopFixedItemsTable>();
            acceleratorsTable.hideFlags = HideFlags.HideAndDontSave;
            acceleratorsTable.name = "RangeExchange_AcceleratorThingsItemsTable";
            acceleratorsTable._itemListings = new ShopFixedItemsTable.ItemEntry[ModDevices.Length];
            for (int i = 0; i < ModDevices.Length; i++)
            {
                DeviceSpec device = ModDevices[i];
                acceleratorsTable._itemListings[i] = new ShopFixedItemsTable.ItemEntry()
                {
                    ItemCost = new ShopItemCost()
                    {
                        PurchaseCost = GadgetRegistration.CreateCost(device.BlueprintCost),
                        UnlockType = AcquireGadgetType.ITEM_BLUEPRINT,
                        ShopItem = new ShopItemAssetReference()
                        {
                            _assetInterface = new Il2CppMonomiPark.SlimeRancher.UI.Framework.AssetInterface<IAcquirable>("MODDED_AcceleratorThings/" + device.Name),
                            _filterFlags = ShopItemFilterFlags.GADGET,
                            _identifiableReferenceId = device.Definition.ReferenceId
                        }
                    },
                    _acquireLimit = new Optional<int>()
                };
            }
            acceleratorsTable.OnAfterDeserialize(); // puts item entries into the used lists

            acceleratorsLink = ScriptableObject.CreateInstance<ShopCategorySourceLink>();
            acceleratorsLink.hideFlags = HideFlags.HideAndDontSave;
            acceleratorsLink.name = "RangeExchange_AcceleratorThingsSourceLink";
            acceleratorsLink._linkedSource = acceleratorsTable;
            acceleratorsLink._owningRuleSet = new AssetReferenceT<ShopCategorySourceRuleSet>("MODDED_AcceleratorThings/RuleSet");
            acceleratorsLink.OwningRuleSet.LoadAssetAsync(); // likely not needed, but it could help
            acceleratorsLink._sourceSortIndex = 0;

            CustomAddressablesPatch.customAddressablePaths["MODDED_AcceleratorThings/SourceLink"] = acceleratorsLink;
            AddCustomLocation(locationMap, "MODDED_AcceleratorThings/SourceLink", Il2CppType.Of<ShopCategorySourceLink>());

            // add to random shop

            CompositeQueryComponent emptyQuery = CompositeQueryComponent.CreateCompositeQueryComponent(CompositeQueryComponent.BoolOperation.ALL_OF, 
                new Il2CppSystem.Collections.Generic.List<IGameQueryComponent>().Cast<Il2CppSystem.Collections.Generic.IEnumerable<IGameQueryComponent>>());

            ShopRandomItemsTable t3RandomTable = new AssetReferenceT<ShopRandomItemsTable>("6fa42cb350c10064eaaf82bb9d9d7bf0").LoadAssetAsync().WaitForCompletion();
            t3RandomTable._items = t3RandomTable._items
                .AddItem(CreateRandomShopEntry(emptyQuery, "Upccelerator", 50)).ToArray();

            ShopRandomItemsTable t4RandomTable = new AssetReferenceT<ShopRandomItemsTable>("4bc09a5512ed2c346ba6c23c60ecd027").LoadAssetAsync().WaitForCompletion();
            t4RandomTable._items = t4RandomTable._items
                .AddItem(CreateRandomShopEntry(emptyQuery, "Triaccelerator", 100))
                .AddItem(CreateRandomShopEntry(emptyQuery, "Bigccelerator", 100)).ToArray();

            ShopRandomItemsTable t5RandomTable = new AssetReferenceT<ShopRandomItemsTable>("2ed966ba45a5dc84bb8f70eab16d1c89").LoadAssetAsync().WaitForCompletion();
            t5RandomTable._items = t5RandomTable._items
                .AddItem(CreateRandomShopEntry(emptyQuery, "Vaccelerator", 200))
                .AddItem(CreateRandomShopEntry(emptyQuery, "Accelefilter", 250)).ToArray();
        }

        private static ShopRandomItemsTable.ItemRateEntry CreateRandomShopEntry(
            CompositeQueryComponent condition, string deviceName, int cost)
        {
            FindDevice(deviceName);
            return new ShopRandomItemsTable.ItemRateEntry()
            {
                AvailableCondition = condition,
                _occurenceWeight = 1,
                _acquireType = AcquireGadgetType.INDIVIDUAL_ITEM,
                _item = new ShopItemAssetReference()
                {
                    _filterFlags = ShopItemFilterFlags.GADGET,
                    _identifiableReferenceId = GadgetReferenceIds.FromName(deviceName),
                    _assetInterface = new Il2CppMonomiPark.SlimeRancher.UI.Framework.AssetInterface<IAcquirable>("MODDED_AcceleratorThings/" + deviceName)
                },
                _costs = new ShopRandomItemsTable.CostRateEntry[]
                {
                    new ShopRandomItemsTable.CostRateEntry()
                    {
                        _acquireLimit = new Optional<int>().WithValue(1),
                        _occurenceWeight = 0,
                        _purchaseCost = GadgetRegistration.CreateCost(cost)
                    }
                }
            };
        }

        private static void ConfigureDevicesAndPrefabs(Il2CppReferenceArray<UnityEngine.Object> objs)
        {
            // configure device definitions and create prefabs in original order

            foreach (DeviceSpec device in ModDevices)
                GadgetRegistration.ApplyCraftingCosts(device.Definition, device.CraftingNewbucks, device.CraftingItems);

            foreach (DeviceSpec device in ArtDevices)
                GadgetRegistration.ApplyIconAndArt(device.Definition, device.Art, device.Name);

            Material m = Vaccelerator.CreatePrefab(vacceleratorDef, objs);
            Triaccelerator.CreatePrefab(triacceleratorDef, objs, m);
            Upccelerator.CreatePrefab(upcceleratorDef, objs, m);
            Accelefilter.CreatePrefab(accelefilterDef, objs, m);
            Bigccelerator.CreatePrefab(bigcceleratorDef, objs, m);
        }

        [HarmonyPatch(typeof(AddressablesImpl), "LoadResourceLocationsAsync", new [] { typeof(Il2CppSystem.Object), typeof(Il2CppSystem.Type) })]
        [HarmonyPostfix]
        public static void LoadResourceLocations(Il2CppSystem.Object key, Il2CppSystem.Type type, 
            ref AsyncOperationHandle<Il2CppSystem.Collections.Generic.IList<IResourceLocation>> __result)
        {
            // adds the modded category to the list of categories to be loaded
            if (key != null && key.ToString().Contains("Group_ShopCategory"))
            {
                if (!__result.IsValid())
                    return;
                if (!__result.IsDone)
                    __result.WaitForCompletion();
                if (__result.Result == null)
                    return;

                Il2CppSystem.Collections.Generic.List<IResourceLocation> locations =
                    new Il2CppSystem.Collections.Generic.List<IResourceLocation>(__result.Result.Cast<Il2CppSystem.Collections.Generic.IEnumerable<IResourceLocation>>());

                locations.Add(new ResourceLocationBase("MODDED_AcceleratorThings/RuleSet", "MODDED_AcceleratorThings/RuleSet",
                    typeof(BundledAssetProvider).FullName, Il2CppType.Of<ShopCategorySourceRuleSet>()).Cast<IResourceLocation>());
                locations.Add(new ResourceLocationBase("MODDED_AcceleratorThings/SourceLink", "MODDED_AcceleratorThings/SourceLink",
                    typeof(BundledAssetProvider).FullName, Il2CppType.Of<ShopCategorySourceLink>()).Cast<IResourceLocation>());

                __result = Addressables.ResourceManager.CreateCompletedOperationInternal(locations.Cast<Il2CppSystem.Collections.Generic.IList<IResourceLocation>>(),
                    true, null, false);
            }
        }

        [HarmonyPatch(typeof(VacuumItem), "Awake")]
        [HarmonyPrefix]
        public static void VacuumItemAwakePrefix(VacuumItem __instance)
        {
            destroyOnVacFX = __instance.DestroyOnVacFX;
            vacJointPrefab = __instance.VacJointPrefab;
        }

        public static GenericVacuum currVacuum;

        [HarmonyPatch(typeof(SiloCatcher), "OnTriggerStay")]
        [HarmonyPrefix]
        public static void GetCurrVacuumPatch(SiloCatcher __instance, Collider collider)
        {
            currVacuum = null;
            try
            {
                if (collider == null)
                    return;
                GenericVacuum vacuum = collider.GetComponentInParent<GenericVacuum>();
                if (vacuum != null && vacuum.IsSuctionActive)
                    currVacuum = vacuum;
            }
            catch
            {
                currVacuum = null;
            }
        }

        [HarmonyPatch(typeof(SiloCatcher), "OnTriggerStay")]
        [HarmonyFinalizer]
        public static void ClearCurrVacuumPatch() => currVacuum = null;

        [HarmonyPatch(typeof(VacuumItem), "ForceJoint")]
        [HarmonyPrefix]
        public static void ForceJointToCurrVacuumPatch(Vacuumable vacuumable)
        {
            try
            {
                GenericVacuum vacuum = currVacuum;
                if (vacuum != null && vacuum.IsSuctionActive)
                    vacuum.ForceJoint(vacuumable);
            }
            catch
            {
            }
        }

        public override void OnFixedUpdate()
        {
            RelayBoostRuntime.FixedStep(Time.fixedDeltaTime, Time.time, Time.fixedTimeAsDouble);
        }

        public override void OnUpdate()
        {
            FabricatorTitle.Update();
            ModLocalization.Update();
            RelayBoostRuntime.Tick(Time.time);
            PlayerLaunchCarryRuntime.Tick();
            DeviceSoundRuntime.Tick();
            RanchKeepAwakeRuntime.Tick(Time.unscaledTime);
        }
    }
}
