using System;
using System.Collections.Generic;
using System.Globalization;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.World;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Runtime angle switch for a single Upccelerator. The persisted angle lives in the vanilla
    // GadgetModel.GadgetBehaviorRotation field: 0 and invalid values mean 30 degrees, while
    // 15/45/60 are stored as written. The ring visuals, collision and FX tilt and lift
    // together; the launch trigger rotates with the ring but keeps its centre at the level-shot
    // height, and the base and post stay fixed. Geometry is resolved before the prompt appears,
    // and any failure keeps or restores the original 30 degree setup.
    [RegisterTypeInIl2Cpp]
    public class UpccAngleSwitch : MonoBehaviour
    {
        public UpccAngleSwitch(IntPtr ptr) : base(ptr) { }

        private const string LogTag = "[UpccAngleSwitch]";
        private const string ModelName = "model_accelerator";
        private const string TriggerName = "AcceleratorTrigger";
        internal const string GroundTriggerName = "upccelGroundTrigger";
        private const string FxName = "FX_Accelerator";
        private const string CustomModelPrefix = "upccelerator";
        private const string PanelName = "AngleButton";
        private const string ButtonLogTag = "UpccAngleButton";

        // Fixed per-fault warning names (no shared flag can mask a different fault).
        private const string FaultResolve = "resolve";
        private const string FaultRequired = "required-component";
        private const string FaultGeometry = "geometry";
        private const string FaultButtonBind = "button-bind";
        private const string FaultSync = "sync";
        private const string FaultPoll = "poll";
        private const string FaultCanShow = "can-show";
        private const string FaultToggleCheck = "toggle-check";
        private const string FaultToggleRead = "toggle-read";
        private const string FaultToggleApply = "toggle-apply";
        private const string FaultToggleSave = "toggle-save";
        private const string FaultToggleSound = "toggle-sound";
        private const string FaultModel = "model";
        private const string FaultRevert = "revert";
        private const string FaultVisualMesh = "visual-mesh";
        private const string FaultReeval = "reeval";

        private Gadget gadget;
        private Accelerator accelerator;
        private DeviceButtonInteractable button;
        private Transform modelTransform;
        private Transform trigger;
        private SphereCollider triggerSphere;
        private Transform groundTrigger;
        private BoxCollider groundTriggerBox;
        private UpccGroundTriggerRelay groundTriggerRelay;
        private Transform fx;
        private MeshCollider modelCollider;
        private MeshFilter bodyFilter;
        private MeshFilter stripeFilter;

        private Mesh baselineBodyMesh;
        private Mesh baselineStripeMesh;
        private Mesh baselineColliderMesh;
        private Vector3 baselineFxPosition;
        private Quaternion baselineFxRotation;

        private bool resolved;
        private bool geometryReady;
        private bool baselineCaptured;
        private bool buttonBound;
        private bool hasApplied;
        private double appliedAngle = UpccAngleRules.DefaultAngle;
        private double nextPollTime;
        private double nextSwitchTime;
        private HashSet<string> warnedFaults;

        // Appearance transition state (unscaled time). visualAngle is the currently displayed
        // angle of the ring/FX, which may be between the selectable angles while animating.
        private bool visualAnimating;
        private double visualFromAngle;
        private double visualToAngle;
        private double visualAngle;
        private double visualMeshCell;
        private double visualStartTime;

        private void Awake()
        {
            gadget = null;
            accelerator = null;
            button = null;
            modelTransform = null;
            trigger = null;
            triggerSphere = null;
            groundTrigger = null;
            groundTriggerBox = null;
            groundTriggerRelay = null;
            fx = null;
            modelCollider = null;
            bodyFilter = null;
            stripeFilter = null;
            baselineBodyMesh = null;
            baselineStripeMesh = null;
            baselineColliderMesh = null;
            baselineFxPosition = Vector3.zero;
            baselineFxRotation = Quaternion.identity;
            resolved = false;
            geometryReady = false;
            baselineCaptured = false;
            buttonBound = false;
            hasApplied = false;
            appliedAngle = UpccAngleRules.DefaultAngle;
            nextPollTime = 0.0;
            nextSwitchTime = 0.0;
            warnedFaults = null;
            visualAnimating = false;
            visualFromAngle = UpccAngleRules.DefaultAngle;
            visualToAngle = UpccAngleRules.DefaultAngle;
            visualAngle = UpccAngleRules.DefaultAngle;
            visualMeshCell = UpccAngleRules.DefaultAngle;
            visualStartTime = 0.0;
            EnsureResolved();
            TryBindButton();
        }

        private void Start()
        {
            TryBindButton();
            // Apply the saved angle before the first physics step that can launch an object.
            if (EnsureResolved())
                TrySyncFromModel();
        }

        private void OnEnable()
        {
            // Paired with OnDisable/OnDestroy; the prefab template is rejected by the registry.
            RelayBoostRuntime.RegisterRelayDevice(this);
            // The model may have changed while this object was disabled.
            nextPollTime = 0.0;
            if (resolved)
                TrySyncFromModel();
        }

        private void OnDisable()
        {
            StopVisualAnimationAtTarget();
            RelayBoostRuntime.UnregisterRelayDevice(this);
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
                if (modelTransform == null && transform != null)
                {
                    modelTransform = transform.FindChild(ModelName);
                    if (modelTransform == null && transform.childCount > 0)
                        modelTransform = transform.GetChild(0);
                }
                if (trigger == null)
                {
                    if (modelTransform != null)
                        trigger = SharedUtilities.FindDeepChild(modelTransform, TriggerName);
                    if (trigger == null)
                    {
                        Accelerator accelerator = GetComponentInChildren<Accelerator>(true);
                        if (accelerator != null)
                            trigger = accelerator.transform;
                    }
                }
                if (accelerator == null)
                {
                    if (trigger != null)
                        accelerator = trigger.GetComponent<Accelerator>();
                    if (accelerator == null)
                        accelerator = GetComponentInChildren<Accelerator>(true);
                }
                if (triggerSphere == null && trigger != null)
                {
                    triggerSphere = trigger.GetComponent<SphereCollider>();
                    if (triggerSphere == null && accelerator != null)
                        triggerSphere = accelerator.GetComponent<SphereCollider>();
                }
                if (groundTrigger == null && modelTransform != null)
                    groundTrigger = SharedUtilities.FindDeepChild(modelTransform, GroundTriggerName);
                if (groundTriggerBox == null && groundTrigger != null)
                    groundTriggerBox = groundTrigger.GetComponent<BoxCollider>();
                if (groundTriggerRelay == null && groundTrigger != null)
                    groundTriggerRelay = groundTrigger.GetComponent<UpccGroundTriggerRelay>();
                if (fx == null && transform != null)
                {
                    fx = transform.FindChild(FxName);
                    if (fx == null && transform.childCount > 1)
                        fx = transform.GetChild(1);
                }
                if (modelCollider == null && modelTransform != null)
                    modelCollider = modelTransform.GetComponent<MeshCollider>();

                int bodyVertexCount;
                int stripeVertexCount;
                fault = FaultGeometry;
                if (!UpccAngleArt.TryGetSourceCounts(out bodyVertexCount, out stripeVertexCount))
                    throw new InvalidOperationException("Embedded angle geometry is unavailable");

                if (modelTransform != null && (bodyFilter == null || stripeFilter == null))
                {
                    Transform customRoot = FindCustomModelRoot(modelTransform);
                    if (customRoot != null)
                    {
                        MeshFilter[] filters = customRoot.GetComponentsInChildren<MeshFilter>(true);
                        for (int i = 0; filters != null && i < filters.Length; i++)
                        {
                            MeshFilter filter = filters[i];
                            if (filter == null)
                                continue;
                            Mesh mesh = filter.sharedMesh;
                            if (mesh == null)
                                continue;
                            int count = mesh.vertexCount;
                            if (bodyFilter == null && count == bodyVertexCount)
                            {
                                bodyFilter = filter;
                                continue;
                            }
                            if (stripeFilter == null && filter != bodyFilter && count == stripeVertexCount)
                                stripeFilter = filter;
                        }
                    }
                }

                fault = FaultRequired;
                if (gadget == null || modelTransform == null || trigger == null || triggerSphere == null ||
                    groundTrigger == null || groundTriggerBox == null || groundTriggerRelay == null ||
                    fx == null || modelCollider == null || bodyFilter == null || stripeFilter == null)
                {
                    throw new InvalidOperationException(
                        "Required geometry missing: gadget=" + (gadget != null) +
                        ", model=" + (modelTransform != null) +
                        ", trigger=" + (trigger != null) +
                        ", triggerSphere=" + (triggerSphere != null) +
                        ", groundTrigger=" + (groundTrigger != null) +
                        ", groundBox=" + (groundTriggerBox != null) +
                        ", groundRelay=" + (groundTriggerRelay != null) +
                        ", fx=" + (fx != null) +
                        ", collider=" + (modelCollider != null) +
                        ", body=" + (bodyFilter != null) +
                        ", stripes=" + (stripeFilter != null));
                }

                fault = FaultGeometry;
                if (!baselineCaptured)
                {
                    baselineBodyMesh = bodyFilter.sharedMesh;
                    baselineStripeMesh = stripeFilter.sharedMesh;
                    baselineColliderMesh = modelCollider.sharedMesh;
                    if (baselineBodyMesh == null || baselineStripeMesh == null || baselineColliderMesh == null)
                        throw new InvalidOperationException("Baseline geometry mesh is missing");
                    baselineFxPosition = fx.localPosition;
                    baselineFxRotation = fx.localRotation;
                    baselineCaptured = true;
                }

                geometryReady = true;
                resolved = true;
                return true;
            }
            catch (Exception e)
            {
                geometryReady = false;
                resolved = false;
                Warn(fault, "Binding failed: " + SharedUtilities.Describe(e));
                return false;
            }
        }

        private void TryBindButton()
        {
            if (buttonBound)
                return;
            try
            {
                if (button == null)
                    button = GetComponentInChildren<DeviceButtonInteractable>(true);
                if (button == null)
                    return;
                button.Bind(
                    () => CanShowButton,
                    () => RequestToggle(),
                    PanelName,
                    ButtonLogTag,
                    () => GetPromptText());
                buttonBound = true;
            }
            catch (Exception e)
            {
                Warn(FaultButtonBind, "Button binding failed: " + SharedUtilities.Describe(e));
            }
        }

        private void Update()
        {
            try
            {
                if (!buttonBound)
                    TryBindButton();
                double now = Time.unscaledTime;
                // The appearance transition advances before the poll throttle; without a running
                // transition this is only one flag check per frame.
                if (visualAnimating)
                    AdvanceVisualAnimation(now);
                if (!UpccAngleRules.ShouldPollModel(now, nextPollTime))
                    return;
                nextPollTime = now + UpccAngleRules.ModelPollSeconds;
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
                        RevertToBaseline();
                    // Check again next frame so a late model does not leave the default angle active.
                    nextPollTime = 0.0;
                    return false;
                }
                double modelAngle = UpccAngleRules.DecodeSavedAngle(model.GadgetBehaviorRotation);
                if (UpccAngleRules.ShouldApplyModelState(hasApplied, appliedAngle, modelAngle))
                {
                    if (!ApplyChecked(modelAngle, FaultSync))
                    {
                        RevertToBaseline();
                        return false;
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                Warn(FaultSync, "Model state synchronization failed: " + SharedUtilities.Describe(e));
                RevertToBaseline();
                return false;
            }
        }

        private bool ApplyChecked(double angle, string fault)
        {
            try
            {
                ApplyAngle(angle);
                appliedAngle = angle;
                hasApplied = true;
                return true;
            }
            catch (Exception e)
            {
                Warn(fault, "Applying angle " + UpccAngleRules.ToDegrees(angle) + " failed: " + SharedUtilities.Describe(e));
                return false;
            }
        }

        // Immediate full apply (no animation): first load, OnEnable sync and external model
        // changes. Any running appearance transition is cancelled.
        private void ApplyAngle(double angle)
        {
            ClearVisualAnimation();
            visualAngle = angle;
            visualMeshCell = angle;
            if (angle == UpccAngleRules.DefaultAngle)
            {
                RestoreBaselineGeometry();
                return;
            }
            if (!UpccAngleRules.IsTiltedAngle(angle))
                throw new InvalidOperationException("Unsupported angle: " + angle);
            if (!geometryReady || !baselineCaptured)
                throw new InvalidOperationException("Geometry is not ready");
            if (trigger == null || triggerSphere == null || fx == null || modelCollider == null ||
                bodyFilter == null || stripeFilter == null)
                throw new InvalidOperationException("Geometry reference is missing");
            UpccAngleArt.AngleMeshes meshes = UpccAngleArt.Get((int)angle);
            if (meshes == null || meshes.Body == null || meshes.Stripes == null || meshes.Collision == null)
                throw new InvalidOperationException("Angle meshes are unavailable for " + UpccAngleRules.ToDegrees(angle) + " degrees");

            bodyFilter.sharedMesh = meshes.Body;
            stripeFilter.sharedMesh = meshes.Stripes;
            modelCollider.sharedMesh = meshes.Collision;
            ApplyTriggerGeometry(angle);
            ApplyFxTransform(angle);
        }

        // Trigger transform = launch point (LaunchPoint); collider centre = fixed-height detection
        // sphere (DetectionCenter). When a real wall lies between them the launch point falls back
        // to the detection centre so an item is never placed through the wall. The 60 degree
        // ground box is enabled only for that angle, in the same switch.
        private void ApplyTriggerGeometry(double angle)
        {
            if (trigger == null || triggerSphere == null)
                throw new InvalidOperationException("Trigger collider is missing");
            Vector3 scale = trigger.lossyScale;
            float triggerScale = (float)Math.Max(Math.Abs((double)scale.x),
                Math.Max(Math.Abs((double)scale.y), Math.Abs((double)scale.z)));
            if (!(triggerScale > 0f) || float.IsNaN(triggerScale) || float.IsInfinity(triggerScale))
                throw new InvalidOperationException("Trigger scale is invalid");
            UpccAngleRules.LaunchPoint(angle, out float lx, out float ly, out float lz);
            UpccAngleRules.DetectionCenter(angle, out float dx, out float dy, out float dz);
            Vector3 launchLocal = new Vector3(lx, ly, lz);
            Vector3 detectLocal = new Vector3(dx, dy, dz);
            Transform space = trigger.parent != null ? trigger.parent : modelTransform;
            bool blocked = TryFindLaunchBlocker(space, detectLocal, launchLocal, out Collider blocker,
                out Vector3 blockerPoint);
            trigger.localRotation = Quaternion.Euler(UpccAngleRules.TriggerLocalEulerX(angle), 0f, 0f);
            triggerSphere.radius = UpccAngleRules.TriggerColliderRadius(triggerScale);
            if (blocked)
            {
                trigger.localPosition = detectLocal;
                triggerSphere.center = Vector3.zero;
                try
                {
                    MelonLogger.Msg(LogTag + " launch point blocked at " +
                        UpccAngleRules.ToDegrees(angle) + " deg by " + blocker.name + " at " +
                        blockerPoint.x.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                        blockerPoint.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                        blockerPoint.z.ToString("0.###", CultureInfo.InvariantCulture) +
                        "; using detection centre");
                }
                catch (Exception)
                {
                }
            }
            else
            {
                trigger.localPosition = launchLocal;
                UpccAngleRules.TriggerColliderLocalCenter(angle, triggerScale,
                    out float cx, out float cy, out float cz);
                triggerSphere.center = new Vector3(cx, cy, cz);
            }
            ApplyGroundTrigger(angle);
            RelayBoostRuntime.RefreshDeviceGeometry(gadget);
        }

        private bool TryFindLaunchBlocker(Transform space, Vector3 fromLocal, Vector3 toLocal,
            out Collider blocker, out Vector3 point)
        {
            blocker = null;
            point = Vector3.zero;
            if (space == null || gadget == null)
                return false;
            Vector3 from = space.TransformPoint(fromLocal);
            Vector3 to = space.TransformPoint(toLocal);
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (!(distance > 1e-4f) || float.IsNaN(distance) || float.IsInfinity(distance))
                return false;
            RaycastHit[] hits;
            try
            {
                hits = Physics.RaycastAll(from, delta / distance, distance, ~0, QueryTriggerInteraction.Ignore);
            }
            catch (Exception)
            {
                return false;
            }
            if (hits == null)
                return false;
            float best = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider hitCollider = hits[i].collider;
                if (hitCollider == null || hitCollider.isTrigger)
                    continue;
                Rigidbody body = hitCollider.attachedRigidbody;
                if (body != null && !body.isKinematic)
                    continue;
                if (hitCollider.GetComponentInParent<Gadget>() == gadget)
                    continue;
                if (hits[i].distance < best)
                {
                    best = hits[i].distance;
                    blocker = hitCollider;
                    point = hits[i].point;
                }
            }
            return blocker != null;
        }

        private void ApplyGroundTrigger(double angle)
        {
            if (groundTrigger == null || groundTriggerBox == null)
                throw new InvalidOperationException("Ground trigger is missing");
            bool enabled = UpccAngleRules.IsGroundZoneAngle(angle);
            if (groundTrigger.gameObject.activeSelf != enabled)
                groundTrigger.gameObject.SetActive(enabled);
            groundTriggerBox.enabled = enabled;
            if (groundTriggerRelay != null)
                groundTriggerRelay.enabled = enabled;
        }

        private void ApplyFxTransform(double angle)
        {
            if (fx == null)
                throw new InvalidOperationException("FX reference is missing");
            if (angle == UpccAngleRules.DefaultAngle && baselineCaptured)
            {
                fx.localPosition = baselineFxPosition;
                fx.localRotation = baselineFxRotation;
                return;
            }
            UpccAngleRules.FxRootLocalPosition(angle, out float x, out float y, out float z);
            fx.localPosition = new Vector3(x, y, z);
            fx.localRotation = Quaternion.Euler(UpccAngleRules.FxRootLocalEulerX(angle), 0f, 0f);
        }

        // Press-time immediate physical state: the collision mesh and the launch trigger switch
        // to the target angle right away; the ring/FX appearance follows the 0.30 s transition.
        private void ApplySwitchTarget(double angle)
        {
            if (!geometryReady || !baselineCaptured)
                throw new InvalidOperationException("Geometry is not ready");
            if (trigger == null || triggerSphere == null || modelCollider == null)
                throw new InvalidOperationException("Geometry reference is missing");
            if (angle == UpccAngleRules.DefaultAngle)
            {
                if (baselineColliderMesh == null)
                    throw new InvalidOperationException("Baseline collision mesh is missing");
                modelCollider.sharedMesh = baselineColliderMesh;
                ApplyTriggerGeometry(UpccAngleRules.DefaultAngle);
                return;
            }
            if (!UpccAngleRules.IsTiltedAngle(angle))
                throw new InvalidOperationException("Unsupported angle: " + angle);
            UpccAngleArt.AngleMeshes meshes = UpccAngleArt.Get((int)angle);
            if (meshes == null || meshes.Body == null || meshes.Stripes == null || meshes.Collision == null)
                throw new InvalidOperationException("Angle meshes are unavailable for " + UpccAngleRules.ToDegrees(angle) + " degrees");
            modelCollider.sharedMesh = meshes.Collision;
            ApplyTriggerGeometry(angle);
        }

        // Formal body/stripes meshes for a selectable angle (30 degrees uses the captured
        // baseline). Other angles have no formal mesh.
        private bool ApplyFormalVisual(double angle)
        {
            if (bodyFilter == null || stripeFilter == null)
                return false;
            Mesh body;
            Mesh stripes;
            if (angle == UpccAngleRules.DefaultAngle)
            {
                body = baselineBodyMesh;
                stripes = baselineStripeMesh;
            }
            else if (UpccAngleRules.IsTiltedAngle(angle))
            {
                UpccAngleArt.AngleMeshes meshes = UpccAngleArt.Get((int)angle);
                if (meshes == null)
                    return false;
                body = meshes.Body;
                stripes = meshes.Stripes;
            }
            else
            {
                return false;
            }
            if (body == null || stripes == null)
                return false;
            if (bodyFilter.sharedMesh != body)
                bodyFilter.sharedMesh = body;
            if (stripeFilter.sharedMesh != stripes)
                stripeFilter.sharedMesh = stripes;
            return true;
        }

        // Shows the visual mesh for one grid cell: selectable angles use the formal meshes and
        // every other snapped angle uses the shared intermediate cache (body and stripes only).
        private bool ApplyVisualCell(double cell)
        {
            if (cell == UpccAngleRules.DefaultAngle || UpccAngleRules.IsTiltedAngle(cell))
            {
                if (!ApplyFormalVisual(cell))
                    return false;
                visualMeshCell = cell;
                return true;
            }
            if (bodyFilter == null || stripeFilter == null)
                return false;
            UpccAngleArt.AngleMeshes meshes = UpccAngleArt.GetIntermediate(cell);
            if (meshes == null || meshes.Body == null || meshes.Stripes == null)
                return false;
            if (bodyFilter.sharedMesh != meshes.Body)
                bodyFilter.sharedMesh = meshes.Body;
            if (stripeFilter.sharedMesh != meshes.Stripes)
                stripeFilter.sharedMesh = meshes.Stripes;
            visualMeshCell = cell;
            return true;
        }

        private void ClearVisualAnimation()
        {
            visualAnimating = false;
            visualFromAngle = UpccAngleRules.DefaultAngle;
            visualToAngle = UpccAngleRules.DefaultAngle;
            visualStartTime = 0.0;
        }

        // Leaves the appearance at the last applied angle and re-applies it on the next poll
        // once the visual parts resolve again.
        private void ResetVisualToAppliedAngle()
        {
            ClearVisualAnimation();
            visualFromAngle = appliedAngle;
            visualToAngle = appliedAngle;
            visualAngle = appliedAngle;
            visualMeshCell = double.NaN;
            hasApplied = false;
        }

        private double CurrentVisualAngle(double now)
        {
            if (!visualAnimating)
                return visualAngle;
            return UpccAngleRules.VisualTransitionAngle(visualFromAngle, visualToAngle, now - visualStartTime);
        }

        private void StartVisualTransition(double fromAngle, double toAngle, double startTime)
        {
            visualFromAngle = fromAngle;
            visualToAngle = toAngle;
            visualStartTime = startTime;
            visualAngle = fromAngle;
            visualAnimating = true;
        }

        // Ends the transition by applying the exact target formal mesh and FX (30 degrees uses
        // the captured baseline). Also used when an intermediate mesh is unavailable: the switch
        // result is already committed and stays unchanged.
        private void CompleteVisualTransition()
        {
            double target = visualToAngle;
            if (!ApplyFormalVisual(target))
                throw new InvalidOperationException("Target visual meshes are unavailable for " + UpccAngleRules.ToDegrees(target) + " degrees");
            ApplyFxTransform(target);
            ClearVisualAnimation();
            visualFromAngle = target;
            visualToAngle = target;
            visualAngle = target;
            visualMeshCell = target;
        }

        // Advances the 0.30 s smoothstep appearance transition. The FX follows the continuous
        // angle every frame; the body/stripes mesh follows the nearest grid cell and is only
        // replaced when that cell changes.
        private void AdvanceVisualAnimation(double now)
        {
            try
            {
                double elapsed = now - visualStartTime;
                if (elapsed >= UpccAngleRules.VisualTransitionSeconds)
                {
                    CompleteVisualTransition();
                    return;
                }
                if (!(elapsed > 0.0))
                    elapsed = 0.0;
                double target = visualToAngle;
                double current = UpccAngleRules.VisualTransitionAngle(visualFromAngle, target, elapsed);
                visualAngle = current;
                ApplyFxTransform(current);
                double step = UpccAngleArt.GetVisualGridStep();
                double cell = UpccAngleRules.SnapToVisualGrid(current, step);
                if (cell == visualMeshCell)
                    return;
                if (ApplyVisualCell(cell))
                    return;
                Warn(FaultVisualMesh, "Intermediate mesh at "
                    + cell.ToString("0.0", CultureInfo.InvariantCulture)
                    + " degrees is unavailable; applying the target directly");
                CompleteVisualTransition();
            }
            catch (Exception e)
            {
                Warn(FaultVisualMesh, "Visual transition failed: " + SharedUtilities.Describe(e));
                try
                {
                    CompleteVisualTransition();
                }
                catch
                {
                    ResetVisualToAppliedAngle();
                }
            }
        }

        // Disable / recall: jump the appearance straight to the target angle and clear the
        // transition.
        private void StopVisualAnimationAtTarget()
        {
            if (!visualAnimating)
                return;
            try
            {
                CompleteVisualTransition();
            }
            catch (Exception e)
            {
                Warn(FaultVisualMesh, "Stopping the visual transition failed: " + SharedUtilities.Describe(e));
                ResetVisualToAppliedAngle();
            }
        }

        private void RestoreBaselineGeometry()
        {
            if (!baselineCaptured)
                throw new InvalidOperationException("Baseline geometry was not captured");
            if (trigger == null || triggerSphere == null || fx == null || modelCollider == null ||
                bodyFilter == null || stripeFilter == null)
                throw new InvalidOperationException("Geometry reference is missing");
            if (bodyFilter.sharedMesh != baselineBodyMesh)
                bodyFilter.sharedMesh = baselineBodyMesh;
            if (stripeFilter.sharedMesh != baselineStripeMesh)
                stripeFilter.sharedMesh = baselineStripeMesh;
            if (modelCollider.sharedMesh != baselineColliderMesh)
                modelCollider.sharedMesh = baselineColliderMesh;
            ApplyTriggerGeometry(UpccAngleRules.DefaultAngle);
            fx.localPosition = baselineFxPosition;
            fx.localRotation = baselineFxRotation;
        }

        // When the baseline cannot be restored the actual angle is unknown, so the prompt is
        // hidden and the next poll looks the parts up again before retrying.
        private void RevertToBaseline()
        {
            hasApplied = false;
            ClearVisualAnimation();
            try
            {
                if (baselineCaptured)
                    RestoreBaselineGeometry();
                appliedAngle = UpccAngleRules.DefaultAngle;
                visualAngle = UpccAngleRules.DefaultAngle;
                visualMeshCell = UpccAngleRules.DefaultAngle;
            }
            catch (Exception e)
            {
                geometryReady = false;
                resolved = false;
                visualMeshCell = double.NaN;
                Warn(FaultRevert, "Returning to the baseline angle failed: " + SharedUtilities.Describe(e));
            }
        }

        private bool AbortToggle()
        {
            RevertToBaseline();
            nextPollTime = Time.unscaledTime + UpccAngleRules.ModelPollSeconds;
            return false;
        }

        public bool CanShowButton
        {
            get
            {
                try
                {
                    if (!resolved || !geometryReady)
                        return false;
                    GadgetModel model = ResolveModel();
                    return UpccAngleRules.CanShowPrompt(model != null, IsGadgetInactive(), geometryReady);
                }
                catch (Exception e)
                {
                    Warn(FaultCanShow, "CanShowButton failed: " + SharedUtilities.Describe(e));
                    return false;
                }
            }
        }

        // Order: check -> apply target geometry -> write model -> update applied state -> play
        // the button sound. Co-op and cooldown reject the request without changing anything.
        public bool RequestToggle()
        {
            bool accepted = false;
            bool saved = false;
            double requestedAt = 0.0;
            string fault = FaultToggleCheck;
            try
            {
                if (!resolved || !geometryReady)
                    return false;
                GadgetModel model = ResolveModel();
                if (model == null)
                    return AbortToggle();
                requestedAt = Time.unscaledTime;
                if (!UpccAngleRules.CanBeginSwitch(
                        CoopGuard.InSession,
                        true,
                        IsGadgetInactive(),
                        geometryReady,
                        requestedAt,
                        nextSwitchTime))
                {
                    return false;
                }

                accepted = true;
                fault = FaultToggleRead;
                double currentAngle = UpccAngleRules.DecodeSavedAngle(model.GadgetBehaviorRotation);
                double targetAngle = UpccAngleRules.NextAngle(currentAngle);
                // Continue from the currently displayed angle when pressed mid-transition.
                double fromAngle = CurrentVisualAngle(requestedAt);
                fault = FaultToggleApply;
                ApplySwitchTarget(targetAngle);
                fault = FaultToggleSave;
                model.GadgetBehaviorRotation = UpccAngleRules.ToSavedRotation(targetAngle);
                saved = true;
                appliedAngle = targetAngle;
                hasApplied = true;
                // The larger detection sphere may now enclose an item that came to rest
                // inside it without a new trigger callback. Re-check once on the switch only;
                // load, sync and enable paths never call this.
                ReevaluateRestingItems();
                StartVisualTransition(fromAngle, targetAngle, requestedAt);
                try
                {
                    if (DeviceSoundRules.ShouldPlayButtonFeedback(true, hasApplied, true))
                    {
                        Vector3 soundPosition = transform != null ? transform.position : Vector3.zero;
                        DeviceSoundRuntime.PlayButtonSound(soundPosition);
                    }
                }
                catch (Exception soundException)
                {
                    Warn(FaultToggleSound, "Button feedback failed: " + SharedUtilities.Describe(soundException));
                }
                return true;
            }
            catch (Exception e)
            {
                Warn(fault, "RequestToggle failed: " + SharedUtilities.Describe(e));
                if (saved)
                    return true;
                return AbortToggle();
            }
            finally
            {
                if (accepted)
                    nextSwitchTime = UpccAngleRules.NextAllowedTime(requestedAt);
            }
        }

        private string GetPromptText()
        {
            // The angle in effect; it stays at the default when a saved angle could not be applied.
            return ModLocalization.GetUpccAnglePromptText(appliedAngle);
        }

        // One-shot re-check after an angle switch: resting items already inside the new
        // opening or 60 degree ground box go through the shared entry judgement in
        // RelayBoostRuntime. The runtime call records the source as "recheck".
        private void ReevaluateRestingItems()
        {
            try
            {
                RelayBoostRuntime.ReevaluateRestingUpccelerator(this);
            }
            catch (Exception e)
            {
                Warn(FaultReeval, "Resting item re-check failed: " + SharedUtilities.Describe(e));
            }
        }

        internal Accelerator Accelerator
        {
            get { return accelerator; }
        }

        internal SphereCollider TriggerSphere
        {
            get { return triggerSphere; }
        }

        internal Gadget Gadget
        {
            get { return gadget; }
        }

        internal Transform ModelTransform
        {
            get { return modelTransform; }
        }

        internal BoxCollider GroundTriggerBox
        {
            get { return groundTriggerBox; }
        }

        internal double AppliedAngle
        {
            get { return appliedAngle; }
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

        private static Transform FindCustomModelRoot(Transform model)
        {
            if (model == null)
                return null;
            for (int i = 0; i < model.childCount; i++)
            {
                Transform child = model.GetChild(i);
                if (child == null)
                    continue;
                string childName = child.name;
                if (!string.IsNullOrEmpty(childName) &&
                    childName.StartsWith(CustomModelPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }
            return null;
        }

        private void OnDestroy()
        {
            RelayBoostRuntime.UnregisterRelayDevice(this);
            gadget = null;
            accelerator = null;
            button = null;
            modelTransform = null;
            trigger = null;
            triggerSphere = null;
            groundTrigger = null;
            groundTriggerBox = null;
            groundTriggerRelay = null;
            fx = null;
            modelCollider = null;
            bodyFilter = null;
            stripeFilter = null;
            baselineBodyMesh = null;
            baselineStripeMesh = null;
            baselineColliderMesh = null;
            resolved = false;
            geometryReady = false;
            baselineCaptured = false;
            buttonBound = false;
            hasApplied = false;
            appliedAngle = UpccAngleRules.DefaultAngle;
            ClearVisualAnimation();
            visualAngle = UpccAngleRules.DefaultAngle;
            visualMeshCell = UpccAngleRules.DefaultAngle;
        }

        private void Warn(string fault, string detail)
        {
            SharedUtilities.WarnOnceFault(ref warnedFaults, LogTag, fault, detail);
        }
    }
}
