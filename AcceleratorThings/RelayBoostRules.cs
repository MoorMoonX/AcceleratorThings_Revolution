using System;

namespace AcceleratorThings
{
    // Pure, Unity-independent state machine for the large-accelerator relay boost.
    // Kept free of UnityEngine types so it can be compiled and tested directly.
    public struct RelayBoostState
    {
        public bool HasRecord;
        public int LastDeviceId;
        public bool LastWasLarge;
        public float LastLaunchTime;
        public float Boost;
        // Final launch speed (force magnitude) applied by the last large launch; inherited by
        // the next non-large item launch. Zero after a non-large launch or when cleared.
        public float InheritedSpeed;
        // Force scale applied by the last launch; reused by a same non-large device repeat so
        // the repeated launch keeps that final speed.
        public float LastMultiplier;
        // Direction of the actual launch vector (unnormalised, validated before use).
        public float LastDirX;
        public float LastDirY;
        public float LastDirZ;
    }

    public struct RelayBoostDecision
    {
        // Scale applied to the facility's launch force/vector.
        public float Multiplier;
        public RelayBoostState State;
#if RELAY_TRACE
        // Item launch speeds in _accelerationForce units (equal to launch speed; 50 = 1x):
        // this facility's original speed, the speed inherited from the previous large launch
        // (0 when none applied), and the final speed after scaling (large safety ceiling).
        public float OriginalSpeed;
        public float InheritedSpeed;
        public float FinalSpeed;
#endif
    }

    public enum RelayQueuedLaunchAction
    {
        Launch,
        SkipDuplicate,
        SkipStaleWaitCatchUp
    }

    public enum RelaySkipReason
    {
        None,
        NonFinite,
        ClosedVacuum,
        DuplicateQueued,
        StaleQueued,
        Cooldown,
        NotLocalPlayer,
        SameDeviceProcessed,
        TeleportDiscard,
        NotEligible,
        MissingDirection,
        EarlierDevice,
        Blocked,
        LaunchFailed,
        UpccRejected
    }

    public enum RelayDeviceKind
    {
        Normal,
        Upccelerator,
        Large,
        Filter,
        Triaccelerator,
        Vaccelerator
    }

    public static class RelayBoostRules
    {
        // Every relay step (1x -> 2x -> 4x -> 8x ...) must happen within this window.
        public const float RelayWindowSeconds = 2f;
        // Entry counts as "from behind" when its velocity points along the actual launch direction
        // within 60 degrees (dot >= 0.5).
        public const float RearEntryMinDot = 0.5f;
        // Below this speed an entry velocity is treated as missing (returns -1).
        public const float RearEntryMinSpeed = 0.01f;
        // Slime Rancher 2 physics step; the close-range fallback only spans about two steps.
        public const float PhysicsStepSeconds = 0.025f;
        public const float RecentLaunchWindowSeconds = PhysicsStepSeconds * 2f;
        // A non-large device that launches the same item again within three physics steps
        // (0.075 s) keeps the multiplier of its previous launch instead of dropping to 1x.
        public const float NonLargeRepeatWindowSeconds = 0.075f;
        // An Upccelerator may use the previous large launch's actual direction for its entry
        // dot when the large launch happened within this window.
        public const float UpcceleratorLargeDirectionWindowSeconds = 0.25f;
        // The entry axis falls back to the launch direction when the projection onto the plane
        // perpendicular to the facility root up is shorter than this (sine^2 of the angle).
        public const float EntryAxisMinProjectionSq = 1e-8f;
        // Entry speeds at or below this count as near zero when deciding whether the previous
        // launch direction replaces the sampled velocity (normal launches are ~50 for items
        // and >= 600 for players).
        public const float NearZeroEntrySpeed = 0.5f;
        // One fixed step's displacement is a teleport/reset only when it exceeds
        // max(previous step speed, current sampled speed) * deltaTime * this factor plus the
        // fixed slack below. The 1.25 factor tolerates a 20% deceleration, a rebound and a
        // one-step velocity sampling lag without flagging them as teleports, while a clear
        // jump (for example 31 m at 600 m/s over a 0.025 s step, where the limit is ~19.25 m)
        // is still rejected. The 0.5 m floor covers gravity over one step (~0.006 m at
        // 2 * 9.81 m/s^2), depenetration and float corrections, and rejects a 1 m jump at
        // rest. Direction is deliberately not compared: turning and rebounding are normal
        // motion; rear entry is judged separately by the launch-direction dot rule.
        public const float DiscontinuitySpeedFactor = 1.25f;
        public const float DiscontinuitySlack = 0.5f;
        // A centre-plane crossing must start clearly behind and end clearly in front; this
        // rejects float jitter right after a vanilla teleport to the trigger centre.
        public const float PlaneCrossingEpsilon = 1e-4f;

        // Safety insurance against runaway doubling. These are not gameplay caps: a chain keeps
        // doubling until it reaches the safety value, then stays there. All limits live in this
        // block so empirical tuning only touches these constants.
        // Player launches use PlayerBaseLaunchSpeed * multiplier (600 at 1x, measured in field
        // tests). Items scale Accelerator._accelerationForce; the Bigccelerator force is 50 and
        // its measured 1x launch speed is ~49.75, so item speed tracks the force magnitude.
        public const float MaxSafeMultiplier = 1024f;      // shared safety ceiling (not a gameplay cap)
        public const float PlayerBaseLaunchSpeed = 600f;
        public const float PlayerMaxLaunchSpeed = PlayerBaseLaunchSpeed * MaxSafeMultiplier; // 614400
        public const float MaxPlayerMultiplier = MaxSafeMultiplier;
        public const float ItemBaseLaunchForce = 50f;      // Bigccelerator _accelerationForce
        public const float ItemMaxLaunchSpeed = ItemBaseLaunchForce * MaxSafeMultiplier;    // 51200; also the scaled-force ceiling
        public const float MaxItemMultiplier = MaxSafeMultiplier;

        public static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static bool IsFiniteVector(float x, float y, float z)
        {
            return IsFinite(x) && IsFinite(y) && IsFinite(z);
        }

        // Returns dot(entry velocity normalized, launch direction normalized), or -1 when the
        // entry velocity or launch direction is too small or not finite to judge a rear entry.
        public static float ComputeRearDot(
            float velocityX, float velocityY, float velocityZ,
            float launchX, float launchY, float launchZ)
        {
            if (!IsFiniteVector(velocityX, velocityY, velocityZ) ||
                !IsFiniteVector(launchX, launchY, launchZ))
                return -1f;

            float velocitySq = velocityX * velocityX + velocityY * velocityY + velocityZ * velocityZ;
            float launchSq = launchX * launchX + launchY * launchY + launchZ * launchZ;
            if (!IsFinite(velocitySq) || !IsFinite(launchSq) ||
                velocitySq < RearEntryMinSpeed * RearEntryMinSpeed || launchSq <= 1e-8f)
                return -1f;

            double dot = (double)velocityX * launchX + (double)velocityY * launchY + (double)velocityZ * launchZ;
            double denominator = Math.Sqrt((double)velocitySq * launchSq);
            if (double.IsNaN(denominator) || double.IsInfinity(denominator) || denominator <= 0.0)
                return -1f;
            double cos = dot / denominator;
            if (double.IsNaN(cos) || double.IsInfinity(cos))
                return -1f;
            return (float)cos;
        }

        public static bool IsLive(RelayBoostState state, float now)
        {
            if (!state.HasRecord || !IsFinite(now) || !IsFinite(state.LastLaunchTime))
                return false;
            float elapsed = now - state.LastLaunchTime;
            return elapsed >= 0f && elapsed <= RelayWindowSeconds;
        }

        // Evaluates one launch. previous is the entity's state from its previous launch (or a
        // default/unset state). deviceId identifies the physical accelerator (gadget instance).
        // allowNonLargeRelay is true for items/slimes and false for the player, who only stacks
        // through consecutive large accelerators. maxMultiplier is the finite safety ceiling for
        // this entity kind (items and players may differ). originalSpeed is the facility's own
        // launch speed in _accelerationForce units (items only; players pass 0).
        //
        // Items: large launches double the chain and record their final launch speed (after
        // multiplier and ItemMaxLaunchSpeed). A non-large launch that follows a large launch
        // under the normal relay conditions keeps its own direction and inherits that speed:
        // final speed = max(own original speed, previous large final speed), applied by scaling
        // its own force. The inherited speed and the large chain are cleared afterwards.
        // A same non-large device repeat within NonLargeRepeatWindowSeconds keeps the scale that
        // launch applied (same final speed, no drop to original and no further acceleration).
        public static RelayBoostDecision Evaluate(
            RelayBoostState previous,
            int deviceId,
            bool isLarge,
            bool allowNonLargeRelay,
            float now,
            float entryDot,
            float maxMultiplier,
            float originalSpeed = ItemBaseLaunchForce)
        {
            float safeMax = SanitizeMaxMultiplier(maxMultiplier);
            float original = IsFinite(originalSpeed) && originalSpeed > 0f ? originalSpeed : 0f;

            if (!isLarge)
            {
                // Same non-large device repeat: reuse the scale applied by that launch. The
                // inherited speed is already stored in that scale; LastLaunchTime is deliberately
                // not refreshed so repeated launches cannot extend the relay window.
                if (allowNonLargeRelay && previous.HasRecord && !previous.LastWasLarge &&
                    previous.LastDeviceId == deviceId &&
                    IsFinite(previous.LastLaunchTime) && IsFinite(now) &&
                    IsFinite(previous.LastMultiplier) && previous.LastMultiplier >= 1f)
                {
                    float repeatElapsed = now - previous.LastLaunchTime;
                    if (repeatElapsed >= 0f && repeatElapsed <= NonLargeRepeatWindowSeconds)
                    {
                        float repeatScale = previous.LastMultiplier;
#if RELAY_TRACE
                        float repeatSpeed = ComputeScaledSpeed(original, repeatScale);
#endif
                        RelayBoostState repeatedState = previous;
                        return new RelayBoostDecision
                        {
                            Multiplier = repeatScale,
                            State = repeatedState,
#if RELAY_TRACE
                            OriginalSpeed = original,
                            // A scale above 1 is the inherited speed kept by the repeat.
                            InheritedSpeed = repeatScale > 1f ? repeatSpeed : 0f,
                            FinalSpeed = repeatSpeed
#endif
                        };
                    }
                }

                bool previousBoostUsable = !float.IsNaN(previous.Boost) && previous.Boost >= 1f;
                bool canRelay = allowNonLargeRelay
                    && IsLive(previous, now)
                    && previous.LastWasLarge
                    && previous.LastDeviceId != deviceId
                    && IsFinite(entryDot)
                    && entryDot >= RearEntryMinDot
                    && previousBoostUsable;

                float inheritScale = 1f;
#if RELAY_TRACE
                // InheritedSpeed in the decision is the inherited speed actually applied (0
                // when the facility's own original speed already meets or exceeds it).
                float inherited = 0f;
#endif
                if (canRelay && IsFinite(previous.InheritedSpeed) && previous.InheritedSpeed > 0f)
                {
                    float inheritedSpeed = Math.Min(previous.InheritedSpeed, ItemMaxLaunchSpeed);
                    if (original > 0f && inheritedSpeed > original)
                    {
                        double scale = (double)inheritedSpeed / original;
                        if (scale > 1.0 && !double.IsNaN(scale) && !double.IsInfinity(scale))
                        {
                            float finiteScale = (float)scale;
                            if (IsFinite(finiteScale) && finiteScale > 1f)
                            {
                                inheritScale = finiteScale;
#if RELAY_TRACE
                                inherited = inheritedSpeed;
#endif
                            }
                        }
                    }
                }

                RelayBoostState next = new RelayBoostState
                {
                    HasRecord = true,
                    LastDeviceId = deviceId,
                    LastWasLarge = false,
                    LastLaunchTime = now,
                    // A non-large launch clears the large chain and the inherited speed.
                    Boost = 1f,
                    InheritedSpeed = 0f,
                    LastMultiplier = inheritScale
                };
                return new RelayBoostDecision
                {
                    Multiplier = inheritScale,
                    State = next,
#if RELAY_TRACE
                    OriginalSpeed = original,
                    InheritedSpeed = inherited,
                    FinalSpeed = ComputeScaledSpeed(original, inheritScale)
#endif
                };
            }

            bool largePreviousBoostUsable = !float.IsNaN(previous.Boost) && previous.Boost >= 1f;
            bool largeCanRelay = IsLive(previous, now)
                && previous.LastWasLarge
                && previous.LastDeviceId != deviceId
                && IsFinite(entryDot)
                && entryDot >= RearEntryMinDot
                && largePreviousBoostUsable;
            float multiplier = largeCanRelay ? NextBoost(previous.Boost, safeMax) : 1f;
            multiplier = ClampMultiplier(multiplier, safeMax);
            float finalSpeed = ComputeScaledSpeed(original, multiplier);
            RelayBoostState largeNext = new RelayBoostState
            {
                HasRecord = true,
                LastDeviceId = deviceId,
                LastWasLarge = true,
                LastLaunchTime = now,
                Boost = multiplier,
                // The next non-large facility may inherit this large launch's final speed.
                InheritedSpeed = finalSpeed
            };
            return new RelayBoostDecision
            {
                Multiplier = multiplier,
                State = largeNext,
#if RELAY_TRACE
                OriginalSpeed = original,
                InheritedSpeed = 0f,
                FinalSpeed = finalSpeed
#endif
            };
        }

        // Final speed after scaling originalSpeed by scale. A scale of 1 leaves the original
        // speed untouched; larger scales are capped at the item safety ceiling, matching
        // TryScaleLaunchVector (which clamps the scaled force magnitude).
        private static float ComputeScaledSpeed(float originalSpeed, float scale)
        {
            if (!IsFinite(originalSpeed) || originalSpeed <= 0f)
                return 0f;
            if (!IsFinite(scale) || scale <= 1f)
                return originalSpeed;
            double speed = (double)originalSpeed * scale;
            if (double.IsNaN(speed) || double.IsInfinity(speed) || speed >= ItemMaxLaunchSpeed)
                return ItemMaxLaunchSpeed;
            return (float)speed;
        }

        // Item rear-entry axis: the launch direction projected onto the plane perpendicular to
        // the facility root's up axis and normalised. When the projection is invalid or too
        // short (launch direction parallel to up), the normalised launch direction is used.
        // Horizontal facilities therefore get exactly their launch direction.
        public static void ComputeEntryAxis(
            float launchX, float launchY, float launchZ,
            float upX, float upY, float upZ,
            out float axisX, out float axisY, out float axisZ)
        {
            axisX = launchX;
            axisY = launchY;
            axisZ = launchZ;
            if (!IsValidDirection(launchX, launchY, launchZ))
                return;

            double launchSq = (double)launchX * launchX + (double)launchY * launchY + (double)launchZ * launchZ;
            double launchLength = Math.Sqrt(launchSq);
            double lx = launchX / launchLength;
            double ly = launchY / launchLength;
            double lz = launchZ / launchLength;

            if (IsValidDirection(upX, upY, upZ))
            {
                double upSq = (double)upX * upX + (double)upY * upY + (double)upZ * upZ;
                double upLength = Math.Sqrt(upSq);
                double ux = upX / upLength;
                double uy = upY / upLength;
                double uz = upZ / upLength;
                double dot = lx * ux + ly * uy + lz * uz;
                double px = lx - ux * dot;
                double py = ly - uy * dot;
                double pz = lz - uz * dot;
                double projectionSq = px * px + py * py + pz * pz;
                if (!double.IsNaN(projectionSq) && !double.IsInfinity(projectionSq) &&
                    projectionSq > EntryAxisMinProjectionSq)
                {
                    double inverse = 1.0 / Math.Sqrt(projectionSq);
                    float ax = (float)(px * inverse);
                    float ay = (float)(py * inverse);
                    float az = (float)(pz * inverse);
                    if (IsFiniteVector(ax, ay, az))
                    {
                        axisX = ax;
                        axisY = ay;
                        axisZ = az;
                        return;
                    }
                }
            }

            axisX = (float)lx;
            axisY = (float)ly;
            axisZ = (float)lz;
        }

        // Facility-level entry axis modes. Default keeps the projection rule above; Straight
        // uses the filter's straight-path launch direction (follows reversal); Midline uses the
        // normalized sum of both three-way exit directions (their centre line).
        public enum RelayEntryAxisKind
        {
            Default,
            Straight,
            Midline
        }

        public static void ComputeFacilityEntryAxis(
            RelayEntryAxisKind kind,
            float launchX, float launchY, float launchZ,
            float straightX, float straightY, float straightZ,
            float exitAX, float exitAY, float exitAZ,
            float exitBX, float exitBY, float exitBZ,
            float upX, float upY, float upZ,
            out float axisX, out float axisY, out float axisZ)
        {
            if (kind == RelayEntryAxisKind.Straight)
            {
                if (TryNormalizeDirection(straightX, straightY, straightZ,
                        out axisX, out axisY, out axisZ))
                    return;
                ComputeEntryAxis(launchX, launchY, launchZ, upX, upY, upZ,
                    out axisX, out axisY, out axisZ);
                return;
            }
            if (kind == RelayEntryAxisKind.Midline)
            {
                if (TryNormalizeDirection(exitAX, exitAY, exitAZ,
                        out double ax, out double ay, out double az) &&
                    TryNormalizeDirection(exitBX, exitBY, exitBZ,
                        out double bx, out double by, out double bz))
                {
                    double sx = ax + bx;
                    double sy = ay + by;
                    double sz = az + bz;
                    float mx = (float)sx;
                    float my = (float)sy;
                    float mz = (float)sz;
                    if (TryNormalizeDirection(mx, my, mz, out axisX, out axisY, out axisZ))
                        return;
                }
                float fallbackX = exitAX;
                float fallbackY = exitAY;
                float fallbackZ = exitAZ;
                if (!IsValidDirection(fallbackX, fallbackY, fallbackZ))
                {
                    fallbackX = launchX;
                    fallbackY = launchY;
                    fallbackZ = launchZ;
                }
                ComputeEntryAxis(fallbackX, fallbackY, fallbackZ, upX, upY, upZ,
                    out axisX, out axisY, out axisZ);
                return;
            }
            ComputeEntryAxis(launchX, launchY, launchZ, upX, upY, upZ,
                out axisX, out axisY, out axisZ);
        }

        private static bool TryNormalizeDirection(
            float x, float y, float z,
            out float nx, out float ny, out float nz)
        {
            nx = x;
            ny = y;
            nz = z;
            if (!IsValidDirection(x, y, z))
                return false;
            double lengthSq = (double)x * x + (double)y * y + (double)z * z;
            double length = Math.Sqrt(lengthSq);
            if (double.IsNaN(length) || double.IsInfinity(length) || length <= 0.0)
                return false;
            float rx = (float)(x / length);
            float ry = (float)(y / length);
            float rz = (float)(z / length);
            if (!IsFiniteVector(rx, ry, rz))
                return false;
            nx = rx;
            ny = ry;
            nz = rz;
            return true;
        }

        private static bool TryNormalizeDirection(
            float x, float y, float z,
            out double nx, out double ny, out double nz)
        {
            nx = 0.0;
            ny = 0.0;
            nz = 0.0;
            if (!IsValidDirection(x, y, z))
                return false;
            double lengthSq = (double)x * x + (double)y * y + (double)z * z;
            double length = Math.Sqrt(lengthSq);
            if (double.IsNaN(length) || double.IsInfinity(length) || length <= 0.0)
                return false;
            nx = x / length;
            ny = y / length;
            nz = z / length;
            return !double.IsNaN(nx) && !double.IsNaN(ny) && !double.IsNaN(nz) &&
                !double.IsInfinity(nx) && !double.IsInfinity(ny) && !double.IsInfinity(nz);
        }

        // Keeps a multiplier finite and between 1x and the supplied finite safety ceiling.
        // NaN and negative values fall back to 1x; values above the ceiling stop at the ceiling.
        public static float ClampMultiplier(float multiplier, float maxMultiplier)
        {
            float max = SanitizeMaxMultiplier(maxMultiplier);
            if (float.IsNaN(multiplier) || float.IsNegativeInfinity(multiplier) || multiplier < 1f)
                return 1f;
            if (float.IsPositiveInfinity(multiplier) || multiplier > max)
                return max;
            return multiplier;
        }

        // Keeps a scalar speed finite and between 0 and maxSpeed. NaN/negative values become 0;
        // values above the ceiling (including +Infinity) stop at the ceiling.
        public static float ClampSpeed(float speed, float maxSpeed)
        {
            if (!IsFinite(maxSpeed) || maxSpeed <= 0f)
                return 0f;
            if (float.IsPositiveInfinity(speed) || speed >= maxSpeed)
                return maxSpeed;
            if (float.IsNaN(speed) || float.IsNegativeInfinity(speed) || speed <= 0f)
                return 0f;
            return speed;
        }

        // Player launch speed = base 600 * finite clamped multiplier, capped at the player safety
        // ceiling. A NaN multiplier degrades to 1x; values above the player ceiling stop at it.
        public static float ComputePlayerLaunchSpeed(float multiplier)
        {
            float safeMultiplier = ClampMultiplier(multiplier, MaxPlayerMultiplier);
            double speed = (double)PlayerBaseLaunchSpeed * safeMultiplier;
            if (double.IsNaN(speed) || double.IsInfinity(speed))
                return PlayerMaxLaunchSpeed;
            return ClampSpeed((float)speed, PlayerMaxLaunchSpeed);
        }

        // Computes a safe player launch velocity from the launch direction and multiplier. Returns
        // false when the direction or result is non-finite/zero; callers must not write velocity
        // in that case.
        public static bool TryComputePlayerLaunchVelocity(
            float forwardX, float forwardY, float forwardZ, float multiplier,
            out float velocityX, out float velocityY, out float velocityZ)
        {
            velocityX = 0f;
            velocityY = 0f;
            velocityZ = 0f;
            if (!IsFiniteVector(forwardX, forwardY, forwardZ))
                return false;

            float speed = ComputePlayerLaunchSpeed(multiplier);
            if (!IsFinite(speed) || speed <= 0f)
                return false;

            double lengthSq = (double)forwardX * forwardX + (double)forwardY * forwardY + (double)forwardZ * forwardZ;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq) || lengthSq <= 1e-12)
                return false;

            double scale = speed / Math.Sqrt(lengthSq);
            double vx = forwardX * scale;
            double vy = forwardY * scale;
            double vz = forwardZ * scale;
            float fx = (float)vx;
            float fy = (float)vy;
            float fz = (float)vz;
            if (!IsFiniteVector(fx, fy, fz))
                return false;

            velocityX = fx;
            velocityY = fy;
            velocityZ = fz;
            return true;
        }

        // Scales a launch vector (e.g. Accelerator._accelerationForce) and clamps its magnitude
        // to maxMagnitude so the resulting launch speed stays finite and inside the safety limit.
        // Returns false when any input is non-finite or the result cannot be represented finitely.
        public static bool TryScaleLaunchVector(
            float x, float y, float z, float scale, float maxMagnitude,
            out float outX, out float outY, out float outZ)
        {
            outX = 0f;
            outY = 0f;
            outZ = 0f;
            if (!IsFiniteVector(x, y, z) || !IsFinite(scale) || scale < 0f)
                return false;
            if (!IsFinite(maxMagnitude) || maxMagnitude <= 0f)
                return false;

            double sx = (double)x * scale;
            double sy = (double)y * scale;
            double sz = (double)z * scale;
            double lengthSq = sx * sx + sy * sy + sz * sz;
            if (double.IsNaN(lengthSq) || double.IsInfinity(lengthSq))
                return false;
            double length = Math.Sqrt(lengthSq);
            if (double.IsNaN(length) || double.IsInfinity(length))
                return false;
            if (length > maxMagnitude)
            {
                double factor = maxMagnitude / length;
                sx *= factor;
                sy *= factor;
                sz *= factor;
            }

            float fx = (float)sx;
            float fy = (float)sy;
            float fz = (float)sz;
            if (!IsFiniteVector(fx, fy, fz))
                return false;

            outX = fx;
            outY = fy;
            outZ = fz;
            return true;
        }

        // Direction stored on a new state; invalid directions clear the previous one so a stale
        // direction can never be reused.
        public static RelayBoostState WithLastDirection(RelayBoostState state, float dirX, float dirY, float dirZ)
        {
            if (IsValidDirection(dirX, dirY, dirZ))
            {
                state.LastDirX = dirX;
                state.LastDirY = dirY;
                state.LastDirZ = dirZ;
            }
            else
            {
                state.LastDirX = 0f;
                state.LastDirY = 0f;
                state.LastDirZ = 0f;
            }
            return state;
        }

        public static bool IsValidDirection(float x, float y, float z)
        {
            if (!IsFiniteVector(x, y, z))
                return false;
            double lengthSq = (double)x * x + (double)y * y + (double)z * z;
            return !double.IsNaN(lengthSq) && !double.IsInfinity(lengthSq) && lengthSq > 1e-8;
        }

        // True when the current device lies ahead of the previous launch device along the
        // previous launch direction. The near-zero fallback is only valid in this forward order;
        // in reversed order (B launched first, A behind B later) A must not double.
        public static bool IsDeviceAheadOfPreviousLaunch(
            RelayBoostState previous,
            float previousX, float previousY, float previousZ,
            float currentX, float currentY, float currentZ)
        {
            if (!previous.HasRecord || !IsValidDirection(previous.LastDirX, previous.LastDirY, previous.LastDirZ))
                return false;
            if (!IsFiniteVector(previousX, previousY, previousZ) ||
                !IsFiniteVector(currentX, currentY, currentZ))
                return false;
            double dx = (double)currentX - previousX;
            double dy = (double)currentY - previousY;
            double dz = (double)currentZ - previousZ;
            double dirLengthSq = (double)previous.LastDirX * previous.LastDirX
                + (double)previous.LastDirY * previous.LastDirY
                + (double)previous.LastDirZ * previous.LastDirZ;
            if (dirLengthSq <= 0.0 || double.IsNaN(dirLengthSq) || double.IsInfinity(dirLengthSq))
                return false;
            double projection = (dx * previous.LastDirX + dy * previous.LastDirY + dz * previous.LastDirZ)
                / Math.Sqrt(dirLengthSq);
            return !double.IsNaN(projection) && !double.IsInfinity(projection) && projection > 0.0;
        }

        // True when the previous launch direction may stand in for a missing entry velocity:
        // the previous launch was by another large device within the recent window AND the
        // current device is ahead of the previous device along that launch direction.
        public static bool CanUseRecentLaunchDirection(
            RelayBoostState previous, int deviceId, float now,
            float previousDeviceX, float previousDeviceY, float previousDeviceZ,
            float currentDeviceX, float currentDeviceY, float currentDeviceZ)
        {
            if (!previous.HasRecord || !previous.LastWasLarge || previous.LastDeviceId == deviceId)
                return false;
            if (!IsFinite(now) || !IsFinite(previous.LastLaunchTime))
                return false;
            float elapsed = now - previous.LastLaunchTime;
            if (elapsed < 0f || elapsed > RecentLaunchWindowSeconds)
                return false;
            if (!IsValidDirection(previous.LastDirX, previous.LastDirY, previous.LastDirZ))
                return false;
            return IsDeviceAheadOfPreviousLaunch(
                previous,
                previousDeviceX, previousDeviceY, previousDeviceZ,
                currentDeviceX, currentDeviceY, currentDeviceZ);
        }

        // Chooses the previous device center for a launch decision. A previous device whose
        // geometry cannot be resolved falls back to the current device center (same as having
        // no record) instead of the zero vector returned by a failed lookup.
        public static void ResolvePreviousDeviceCenter(
            bool previousFound,
            float foundX, float foundY, float foundZ,
            float currentX, float currentY, float currentZ,
            out float previousX, out float previousY, out float previousZ)
        {
            if (previousFound)
            {
                previousX = foundX;
                previousY = foundY;
                previousZ = foundZ;
                return;
            }
            previousX = currentX;
            previousY = currentY;
            previousZ = currentZ;
        }

        // Resolves the entry dot for one launch. Normal or head-on velocities use the sampled
        // velocity directly. Only a near-zero velocity falls back to the previous launch
        // direction, and only when the current device is ahead of the previous launch device.
        public static float ResolveEntryDot(
            RelayBoostState previous,
            int deviceId,
            float now,
            float previousDeviceX, float previousDeviceY, float previousDeviceZ,
            float currentDeviceX, float currentDeviceY, float currentDeviceZ,
            float velocityX, float velocityY, float velocityZ,
            float launchX, float launchY, float launchZ,
            out bool usedLastDirection)
        {
            usedLastDirection = false;
            float dot = ComputeRearDot(velocityX, velocityY, velocityZ, launchX, launchY, launchZ);

            bool nearZero;
            if (!IsFiniteVector(velocityX, velocityY, velocityZ))
            {
                nearZero = true;
            }
            else
            {
                double speedSq = (double)velocityX * velocityX
                    + (double)velocityY * velocityY
                    + (double)velocityZ * velocityZ;
                double threshold = (double)NearZeroEntrySpeed * NearZeroEntrySpeed;
                nearZero = double.IsNaN(speedSq) || double.IsInfinity(speedSq) || speedSq <= threshold;
            }
            if (!nearZero)
                return dot;
            if (!CanUseRecentLaunchDirection(
                    previous, deviceId, now,
                    previousDeviceX, previousDeviceY, previousDeviceZ,
                    currentDeviceX, currentDeviceY, currentDeviceZ) ||
                !IsValidDirection(launchX, launchY, launchZ))
                return dot;

            float fallback = ComputeRearDot(
                previous.LastDirX, previous.LastDirY, previous.LastDirZ,
                launchX, launchY, launchZ);
            if (!IsFinite(fallback))
                return dot;
            usedLastDirection = true;
            return fallback;
        }

        // Upccelerator-only entry dot: when the previous launch was another large accelerator
        // within UpcceleratorLargeDirectionWindowSeconds, the entry dot is the larger of the
        // sampled velocity dot and the dot of the large accelerator's actual launch direction
        // against the Upccelerator entry axis. The 0.5 rear threshold still applies, so a large
        // launch from the front or side does not inherit. Other facilities keep ResolveEntryDot.
        public static float ResolveUpcceleratorEntryDot(
            RelayBoostState previous,
            int deviceId,
            float now,
            float velocityDot,
            bool velocityUsedLastDirection,
            float axisX, float axisY, float axisZ,
            out bool usedLastDirection)
        {
            usedLastDirection = velocityUsedLastDirection;
            if (!previous.HasRecord || !previous.LastWasLarge || previous.LastDeviceId == deviceId)
                return velocityDot;
            if (!IsFinite(now) || !IsFinite(previous.LastLaunchTime))
                return velocityDot;
            float elapsed = now - previous.LastLaunchTime;
            if (elapsed < 0f || elapsed > UpcceleratorLargeDirectionWindowSeconds)
                return velocityDot;
            if (float.IsNaN(previous.Boost) || previous.Boost < 1f)
                return velocityDot;
            if (!IsValidDirection(previous.LastDirX, previous.LastDirY, previous.LastDirZ))
                return velocityDot;
            float lastDirectionDot = ComputeRearDot(
                previous.LastDirX, previous.LastDirY, previous.LastDirZ,
                axisX, axisY, axisZ);
            if (!IsFinite(lastDirectionDot))
                return velocityDot;
            if (!IsFinite(velocityDot) || lastDirectionDot > velocityDot)
            {
                usedLastDirection = true;
                return lastDirectionDot;
            }
            return velocityDot;
        }

        // A device that was last launched by the entity is treated as already processed until
        // another device launches, which prevents same-device float recounts and ping-pong.
        public static bool HasProcessedSinceLastLaunch(RelayBoostState previous, int deviceId)
        {
            return previous.HasRecord && previous.LastDeviceId == deviceId;
        }

        // Catch-up eligibility for a candidate device: a device that already processed the
        // entity since the last launch is skipped; otherwise crossing its centre plane is enough
        // to evaluate a launch (the relay rules still decide the multiplier).
        public static bool CanCatchUpLaunchDevice(RelayBoostState previous, int deviceId)
        {
            return !HasProcessedSinceLastLaunch(previous, deviceId);
        }

        // Item catch-up eligibility mirrors the vanilla Accelerator.OnTriggerEnter object filters
        // (via Accelerator.CanLaunchObject: Vacuumable, Identifiable, type group, excluded type)
        // plus the gadget enabled and item active states, and rejects items held by the player or
        // captive in a vacuum. Items merely launched are allowed: they are the catch-up targets.
        public static bool IsItemCatchUpEligible(
            bool deviceActive,
            bool itemActive,
            bool vanillaAcceptsObject,
            bool held,
            bool captive)
        {
            return deviceActive && itemActive && vanillaAcceptsObject && !held && !captive;
        }

        // Centre-plane crossing for a sphere/capsule centre path. The plane passes through the
        // device trigger sphere centre with normal = the device launch direction. The entity
        // centre must start clearly behind (side < -epsilon) and end in front (side > 0) or
        // arrive on the plane within epsilon (a fixed step can land exactly on or one ulp
        // before the plane). The crossing point is checked against the closest point on the
        // entity capsule axis (halfAxis = capsule half segment, zero for a sphere) using
        // triggerRadius + entityRadius.
        public static bool TryCenterPlaneCrossing(
            float p0x, float p0y, float p0z,
            float p1x, float p1y, float p1z,
            float cx, float cy, float cz,
            float nx, float ny, float nz,
            float halfAxisX, float halfAxisY, float halfAxisZ,
            float combinedRadius,
            out float t, out float hitX, out float hitY, out float hitZ,
            out float lateralDistance)
        {
            t = -1f;
            hitX = 0f;
            hitY = 0f;
            hitZ = 0f;
            lateralDistance = float.PositiveInfinity;
            if (!IsFiniteVector(p0x, p0y, p0z) || !IsFiniteVector(p1x, p1y, p1z) ||
                !IsFiniteVector(cx, cy, cz) || !IsFiniteVector(nx, ny, nz) ||
                !IsFiniteVector(halfAxisX, halfAxisY, halfAxisZ) ||
                !IsFinite(combinedRadius) || combinedRadius < 0f)
                return false;

            double normalLengthSq = (double)nx * nx + (double)ny * ny + (double)nz * nz;
            if (double.IsNaN(normalLengthSq) || double.IsInfinity(normalLengthSq) || normalLengthSq <= 1e-12)
                return false;
            double invNormal = 1.0 / Math.Sqrt(normalLengthSq);
            double ux = nx * invNormal;
            double uy = ny * invNormal;
            double uz = nz * invNormal;

            double s0 = ((double)p0x - cx) * ux + ((double)p0y - cy) * uy + ((double)p0z - cz) * uz;
            double s1 = ((double)p1x - cx) * ux + ((double)p1y - cy) * uy + ((double)p1z - cz) * uz;
            double epsilon = PlaneCrossingEpsilon;
            if (!(s0 < -epsilon) || !(s1 > -epsilon))
                return false;

            double span = s1 - s0;
            if (span <= 0.0 || double.IsNaN(span) || double.IsInfinity(span))
                return false;
            double tHit = -s0 / span;
            if (tHit < 0.0 || double.IsNaN(tHit) || double.IsInfinity(tHit))
                return false;
            if (tHit > 1.0)
                tHit = 1.0;

            double hx = p0x + ((double)p1x - p0x) * tHit;
            double hy = p0y + ((double)p1y - p0y) * tHit;
            double hz = p0z + ((double)p1z - p0z) * tHit;

            // Closest point on the entity capsule axis segment [hit - halfAxis, hit + halfAxis].
            double ax = hx - halfAxisX;
            double ay = hy - halfAxisY;
            double az = hz - halfAxisZ;
            double sx = 2.0 * halfAxisX;
            double sy = 2.0 * halfAxisY;
            double sz = 2.0 * halfAxisZ;
            double segLenSq = sx * sx + sy * sy + sz * sz;
            double qx = cx;
            double qy = cy;
            double qz = cz;
            if (segLenSq > 1e-18)
            {
                double u = ((qx - ax) * sx + (qy - ay) * sy + (qz - az) * sz) / segLenSq;
                if (u < 0.0) u = 0.0;
                else if (u > 1.0) u = 1.0;
                ax += sx * u;
                ay += sy * u;
                az += sz * u;
            }
            double dx = qx - ax;
            double dy = qy - ay;
            double dz = qz - az;
            double distSq = dx * dx + dy * dy + dz * dz;
            if (double.IsNaN(distSq) || double.IsInfinity(distSq) || distSq < 0.0)
                return false;
            double dist = Math.Sqrt(distSq);
            if (dist > combinedRadius)
                return false;

            hitX = (float)hx;
            hitY = (float)hy;
            hitZ = (float)hz;
            lateralDistance = (float)dist;
            t = (float)tHit;
            return IsFiniteVector(hitX, hitY, hitZ);
        }

        public static bool IsQueuedEntryStale(long queuedEntrySerial, long currentLaunchSerial)
        {
            return queuedEntrySerial < currentLaunchSerial;
        }

        // What to do when vanilla Accelerator.FixedUpdate calls LaunchObject for a queued body.
        // - A queue entry from before a catch-up launch by the same device, or a same-device
        //   re-trigger within the recent window (vanilla teleports the body to the trigger
        //   centre), is a duplicate of the launch that just happened.
        // - A stale queue entry from before another device's launch with a near-zero sampled
        //   velocity must not overwrite the relay record at 1x. If the current device lies
        //   ahead of the previous launch device along the previous launch direction, skip it
        //   and let centre-plane catch-up launch this device once the body actually crosses.
        //   If it lies behind (reversed order), waiting for a crossing would never happen, so
        //   launch now at 1x (ResolveEntryDot refuses the near-zero fallback behind it).
        // Vanilla FixedUpdate still drains its queue after a skip, so the body cannot remain
        // stuck there.
        public static RelayQueuedLaunchAction DecideQueuedLaunch(
            RelayBoostState previous,
            int deviceId,
            float entrySpeed,
            long queuedEntrySerial,
            long currentLaunchSerial,
            float now,
            bool deviceAheadOfPreviousLaunch)
        {
            bool stale = IsQueuedEntryStale(queuedEntrySerial, currentLaunchSerial);
            if (previous.HasRecord && previous.LastDeviceId == deviceId)
            {
                if (stale)
                    return RelayQueuedLaunchAction.SkipDuplicate;
                bool recent = IsFinite(now) && IsFinite(previous.LastLaunchTime) &&
                    now >= previous.LastLaunchTime &&
                    now - previous.LastLaunchTime <= RecentLaunchWindowSeconds;
                if (recent)
                    return RelayQueuedLaunchAction.SkipDuplicate;
            }
            bool nearZero = !IsFinite(entrySpeed) || entrySpeed <= NearZeroEntrySpeed;
            if (stale && nearZero && deviceAheadOfPreviousLaunch)
                return RelayQueuedLaunchAction.SkipStaleWaitCatchUp;
            return RelayQueuedLaunchAction.Launch;
        }

        // A segment is discontinuous (teleport/reset) when any input is non-finite or when its
        // length exceeds max(previous speed, current speed) * deltaTime * factor + slack.
        // Direction is not checked; small displacements below the slack always pass.
        public static bool IsDiscontinuousSegment(
            float dx, float dy, float dz,
            float previousVx, float previousVy, float previousVz,
            float currentVx, float currentVy, float currentVz,
            float deltaTime)
        {
            if (!IsFiniteVector(dx, dy, dz) ||
                !IsFiniteVector(previousVx, previousVy, previousVz) ||
                !IsFiniteVector(currentVx, currentVy, currentVz) ||
                !IsFinite(deltaTime) || deltaTime <= 0f)
                return true;
            double distSq = (double)dx * dx + (double)dy * dy + (double)dz * dz;
            double previousSq = (double)previousVx * previousVx + (double)previousVy * previousVy + (double)previousVz * previousVz;
            double currentSq = (double)currentVx * currentVx + (double)currentVy * currentVy + (double)currentVz * currentVz;
            if (double.IsNaN(distSq) || double.IsInfinity(distSq) || distSq < 0.0 ||
                double.IsNaN(previousSq) || double.IsInfinity(previousSq) || previousSq < 0.0 ||
                double.IsNaN(currentSq) || double.IsInfinity(currentSq) || currentSq < 0.0)
                return true;
            double speed = Math.Max(Math.Sqrt(previousSq), Math.Sqrt(currentSq));
            double limit = speed * deltaTime * DiscontinuitySpeedFactor + DiscontinuitySlack;
            if (double.IsNaN(limit) || double.IsInfinity(limit))
                return true;
            // 1e-4 absorbs float rounding of the limit so a displacement exactly at the bound
            // is not rejected by rounding noise.
            return Math.Sqrt(distSq) > limit + 1e-4;
        }

        // Filter exit selection shared by FilterAccelerator.Route and the catch-up launch: the
        // side exit is used only when a filter type is set, the actor matches it, and the side
        // exit exists; otherwise the straight exit is used.
        public static bool SelectFilterSide(bool hasFilterType, bool actorMatchesFilterType, bool hasSideExit)
        {
            return hasFilterType && actorMatchesFilterType && hasSideExit;
        }

        // Three-way exit selection: swapping selects the second exit. The exit is allocated when
        // the item is actually queued (or on a successful catch-up), not when LaunchObject runs.
        public static bool SelectTriSecondary(bool swapping)
        {
            return swapping;
        }

        // Catch-up keeps the exit the item was already queued on; an item that was not queued
        // uses the current swapping allocation.
        public static bool TriCatchUpSecondary(bool swapping, bool queuedOnFirst, bool queuedOnSecond)
        {
            if (queuedOnFirst)
                return false;
            if (queuedOnSecond)
                return true;
            return SelectTriSecondary(swapping);
        }

        // Normal enqueue allocates the exit only when the accelerator actually queued the item.
        public static bool TriSwappingAfterEnqueue(bool swapping, bool enqueued)
        {
            return enqueued ? !swapping : swapping;
        }

        // A skipped queued launch returns the allocation made when the item was enqueued.
        public static bool TriSwappingAfterSkippedLaunch(bool swapping)
        {
            return !swapping;
        }

        // Catch-up: an already-queued item keeps its allocated exit on success and returns it
        // once on failure (its queue entry was removed). An item that was not queued allocates
        // an exit only on success.
        public static bool TriSwappingAfterCatchUp(bool swapping, bool wasQueued, bool launchSucceeded)
        {
            if (wasQueued)
                return launchSucceeded ? swapping : !swapping;
            return launchSucceeded ? !swapping : swapping;
        }

        // A closed (or unsynced) vacuum takes part in centre-plane catch-up only while its
        // vanilla entry trigger is enabled. An open vacuum is launched by suction instead.
        public static bool CanCatchUpClosedVacuum(bool closedForRules, bool entryTriggerEnabled)
        {
            return closedForRules && entryTriggerEnabled;
        }

        // An open vacuum launches by suction instead of the centre-plane path. Its launch counts
        // as a rear entry only when the entity's previous launch was a large accelerator still
        // inside the relay window; the window is measured from that large launch and suction
        // does not refresh it. This exception applies only to open vacuums.
        public static bool TreatOpenVacuumAsRearEntry(bool openVacuum, RelayBoostState previous, float now)
        {
            return openVacuum && previous.LastWasLarge && IsLive(previous, now);
        }

        // Cheap broadphase before the exact centre-plane crossing: any segment point is within
        // half the segment length of the midpoint, so a sphere that can touch the segment must
        // have its centre within radius + halfLength of the midpoint. Non-finite input is
        // accepted here and left to the exact crossing test.
        public static bool SegmentMayOverlapSphere(
            float p0x, float p0y, float p0z,
            float p1x, float p1y, float p1z,
            float cx, float cy, float cz,
            float radius)
        {
            if (!IsFiniteVector(p0x, p0y, p0z) || !IsFiniteVector(p1x, p1y, p1z) ||
                !IsFiniteVector(cx, cy, cz) || !IsFinite(radius) || radius < 0f)
                return true;
            double dx = (double)p1x - p0x;
            double dy = (double)p1y - p0y;
            double dz = (double)p1z - p0z;
            double length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double mx = ((double)p0x + p1x) * 0.5 - cx;
            double my = ((double)p0y + p1y) * 0.5 - cy;
            double mz = ((double)p0z + p1z) * 0.5 - cz;
            double reach = radius + length * 0.5;
            double distanceSq = mx * mx + my * my + mz * mz;
            double reachSq = reach * reach;
            if (double.IsNaN(length) || double.IsNaN(distanceSq) || double.IsNaN(reachSq) ||
                double.IsInfinity(length) || double.IsInfinity(distanceSq) || double.IsInfinity(reachSq))
                return true;
            return distanceSq <= reachSq;
        }

        // Effective radius = trigger sphere radius + entity radius. Returns -1 when invalid.
        public static float ComputeEffectiveRadius(float sphereRadius, float entityRadius)
        {
            if (!IsFinite(sphereRadius) || !IsFinite(entityRadius) || sphereRadius < 0f || entityRadius < 0f)
                return -1f;
            double sum = (double)sphereRadius + entityRadius;
            if (double.IsNaN(sum) || double.IsInfinity(sum) || sum > 1e6)
                return -1f;
            return (float)sum;
        }

        // World radius of a scaled sphere collider uses the largest absolute scale component.
        public static float ScaleRadius(float localRadius, float scaleX, float scaleY, float scaleZ)
        {
            if (!IsFinite(localRadius) || localRadius < 0f)
                return -1f;
            if (!IsFiniteVector(scaleX, scaleY, scaleZ))
                return localRadius;
            double maxScale = Math.Max(
                Math.Abs((double)scaleX),
                Math.Max(Math.Abs((double)scaleY), Math.Abs((double)scaleZ)));
            double result = (double)localRadius * maxScale;
            if (double.IsNaN(result) || double.IsInfinity(result) || result > 1e6)
                return localRadius;
            return (float)result;
        }

        private static float SanitizeMaxMultiplier(float maxMultiplier)
        {
            if (!IsFinite(maxMultiplier) || maxMultiplier < 1f)
                return 1f;
            return maxMultiplier;
        }

        private static float NextBoost(float boost, float maxMultiplier)
        {
            float max = SanitizeMaxMultiplier(maxMultiplier);
            if (float.IsNaN(boost) || boost < 1f)
                boost = 1f;
            if (float.IsPositiveInfinity(boost) || boost >= max)
                return max;
            double doubled = (double)boost * 2.0;
            if (double.IsNaN(doubled) || double.IsInfinity(doubled) || doubled >= max)
                return max;
            float result = (float)doubled;
            return IsFinite(result) ? result : max;
        }
    }
}
