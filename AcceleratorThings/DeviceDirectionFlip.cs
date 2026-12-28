using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Shared reversible straight path component. It rotates the assigned straight-path
    // transforms 180 degrees around the gadget root's local Y axis, mirrors the visible
    // shell so the rings and arrows follow while the side port stays on its side, persists the choice in the vanilla GadgetModel.GadgetBehaviorRotation field, and
    // drains the old exit queue for one physics step before moving the entrance trigger.
    // When attached to a prefab root it discovers the hero's straight path parts at runtime,
    // because prefab-time managed field values do not carry over to Instantiate clones.
    [RegisterTypeInIl2Cpp]
    public class DeviceDirectionFlip : MonoBehaviour
    {
        public DeviceDirectionFlip(IntPtr ptr) : base(ptr) { }

        private const float PivotAngleDegrees = 180f;
        private const float SwitchCooldownSeconds = 0.25f;
        private const float ModelPollSeconds = 0.25f;
        private const float FixedTimeTolerance = 0.0001f;
        private const float ShellTurnSeconds = 0.25f;
        // Local Z of the side port centre in the accelefilter mesh. Mirroring around it keeps
        // the side port and the base in place.
        private const float ShellMirrorCenterZ = -0.0213f;
        private const string ShellName = "accelefilter";

        private Transform pivotRoot;
        private Transform[] straightParts;
        private Vector3[] baseRootPositions;
        private Quaternion[] baseRootRotations;
        private FilterAccelerator filterGate;
        private Transform shell;
        private Vector3 shellBasePosition;
        private Vector3 shellBaseScale;
        private bool shellTurning;
        private float shellTurnElapsed;

        private Gadget gadget;
        private bool hasAppliedDirection;
        private bool reversed;
        private bool switchPending;
        private bool pendingReversed;
        private float pendingFixedTime;
        private float nextPollTime;
        private float nextSwitchTime;
        private bool broken;
        private bool warnedModel;
        private bool warnedApply;

        private void Awake()
        {
            // Clear any values that might have been copied from the prefab instance; discovery
            // below must bind this clone's own transforms and components.
            pivotRoot = null;
            straightParts = null;
            baseRootPositions = null;
            baseRootRotations = null;
            filterGate = null;
            shell = null;
            shellTurning = false;
            gadget = null;
            hasAppliedDirection = false;
            reversed = false;
            switchPending = false;
            broken = false;
        }

        private void Start()
        {
            if (EnsureBound())
            {
                GadgetModel model = ResolveModel();
                if (model != null)
                    SyncFromModel(model);
            }
        }

        public void Bind(
            Transform root,
            Transform[] parts,
            FilterAccelerator captureGate)
        {
            try
            {
                if (root == null || parts == null || parts.Length == 0)
                {
                    broken = true;
                    return;
                }

                List<Transform> validParts = new List<Transform>();
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i] != null)
                        validParts.Add(parts[i]);
                if (validParts.Count == 0)
                {
                    broken = true;
                    return;
                }

                pivotRoot = root;
                straightParts = validParts.ToArray();
                baseRootPositions = new Vector3[straightParts.Length];
                baseRootRotations = new Quaternion[straightParts.Length];
                for (int i = 0; i < straightParts.Length; i++)
                {
                    Transform part = straightParts[i];
                    baseRootPositions[i] = pivotRoot.InverseTransformPoint(part.position);
                    baseRootRotations[i] = Quaternion.Inverse(pivotRoot.rotation) * part.rotation;
                }

                filterGate = captureGate;
                hasAppliedDirection = false;
                broken = false;
            }
            catch (Exception e)
            {
                broken = true;
                WarnOnce(ref warnedApply, "Bind failed: " + SharedUtilities.Describe(e));
            }
        }

        private bool EnsureBound()
        {
            if (broken)
                return false;
            if (pivotRoot != null && straightParts != null && straightParts.Length > 0)
                return true;
            if (transform == null)
            {
                broken = true;
                return false;
            }

            try
            {
                FilterAccelerator filter = transform.GetComponentInChildren<FilterAccelerator>(true);
                if (filter == null)
                    return false;
                Accelerator straight = filter.StraightAccelerator;
                if (straight == null)
                    return false;

                Transform fx = SharedUtilities.FindDeepChild(transform, "FX_Accelerator");

                List<Transform> parts = new List<Transform>();
                parts.Add(filter.transform);
                parts.Add(straight.transform);
                if (fx != null)
                    parts.Add(fx);

                BindShell(filter.transform.parent);
                Bind(transform, parts.ToArray(), filter);
                return !broken && pivotRoot != null && straightParts != null;
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "Hierarchy discovery failed: " + SharedUtilities.Describe(e));
                broken = true;
                return false;
            }
        }

        private void BindShell(Transform model)
        {
            for (int i = 0; model != null && i < model.childCount; i++)
            {
                Transform child = model.GetChild(i);
                if (!child.name.StartsWith(ShellName, StringComparison.Ordinal))
                    continue;
                shell = child;
                shellBasePosition = child.localPosition;
                shellBaseScale = child.localScale;
                return;
            }
            MelonLogger.Warning("[DeviceDirectionFlip] Shell model was not found; its look will not follow the direction.");
        }

        public bool CanShowButton
        {
            get
            {
                try
                {
                    if (!EnsureBound())
                        return false;
                    GadgetModel model = ResolveModel();
                    if (model == null)
                        return false;
                    if (IsGadgetInactive())
                        return false;
                    return DeviceDirectionFlipRules.CanShowPrompt(
                        CoopGuard.InSession,
                        switchPending,
                        true,
                        Time.unscaledTime,
                        nextSwitchTime);
                }
                catch (Exception e)
                {
                    WarnOnce(ref warnedModel, "CanShowButton failed: " + SharedUtilities.Describe(e));
                    return false;
                }
            }
        }

        public bool RequestToggle()
        {
            try
            {
                if (!EnsureBound())
                    return false;
                GadgetModel model = ResolveModel();
                if (model == null)
                    return false;
                if (IsGadgetInactive())
                    return false;
                if (!DeviceDirectionFlipRules.CanBeginSwitch(
                        CoopGuard.InSession,
                        switchPending,
                        true,
                        Time.unscaledTime,
                        nextSwitchTime))
                    return false;

                SyncFromModel(model);
                bool target = DeviceDirectionFlipRules.ComputeTarget(reversed);
                if (!BeginCapture())
                    return false;

                pendingReversed = target;
                pendingFixedTime = Time.fixedTime;
                switchPending = true;
                return true;
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "RequestToggle failed: " + SharedUtilities.Describe(e));
                CancelCapture();
                switchPending = false;
                return false;
            }
        }

        private void Update()
        {
            try
            {
                if (!EnsureBound())
                    return;
                if (shellTurning)
                    AdvanceShellTurn();
                if (switchPending)
                {
                    if (DeviceDirectionFlipRules.ShouldCompleteSwitch(
                            pendingFixedTime,
                            Time.fixedTime,
                            FixedTimeTolerance))
                        CompleteSwitch();
                    return;
                }
                if (Time.unscaledTime < nextPollTime)
                    return;
                nextPollTime = Time.unscaledTime + ModelPollSeconds;
                GadgetModel model = ResolveModel();
                if (model != null)
                    SyncFromModel(model);
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedModel, "Update failed: " + SharedUtilities.Describe(e));
            }
        }

        private void SyncFromModel(GadgetModel model)
        {
            if (model == null)
                return;
            bool savedReversed = DeviceDirectionFlipRules.IsReversed(model.GadgetBehaviorRotation);
            if (!hasAppliedDirection || savedReversed != reversed)
            {
                ApplyReversed(savedReversed);
                reversed = savedReversed;
                hasAppliedDirection = true;
                FinishShellTurn();
            }
        }

        private void CompleteSwitch()
        {
            GadgetModel model = ResolveModel();
            if (model == null)
            {
                switchPending = false;
                nextSwitchTime = Time.unscaledTime + SwitchCooldownSeconds;
                CompleteCapture();
                return;
            }

            bool applied = false;
            try
            {
                model.GadgetBehaviorRotation = DeviceDirectionFlipRules.ToSavedRotation(pendingReversed);
                ApplyReversed(pendingReversed);
                reversed = pendingReversed;
                hasAppliedDirection = true;
                applied = true;
                shellTurnElapsed = 0f;
                shellTurning = true;
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "Applying direction failed: " + SharedUtilities.Describe(e));
            }
            finally
            {
                switchPending = false;
                nextSwitchTime = Time.unscaledTime + SwitchCooldownSeconds;
            }

            bool flushed = CompleteCapture();
            if (DeviceSoundRules.ShouldPlayButtonFeedback(true, applied, flushed))
            {
                Vector3 soundPosition = transform != null ? transform.position : Vector3.zero;
                DeviceSoundRuntime.PlayButtonSound(soundPosition);
            }
        }

        private bool BeginCapture()
        {
            if (filterGate == null)
                return false;
            try
            {
                return filterGate.BeginSwitchCapture();
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "Starting entry capture failed: " + SharedUtilities.Describe(e));
                return false;
            }
        }

        private bool CompleteCapture()
        {
            if (filterGate == null)
                return false;
            try
            {
                filterGate.CompleteSwitchCapture();
                return true;
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "Flushing captured entries failed: " + SharedUtilities.Describe(e));
                return false;
            }
        }

        private void CancelCapture()
        {
            if (filterGate == null)
                return;
            try
            {
                filterGate.CancelSwitchCapture();
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedApply, "Cancelling entry capture failed: " + SharedUtilities.Describe(e));
            }
        }

        private void ApplyReversed(bool value)
        {
            Quaternion pivot = value
                ? Quaternion.Euler(0f, PivotAngleDegrees, 0f)
                : Quaternion.identity;
            for (int i = 0; i < straightParts.Length; i++)
            {
                Transform part = straightParts[i];
                if (part == null)
                    continue;
                Vector3 rootLocalPosition = pivot * baseRootPositions[i];
                Quaternion rootLocalRotation = pivot * baseRootRotations[i];
                part.position = pivotRoot.TransformPoint(rootLocalPosition);
                part.rotation = pivotRoot.rotation * rootLocalRotation;
            }
        }

        private void AdvanceShellTurn()
        {
            shellTurnElapsed += Time.unscaledDeltaTime;
            if (shellTurnElapsed >= ShellTurnSeconds)
                FinishShellTurn();
            else
                ApplyShellFactor(DeviceDirectionFlipRules.ShellFactor(reversed, shellTurnElapsed / ShellTurnSeconds));
        }

        private void FinishShellTurn()
        {
            shellTurning = false;
            ApplyShellFactor(DeviceDirectionFlipRules.ShellFactor(reversed, 1.0));
        }

        private void ApplyShellFactor(double factor)
        {
            if (shell == null)
                return;
            float f = (float)factor;
            shell.localScale = new Vector3(shellBaseScale.x, shellBaseScale.y, shellBaseScale.z * f);
            shell.localPosition = shellBasePosition
                + new Vector3(0f, 0f, ShellMirrorCenterZ * shellBaseScale.z * (1f - f));
        }

        private GadgetModel ResolveModel()
        {
            try
            {
                if (gadget == null)
                    gadget = pivotRoot != null ? pivotRoot.GetComponent<Gadget>() : GetComponent<Gadget>();
                if (gadget == null)
                    return null;
                return gadget.GetModel();
            }
            catch (Exception e)
            {
                WarnOnce(ref warnedModel, "Gadget model lookup failed: " + SharedUtilities.Describe(e));
                return null;
            }
        }

        private bool IsGadgetInactive()
        {
            try
            {
                if (gadget == null)
                    gadget = pivotRoot != null ? pivotRoot.GetComponent<Gadget>() : GetComponent<Gadget>();
                return gadget != null && gadget.IsGadgetInactive();
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OnDisable()
        {
            if (shellTurning)
                FinishShellTurn();
            if (switchPending)
            {
                CancelCapture();
                switchPending = false;
            }
        }

        private void OnDestroy()
        {
            if (switchPending)
            {
                CancelCapture();
                switchPending = false;
            }
            pivotRoot = null;
            straightParts = null;
            baseRootPositions = null;
            baseRootRotations = null;
            filterGate = null;
            shell = null;
            gadget = null;
        }

        private static void WarnOnce(ref bool warned, string message)
        {
            if (warned)
                return;
            warned = true;
            try
            {
                MelonLogger.Warning("[DeviceDirectionFlip] " + message);
            }
            catch (Exception)
            {
            }
        }
    }
}
