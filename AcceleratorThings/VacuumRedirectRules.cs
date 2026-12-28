using System;

namespace AcceleratorThings
{
    // Pure decision rules for the vacuum accelerator. Kept free of Unity types so the
    // draw, launch, blocking and visual-fit math can be exercised by a console test project.
    public enum VacuumCaptureDecision
    {
        BlockedByRay,
        HeldByOther,
        TakeOverTornado,
        Capturable,
    }

    public enum VacuumPullStep
    {
        Pulling,
        LaunchReady,
        Blocked,
    }

    public struct VacuumPullProgress
    {
        public bool HasBest;
        public float BestDistance;
        public float StuckSeconds;
    }

    public static class VacuumRedirectRules
    {
        public const float MaxVacDist = 9f;
        public const float AccelDist = 2.8f;
        public const float PullSpeed = 30f;
        public const float LaunchDelayBeforeRevac = 0.1f;
        public const float OwnedPruneInterval = 1f;
        public const float ProgressEpsilon = 0.03f;
        public const float BlockedReleaseSeconds = 0.35f;
        public const float BlockedRecaptureDelay = 1f;

        // Measured from the v1.6.1 / b976489 vac_shape_0 trigger cone and runtime vacOrigin.
        // Root-local: the cone starts at z=0.09, centered at y=2.22, is 14.1343m long with
        // its wide end radius 2.3142m; vacOrigin sits at z=-0.39. The collider is longer
        // than 9m and is intentionally left untouched.
        public const float TriggerConeStartRootZ = 0.09f;
        public const float TriggerConeCenterRootY = 2.22f;
        public const float TriggerConeLength = 14.1343f;
        public const float TriggerConeFarRadius = 2.3142f;
        public const float VacOriginRootZ = -0.39f;

        public static float CaptureReachAlongForward(float maxVacDist)
        {
            if (maxVacDist <= 0f)
                return 0f;
            float usable = maxVacDist - (TriggerConeStartRootZ - VacOriginRootZ);
            if (usable <= 0f)
                return 0f;
            return Math.Min(usable, TriggerConeLength);
        }

        public static float CaptureRadiusAtForwardReach(float maxVacDist)
        {
            float reach = CaptureReachAlongForward(maxVacDist);
            if (reach <= 0f)
                return 0f;
            return reach / TriggerConeLength * TriggerConeFarRadius;
        }

        public static VacuumCaptureDecision DecideCapture(
            float distance,
            float maxDistance,
            bool rayHit,
            bool rayHitTarget,
            bool isCaptive,
            bool isTornadoed)
        {
            if (distance <= 0f || distance > maxDistance || !rayHit || !rayHitTarget)
                return VacuumCaptureDecision.BlockedByRay;
            if (isCaptive && !isTornadoed)
                return VacuumCaptureDecision.HeldByOther;
            if (isCaptive && isTornadoed)
                return VacuumCaptureDecision.TakeOverTornado;
            return VacuumCaptureDecision.Capturable;
        }

        public static float PullSpeedAtDistance(float distance, float maxDistance)
        {
            if (distance <= 0f || distance > maxDistance)
                return 0f;
            return PullSpeed;
        }

        public static bool IsWithinLaunchDistance(float distance, float launchDistance)
        {
            return distance >= 0f && distance <= launchDistance;
        }

        public static VacuumPullStep AdvancePull(ref VacuumPullProgress progress, float distance, float deltaTime)
        {
            if (IsWithinLaunchDistance(distance, AccelDist))
                return VacuumPullStep.LaunchReady;

            if (deltaTime < 0f)
                deltaTime = 0f;

            if (!progress.HasBest || distance < progress.BestDistance - ProgressEpsilon)
            {
                progress.HasBest = true;
                progress.BestDistance = distance;
                progress.StuckSeconds = 0f;
                return VacuumPullStep.Pulling;
            }

            progress.StuckSeconds += deltaTime;
            return progress.StuckSeconds >= BlockedReleaseSeconds
                ? VacuumPullStep.Blocked
                : VacuumPullStep.Pulling;
        }

        public static bool TryComputeFunnelScale(
            float meshLength,
            float meshRadialExtent,
            float targetLength,
            float targetRadius,
            out float axialScale,
            out float radialScale)
        {
            axialScale = 1f;
            radialScale = 1f;
            if (meshLength <= 0.0001f || meshRadialExtent <= 0.0001f ||
                targetLength <= 0f || targetRadius <= 0f)
                return false;

            axialScale = targetLength / meshLength;
            radialScale = targetRadius / meshRadialExtent;
            return true;
        }
    }
}
