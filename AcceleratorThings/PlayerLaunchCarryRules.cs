using System;

namespace AcceleratorThings
{
    // End reasons for the large-accelerator horizontal speed carry. Shared by the runtime
    // state machine, the RELAY_TRACE output and the pure rule tests.
    public enum PlayerLaunchCarryEndReason
    {
        None = 0,
        Expired,
        InvalidValue,
        DirectionCut,
        VelocityReset,
        ReverseInput,
        Teleport,
        InWater,
        DeathOrLocked,
        ControllerDisabled,
        NonLargeLaunch,
        Replaced,
        Cleared,
        Exception
    }

    // Pure state of one carry started by a successful large-accelerator player launch.
    // Kept free of UnityEngine types so it can be compiled and tested on its own.
    public struct PlayerLaunchCarryState
    {
        public bool Active;
        // Horizontal launch direction (unit length in the XZ plane).
        public float DirX;
        public float DirZ;
        // Target speed along DirX/DirZ at the start of the hold phase (50 * multiplier).
        public float TargetSpeed;
        // Game time elapsed since the state was started; frozen while the game is paused.
        public float Elapsed;
        // Speed along the launch direction left by the previous step's postfix. Collision
        // projections in the motor write back into BaseVelocity, so the next step's entry
        // velocity can be compared against this value.
        public float LastOutputAlongDir;
        // Previous step's postfix output, used to detect resets by other forces and teleports.
        public float LastVelocityX;
        public float LastVelocityY;
        public float LastVelocityZ;
        public bool HasSample;
        // Start-of-step position of the previous step and that step's delta time.
        public float LastPositionX;
        public float LastPositionY;
        public float LastPositionZ;
        public float LastDeltaTime;
    }

    // Pure rules for the post-launch horizontal speed carry. The target speed is
    // BaseSpeed * multiplier (m/s) with no upper cap; the hold lasts HoldSeconds, then
    // SmoothStep decays to zero over DecaySeconds. Only missing speed along the fixed
    // launch direction is added; vertical velocity and lateral velocity are untouched.
    public static class PlayerLaunchCarryRules
    {
        public const float BaseSpeed = 50f;
        public const float HoldSeconds = 0.6f;
        public const float DecaySeconds = 1f;
        public const float TotalSeconds = HoldSeconds + DecaySeconds;
        // Horizontal launch direction components below this squared length count as no
        // direction and do not start a carry.
        public const float MinDirectionHorizontalSq = 1e-6f;
        // Explicit reverse input: horizontal movement vector magnitude >= 0.2 and at least
        // 120 degrees away from the launch direction (cosine <= -0.5).
        public const float ReverseInputMinMagnitude = 0.2f;
        public const float ReverseInputMinCos = -0.5f;
        // Collision cut: velocity along the launch direction falls below this fraction of the
        // previous step's postfix output. Vanilla speed limiting runs before the postfix and
        // is never seen by this comparison.
        public const float DirectionCutRatio = 0.75f;
        // External velocity reset: the entry velocity differs from the previous step's output
        // by more than max(VelocityResetSlack, previous speed * VelocityResetRatio).
        public const float VelocityResetRatio = 0.25f;
        public const float VelocityResetSlack = 1f;
        // Teleport: position differs from previous position + previous velocity * dt by more
        // than TeleportSlack + TeleportFactor * previous step distance.
        public const float TeleportSlack = 2f;
        public const float TeleportFactor = 1.5f;

        public static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // Target speed for a launch multiplier. Only invalid numbers are rejected; there is no
        // upper gameplay cap.
        public static bool TryComputeTargetSpeed(float multiplier, out float speed)
        {
            speed = 0f;
            if (!IsFinite(multiplier) || multiplier <= 0f)
                return false;
            double target = (double)BaseSpeed * multiplier;
            if (double.IsNaN(target) || double.IsInfinity(target) || target <= 0.0)
                return false;
            float result = (float)target;
            if (!IsFinite(result) || result <= 0f)
                return false;
            speed = result;
            return true;
        }

        // Starts a fresh carry from the launch direction's horizontal projection. A near-zero
        // horizontal component or an invalid number refuses to start.
        public static bool TryStart(float dirX, float dirY, float dirZ, float multiplier,
            out PlayerLaunchCarryState state)
        {
            state = default(PlayerLaunchCarryState);
            if (!IsFinite(dirX) || !IsFinite(dirY) || !IsFinite(dirZ))
                return false;
            float speed;
            if (!TryComputeTargetSpeed(multiplier, out speed))
                return false;
            double hx = dirX;
            double hz = dirZ;
            double lengthSq = hx * hx + hz * hz;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq) ||
                lengthSq <= MinDirectionHorizontalSq)
                return false;
            double length = Math.Sqrt(lengthSq);
            float nx = (float)(hx / length);
            float nz = (float)(hz / length);
            if (!IsFinite(nx) || !IsFinite(nz))
                return false;
            state.Active = true;
            state.DirX = nx;
            state.DirZ = nz;
            state.TargetSpeed = speed;
            state.Elapsed = 0f;
            return true;
        }

        // Decay factor 1 -> 0 over DecaySeconds using SmoothStep; 1 during the hold.
        public static float TargetSpeedAt(PlayerLaunchCarryState state, float elapsed)
        {
            if (!state.Active || !IsFinite(elapsed) || elapsed <= 0f || elapsed <= HoldSeconds)
                return state.TargetSpeed;
            if (elapsed >= TotalSeconds)
                return 0f;
            float u = (elapsed - HoldSeconds) / DecaySeconds;
            float smooth = u * u * (3f - 2f * u);
            float target = state.TargetSpeed * (1f - smooth);
            return target > 0f ? target : 0f;
        }

        // Tops up missing speed along the fixed launch direction only. When the base speed
        // along that direction is already at or above the target, the velocity is unchanged.
        // Vertical and lateral components are preserved. Updates LastOutputAlongDir.
        public static bool TryApply(ref PlayerLaunchCarryState state, float elapsed,
            float vx, float vy, float vz,
            out float outVx, out float outVy, out float outVz)
        {
            outVx = vx;
            outVy = vy;
            outVz = vz;
            if (!state.Active)
                return false;
            if (!IsFinite(vx) || !IsFinite(vy) || !IsFinite(vz) || !IsFinite(elapsed))
                return false;
            float target = TargetSpeedAt(state, elapsed);
            if (!IsFinite(target))
                return false;
            double currentAlong = (double)vx * state.DirX + (double)vz * state.DirZ;
            double newVx = vx;
            double newVz = vz;
            if (currentAlong < target)
            {
                double delta = target - currentAlong;
                newVx += delta * state.DirX;
                newVz += delta * state.DirZ;
            }
            float fx = (float)newVx;
            float fz = (float)newVz;
            if (!IsFinite(fx) || !IsFinite(fz))
                return false;
            outVx = fx;
            outVz = fz;
            state.LastOutputAlongDir =
                (float)((double)fx * state.DirX + (double)fz * state.DirZ);
            return true;
        }

        public static void RecordSample(ref PlayerLaunchCarryState state,
            float vx, float vy, float vz,
            float px, float py, float pz, float deltaTime)
        {
            state.LastVelocityX = vx;
            state.LastVelocityY = vy;
            state.LastVelocityZ = vz;
            state.LastPositionX = px;
            state.LastPositionY = py;
            state.LastPositionZ = pz;
            state.LastDeltaTime = deltaTime;
            state.HasSample = true;
        }

        // Compares the velocity entering this step (after the previous step's collision
        // projection, before vanilla speed limiting) with the previous step's postfix output.
        public static PlayerLaunchCarryEndReason CheckVelocityEntry(PlayerLaunchCarryState state,
            float vx, float vy, float vz)
        {
            if (!state.Active)
                return PlayerLaunchCarryEndReason.None;
            if (!IsFinite(vx) || !IsFinite(vy) || !IsFinite(vz))
                return PlayerLaunchCarryEndReason.InvalidValue;
            if (!state.HasSample)
                return PlayerLaunchCarryEndReason.None;
            double entryAlong = (double)vx * state.DirX + (double)vz * state.DirZ;
            if (state.LastOutputAlongDir > 0f &&
                entryAlong < state.LastOutputAlongDir * DirectionCutRatio)
                return PlayerLaunchCarryEndReason.DirectionCut;
            double dx = (double)vx - state.LastVelocityX;
            double dy = (double)vy - state.LastVelocityY;
            double dz = (double)vz - state.LastVelocityZ;
            double deltaSq = dx * dx + dy * dy + dz * dz;
            double lastSpeedSq =
                (double)state.LastVelocityX * state.LastVelocityX +
                (double)state.LastVelocityY * state.LastVelocityY +
                (double)state.LastVelocityZ * state.LastVelocityZ;
            double tolerance = Math.Max(VelocityResetSlack, Math.Sqrt(lastSpeedSq) * VelocityResetRatio);
            if (deltaSq > tolerance * tolerance)
                return PlayerLaunchCarryEndReason.VelocityReset;
            return PlayerLaunchCarryEndReason.None;
        }

        // Position jump check against the previous step's recorded start position and velocity.
        public static bool IsTeleport(PlayerLaunchCarryState state, float px, float py, float pz)
        {
            if (!state.Active || !state.HasSample)
                return false;
            return IsTeleportStep(state.LastVelocityX, state.LastVelocityY, state.LastVelocityZ,
                state.LastPositionX, state.LastPositionY, state.LastPositionZ,
                state.LastDeltaTime, px, py, pz);
        }

        // Shared position jump check for the carry state and the independent post-launch state.
        public static bool IsTeleportStep(float lastVx, float lastVy, float lastVz,
            float lastPx, float lastPy, float lastPz, float lastDeltaTime,
            float px, float py, float pz)
        {
            if (!IsFinite(px) || !IsFinite(py) || !IsFinite(pz))
                return false;
            double dt = lastDeltaTime;
            double expectedX = (double)lastVx * dt;
            double expectedY = (double)lastVy * dt;
            double expectedZ = (double)lastVz * dt;
            double dx = (double)px - lastPx - expectedX;
            double dy = (double)py - lastPy - expectedY;
            double dz = (double)pz - lastPz - expectedZ;
            double deviation = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double speed = Math.Sqrt(
                (double)lastVx * lastVx +
                (double)lastVy * lastVy +
                (double)lastVz * lastVz);
            double limit = TeleportSlack + TeleportFactor * speed * Math.Abs(dt);
            return deviation > limit;
        }

        // True when the world-space horizontal movement vector clearly points opposite to the
        // launch direction (magnitude >= 0.2 and cosine <= -0.5).
        public static bool IsExplicitReverseInput(float moveX, float moveZ, float dirX, float dirZ)
        {
            if (!IsFinite(moveX) || !IsFinite(moveZ) || !IsFinite(dirX) || !IsFinite(dirZ))
                return false;
            double magSq = (double)moveX * moveX + (double)moveZ * moveZ;
            double min = ReverseInputMinMagnitude;
            if (magSq < min * min)
                return false;
            double dot = (double)moveX * dirX + (double)moveZ * dirZ;
            return dot <= ReverseInputMinCos * Math.Sqrt(magSq);
        }

        // Exact horizontal distance in the ideal case: target * HoldSeconds plus the SmoothStep
        // decay integral (average 0.5 * target over DecaySeconds).
        public static bool TryComputeTheoreticalDistance(float multiplier, out float distance)
        {
            distance = 0f;
            float speed;
            if (!TryComputeTargetSpeed(multiplier, out speed))
                return false;
            double value = (double)speed * (HoldSeconds + 0.5 * DecaySeconds);
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
                return false;
            float result = (float)value;
            if (!IsFinite(result) || result <= 0f)
                return false;
            distance = result;
            return true;
        }
    }
}
