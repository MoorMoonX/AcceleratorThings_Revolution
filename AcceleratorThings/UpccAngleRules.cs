using System;
using System.Globalization;

namespace AcceleratorThings
{
    // Pure rules for the Upccelerator launch-angle adjustment. The persisted state reuses the
    // vanilla GadgetModel.GadgetBehaviorRotation field: 0 (old saves / unspecified) and any
    // invalid value decode to 30 degrees, and 15/30/45/60 are stored as written (tolerance
    // 0.5). 30 degrees is the original fixed geometry, so old saves and the fallback look
    // stay identical to the previous setup.
    internal static class UpccAngleRules
    {
        internal const double DefaultAngle = 30.0;
        internal const double SaveTolerance = 0.5;
        internal const double SwitchCooldownSeconds = 0.25;
        internal const double ModelPollSeconds = 0.25;

        // Ascending order; a button press moves to the next entry and wraps to 15 degrees.
        internal static readonly double[] Angles = { 15.0, 30.0, 45.0, 60.0 };

        // Selectable angles other than the untouched 30 degree baseline.
        internal static bool IsTiltedAngle(double angle)
        {
            return angle == 15.0 || angle == 45.0 || angle == 60.0;
        }

        // Pivot: centre of the neck bottom rim in model space (metres). Every tilting part
        // rotates around this point by delta = 30 - angle about the model X axis, then moves
        // up by the lift of that angle.
        internal const float PivotX = 0f;
        internal const float PivotY = 1.1347f;
        internal const float PivotZ = -0.0314f;

        // Steep rings sink while they tilt back. The lift keeps the tilted collision ring clear
        // of the fixed post/base and joins the neck; 0.36 at 60 degrees was chosen from the
        // launch path so a large item clears the ring edge.
        internal const float Lift45 = 0.10f;
        internal const float Lift60 = 0.36f;

        // Button-triggered appearance transition: ring visuals and FX blend from the currently
        // displayed angle to the target over this time with smoothstep on unscaled time. The
        // trigger, collision mesh, saved value and prompt still switch immediately on press.
        internal const double VisualTransitionSeconds = 0.30;
        // Intermediate visual mesh grid spacing: 1.5 degrees while body + stripes fit within
        // VisualGridFineMaxVertices, 3 degrees otherwise. The four selectable angles always use
        // the formal meshes and the FX follows the continuous angle every frame.
        internal const double VisualGridFineStep = 1.5;
        internal const double VisualGridCoarseStep = 3.0;
        internal const int VisualGridFineMaxVertices = 20000;

        // The main detection sphere keeps the vanilla size (0.5 * trigger scale 1.486 = 0.743 m).
        // It is centred at the level-shot height (model space y=2.137) on the ring axis for
        // every angle, matching the collider offset from the launch point.
        internal const float MainTriggerWorldRadius = 0.743f;
        // The trigger transform is the launch point, moved forward along the ring axis from the
        // ring-follow point just far enough for a Largo (1.0 m) and a carrot in every
        // orientation (0.702 m) to clear the ring rim on the way out (bore clearance 1.0013 m
        // at 1.10 m; 0.9248 m at 1.00 m). The detection sphere stays at TriggerFixedY.
        internal const float LaunchForwardOffset = 1.10f;
        internal const float TriggerFixedY = 2.137f;

        // The inner opening of the ring measured from the collision mesh: axial range along
        // the bore axis relative to the ring-follow point, inner wall radius 0.587 m.
        internal const float OpeningMinAxial = -0.41f;
        internal const float OpeningMaxAxial = 0.41f;
        internal const float OpeningRadius = 0.587f;

        // Front entry zone (shared by every angle): inside the detection sphere
        // (0.743 m + item radius), with at least one path point at |x| <= 0.587,
        // axial <= +0.41 and model-space y >= 1.394. Fast lateral crossings are rejected
        // (horizontal speed > 5 m/s and |vx| / horizontal speed > 0.866).
        internal const float FrontMinY = 1.394f;
        internal const float FrontLateralSpeed = 5f;
        internal const float FrontLateralRatio = 0.866f;

        // Steep 60 degree only: ground zone under the ring and beside the post foot.
        // Model-space box: x +-0.50 (1.00 m wide, narrower than the 1.486 m main sphere),
        // y 0..1.60, z -1.85..+0.55. The BoxCollider built from GroundBoxLocalCenterAndSize
        // uses these same constants. Ground items are accepted only while slow; fast side
        // crossings are rejected but stay candidates until they slow down.
        internal const float GroundBoxHalfWidth = 0.50f;
        internal const float GroundBoxMinY = 0f;
        internal const float GroundBoxMaxY = 1.60f;
        internal const float GroundBoxMinZ = -1.85f;
        internal const float GroundBoxMaxZ = 0.55f;
        internal const float GroundItemMaxSpeed = 5f;

        // A resting item is slow enough for the one-shot re-check after an angle switch.
        internal const float RestingItemMaxSpeed = 0.1f;

        // Baseline (30 degree, ring-following) trigger and FX reference points. The trigger
        // reference is the vanilla trigger centre placed on the 30 degree ring plane; both are
        // a child of the model node (model space). FX is a child of the gadget root, whose
        // 180 degree Y yaw mirrors model space as (x, y, z) -> (-x, y, -z).
        internal const float TriggerBaseX = 0f;
        internal const float TriggerBaseY = 2.239f;
        internal const float TriggerBaseZ = -0.659f;
        internal const float FxBaseModelX = 0f;
        internal const float FxBaseModelY = 2.048f;
        internal const float FxBaseModelZ = -0.659f;

        // Neck blend: the post and base stay fixed and the turn fades in across the neck.
        // The weight depends on the rest position only, so welded vertices always move
        // together and the seam cannot open.
        internal const float NeckStartY = 1.148f;
        internal const float NeckFullY = 1.54f;
        internal const float NeckStartRadius = 0.166f;
        internal const float NeckFadeDistance = 0.36f;
        internal const float NeckCenterZ = 0.0314f;

        // Collision: components inside this envelope are the fixed base and post; every other
        // collision component moves with the ring.
        internal const float ColBaseMaxY = 0.6f;
        internal const float ColPostMaxAbsX = 0.16f;
        internal const float ColPostMinZ = -0.13f;
        internal const float ColPostMaxZ = 0.13f;
        internal const float ColPostMinY = 0.25f;
        internal const float ColPostMaxY = 1.225f;

        internal static double DecodeSavedAngle(double savedRotation)
        {
            if (double.IsNaN(savedRotation) || double.IsInfinity(savedRotation))
                return DefaultAngle;
            for (int i = 0; i < Angles.Length; i++)
            {
                if (Math.Abs(savedRotation - Angles[i]) <= SaveTolerance)
                    return Angles[i];
            }
            return DefaultAngle;
        }

        internal static double NextAngle(double currentAngle)
        {
            for (int i = 0; i < Angles.Length; i++)
            {
                if (Angles[i] == currentAngle)
                    return Angles[(i + 1) % Angles.Length];
            }
            return DefaultAngle;
        }

        internal static double ToSavedRotation(double angle)
        {
            return angle;
        }

        internal static int ToDegrees(double angle)
        {
            return (int)Math.Round(angle);
        }

        // Rotates a model-space point around the neck pivot by delta = 30 - angle.
        internal static void RotatePoint(double angle, float x, float y, float z, out float rx, out float ry, out float rz)
        {
            double delta = DefaultAngle - angle;
            double px = x - PivotX;
            double py = y - PivotY;
            double pz = z - PivotZ;
            RotateAboutX(delta, px, py, pz, out double ox, out double oy, out double oz);
            rx = (float)(ox + PivotX);
            ry = (float)(oy + PivotY);
            rz = (float)(oz + PivotZ);
        }

        // Piecewise linear lift: 0 up to 30 degrees, 0.10 at 45 and 0.36 at 60. Intermediate
        // angles (used by the appearance transition) interpolate linearly between the stops.
        internal static float LiftForAngle(double angle)
        {
            if (double.IsNaN(angle) || angle <= DefaultAngle)
                return 0f;
            if (angle >= 60.0)
                return Lift60;
            if (angle <= 45.0)
                return (float)((angle - DefaultAngle) / (45.0 - DefaultAngle) * Lift45);
            return (float)(Lift45 + (angle - 45.0) / (60.0 - 45.0) * (Lift60 - Lift45));
        }

        // Final model-space position of a point that belongs to the ring: tilt, then lift.
        internal static void PlaceRingPoint(double angle, float x, float y, float z, out float rx, out float ry, out float rz)
        {
            RotatePoint(angle, x, y, z, out rx, out ry, out rz);
            ry += LiftForAngle(angle);
        }

        // SphereCollider.radius that gives MainTriggerWorldRadius under the trigger's scale.
        internal static float TriggerColliderRadius(float triggerScale)
        {
            return MainTriggerWorldRadius / triggerScale;
        }

        // Ring-follow reference point on the tilted/lifted ring axis (model space).
        internal static void OpeningCenter(double angle, out float x, out float y, out float z)
        {
            PlaceRingPoint(angle, TriggerBaseX, TriggerBaseY, TriggerBaseZ, out x, out y, out z);
        }

        // Ring bore axis (0, sin(angle), cos(angle)) in model space.
        internal static void BoreAxis(double angle, out float x, out float y, out float z)
        {
            double radians = angle * (Math.PI / 180.0);
            x = 0f;
            y = (float)Math.Sin(radians);
            z = (float)Math.Cos(radians);
        }

        internal static void RotateDirection(double angle, float x, float y, float z, out float rx, out float ry, out float rz)
        {
            double delta = DefaultAngle - angle;
            RotateAboutX(delta, x, y, z, out double ox, out double oy, out double oz);
            rx = (float)ox;
            ry = (float)oy;
            rz = (float)oz;
        }

        private static void RotateAboutX(double degrees, double x, double y, double z, out double rx, out double ry, out double rz)
        {
            if (degrees == 0.0)
            {
                rx = x;
                ry = y;
                rz = z;
                return;
            }
            double radians = degrees * (Math.PI / 180.0);
            double cos = Math.Cos(radians);
            double sin = Math.Sin(radians);
            rx = x;
            ry = y * cos - z * sin;
            rz = y * sin + z * cos;
        }

        // Trigger transform (launch point): the ring-follow point moved LaunchForwardOffset
        // along the tilted ring axis. Vanilla LaunchObject places the item here and launches
        // along transform.rotation * _accelerationForce.
        internal static void LaunchPoint(double angle, out float x, out float y, out float z)
        {
            OpeningCenter(angle, out float cx, out float cy, out float cz);
            BoreAxis(angle, out float ax, out float ay, out float az);
            x = (float)(cx + LaunchForwardOffset * ax);
            y = (float)(cy + LaunchForwardOffset * ay);
            z = (float)(cz + LaunchForwardOffset * az);
        }

        // Detection sphere centre: the level-shot height on the ring axis (model space y=2.137).
        // This is also the fallback launch point when a real wall lies between the old position
        // and the forward launch point.
        internal static void DetectionCenter(double angle, out float x, out float y, out float z)
        {
            OpeningCenter(angle, out float cx, out float cy, out float cz);
            double radians = angle * (Math.PI / 180.0);
            double sine = Math.Sin(radians);
            double cosine = Math.Cos(radians);
            double t = Math.Abs(sine) > 1e-9 ? (TriggerFixedY - cy) / sine : 0.0;
            x = cx;
            y = TriggerFixedY;
            z = (float)(cz + t * cosine);
        }

        // SphereCollider.center in trigger-local space (trigger rotation Euler(-angle, 0, 0),
        // scale triggerScale) so the detection sphere lands on DetectionCenter while the
        // transform itself is the launch point.
        internal static void TriggerColliderLocalCenter(double angle, float triggerScale,
            out float x, out float y, out float z)
        {
            LaunchPoint(angle, out float lx, out float ly, out float lz);
            DetectionCenter(angle, out float dx, out float dy, out float dz);
            double dxm = dx - lx;
            double dym = dy - ly;
            double dzm = dz - lz;
            // Inverse of the trigger's local rotation Euler(-angle) about X.
            RotateAboutX(angle, 0.0, dym, dzm, out double _, out double localY, out double localZ);
            x = (float)(dxm / triggerScale);
            y = (float)(localY / triggerScale);
            z = (float)(localZ / triggerScale);
        }

        internal static bool IsGroundZoneAngle(double angle)
        {
            return !double.IsNaN(angle) && angle >= 60.0 - 1e-6;
        }

        internal static bool IsInsideGroundBox(double angle, float x, float y, float z)
        {
            if (!IsGroundZoneAngle(angle))
                return false;
            return x >= -GroundBoxHalfWidth && x <= GroundBoxHalfWidth
                && y >= GroundBoxMinY && y <= GroundBoxMaxY
                && z >= GroundBoxMinZ && z <= GroundBoxMaxZ;
        }

        // Model-space centre and size of the 60 degree ground box (for the BoxCollider built
        // under the model node; disabled for every other angle).
        internal static void GroundBoxLocalCenterAndSize(out float cx, out float cy, out float cz,
            out float sx, out float sy, out float sz)
        {
            cx = 0f;
            cy = (GroundBoxMinY + GroundBoxMaxY) * 0.5f;
            cz = (GroundBoxMinZ + GroundBoxMaxZ) * 0.5f;
            sx = GroundBoxHalfWidth * 2f;
            sy = GroundBoxMaxY - GroundBoxMinY;
            sz = GroundBoxMaxZ - GroundBoxMinZ;
        }

        internal enum UpccEntryZone
        {
            None = 0,
            Main = 1,
            Ground = 2,
            Front = 3
        }

        internal enum UpccEntryReject
        {
            None = 0,
            OpeningAxial,
            OpeningLateral,
            GroundTooFast,
            FrontLateralFast
        }

        internal struct UpccEntryEvaluation
        {
            public bool Accept;
            public UpccEntryZone Zone;
            public UpccEntryReject Reject;
            public float LateralOffset;
            public float Axial;
            public bool UsedPrePath;
            public bool VanillaTriggerAssumed;
            public float LocalX;
            public float LocalY;
            public float LocalZ;
            public float PathT;
            public float PreVx;
            public float PreVy;
            public float PreVz;
            public float CurVx;
            public float CurVy;
            public float CurVz;
        }

        internal static string DescribeReject(UpccEntryReject reject)
        {
            switch (reject)
            {
                case UpccEntryReject.OpeningAxial:
                    return "opening-axial";
                case UpccEntryReject.OpeningLateral:
                    return "opening-lateral";
                case UpccEntryReject.GroundTooFast:
                    return "ground-fast";
                case UpccEntryReject.FrontLateralFast:
                    return "front-lateral-fast";
                default:
                    return "none";
            }
        }

        internal static string DescribeZone(UpccEntryZone zone)
        {
            switch (zone)
            {
                case UpccEntryZone.Main:
                    return "inside";
                case UpccEntryZone.Front:
                    return "front";
                case UpccEntryZone.Ground:
                    return "ground";
                default:
                    return "none";
            }
        }

        // Shared Upccelerator entry judgement for the vanilla trigger, catch-up and re-check
        // paths. Main zone: either the actual centre path (prev -> cur) or the pre-impact path
        // (prev + preVelocity * deltaTime) passes through the ring's inner opening cylinder.
        // Front zone (all angles): a path point inside the detection sphere (0.743 m + item
        // radius, or assumed when the vanilla trigger already fired) also satisfies
        // |x| <= 0.587, axial <= +0.41 and model-space y >= 1.394, unless it is a fast lateral
        // crossing (horizontal speed > 5 m/s and |vx| / horizontal > 0.866). 60 degree ground
        // zone: the current centre must be inside the ground box and slower than
        // GroundItemMaxSpeed; fast side crossings are rejected.
        internal static UpccEntryEvaluation EvaluateEntry(double angle,
            float prevX, float prevY, float prevZ,
            float curX, float curY, float curZ,
            float speed,
            float preVx, float preVy, float preVz,
            float curVx, float curVy, float curVz,
            float entityRadius,
            float deltaTime,
            bool vanillaTriggered)
        {
            UpccEntryEvaluation result = new UpccEntryEvaluation();
            result.Zone = UpccEntryZone.None;
            result.Reject = UpccEntryReject.None;
            result.VanillaTriggerAssumed = vanillaTriggered;
            result.PreVx = preVx;
            result.PreVy = preVy;
            result.PreVz = preVz;
            result.CurVx = curVx;
            result.CurVy = curVy;
            result.CurVz = curVz;
            if (double.IsNaN(angle) || double.IsInfinity(angle) ||
                !IsFinite(prevX) || !IsFinite(prevY) || !IsFinite(prevZ) ||
                !IsFinite(curX) || !IsFinite(curY) || !IsFinite(curZ) ||
                !IsFinite(preVx) || !IsFinite(preVy) || !IsFinite(preVz) ||
                !IsFinite(curVx) || !IsFinite(curVy) || !IsFinite(curVz) ||
                !IsFinite(entityRadius) || !IsFinite(deltaTime))
                return result;

            double dt = deltaTime > 0f ? (double)deltaTime : 0.0;
            double preEndX = (double)prevX + (double)preVx * dt;
            double preEndY = (double)prevY + (double)preVy * dt;
            double preEndZ = (double)prevZ + (double)preVz * dt;
            if (double.IsNaN(preEndX) || double.IsInfinity(preEndX) ||
                double.IsNaN(preEndY) || double.IsInfinity(preEndY) ||
                double.IsNaN(preEndZ) || double.IsInfinity(preEndZ))
            {
                preEndX = prevX;
                preEndY = prevY;
                preEndZ = prevZ;
            }

            OpeningCenter(angle, out float fx, out float fy, out float fz);
            BoreAxis(angle, out float ax, out float ay, out float az);

            // Main opening, actual path first, then the pre-impact path.
            bool actualAxialOverlap;
            double actualBestLateral;
            double actualBestAxial;
            double actualCurLateral;
            double actualCurAxial;
            double openT;
            double openLateral;
            double openAxial;
            if (TryOpeningAccept(fx, fy, fz, ax, ay, az,
                    prevX, prevY, prevZ, curX, curY, curZ,
                    out openT, out openLateral, out openAxial,
                    out actualAxialOverlap, out actualBestLateral, out actualBestAxial,
                    out actualCurLateral, out actualCurAxial))
            {
                result.Accept = true;
                result.Zone = UpccEntryZone.Main;
                result.UsedPrePath = false;
                result.LateralOffset = (float)openLateral;
                result.Axial = (float)openAxial;
                result.PathT = (float)Clamp01(openT);
                result.LocalX = (float)(prevX + openT * ((double)curX - prevX));
                result.LocalY = (float)(prevY + openT * ((double)curY - prevY));
                result.LocalZ = (float)(prevZ + openT * ((double)curZ - prevZ));
                return result;
            }
            if (TryOpeningAccept(fx, fy, fz, ax, ay, az,
                    prevX, prevY, prevZ, preEndX, preEndY, preEndZ,
                    out openT, out openLateral, out openAxial,
                    out bool preAxialOverlap, out double preBestLateral, out double preBestAxial,
                    out double preCurLateral, out double preCurAxial))
            {
                result.Accept = true;
                result.Zone = UpccEntryZone.Main;
                result.UsedPrePath = true;
                result.LateralOffset = (float)openLateral;
                result.Axial = (float)openAxial;
                result.PathT = (float)Clamp01(openT);
                result.LocalX = (float)(prevX + openT * (preEndX - prevX));
                result.LocalY = (float)(prevY + openT * (preEndY - prevY));
                result.LocalZ = (float)(prevZ + openT * (preEndZ - prevZ));
                return result;
            }

            // Front zone, actual path first, then the pre-impact path.
            bool fastLateral = IsFastLateral(preVx, preVy, preVz) || IsFastLateral(curVx, curVy, curVz);
            double frontT;
            double frontLateral;
            double frontAxial;
            bool frontActual = TryFrontMatch(fx, fy, fz, ax, ay, az, angle,
                entityRadius, vanillaTriggered,
                prevX, prevY, prevZ, curX, curY, curZ,
                out frontT, out frontLateral, out frontAxial);
            double preFrontT = 0.0;
            double preFrontLateral = 0.0;
            double preFrontAxial = 0.0;
            bool frontPre = false;
            if (!frontActual)
            {
                frontPre = TryFrontMatch(fx, fy, fz, ax, ay, az, angle,
                    entityRadius, vanillaTriggered,
                    prevX, prevY, prevZ, preEndX, preEndY, preEndZ,
                    out preFrontT, out preFrontLateral, out preFrontAxial);
            }
            bool frontFastRejected = false;
            if (frontActual || frontPre)
            {
                bool usedPre = !frontActual;
                double tUse = usedPre ? preFrontT : frontT;
                double endX = usedPre ? preEndX : curX;
                double endY = usedPre ? preEndY : curY;
                double endZ = usedPre ? preEndZ : curZ;
                result.Zone = UpccEntryZone.Front;
                result.UsedPrePath = usedPre;
                result.PathT = (float)Clamp01(tUse);
                result.LocalX = (float)(prevX + tUse * (endX - prevX));
                result.LocalY = (float)(prevY + tUse * (endY - prevY));
                result.LocalZ = (float)(prevZ + tUse * (endZ - prevZ));
                result.LateralOffset = (float)(usedPre ? preFrontLateral : frontLateral);
                result.Axial = (float)(usedPre ? preFrontAxial : frontAxial);
                if (fastLateral)
                {
                    result.Accept = false;
                    result.Reject = UpccEntryReject.FrontLateralFast;
                    frontFastRejected = true;
                }
                else
                {
                    result.Accept = true;
                    result.Reject = UpccEntryReject.None;
                    return result;
                }
            }

            bool insideGround = IsInsideGroundBox(angle, curX, curY, curZ);
            bool speedFinite = IsFinite(speed) && speed >= 0f;
            if (insideGround)
            {
                if (speedFinite && speed <= GroundItemMaxSpeed)
                {
                    result.Accept = true;
                    result.Zone = UpccEntryZone.Ground;
                    result.Reject = UpccEntryReject.None;
                    result.UsedPrePath = false;
                    result.PathT = 1f;
                    result.LocalX = curX;
                    result.LocalY = curY;
                    result.LocalZ = curZ;
                    result.LateralOffset = (float)actualCurLateral;
                    result.Axial = (float)actualCurAxial;
                    return result;
                }
                if (!frontFastRejected)
                {
                    result.Accept = false;
                    result.Zone = UpccEntryZone.Ground;
                    result.Reject = UpccEntryReject.GroundTooFast;
                    result.UsedPrePath = false;
                    result.PathT = 1f;
                    result.LocalX = curX;
                    result.LocalY = curY;
                    result.LocalZ = curZ;
                    result.LateralOffset = (float)actualCurLateral;
                    result.Axial = (float)actualCurAxial;
                    return result;
                }
            }
            if (frontFastRejected)
                return result;

            result.Accept = false;
            result.Zone = UpccEntryZone.None;
            result.Reject = actualAxialOverlap ? UpccEntryReject.OpeningLateral : UpccEntryReject.OpeningAxial;
            result.LocalX = curX;
            result.LocalY = curY;
            result.LocalZ = curZ;
            result.PathT = 1f;
            if (actualAxialOverlap)
            {
                result.LateralOffset = (float)actualBestLateral;
                result.Axial = (float)actualBestAxial;
            }
            else
            {
                result.LateralOffset = (float)actualCurLateral;
                result.Axial = (float)actualCurAxial;
            }
            return result;
        }

        // Legacy wrapper without velocity/radius information: the pre-impact path collapses to
        // the previous position and the detection sphere uses the bare 0.743 m radius.
        internal static UpccEntryEvaluation EvaluateEntry(double angle,
            float prevX, float prevY, float prevZ,
            float curX, float curY, float curZ,
            float speed)
        {
            return EvaluateEntry(angle,
                prevX, prevY, prevZ, curX, curY, curZ, speed,
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0)
                return 0.0;
            if (value > 1.0)
                return 1.0;
            return value;
        }

        private static bool TryOpeningAccept(double fx, double fy, double fz,
            double ax, double ay, double az,
            double x0, double y0, double z0,
            double x1, double y1, double z1,
            out double tAccept, out double lateral, out double axial,
            out bool axialOverlap, out double bestLateral, out double bestAxial,
            out double curLateral, out double curAxial)
        {
            tAccept = 0.0;
            lateral = 0.0;
            axial = 0.0;
            axialOverlap = true;
            bestLateral = 0.0;
            bestAxial = 0.0;
            curLateral = 0.0;
            curAxial = 0.0;

            // Main opening: any t in [0,1] with axial in [-0.41, 0.41] and lateral <= 0.587.
            double ax0 = (x0 - fx) * ax + (y0 - fy) * ay + (z0 - fz) * az;
            double ax1 = (x1 - fx) * ax + (y1 - fy) * ay + (z1 - fz) * az;
            double p0x = x0 - fx - ax0 * ax;
            double p0y = y0 - fy - ax0 * ay;
            double p0z = z0 - fz - ax0 * az;
            double p1x = x1 - fx - ax1 * ax;
            double p1y = y1 - fy - ax1 * ay;
            double p1z = z1 - fz - ax1 * az;
            curAxial = ax1;
            curLateral = Math.Sqrt(p1x * p1x + p1y * p1y + p1z * p1z);
            bestAxial = ax1;
            bestLateral = curLateral;

            double dax = ax1 - ax0;
            double dpx = p1x - p0x;
            double dpy = p1y - p0y;
            double dpz = p1z - p0z;

            double tMin = 0.0;
            double tMax = 1.0;
            axialOverlap = true;
            if (Math.Abs(dax) > 1e-12)
            {
                double ta = (OpeningMinAxial - ax0) / dax;
                double tb = (OpeningMaxAxial - ax0) / dax;
                if (ta > tb)
                {
                    double swap = ta;
                    ta = tb;
                    tb = swap;
                }
                if (ta > tMin) tMin = ta;
                if (tb < tMax) tMax = tb;
                if (tMin > tMax + 1e-9)
                    axialOverlap = false;
            }
            else if (ax0 < OpeningMinAxial - 1e-6 || ax0 > OpeningMaxAxial + 1e-6)
            {
                axialOverlap = false;
            }

            if (!axialOverlap)
                return false;

            if (tMin > tMax) tMin = tMax;
            double lenSq = dpx * dpx + dpy * dpy + dpz * dpz;
            double tc = 0.0;
            if (lenSq > 1e-18)
            {
                tc = -(p0x * dpx + p0y * dpy + p0z * dpz) / lenSq;
                if (tc < tMin) tc = tMin;
                else if (tc > tMax) tc = tMax;
            }
            else
            {
                tc = tMin;
            }
            double qx = p0x + tc * dpx;
            double qy = p0y + tc * dpy;
            double qz = p0z + tc * dpz;
            bestLateral = Math.Sqrt(qx * qx + qy * qy + qz * qz);
            bestAxial = ax0 + tc * dax;
            if (bestLateral <= OpeningRadius + 1e-6)
            {
                tAccept = Clamp01(tc);
                lateral = bestLateral;
                axial = bestAxial;
                return true;
            }
            return false;
        }

        private static bool IsFastLateral(float vx, float vy, float vz)
        {
            if (!IsFinite(vx) || !IsFinite(vy) || !IsFinite(vz))
                return false;
            double horizontal = Math.Sqrt((double)vx * vx + (double)vz * vz);
            if (!(horizontal > FrontLateralSpeed))
                return false;
            return Math.Abs((double)vx) / horizontal > FrontLateralRatio;
        }

        private static bool IntersectLinearRange(ref double tMin, ref double tMax,
            double v0, double dv, double min, double max)
        {
            if (Math.Abs(dv) < 1e-12)
                return v0 >= min - 1e-9 && v0 <= max + 1e-9;
            double ta = (min - v0) / dv;
            double tb = (max - v0) / dv;
            if (ta > tb)
            {
                double swap = ta;
                ta = tb;
                tb = swap;
            }
            if (ta > tMin) tMin = ta;
            if (tb < tMax) tMax = tb;
            return tMin <= tMax + 1e-9;
        }

        private static bool IntersectSphereRange(ref double tMin, ref double tMax,
            double x0, double y0, double z0,
            double dx, double dy, double dz,
            double cx, double cy, double cz, double radius)
        {
            double ox = x0 - cx;
            double oy = y0 - cy;
            double oz = z0 - cz;
            double a = dx * dx + dy * dy + dz * dz;
            double b = 2.0 * (ox * dx + oy * dy + oz * dz);
            double c = ox * ox + oy * oy + oz * oz - radius * radius;
            if (a < 1e-18)
            {
                if (c > 1e-9)
                    return false;
                return tMin <= tMax + 1e-9;
            }
            double disc = b * b - 4.0 * a * c;
            if (disc < 0.0)
                return false;
            double root = Math.Sqrt(disc);
            double t1 = (-b - root) / (2.0 * a);
            double t2 = (-b + root) / (2.0 * a);
            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax + 1e-9;
        }

        // Front zone: either the whole path (when the vanilla trigger already fired) or only
        // the part inside the detection sphere expanded by the item radius, intersected with
        // |x| <= 0.587, axial <= +0.41 and y >= 1.394. Returns the earliest matching point.
        private static bool TryFrontMatch(double fx, double fy, double fz,
            double ax, double ay, double az, double angle,
            float entityRadius, bool vanillaTriggered,
            double x0, double y0, double z0,
            double x1, double y1, double z1,
            out double tMatch, out double lateral, out double axial)
        {
            tMatch = 0.0;
            lateral = 0.0;
            axial = 0.0;
            double dx = x1 - x0;
            double dy = y1 - y0;
            double dz = z1 - z0;
            double tMin = 0.0;
            double tMax = 1.0;
            if (!vanillaTriggered)
            {
                DetectionCenter(angle, out float dcx, out float dcy, out float dcz);
                double radius = (double)MainTriggerWorldRadius + Math.Max(0f, entityRadius);
                if (!IntersectSphereRange(ref tMin, ref tMax,
                        x0, y0, z0, dx, dy, dz,
                        dcx, dcy, dcz, radius))
                    return false;
            }
            if (!IntersectLinearRange(ref tMin, ref tMax, x0, dx, -OpeningRadius, OpeningRadius))
                return false;
            double ax0 = (x0 - fx) * ax + (y0 - fy) * ay + (z0 - fz) * az;
            double dax = dx * ax + dy * ay + dz * az;
            if (!IntersectLinearRange(ref tMin, ref tMax, ax0, dax, -1e30, OpeningMaxAxial))
                return false;
            if (!IntersectLinearRange(ref tMin, ref tMax, y0, dy, FrontMinY, 1e30))
                return false;
            if (tMin > tMax)
            {
                if (tMin - tMax > 1e-9)
                    return false;
                tMin = tMax;
            }
            if (tMax < 0.0 || tMin > 1.0)
                return false;
            tMatch = Clamp01(tMin);
            double px = x0 + tMatch * dx;
            double py = y0 + tMatch * dy;
            double pz = z0 + tMatch * dz;
            axial = (px - fx) * ax + (py - fy) * ay + (pz - fz) * az;
            double rx = px - fx - axial * ax;
            double ry = py - fy - axial * ay;
            double rz = pz - fz - axial * az;
            lateral = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            return true;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // Trigger forward (0, sin(angle), cos(angle)) in model space, matching the ring axis.
        internal static float TriggerLocalEulerX(double angle)
        {
            return (float)(-angle);
        }

        internal static void FxRootLocalPosition(double angle, out float x, out float y, out float z)
        {
            PlaceRingPoint(angle, FxBaseModelX, FxBaseModelY, FxBaseModelZ, out float mx, out float my, out float mz);
            x = -mx;
            y = my;
            z = -mz;
        }

        internal static float FxRootLocalEulerX(double angle)
        {
            return (float)angle;
        }

        // 0 at the fixed post/base, 1 on the ring; smooth step of the larger height/rim fade.
        internal static float NeckBlendWeight(float x, float y, float z)
        {
            double r = Math.Sqrt((double)x * x + (double)(z + NeckCenterZ) * (z + NeckCenterZ));
            double byHeight = ((double)y - NeckStartY) / (NeckFullY - NeckStartY);
            double byFade = (((double)y - NeckStartY) + (r - NeckStartRadius)) / NeckFadeDistance;
            double s = Math.Max(byHeight, byFade);
            if (s <= 0.0)
                return 0f;
            if (s >= 1.0)
                return 1f;
            return (float)(s * s * (3.0 - 2.0 * s));
        }

        internal static void TransformVisualPosition(double angle, float x, float y, float z, out float ox, out float oy, out float oz)
        {
            if (angle == DefaultAngle)
            {
                ox = x;
                oy = y;
                oz = z;
                return;
            }
            float weight = NeckBlendWeight(x, y, z);
            if (weight <= 0f)
            {
                ox = x;
                oy = y;
                oz = z;
                return;
            }
            PlaceRingPoint(angle, x, y, z, out float rx, out float ry, out float rz);
            if (weight >= 1f)
            {
                ox = rx;
                oy = ry;
                oz = rz;
                return;
            }
            ox = x + weight * (rx - x);
            oy = y + weight * (ry - y);
            oz = z + weight * (rz - z);
        }

        internal static void TransformVisualNormal(double angle, float weight, float nx, float ny, float nz,
            out float ox, out float oy, out float oz)
        {
            if (angle == DefaultAngle || weight <= 0f)
            {
                ox = nx;
                oy = ny;
                oz = nz;
                return;
            }
            RotateDirection(angle, nx, ny, nz, out float rx, out float ry, out float rz);
            double bx = nx + weight * (rx - nx);
            double by = ny + weight * (ry - ny);
            double bz = nz + weight * (rz - nz);
            double length = Math.Sqrt(bx * bx + by * by + bz * bz);
            if (length < 1e-9)
            {
                ox = nx;
                oy = ny;
                oz = nz;
                return;
            }
            ox = (float)(bx / length);
            oy = (float)(by / length);
            oz = (float)(bz / length);
        }

        // Rest AABB test for a collision component that belongs to the fixed base or post.
        internal static bool IsFixedColComponent(float minX, float maxX, float minY, float maxY, float minZ, float maxZ)
        {
            if (maxY <= ColBaseMaxY)
                return true;
            return minX >= -ColPostMaxAbsX && maxX <= ColPostMaxAbsX
                && minZ >= ColPostMinZ && maxZ <= ColPostMaxZ
                && minY >= ColPostMinY && maxY <= ColPostMaxY;
        }

        // Groups collision vertices into connected components and returns the per-vertex fixed
        // mask (true for base/post components, false for ring components). Returns null when
        // the mesh arrays are inconsistent.
        internal static bool[] ClassifyCollisionFixedVertices(
            int vertexCount,
            float[] positions,
            int[] indices,
            out int fixedVertexCount,
            out int rotatingVertexCount)
        {
            fixedVertexCount = 0;
            rotatingVertexCount = 0;
            if (vertexCount <= 0 || positions == null || positions.Length < vertexCount * 3)
                return null;
            if (indices == null || indices.Length < 3 || indices.Length % 3 != 0)
                return null;

            int[] parent = new int[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                parent[i] = i;
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i];
                int b = indices[i + 1];
                int c = indices[i + 2];
                if (a < 0 || a >= vertexCount || b < 0 || b >= vertexCount || c < 0 || c >= vertexCount)
                    return null;
                UnionComponents(parent, a, b);
                UnionComponents(parent, a, c);
            }

            float[] minX = new float[vertexCount];
            float[] maxX = new float[vertexCount];
            float[] minY = new float[vertexCount];
            float[] maxY = new float[vertexCount];
            float[] minZ = new float[vertexCount];
            float[] maxZ = new float[vertexCount];
            bool[] seen = new bool[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                int root = ComponentRoot(parent, i);
                int p = i * 3;
                float x = positions[p];
                float y = positions[p + 1];
                float z = positions[p + 2];
                if (!seen[root])
                {
                    seen[root] = true;
                    minX[root] = maxX[root] = x;
                    minY[root] = maxY[root] = y;
                    minZ[root] = maxZ[root] = z;
                }
                else
                {
                    if (x < minX[root]) minX[root] = x;
                    if (x > maxX[root]) maxX[root] = x;
                    if (y < minY[root]) minY[root] = y;
                    if (y > maxY[root]) maxY[root] = y;
                    if (z < minZ[root]) minZ[root] = z;
                    if (z > maxZ[root]) maxZ[root] = z;
                }
            }

            bool[] fixedVertices = new bool[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                int root = ComponentRoot(parent, i);
                bool isFixed = IsFixedColComponent(
                    minX[root], maxX[root], minY[root], maxY[root], minZ[root], maxZ[root]);
                fixedVertices[i] = isFixed;
                if (isFixed)
                    fixedVertexCount++;
                else
                    rotatingVertexCount++;
            }
            return fixedVertices;
        }

        private static int ComponentRoot(int[] parent, int vertex)
        {
            int root = vertex;
            while (parent[root] != root)
                root = parent[root];
            while (parent[vertex] != root)
            {
                int next = parent[vertex];
                parent[vertex] = root;
                vertex = next;
            }
            return root;
        }

        private static void UnionComponents(int[] parent, int a, int b)
        {
            int rootA = ComponentRoot(parent, a);
            int rootB = ComponentRoot(parent, b);
            if (rootA != rootB)
                parent[rootB] = rootA;
        }

        internal static bool IsCooldownActive(double unscaledTime, double nextAllowedTime)
        {
            return unscaledTime < nextAllowedTime;
        }

        internal static double NextAllowedTime(double unscaledTime)
        {
            return unscaledTime + SwitchCooldownSeconds;
        }

        // Smoothstep 0..1 (3t^2 - 2t^3). NaN and values <= 0 map to 0; values >= 1 map to 1.
        internal static float SmoothStep01(float t)
        {
            if (!(t > 0f))
                return 0f;
            if (t >= 1f)
                return 1f;
            return t * t * (3f - 2f * t);
        }

        // Displayed angle of a visual transition from fromAngle to toAngle after elapsed
        // unscaled seconds. At or before the start it shows fromAngle; at or after
        // VisualTransitionSeconds it shows toAngle exactly; in between it follows smoothstep.
        internal static double VisualTransitionAngle(double fromAngle, double toAngle, double elapsed)
        {
            if (double.IsNaN(fromAngle) || double.IsInfinity(fromAngle) ||
                double.IsNaN(toAngle) || double.IsInfinity(toAngle))
                return toAngle;
            if (double.IsNaN(elapsed) || elapsed <= 0.0)
                return fromAngle;
            if (elapsed >= VisualTransitionSeconds)
                return toAngle;
            float t = SmoothStep01((float)(elapsed / VisualTransitionSeconds));
            return fromAngle + (toAngle - fromAngle) * t;
        }

        // Grid spacing for intermediate visual meshes: 1.5 degrees when the combined body and
        // stripes vertex count fits within VisualGridFineMaxVertices, 3 degrees otherwise.
        internal static double VisualGridStep(int vertexTotal)
        {
            return vertexTotal > VisualGridFineMaxVertices ? VisualGridCoarseStep : VisualGridFineStep;
        }

        // Nearest cell on the intermediate visual grid, clamped to the 15..60 degree range.
        // Invalid input falls back to the default angle.
        internal static double SnapToVisualGrid(double angle, double step)
        {
            if (double.IsNaN(angle) || double.IsInfinity(angle) ||
                double.IsNaN(step) || double.IsInfinity(step) || step <= 0.0)
                return DefaultAngle;
            double snapped = Math.Floor(angle / step + 0.5) * step;
            if (double.IsNaN(snapped) || double.IsInfinity(snapped))
                return DefaultAngle;
            if (snapped <= Angles[0])
                return Angles[0];
            if (snapped >= Angles[Angles.Length - 1])
                return Angles[Angles.Length - 1];
            return snapped;
        }

        // Co-op still shows the prompt (read-only feedback of the current angle); the request
        // itself is rejected by CanBeginSwitch.
        internal static bool CanShowPrompt(bool hasModel, bool gadgetInactive, bool geometryReady)
        {
            return hasModel && !gadgetInactive && geometryReady;
        }

        internal static bool CanBeginSwitch(
            bool coopInSession,
            bool hasModel,
            bool gadgetInactive,
            bool geometryReady,
            double unscaledTime,
            double nextAllowedTime)
        {
            if (coopInSession || !hasModel || gadgetInactive || !geometryReady)
                return false;
            return !IsCooldownActive(unscaledTime, nextAllowedTime);
        }

        // Polling (initial sync, external model changes and retries after a failure) waits for
        // the 0.25s interval instead of retrying every frame.
        internal static bool ShouldPollModel(double unscaledTime, double nextPollTime)
        {
            return unscaledTime >= nextPollTime;
        }

        internal static bool ShouldApplyModelState(bool hasApplied, double appliedAngle, double modelAngle)
        {
            return !hasApplied || appliedAngle != modelAngle;
        }

        internal static string GetPromptText(string languageCode, double angle)
        {
            string degrees = ToDegrees(angle).ToString(CultureInfo.InvariantCulture);
            switch (NormalizeLanguageCode(languageCode))
            {
                case "zh":
                    return "调整角度（" + degrees + "°）";
                case "de":
                    return "Winkel anpassen (" + degrees + "°)";
                case "es":
                    return "Ajustar ángulo (" + degrees + "°)";
                case "fr":
                    return "Ajuster l'angle (" + degrees + "°)";
                case "ja":
                    return "角度を調整（" + degrees + "°）";
                case "ko":
                    return "각도 조절 (" + degrees + "°)";
                case "pt":
                    return "Ajustar ângulo (" + degrees + "°)";
                case "ru":
                    return "Настроить угол (" + degrees + "°)";
                default:
                    return "Adjust Angle (" + degrees + "°)";
            }
        }

        internal static string NormalizeLanguageCode(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
                return "en";
            string code = languageCode.Trim().ToLowerInvariant();
            int separator = code.IndexOfAny(new[] { '-', '_' });
            if (separator > 0)
                code = code.Substring(0, separator);
            switch (code)
            {
                case "zh":
                case "de":
                case "es":
                case "fr":
                case "ja":
                case "ko":
                case "pt":
                case "ru":
                case "en":
                    return code;
                default:
                    return "en";
            }
        }
    }
}
