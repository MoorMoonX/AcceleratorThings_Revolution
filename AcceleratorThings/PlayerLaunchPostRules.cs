using System;

namespace AcceleratorThings
{
    public enum PlayerLaunchVerticalReason
    {
        None = 0,
        Inactive,
        Invalid,
        NoChange,
        Applied,
        ReachedTarget,
        Exhausted
    }

    public struct PlayerLaunchVerticalResult
    {
        public bool Applied;
        public bool Ended;
        public PlayerLaunchVerticalReason Reason;
        public float BeforeVy;
        public float AfterVy;
        public float Reduced;
        public float Remaining;
        public float Target;
        public float HorizontalNow;
    }

    public enum PlayerLaunchSlopeReason
    {
        None = 0,
        Inactive,
        NoPreviousOutput,
        WindowExpired,
        Invalid,
        SameSlope,
        BelowMinSpeed,
        NotTurnedUp,
        SpeedIncrease,
        Applied,
        NoReduction
    }

    public struct PlayerLaunchSlopeResult
    {
        public bool Candidate;
        public bool NewCollision;
        public bool Applied;
        public PlayerLaunchSlopeReason Reason;
        public float BeforeSpeed;
        public float EntrySpeed;
        public float AfterSpeed;
        public float TurnUp;
        public float ReferenceSpeed;
    }

    // Independent post-launch correction state for large-accelerator player launches.
    // Vertical correction (part B) and slope collision correction (part A) both live here
    // and are intentionally separate from PlayerLaunchCarryState so ending the horizontal
    // carry does not disable either correction. No UnityEngine types are used.
    public struct PlayerLaunchPostState
    {
        public bool Active;
        // Normalised launch forward.
        public float ForwardX;
        public float ForwardY;
        public float ForwardZ;
        public float Multiplier;
        // 50 * multiplier, shared by vertical target and slope reference cap.
        public float TargetSpeed;
        public float Elapsed;

        // Previous step's postfix output (before the motor collision projection).
        public bool HasOutput;
        public float OutX;
        public float OutY;
        public float OutZ;

        // Vertical correction. VerticalTarget is 50 * multiplier * forward.y; the launch
        // contributes InitialVertical upward speed which decays in proportion to horizontal
        // speed until only VerticalTarget remains.
        public bool VerticalActive;
        public bool NearVertical;
        public float DirHX;
        public float DirHZ;
        public float InitialHorizontal;
        public float InitialVertical;
        public float VerticalTarget;
        public float VerticalRemaining;

        // Same-slope latch for consecutive collisions along one slope plane.
        public bool HasSlopeLatch;
        public float SlopeDirX;
        public float SlopeDirY;
        public float SlopeDirZ;

        // Position sample for teleport detection and max-rise trace, independent of carry.
        public bool HasStartPosition;
        public float StartY;
        public float MaxY;
        public bool HasPositionSample;
        public float LastPositionX;
        public float LastPositionY;
        public float LastPositionZ;
        public float LastDeltaTime;
    }

    public static class PlayerLaunchPostRules
    {
        // Both corrections stay available for the same 1.6 s window as the launch carry.
        public const float WindowSeconds = 1.6f;
        public const float WindowEpsilon = 1e-4f;

        // Near-vertical launches skip the horizontal ratio and drop straight to the target.
        public const float NearVerticalHorizontal = 0.01f;

        // Slope correction trigger thresholds. Normal running speed is about 8-10 m/s, so
        // 20 m/s is clearly above normal movement while still covering the 50 m/s reference.
        public const float SlopeMinPreSpeed = 20f;
        public const float SlopeMinTurnUp = 0.02f;
        public const float SlopeSpeedGainRatio = 0.05f;
        public const float SlopeSpeedGainSlack = 0.5f;
        // Entry direction within ~5.7 degrees of the last corrected slope counts as the
        // same slope already being followed.
        public const float SlopeSameDirectionDot = 0.995f;
        public const float DirectionEpsilonSq = 1e-12f;

        public static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static bool TryStart(float dirX, float dirY, float dirZ, float multiplier,
            out PlayerLaunchPostState state)
        {
            state = default(PlayerLaunchPostState);
            if (!IsFinite(dirX) || !IsFinite(dirY) || !IsFinite(dirZ))
                return false;
            float targetSpeed;
            if (!PlayerLaunchCarryRules.TryComputeTargetSpeed(multiplier, out targetSpeed))
                return false;
            double lengthSq = (double)dirX * dirX + (double)dirY * dirY + (double)dirZ * dirZ;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq) ||
                lengthSq <= DirectionEpsilonSq)
                return false;
            double length = Math.Sqrt(lengthSq);
            float fx = (float)(dirX / length);
            float fy = (float)(dirY / length);
            float fz = (float)(dirZ / length);
            if (!IsFinite(fx) || !IsFinite(fy) || !IsFinite(fz))
                return false;

            float launchVx;
            float launchVy;
            float launchVz;
            if (!RelayBoostRules.TryComputePlayerLaunchVelocity(fx, fy, fz, multiplier,
                    out launchVx, out launchVy, out launchVz))
                return false;
            float initialHorizontal = (float)Math.Sqrt(
                (double)launchVx * launchVx + (double)launchVz * launchVz);
            if (!IsFinite(initialHorizontal) || !IsFinite(launchVy))
                return false;
            double hSq = (double)fx * fx + (double)fz * fz;
            float hLen = (float)Math.Sqrt(hSq);
            float dirHX = 0f;
            float dirHZ = 0f;
            if (hLen > 1e-6f)
            {
                dirHX = fx / hLen;
                dirHZ = fz / hLen;
            }

            state.Active = true;
            state.ForwardX = fx;
            state.ForwardY = fy;
            state.ForwardZ = fz;
            state.Multiplier = multiplier;
            state.TargetSpeed = targetSpeed;
            state.Elapsed = 0f;
            state.NearVertical = hLen <= NearVerticalHorizontal;
            state.DirHX = dirHX;
            state.DirHZ = dirHZ;
            state.InitialHorizontal = initialHorizontal;
            state.InitialVertical = launchVy;
            if (fy > 0f)
            {
                double targetVertical = (double)targetSpeed * fy;
                if (double.IsNaN(targetVertical) || double.IsInfinity(targetVertical))
                {
                    state = default(PlayerLaunchPostState);
                    return false;
                }
                state.VerticalTarget = (float)targetVertical;
                state.VerticalRemaining = launchVy > 0f ? launchVy : 0f;
                state.VerticalActive = state.VerticalRemaining > state.VerticalTarget;
            }
            return true;
        }

        public static bool IsTeleport(PlayerLaunchPostState state, float px, float py, float pz)
        {
            if (!state.Active || !state.HasPositionSample || !state.HasOutput)
                return false;
            return PlayerLaunchCarryRules.IsTeleportStep(state.OutX, state.OutY, state.OutZ,
                state.LastPositionX, state.LastPositionY, state.LastPositionZ,
                state.LastDeltaTime, px, py, pz);
        }

        public static void RecordStartPosition(ref PlayerLaunchPostState state, float y)
        {
            if (!IsFinite(y))
                return;
            state.HasStartPosition = true;
            state.StartY = y;
            state.MaxY = y;
        }

        public static void RecordPositionY(ref PlayerLaunchPostState state, float y)
        {
            if (!IsFinite(y))
                return;
            if (!state.HasStartPosition)
            {
                state.HasStartPosition = true;
                state.StartY = y;
                state.MaxY = y;
                return;
            }
            if (y > state.MaxY)
                state.MaxY = y;
        }

        public static float MaxRise(PlayerLaunchPostState state)
        {
            if (!state.HasStartPosition)
                return 0f;
            float rise = state.MaxY - state.StartY;
            return rise > 0f ? rise : 0f;
        }

        // Reduces only the upward speed contributed by the launch. Horizontal speed is
        // measured after the vanilla airborne drag handlers and before the carry top-up.
        // The launch-derived vertical speed follows the horizontal ratio down to
        // 50 * multiplier * forward.y. When the current vertical speed is too small to
        // contain the requested reduction (it was already lost to gravity/collision), the
        // correction stops without cutting into jetpack or jump velocity.
        public static bool TryApplyVertical(ref PlayerLaunchPostState state,
            float vx, float vy, float vz,
            out float outVx, out float outVy, out float outVz,
            out PlayerLaunchVerticalResult result)
        {
            outVx = vx;
            outVy = vy;
            outVz = vz;
            result = default(PlayerLaunchVerticalResult);
            result.BeforeVy = vy;
            result.AfterVy = vy;
            result.Target = state.VerticalTarget;
            result.Remaining = state.VerticalRemaining;
            if (!state.Active || !state.VerticalActive)
            {
                result.Reason = PlayerLaunchVerticalReason.Inactive;
                return false;
            }
            if (!IsFinite(vx) || !IsFinite(vy) || !IsFinite(vz))
            {
                state.VerticalActive = false;
                result.Reason = PlayerLaunchVerticalReason.Invalid;
                return false;
            }

            float horizontalNow = 0f;
            float newRemaining;
            if (state.NearVertical)
            {
                newRemaining = state.VerticalTarget;
            }
            else
            {
                double along = (double)vx * state.DirHX + (double)vz * state.DirHZ;
                horizontalNow = along > 0.0 ? (float)along : 0f;
                float ratio = 0f;
                if (state.InitialHorizontal > 1e-6f)
                    ratio = horizontalNow / state.InitialHorizontal;
                if (ratio < 0f)
                    ratio = 0f;
                else if (ratio > 1f)
                    ratio = 1f;
                double proportional = (double)state.InitialVertical * ratio;
                newRemaining = state.VerticalTarget;
                if (!double.IsNaN(proportional) && !double.IsInfinity(proportional) &&
                    proportional > state.VerticalTarget)
                    newRemaining = (float)proportional;
            }
            if (!IsFinite(newRemaining))
            {
                state.VerticalActive = false;
                result.Reason = PlayerLaunchVerticalReason.Invalid;
                return false;
            }
            // Never let the launch-derived vertical speed rise.
            if (newRemaining > state.VerticalRemaining)
                newRemaining = state.VerticalRemaining;
            if (newRemaining < state.VerticalTarget)
                newRemaining = state.VerticalTarget;
            result.HorizontalNow = horizontalNow;

            float tolerance = Math.Max(1e-5f, Math.Abs(state.VerticalTarget) * 1e-6f);
            float reduced = state.VerticalRemaining - newRemaining;
            if (reduced <= tolerance)
            {
                if (state.VerticalRemaining <= state.VerticalTarget + tolerance)
                {
                    state.VerticalRemaining = state.VerticalTarget;
                    state.VerticalActive = false;
                    result.Ended = true;
                    result.Remaining = state.VerticalRemaining;
                    result.Reason = PlayerLaunchVerticalReason.ReachedTarget;
                    return true;
                }
                result.Reason = PlayerLaunchVerticalReason.NoChange;
                return true;
            }

            if (vy <= 0f || vy < reduced - tolerance)
            {
                // The launch's upward share is no longer present (for example a ceiling or
                // ground collision removed it); do not subtract from remaining up speed,
                // which may belong to jetpack or jump.
                state.VerticalActive = false;
                result.Ended = true;
                result.Reason = PlayerLaunchVerticalReason.Exhausted;
                return true;
            }

            double newVy = (double)vy - reduced;
            if (double.IsNaN(newVy) || double.IsInfinity(newVy))
            {
                state.VerticalActive = false;
                result.Reason = PlayerLaunchVerticalReason.Invalid;
                return false;
            }
            float finalVy = (float)newVy;
            if (finalVy > vy)
                finalVy = vy;
            outVy = finalVy;
            state.VerticalRemaining = newRemaining;
            result.Applied = true;
            result.Reduced = vy - finalVy;
            result.AfterVy = finalVy;
            result.Remaining = state.VerticalRemaining;

            if (state.VerticalRemaining <= state.VerticalTarget + tolerance)
            {
                state.VerticalRemaining = state.VerticalTarget;
                state.VerticalActive = false;
                result.Ended = true;
                result.Reason = PlayerLaunchVerticalReason.ReachedTarget;
            }
            else
            {
                result.Reason = PlayerLaunchVerticalReason.Applied;
            }
            result.Remaining = state.VerticalRemaining;
            return true;
        }

        // Slope collision correction. The velocity changed between the previous step's
        // postfix output (v) and this step's prefix entry only because the motor projected
        // it during collision (or something wrote BaseVelocity). Jetpack, jump and external
        // forces run inside UpdateVelocity and are already part of v, so they are not
        // mistaken for a slope hit. The collision must also turn the direction upward,
        // lose speed, and happen while the pre-collision speed is well above run speed.
        public static bool TryApplySlope(ref PlayerLaunchPostState state,
            float ex, float ey, float ez,
            out float outX, out float outY, out float outZ,
            out PlayerLaunchSlopeResult result)
        {
            outX = ex;
            outY = ey;
            outZ = ez;
            result = default(PlayerLaunchSlopeResult);
            if (!state.Active)
            {
                result.Reason = PlayerLaunchSlopeReason.Inactive;
                return false;
            }
            if (!IsFinite(ex) || !IsFinite(ey) || !IsFinite(ez) ||
                !IsFinite(state.OutX) || !IsFinite(state.OutY) || !IsFinite(state.OutZ))
            {
                result.Reason = PlayerLaunchSlopeReason.Invalid;
                return false;
            }
            if (!state.HasOutput)
            {
                result.Reason = PlayerLaunchSlopeReason.NoPreviousOutput;
                return true;
            }
            if (state.Elapsed > WindowSeconds + WindowEpsilon)
            {
                result.Reason = PlayerLaunchSlopeReason.WindowExpired;
                return true;
            }

            double vSq = (double)state.OutX * state.OutX +
                (double)state.OutY * state.OutY +
                (double)state.OutZ * state.OutZ;
            double eSq = (double)ex * ex + (double)ey * ey + (double)ez * ez;
            if (vSq <= 1e-12 || eSq <= 1e-12)
            {
                result.Reason = PlayerLaunchSlopeReason.Invalid;
                return false;
            }
            float beforeSpeed = (float)Math.Sqrt(vSq);
            float entrySpeed = (float)Math.Sqrt(eSq);
            result.BeforeSpeed = beforeSpeed;
            result.EntrySpeed = entrySpeed;
            result.AfterSpeed = entrySpeed;

            float tx = (float)(ex / entrySpeed);
            float ty = (float)(ey / entrySpeed);
            float tz = (float)(ez / entrySpeed);
            if (!IsFinite(tx) || !IsFinite(ty) || !IsFinite(tz))
            {
                result.Reason = PlayerLaunchSlopeReason.Invalid;
                return false;
            }

            if (state.HasSlopeLatch)
            {
                double same = (double)tx * state.SlopeDirX +
                    (double)ty * state.SlopeDirY +
                    (double)tz * state.SlopeDirZ;
                if (same >= SlopeSameDirectionDot)
                {
                    result.Reason = PlayerLaunchSlopeReason.SameSlope;
                    return true;
                }
                state.HasSlopeLatch = false;
            }

            if (beforeSpeed < SlopeMinPreSpeed)
            {
                result.Reason = PlayerLaunchSlopeReason.BelowMinSpeed;
                return true;
            }

            float vxUnit = (float)(state.OutX / beforeSpeed);
            float vyUnit = (float)(state.OutY / beforeSpeed);
            float vzUnit = (float)(state.OutZ / beforeSpeed);
            float turnUp = ty - vyUnit;
            result.TurnUp = turnUp;
            if (ty <= 0f || turnUp <= SlopeMinTurnUp)
            {
                result.Reason = PlayerLaunchSlopeReason.NotTurnedUp;
                return true;
            }
            double maxEntry = (double)beforeSpeed * (1.0 + SlopeSpeedGainRatio) +
                SlopeSpeedGainSlack;
            if (entrySpeed > maxEntry)
            {
                result.Reason = PlayerLaunchSlopeReason.SpeedIncrease;
                return true;
            }

            result.Candidate = true;
            result.NewCollision = true;
            float referenceSpeed = beforeSpeed < state.TargetSpeed
                ? beforeSpeed
                : state.TargetSpeed;
            if (!IsFinite(referenceSpeed) || referenceSpeed < 0f)
                referenceSpeed = 0f;
            result.ReferenceSpeed = referenceSpeed;
            double dot = (double)vxUnit * tx + (double)vyUnit * ty + (double)vzUnit * tz;
            double corrected = (double)referenceSpeed * dot;
            if (corrected < 0.0)
                corrected = 0.0;
            if (corrected > entrySpeed)
                corrected = entrySpeed;
            float correctedSpeed = (float)corrected;
            if (!IsFinite(correctedSpeed))
            {
                result.Reason = PlayerLaunchSlopeReason.Invalid;
                return false;
            }

            state.HasSlopeLatch = true;
            state.SlopeDirX = tx;
            state.SlopeDirY = ty;
            state.SlopeDirZ = tz;

            float tolerance = Math.Max(1e-4f, entrySpeed * 1e-6f);
            if (correctedSpeed >= entrySpeed - tolerance)
            {
                result.Reason = PlayerLaunchSlopeReason.NoReduction;
                result.AfterSpeed = entrySpeed;
                return true;
            }

            float ox = (float)((double)tx * correctedSpeed);
            float oy = (float)((double)ty * correctedSpeed);
            float oz = (float)((double)tz * correctedSpeed);
            if (!IsFinite(ox) || !IsFinite(oy) || !IsFinite(oz))
            {
                result.Reason = PlayerLaunchSlopeReason.Invalid;
                return false;
            }
            outX = ox;
            outY = oy;
            outZ = oz;
            result.Applied = true;
            result.AfterSpeed = correctedSpeed;
            result.Reason = PlayerLaunchSlopeReason.Applied;
            return true;
        }

        public static void RecordOutput(ref PlayerLaunchPostState state,
            float vx, float vy, float vz,
            float px, float py, float pz, float deltaTime)
        {
            state.OutX = vx;
            state.OutY = vy;
            state.OutZ = vz;
            state.HasOutput = true;
            state.LastPositionX = px;
            state.LastPositionY = py;
            state.LastPositionZ = pz;
            state.LastDeltaTime = deltaTime;
            state.HasPositionSample = true;
        }
    }
}
