using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Marks only real player placements. GadgetItem.PlaceGadgetEvent synchronously creates
    // the model through GameModel.CreateGadgetModel; loading a save uses PushGadget (which
    // calls PushBase afterwards) and never enters this scope, so old saves keep rotation 0
    // (open) and only freshly placed vacuums start closed in single-player.
    [HarmonyPatch]
    internal static class VacuumNewPlacementPatch
    {
        private const string LogTag = "[VacceleratorSwitch]";
        private static int placementDepth;
        private static bool warned;

        [HarmonyPatch(typeof(GadgetItem), nameof(GadgetItem.PlaceGadgetEvent))]
        [HarmonyPrefix]
        private static void PlaceGadgetEventPrefix()
        {
            placementDepth++;
        }

        [HarmonyPatch(typeof(GadgetItem), nameof(GadgetItem.PlaceGadgetEvent))]
        [HarmonyFinalizer]
        private static Exception PlaceGadgetEventFinalizer(Exception __exception)
        {
            if (placementDepth > 0)
                placementDepth--;
            return __exception;
        }

        [HarmonyPatch(typeof(GameModel), nameof(GameModel.CreateGadgetModel))]
        [HarmonyPostfix]
        private static void CreateGadgetModelPostfix(GadgetDefinition definition, GadgetModel __result)
        {
            try
            {
                if (placementDepth <= 0 || definition == null || __result == null)
                    return;
                if (definition.ReferenceId != GadgetReferenceIds.Vaccelerator)
                    return;
                __result.GadgetBehaviorRotation =
                    VacuumSwitchRules.NewPlacementRotation(CoopGuard.InSession);
            }
            catch (Exception e)
            {
                if (warned)
                    return;
                warned = true;
                try
                {
                    MelonLogger.Warning(LogTag + " New placement default failed: " +
                        e.GetType().Name + ": " + e.Message);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    // Runtime switch for a single Vaccelerator. It mirrors the saved state held in the
    // vanilla GadgetModel.GadgetBehaviorRotation (0 = open, 180 = closed) without rotating
    // the gadget itself, and gates the entry trigger, suction, silo activator, funnel
    // visual, rotator and button brightness. Before the model is available it stays in a
    // safe state (no suction, entry trigger disabled, funnel hidden, button dark).
    [RegisterTypeInIl2Cpp]
    public class VacceleratorSwitch : MonoBehaviour
    {
        public VacceleratorSwitch(IntPtr ptr) : base(ptr) { }

        private const string FunnelName = "VacceleratorSuctionFunnel";
        private const string ButtonRootName = "SuctionButton";
        private const string SuctionPanelName = "SuctionButton";
        private const string ButtonLogTag = "VacceleratorButton";

        // Fixed per-fault warning names (no shared flag can mask a different fault).
        private const string FaultResolve = "resolve";
        private const string FaultRequired = "required-component";
        private const string FaultVacuumBind = "vacuum-bind";
        private const string FaultButtonBind = "button-bind";
        private const string FaultMaterials = "button-material";
        private const string FaultVisual = "visual";
        private const string FaultUnsyncedSuction = "unsynced-suction";
        private const string FaultUnsyncedEntry = "unsynced-entry";
        private const string FaultUnsyncedSilo = "unsynced-silo";
        private const string FaultSync = "sync";
        private const string FaultPoll = "poll";
        private const string FaultCanShow = "can-show";
        private const string FaultToggleCheck = "toggle-check";
        private const string FaultToggleRead = "toggle-read";
        private const string FaultToggleApply = "toggle-apply";
        private const string FaultToggleSave = "toggle-save";
        private const string FaultToggleSound = "toggle-sound";
        private const string FaultSuctionGate = "suction-gate";
        private const string FaultPrompt = "prompt";
        private const string FaultModel = "model";

        private sealed class ButtonMaterialEntry
        {
            public Material material;
            public bool hasBaseColor;
            public Color baseColor;
            public bool hasColor;
            public Color color;
            public bool hasEmissiveColor;
            public Color emissiveColor;
        }

        private Gadget gadget;
        private GenericVacuum vacuum;
        private SiloActivator silo;
        private Accelerator accelerator;
        private Collider entryCollider;
        private RotateObject rotator;
        private GameObject funnel;
        private DeviceButtonInteractable button;
        private Transform buttonRoot;
        private ButtonMaterialEntry[] buttonEntries;

        private bool resolved;
        private bool hasApplied;
        private bool closed = true;
        private bool vacuumBound;
        private bool buttonBound;
        private bool materialsPrepared;
        private double nextPollTime;
        private double nextSwitchTime;
        private HashSet<string> warnedFaults;

        // Read by RelayBoostLaunchPatch. Unsynced counts as closed (1x, clear relay record).
        public bool HasSynced
        {
            get { return hasApplied; }
        }

        public bool IsClosedForRules
        {
            get { return closed; }
        }

        internal Accelerator EntryAccelerator
        {
            get { return accelerator; }
        }

        internal SphereCollider EntrySphere
        {
            get { return entryCollider as SphereCollider; }
        }

        internal bool IsEntryTriggerEnabled
        {
            get { return entryCollider != null && entryCollider.enabled; }
        }

        private void OnEnable()
        {
            RelayBoostRuntime.RegisterRelayDevice(this);
        }

        private void OnDisable()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
        }

        private void Awake()
        {
            gadget = null;
            vacuum = null;
            silo = null;
            accelerator = null;
            entryCollider = null;
            rotator = null;
            funnel = null;
            button = null;
            buttonRoot = null;
            buttonEntries = null;
            resolved = false;
            hasApplied = false;
            closed = true;
            vacuumBound = false;
            buttonBound = false;
            materialsPrepared = false;
            nextPollTime = 0.0;
            nextSwitchTime = 0.0;
            warnedFaults = null;
            EnsureResolved();
        }

        private void Start()
        {
            EnsureResolved();
        }

        private bool EnsureResolved()
        {
            if (resolved)
                return true;
            string fault = FaultResolve;
            try
            {
                if (gadget == null)
                    gadget = GetComponent<Gadget>();
                if (vacuum == null)
                    vacuum = GetComponentInChildren<GenericVacuum>(true);
                if (silo == null)
                    silo = GetComponentInChildren<SiloActivator>(true);
                if (accelerator == null)
                    accelerator = GetComponentInChildren<Accelerator>(true);
                if (entryCollider == null && accelerator != null)
                {
                    SphereCollider sphere = accelerator.GetComponent<SphereCollider>();
                    if (sphere != null)
                        entryCollider = sphere;
                    else
                        entryCollider = accelerator.GetComponent<Collider>();
                }
                if (rotator == null)
                    rotator = GetComponentInChildren<RotateObject>(true);
                if (funnel == null)
                {
                    Transform funnelTransform = SharedUtilities.FindDeepChild(transform, FunnelName);
                    if (funnelTransform != null)
                        funnel = funnelTransform.gameObject;
                }
                if (button == null)
                    button = GetComponentInChildren<DeviceButtonInteractable>(true);
                if (buttonRoot == null)
                {
                    if (button != null && button.transform.parent != null)
                        buttonRoot = button.transform.parent;
                    else
                        buttonRoot = SharedUtilities.FindDeepChild(transform, ButtonRootName);
                }

                fault = FaultRequired;
                if (vacuum == null || entryCollider == null || silo == null)
                    throw new InvalidOperationException(
                        "Required component missing: vacuum=" + (vacuum != null) +
                        ", entryCollider=" + (entryCollider != null) +
                        ", silo=" + (silo != null));

                fault = FaultVacuumBind;
                if (!vacuumBound)
                {
                    BindVacuum();
                    vacuumBound = true;
                }

                fault = FaultButtonBind;
                if (!buttonBound && button != null)
                {
                    BindButton();
                    buttonBound = true;
                }

                if (!materialsPrepared)
                {
                    materialsPrepared = true;
                    PrepareButtonMaterials();
                }

                ApplyUnsyncedSafeState();
                resolved = true;
                RelayBoostRuntime.RegisterRelayDevice(this);
                return true;
            }
            catch (Exception e)
            {
                Warn(fault, "Binding failed: " + SharedUtilities.Describe(e));
                ApplyUnsyncedSafeState();
                return false;
            }
        }

        private void BindVacuum()
        {
            if (vacuum == null)
                throw new InvalidOperationException("Vacuum component is missing.");
            vacuum.BindSwitch(this);
        }

        private void BindButton()
        {
            if (button == null)
                return;
            button.Bind(() => CanShowButton, () => RequestToggle(), SuctionPanelName, ButtonLogTag, () => GetPromptText());
        }

        // Tries each safety-critical step even when another one fails; visual steps share one
        // attempt and never affect the necessary steps.
        private void ApplyUnsyncedSafeState()
        {
            hasApplied = false;
            closed = true;
            try
            {
                SetVacuumSuctionOpen(false);
            }
            catch (Exception e)
            {
                Warn(FaultUnsyncedSuction, "Unsynced suction shutdown failed: " + SharedUtilities.Describe(e));
            }
            try
            {
                SetEntryEnabled(false);
            }
            catch (Exception e)
            {
                Warn(FaultUnsyncedEntry, "Unsynced entry shutdown failed: " + SharedUtilities.Describe(e));
            }
            try
            {
                SetSiloEnabled(false);
            }
            catch (Exception e)
            {
                Warn(FaultUnsyncedSilo, "Unsynced silo shutdown failed: " + SharedUtilities.Describe(e));
            }
            ApplyVisuals(true);
        }

        private void Update()
        {
            try
            {
                double now = Time.unscaledTime;
                if (!VacuumSwitchRules.ShouldPollModel(now, nextPollTime))
                    return;
                nextPollTime = now + VacuumSwitchRules.ModelPollSeconds;
                if (!EnsureResolved())
                    return;
                TrySyncFromModel();
            }
            catch (Exception e)
            {
                Warn(FaultPoll, "Update failed: " + SharedUtilities.Describe(e));
            }
        }

        private bool TrySyncFromModel()
        {
            try
            {
                GadgetModel model = ResolveModel();
                if (model == null)
                {
                    if (hasApplied)
                        ApplyUnsyncedSafeState();
                    return false;
                }
                bool modelClosed = VacuumSwitchRules.IsClosed(model.GadgetBehaviorRotation);
                if (VacuumSwitchRules.ShouldApplyModelState(hasApplied, closed, modelClosed))
                    ApplyState(modelClosed);
                closed = modelClosed;
                hasApplied = true;
                return true;
            }
            catch (Exception e)
            {
                Warn(FaultSync, "Model state synchronization failed: " + SharedUtilities.Describe(e));
                ApplyUnsyncedSafeState();
                return false;
            }
        }

        // Applies the runtime switch state. Closing releases held items before re-enabling
        // the vanilla entry trigger; opening disables the entry trigger before turning
        // suction on so one item is never launched by both paths.
        private void ApplyState(bool newClosed)
        {
            if (newClosed)
            {
                SetVacuumSuctionOpen(false);
                SetEntryEnabled(true);
                SetSiloEnabled(false);
                ApplyVisuals(true);
            }
            else
            {
                SetEntryEnabled(false);
                SetVacuumSuctionOpen(true);
                SetSiloEnabled(true);
                ApplyVisuals(false);
            }
        }

        // Funnel, rotator and button brightness share one catch: a visual failure is logged
        // once and never blocks or changes the outcome of the necessary steps.
        private void ApplyVisuals(bool newClosed)
        {
            try
            {
                SetFunnelVisible(!newClosed);
                SetRotatorEnabled(!newClosed);
                ApplyButtonBrightness(newClosed);
            }
            catch (Exception e)
            {
                Warn(FaultVisual, "Visual update failed: " + SharedUtilities.Describe(e));
            }
        }

        private void SetEntryEnabled(bool enabled)
        {
            if (entryCollider == null)
                throw new InvalidOperationException("Entry trigger collider is missing.");
            if (entryCollider.enabled != enabled)
                entryCollider.enabled = enabled;
        }

        private void SetVacuumSuctionOpen(bool open)
        {
            if (vacuum == null)
                throw new InvalidOperationException("Vacuum component is missing.");
            vacuum.SetSuctionOpen(open);
        }

        private void SetSiloEnabled(bool enabled)
        {
            if (silo == null)
                throw new InvalidOperationException("SiloActivator is missing.");
            if (silo.enabled != enabled)
                silo.enabled = enabled;
        }

        private void SetFunnelVisible(bool visible)
        {
            if (funnel != null && funnel.activeSelf != visible)
                funnel.SetActive(visible);
        }

        private void SetRotatorEnabled(bool enabled)
        {
            if (rotator != null && rotator.enabled != enabled)
                rotator.enabled = enabled;
        }

        private void PrepareButtonMaterials()
        {
            if (buttonEntries != null || buttonRoot == null)
                return;
            List<ButtonMaterialEntry> entries = null;
            try
            {
                MeshRenderer[] renderers = buttonRoot.GetComponentsInChildren<MeshRenderer>(true);
                if (renderers == null || renderers.Length == 0)
                    return;
                entries = new List<ButtonMaterialEntry>();
                for (int r = 0; r < renderers.Length; r++)
                {
                    MeshRenderer renderer = renderers[r];
                    if (renderer == null)
                        continue;
                    // Renderer.materials returns per-renderer copies; track every copy before
                    // assigning or reading properties so OnDestroy can release it after a
                    // partial failure, and store them back to keep this device's own state.
                    Material[] mats = renderer.materials;
                    if (mats == null || mats.Length == 0)
                        continue;
                    int first = entries.Count;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        Material mat = mats[i];
                        if (mat == null)
                            continue;
                        ButtonMaterialEntry entry = new ButtonMaterialEntry();
                        entry.material = mat;
                        entries.Add(entry);
                    }
                    renderer.materials = mats;
                    int last = entries.Count;
                    for (int e = first; e < last; e++)
                    {
                        ButtonMaterialEntry entry = entries[e];
                        Material mat = entry.material;
                        entry.hasBaseColor = mat.HasProperty(MaterialIds.BaseColor);
                        if (entry.hasBaseColor)
                            entry.baseColor = mat.GetColor(MaterialIds.BaseColor);
                        entry.hasColor = mat.HasProperty(MaterialIds.Color);
                        if (entry.hasColor)
                            entry.color = mat.GetColor(MaterialIds.Color);
                        entry.hasEmissiveColor = mat.HasProperty(MaterialIds.EmissiveColor);
                        if (entry.hasEmissiveColor)
                            entry.emissiveColor = mat.GetColor(MaterialIds.EmissiveColor);
                    }
                }
                buttonEntries = entries.ToArray();
            }
            catch (Exception e)
            {
                // Keep ownership of any material copies already created so OnDestroy releases them.
                if (entries != null && entries.Count > 0)
                    buttonEntries = entries.ToArray();
                Warn(FaultMaterials, "Button material setup failed: " + SharedUtilities.Describe(e));
            }
        }

        private void ApplyButtonBrightness(bool newClosed)
        {
            if (buttonEntries == null)
                return;
            float brightness = VacuumSwitchRules.GetButtonBrightness(newClosed);
            for (int i = 0; i < buttonEntries.Length; i++)
            {
                ButtonMaterialEntry entry = buttonEntries[i];
                Material mat = entry != null ? entry.material : null;
                if (mat == null)
                    continue;
                if (entry.hasBaseColor)
                    mat.SetColor(MaterialIds.BaseColor, ScaleRgb(entry.baseColor, brightness));
                if (entry.hasColor)
                    mat.SetColor(MaterialIds.Color, ScaleRgb(entry.color, brightness));
                if (entry.hasEmissiveColor)
                    mat.SetColor(MaterialIds.EmissiveColor, ScaleRgb(entry.emissiveColor, brightness));
            }
        }

        private static Color ScaleRgb(Color color, float brightness)
        {
            return new Color(color.r * brightness, color.g * brightness, color.b * brightness, color.a);
        }

        public bool CanShowButton
        {
            get
            {
                try
                {
                    if (!resolved)
                        return false;
                    GadgetModel model = ResolveModel();
                    return VacuumSwitchRules.CanShowPrompt(model != null, IsGadgetInactive());
                }
                catch (Exception e)
                {
                    Warn(FaultCanShow, "CanShowButton failed: " + SharedUtilities.Describe(e));
                    return false;
                }
            }
        }

        // Order: check -> apply target state -> write model -> update closed/hasApplied -> play
        // success sound. Any failure enters the unsynced safe state, returns false and leaves
        // recovery to the 0.25s model poll; there is no manual rollback.
        public bool RequestToggle()
        {
            bool accepted = false;
            string fault = FaultToggleCheck;
            try
            {
                if (!resolved)
                    return false;
                GadgetModel model = ResolveModel();
                if (model == null)
                    return AbortToggle();
                if (!VacuumSwitchRules.CanBeginSwitch(
                        CoopGuard.InSession,
                        true,
                        IsGadgetInactive(),
                        Time.unscaledTime,
                        nextSwitchTime))
                    return false;

                accepted = true;
                fault = FaultToggleRead;
                bool currentClosed = VacuumSwitchRules.IsClosed(model.GadgetBehaviorRotation);
                bool targetClosed = VacuumSwitchRules.ComputeTargetClosed(currentClosed);
                fault = FaultToggleApply;
                ApplyState(targetClosed);
                fault = FaultToggleSave;
                model.GadgetBehaviorRotation = VacuumSwitchRules.ToSavedRotation(targetClosed);
                closed = targetClosed;
                hasApplied = true;
                fault = FaultToggleSound;
                if (DeviceSoundRules.ShouldPlayButtonFeedback(true, hasApplied, true))
                {
                    Vector3 soundPosition = transform != null ? transform.position : Vector3.zero;
                    DeviceSoundRuntime.PlayButtonSound(soundPosition);
                }
                return true;
            }
            catch (Exception e)
            {
                Warn(fault, "RequestToggle failed: " + SharedUtilities.Describe(e));
                return AbortToggle();
            }
            finally
            {
                if (accepted)
                    nextSwitchTime = VacuumSwitchRules.NextAllowedTime(Time.unscaledTime);
            }
        }

        private bool AbortToggle()
        {
            ApplyUnsyncedSafeState();
            nextPollTime = Time.unscaledTime + VacuumSwitchRules.ModelPollSeconds;
            return false;
        }

        public bool CanSuctionRun
        {
            get
            {
                try
                {
                    return VacuumSwitchRules.CanSuck(hasApplied, closed, IsGadgetInactive());
                }
                catch (Exception e)
                {
                    Warn(FaultSuctionGate, "Suction gate query failed: " + SharedUtilities.Describe(e));
                    return false;
                }
            }
        }

        private string GetPromptText()
        {
            bool effectiveClosed = closed;
            try
            {
                GadgetModel model = ResolveModel();
                if (model != null)
                    effectiveClosed = VacuumSwitchRules.IsClosed(model.GadgetBehaviorRotation);
            }
            catch (Exception e)
            {
                Warn(FaultPrompt, "Prompt state lookup failed: " + SharedUtilities.Describe(e));
            }
            return ModLocalization.GetSuctionPromptText(effectiveClosed);
        }

        private GadgetModel ResolveModel()
        {
            Exception error;
            GadgetModel model = SharedUtilities.ResolveGadgetModel(this, ref gadget, out error);
            if (error != null)
                Warn(FaultModel, "Gadget model lookup failed: " + SharedUtilities.Describe(error));
            return model;
        }

        private bool IsGadgetInactive()
        {
            return SharedUtilities.IsGadgetInactive(this, ref gadget);
        }

        private void OnDestroy()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
            if (buttonEntries != null)
            {
                for (int i = 0; i < buttonEntries.Length; i++)
                {
                    ButtonMaterialEntry entry = buttonEntries[i];
                    Material mat = entry != null ? entry.material : null;
                    if (mat != null)
                        UnityEngine.Object.Destroy(mat);
                }
                buttonEntries = null;
            }
            gadget = null;
            vacuum = null;
            silo = null;
            accelerator = null;
            entryCollider = null;
            rotator = null;
            funnel = null;
            button = null;
            buttonRoot = null;
        }

        private void Warn(string fault, string detail)
        {
            SharedUtilities.WarnOnceFault(ref warnedFaults, "[VacceleratorSwitch]", fault, detail);
        }
    }
}
