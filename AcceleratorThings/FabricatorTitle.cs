using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.UI.Fabricator;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.Localization.Components;

namespace AcceleratorThings
{
    [HarmonyPatch]
    internal static class FabricatorTitle
    {
        // Several translations of the five gadget names are wider than the Fabricator details
        // title's visible area, so the title ran past the right edge of the details panel. Keep
        // the translations and shrink only our titles to fit; other items stay at the base size.
        private const float FabricatorTitleBaseFontSize = 48f;
        private const float FabricatorTitleMaxWidth = 530f;
        private const float FabricatorTitleMinFontSize = 20f;
        private static bool fabricatorTitleWarningLogged;
        private static FabricatorItemDetails fabricatorTitlePending;
        private static string fabricatorTitlePendingValue;
        private static int fabricatorTitlePendingFrames;

        private static TextMeshProUGUI ResolveFabricatorTitleText(FabricatorItemDetails details)
        {
            var nameEvent = details != null ? details._name : null;
            if (nameEvent == null)
                return null;
            var title = nameEvent.GetComponent<TextMeshProUGUI>();
            return title != null ? title : nameEvent.GetComponentInChildren<TextMeshProUGUI>(true);
        }

        private static bool IsFabricatorTitleContext(TextMeshProUGUI title)
        {
            for (var t = title != null ? title.transform : null; t != null; t = t.parent)
            {
                string n = t.name;
                if (string.IsNullOrEmpty(n))
                    continue;
                if (n.IndexOf("Fabricator_Root", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (n.IndexOf("PediaUI", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
            }
            return false;
        }

        private static bool TryFitFabricatorTitle(FabricatorItemDetails details, string value)
        {
            try
            {
                var title = ResolveFabricatorTitleText(details);
                if (title == null || !IsFabricatorTitleContext(title))
                    return true;
                string trimmed = (value ?? "").Trim();
                if (!ModLocalization.IsModGadgetName(trimmed))
                {
                    if (Mathf.Abs(title.fontSize - FabricatorTitleBaseFontSize) > 0.01f)
                        title.fontSize = FabricatorTitleBaseFontSize;
                    return true;
                }
                // The details panel or its TMP text can lag a frame behind the selection;
                // retry from OnUpdate until the visible title shows this string.
                if (!title.gameObject.activeInHierarchy ||
                    !string.Equals((title.text ?? "").Trim(), trimmed, StringComparison.Ordinal))
                    return false;
                if (title.fontSize <= 1f)
                    title.fontSize = FabricatorTitleBaseFontSize;
                float width = title.preferredWidth;
                if (width <= 0f)
                    width = title.GetPreferredValues(trimmed).x;
                if (width <= 0f)
                    return false;
                // preferredWidth scales with fontSize; normalize to the base size so refits settle.
                float preferredAtBase = width * FabricatorTitleBaseFontSize / title.fontSize;
                float targetSize = preferredAtBase > FabricatorTitleMaxWidth
                    ? Mathf.Max(FabricatorTitleMinFontSize,
                        Mathf.Floor(FabricatorTitleBaseFontSize * FabricatorTitleMaxWidth / preferredAtBase))
                    : FabricatorTitleBaseFontSize;
                if (Mathf.Abs(title.fontSize - targetSize) > 0.01f)
                    title.fontSize = targetSize;
                return true;
            }
            catch (Exception e)
            {
                if (!fabricatorTitleWarningLogged)
                {
                    fabricatorTitleWarningLogged = true;
                    MelonLogger.Warning($"Fabricator title fit skipped: {e.GetType().Name}: {e.Message}");
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(LocalizeStringEvent), "UpdateString")]
        [HarmonyPostfix]
        private static void FabricatorTitleUpdateStringPostfix(LocalizeStringEvent __instance, string value)
        {
            if (__instance == null)
                return;
            var details = __instance.GetComponentInParent<FabricatorItemDetails>(true);
            if (details == null || details._name == null || details._name.Pointer != __instance.Pointer)
                return; // not the title event: leave any pending title fit alone
            if (TryFitFabricatorTitle(details, value))
            {
                fabricatorTitlePending = null;
                fabricatorTitlePendingValue = null;
                return;
            }
            fabricatorTitlePending = details;
            fabricatorTitlePendingValue = value;
            fabricatorTitlePendingFrames = 0;
        }

        internal static void Update()
        {
            if (fabricatorTitlePending != null &&
                (++fabricatorTitlePendingFrames > 60 ||
                 TryFitFabricatorTitle(fabricatorTitlePending, fabricatorTitlePendingValue)))
            {
                fabricatorTitlePending = null;
                fabricatorTitlePendingValue = null;
            }
        }
    }
}
