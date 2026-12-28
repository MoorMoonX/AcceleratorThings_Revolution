using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.Script.Util;
using MelonLoader;
using System.Text.Json;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;

namespace AcceleratorThings
{
    internal static class ModLocalization
    {
        // 1.3.0 replaces the locale-specific StringTable after LookupDirector.Awake, so entries added
        // there only survive in SharedTableData and resolve to "!! Pedia.<key> !!". Re-apply the
        // localized entries to the live Pedia table once it is loaded; the periodic check reapplies
        // them after locale changes. The English entries below are the fallback when a locale or key
        // is missing from Lang/*.json.
        public static readonly (string Key, string Value)[] LocalizationEntries = new[]
        {
            ("m.gadget.name.vaccelerator", "Vaccelerator"),
            ("m.gadget.desc.vaccelerator", "A ring that not only applies a speed boost to any object that moves through it, but also projects a vacuum stream for twice as much bending of reality."),
            ("m.gadget.name.triaccelerator", "Triaccelerator"),
            ("m.gadget.desc.triaccelerator", "Three rings that work together to boost objects evenly between two separate directions. Some say that they've seen the rings bickering, but diligent work has been done to combat any sentience."),
            ("m.gadget.name.upccelerator", "Upccelerator"),
            ("m.gadget.desc.upccelerator", "An accelerator that will raise the spirits and position of any object that passes through it. Uplifting. Press the side button to tilt the ring between 15°, 30°, 45° and 60°."),
            ("m.gadget.name.accelefilter", "Accelefilter"),
            ("m.gadget.desc.accelefilter", "A carefully-calibrated ring that will boost desired items separately from everything else. Useful if you want to make a complex storage system, or if you're just really into carrots."),
            ("m.gadget.name.bigccelerator", "Bigccelerator"),
            ("m.gadget.desc.bigccelerator", "Place them end to end and the speed doubles with every ring — for you too. Where is the limit? Our testers have not landed yet, so we could not possibly say. Before you use one, make sure there is no fence, neighbour, or cliff ahead, and say goodbye to your dinner for now. Flying off the map is perfectly normal.")
        };

        private static readonly string[] LocalizationLanguages = { "en", "zh", "fr", "de", "ja", "ko", "pt", "ru", "es" };
        private static Dictionary<string, Dictionary<string, string>> localizationTables;
        private static bool localizationResourcesLoaded;

        private static void LoadLocalizationResources()
        {
            if (localizationResourcesLoaded)
                return;
            localizationResourcesLoaded = true;
            localizationTables = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            foreach (var code in LocalizationLanguages)
            {
                try
                {
                    using var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.Lang.{code}.json");
                    if (stream == null)
                        continue;
                    using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
                    var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                    if (entries != null)
                        localizationTables[code] = entries;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning($"Failed to load localization resource '{code}': {e.Message}");
                }
            }
        }

        private static string ResolveLanguageCode(string localeCode)
        {
            if (string.IsNullOrWhiteSpace(localeCode))
                return "en";
            string code = localeCode.Trim().ToLowerInvariant();
            if (Array.IndexOf(LocalizationLanguages, code) >= 0)
                return code;
            int separator = code.IndexOfAny(new[] { '-', '_' });
            if (separator > 0)
            {
                string language = code.Substring(0, separator);
                if (Array.IndexOf(LocalizationLanguages, language) >= 0)
                    return language;
            }
            return "en";
        }

        private static bool RefreshLocalizedString(LocalizedString localizedString)
        {
            if (localizedString == null)
                return false;
            try
            {
                // No subscribers means there is nothing to notify, so no refresh is needed.
                if (!localizedString.HasChangeHandler)
                    return true;
                return localizedString.RefreshString();
            }
            catch
            {
                return false;
            }
        }

        private static bool RefreshDefinitionLocalization(GadgetDefinition definition)
        {
            if (definition == null)
                return false;
            LocalizedString localizedName = null;
            try
            {
                localizedName = definition.localizedName;
            }
            catch
            {
                // A failed lookup counts as a failure, but the description is still tried below.
            }
            bool nameRefreshed = RefreshLocalizedString(localizedName);
            LocalizedString localizedDescription = null;
            try
            {
                localizedDescription = definition._localizedDescription;
            }
            catch
            {
                // A failed lookup counts as a failure; the combined result keeps the retry pending.
            }
            bool descriptionRefreshed = RefreshLocalizedString(localizedDescription);
            return nameRefreshed && descriptionRefreshed;
        }

        private static bool RefreshLocalizationStrings()
        {
            bool allRefreshed = true;
            foreach (EntryPoint.DeviceSpec device in EntryPoint.ModDevices)
                allRefreshed &= RefreshDefinitionLocalization(device.Definition);
            return allRefreshed;
        }

        // Keep retrying until every gadget definition refreshes successfully. Strings without change
        // handlers count as complete without calling RefreshString(); null objects, exceptions, or a
        // false result leave the pending flag set even when the table text itself no longer changes.
        private static bool localizationRefreshPending;

        internal static void EnsureLocalizationEntries()
        {
            try
            {
                var table = LocalizationUtil.GetTable("Pedia");
                if (table == null)
                    return;
                LoadLocalizationResources();
                string language = ResolveLanguageCode(table.LocaleIdentifier.Code);
                localizationTables.TryGetValue(language, out var localized);
                foreach (var entry in LocalizationEntries)
                {
                    string value = entry.Value;
                    if (localized != null && localized.TryGetValue(entry.Key, out var translated) && !string.IsNullOrEmpty(translated))
                        value = translated;
                    var existing = table.GetEntry(entry.Key);
                    if (existing == null)
                    {
                        table.AddEntry(entry.Key, value);
                        localizationRefreshPending = true;
                    }
                    else if (existing.Value != value)
                    {
                        existing.Value = value;
                        localizationRefreshPending = true;
                    }
                }
                if (localizationRefreshPending && RefreshLocalizationStrings())
                    localizationRefreshPending = false;
            }
            catch
            {
                // localization tables may not be ready yet; retried from OnUpdate
            }
        }

        internal static bool IsModGadgetName(string name)
        {
            LoadLocalizationResources();
            foreach (var entry in LocalizationEntries)
                if (entry.Key.StartsWith("m.gadget.name.", StringComparison.Ordinal) && entry.Value == name)
                    return true;
            if (localizationTables == null)
                return false;
            foreach (var table in localizationTables.Values)
                foreach (var entry in LocalizationEntries)
                    if (entry.Key.StartsWith("m.gadget.name.", StringComparison.Ordinal) &&
                        table.TryGetValue(entry.Key, out var value) && value == name)
                        return true;
            return false;
        }

        internal static string ResolveCurrentLanguageCode()
        {
            try
            {
                var table = LocalizationUtil.GetTable("Pedia");
                if (table != null)
                    return ResolveLanguageCode(table.LocaleIdentifier.Code);
            }
            catch
            {
            }
            return "en";
        }

        internal static string GetReverseDirectionText()
        {
            string language = ResolveCurrentLanguageCode();
            return language == "zh" ? "反转出入口" : "Reverse Direction";
        }

        internal static string GetSuctionPromptText(bool currentlyClosed)
        {
            return VacuumSwitchRules.GetSuctionPromptText(ResolveCurrentLanguageCode(), currentlyClosed);
        }

        internal static string GetUpccAnglePromptText(double angle)
        {
            return UpccAngleRules.GetPromptText(ResolveCurrentLanguageCode(), angle);
        }

        private static float nextLocalizationCheck = 0f;

        internal static void Update()
        {
            if (Time.unscaledTime < nextLocalizationCheck)
                return;
            nextLocalizationCheck = Time.unscaledTime + 1f;
            EnsureLocalizationEntries();
        }
    }
}
