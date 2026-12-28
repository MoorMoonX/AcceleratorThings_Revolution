using System;
using System.Collections.Generic;

namespace AcceleratorThings
{
    public enum DeviceSoundRole
    {
        Item = 0,
        Player = 1,
    }

    public enum DeviceSoundSource
    {
        Accelerator = 0, // the launching Accelerator's original _itemAcceleratedCue
        Impact = 1,      // original CannonFire cue (gadget_cannon_fire_01..03)
    }

    public struct DeviceSoundLayerSpec
    {
        public DeviceSoundSource Source;
        public float VolumeScale;
        public float PitchScale;
    }

    public struct DeviceSoundProfile
    {
        public DeviceSoundLayerSpec Primary;
        public DeviceSoundLayerSpec Overlay;
        public bool HasOverlay;
        public float MaxDistanceScale;
    }

    public struct DeviceSoundCueValues
    {
        public bool Valid;
        public float VolumeMin;
        public float VolumeMax;
        public float PitchMin;
        public float PitchMax;
        public float MinDistance;
        public float MaxDistance;
        public int MaxInstances;
        public bool Loops;
        public bool Spatial3D;
        public bool ForceLinearFalloff;
    }

    public struct VacuumRunCandidate
    {
        public int Id;
        public float Distance;
    }

    // Every volume, pitch, distance and concurrency number for the device sounds lives here.
    public static class DeviceSoundTuning
    {
        // Large accelerator: fixed Mixed style. Stacking raises pitch per level, capped at
        // level 5. Volume and distance never change with level; only the role (item/player)
        // changes them slightly.
        public const int MaxLevel = 5;
        public const float LevelPitchStep = 0.06f; // multiplicative: 1.00, 1.06, 1.12, 1.18, 1.24
        public const float SingleUnitMaxDistanceGain = 1.10f; // 20m -> 22m
        public const float PlayerVolumeGain = 1.15f;       // player variant slightly more noticeable
        public const float PlayerMaxDistanceGain = 1.05f;  // 22m -> 23.1m

        // Mixed layers (applied to the cloned source cue's own Volume/Pitch).
        public const float MixedBassVolumeScale = 0.88f;
        public const float MixedBassPitchScale = 0.45f;
        public const float MixedImpactVolumeScale = 0.22f;
        public const float MixedImpactPitchScale = 0.85f;

        // Concurrency: SECTR counts MaxInstances separately per cue instance (each level clone
        // is its own key), so every clone gets MaxInstancesPerClone. There are
        // Roles * Levels * Layers clones, which bounds the sum of simultaneous instances.
        public const int MaxLayerCount = 2;
        public const int LevelCount = 5;
        public const int RoleCount = 2;
        public const int MaxInstancesPerClone = 1;
        public const int AggregateMaxInstances = RoleCount * LevelCount * MaxLayerCount * MaxInstancesPerClone;

        // Vacuum ejection: fixed original VacAcquire cue, non-looping. Its pitch comes from
        // VacAcquire; volume, distance, falloff and MaxInstances are copied from the device's
        // original Accelerator cue so it is as loud and carries as far as the vanilla launch.
        public const float VacuumPitchScale = 1.0f;
        public const bool VacuumLoops = false;
        public const bool VacuumSpatial3D = true;

        // Reverse-direction and suction-switch button: fixed original ButtonPressLow cue.
        // Linear falloff reaches zero at MaxDistance = 10 m so it is inaudible further away.
        public const float ButtonVolumeScale = 0.30f;
        public const float ButtonPitchScale = 1.0f;
        public const float ButtonMinDistance = 1f;
        public const float ButtonMaxDistance = 10f;
        public const int ButtonMaxInstances = 2;
        public const bool ButtonLoops = false;
        public const bool ButtonSpatial3D = true;

        // Continuous vacuum run loop, cloned from the original VacRun cue. The clone's own
        // values are scaled by these fixed factors; the copy loops, is 3D and has linear falloff.
        public const float VacuumRunVolumeScale = 0.15f;
        public const float VacuumRunPitchScale = 0.75f;
        public const float VacuumRunMaxDistance = 5f;
        public const float VacuumRunMinDistance = 1f;
        public const int VacuumRunMaxInstances = 2;
        public const bool VacuumRunLoops = true;
        public const bool VacuumRunSpatial3D = true;
        public const float VacuumRunCheckIntervalSeconds = 0.25f;
        public const float VacuumRunHysteresisMeters = 1f;

        public const string AcceleratorCueName = "Accelerator";
        public const string ImpactCueName = "CannonFire";
        public const string VacRunCueName = "VacRun";
        public const string VacAcquireCueName = "VacAcquire";
        public const string ButtonPressLowCueName = "ButtonPressLow";
    }

    public static class DeviceSoundRules
    {
        // Relay multiplier -> sound level 1..5. 1x=1, 2x=2, 4x=3, 8x=4, 16x and above=5.
        public static int LevelFromMultiplier(float multiplier)
        {
            if (float.IsNaN(multiplier) || float.IsNegativeInfinity(multiplier) || multiplier <= 1f)
                return 1;
            if (float.IsPositiveInfinity(multiplier))
                return DeviceSoundTuning.MaxLevel;
            double level = Math.Floor(Math.Log(multiplier, 2.0)) + 1.0;
            if (double.IsNaN(level) || level < 1.0)
                return 1;
            if (level >= DeviceSoundTuning.MaxLevel)
                return DeviceSoundTuning.MaxLevel;
            return (int)level;
        }

        public static int ClampLevel(int level)
        {
            if (level < 1)
                return 1;
            if (level > DeviceSoundTuning.MaxLevel)
                return DeviceSoundTuning.MaxLevel;
            return level;
        }

        public static float LevelPitchScale(int level)
        {
            int clamped = ClampLevel(level);
            return 1f + DeviceSoundTuning.LevelPitchStep * (clamped - 1);
        }

        // Large accelerator profile: fixed Mixed (bass Accelerator layer + lighter Impact layer).
        public static DeviceSoundProfile GetProfile(DeviceSoundRole role, int level)
        {
            float pitch = LevelPitchScale(level);
            float roleVolume = role == DeviceSoundRole.Player ? DeviceSoundTuning.PlayerVolumeGain : 1f;
            float distanceScale = DeviceSoundTuning.SingleUnitMaxDistanceGain *
                (role == DeviceSoundRole.Player ? DeviceSoundTuning.PlayerMaxDistanceGain : 1f);

            DeviceSoundProfile profile = new DeviceSoundProfile();
            profile.MaxDistanceScale = distanceScale;
            profile.Primary = new DeviceSoundLayerSpec
            {
                Source = DeviceSoundSource.Accelerator,
                VolumeScale = DeviceSoundTuning.MixedBassVolumeScale * roleVolume,
                PitchScale = DeviceSoundTuning.MixedBassPitchScale * pitch,
            };
            profile.Overlay = new DeviceSoundLayerSpec
            {
                Source = DeviceSoundSource.Impact,
                VolumeScale = DeviceSoundTuning.MixedImpactVolumeScale * roleVolume,
                PitchScale = DeviceSoundTuning.MixedImpactPitchScale * pitch,
            };
            profile.HasOverlay = true;
            return profile;
        }

        public static DeviceSoundLayerSpec GetLayerSpec(DeviceSoundRole role, int level, int layerIndex)
        {
            DeviceSoundProfile profile = GetProfile(role, level);
            if (layerIndex == 1)
                return profile.Overlay;
            return profile.Primary;
        }

        public static int MakeBigCloneKey(DeviceSoundRole role, int level, int layerIndex)
        {
            int safeRole = role == DeviceSoundRole.Player ? 1 : 0;
            int safeLevel = ClampLevel(level) - 1;
            int safeLayer = layerIndex == 1 ? 1 : 0;
            return ((safeRole * DeviceSoundTuning.LevelCount + safeLevel) * DeviceSoundTuning.MaxLayerCount) + safeLayer;
        }

        // Turns a source cue's original Volume/Pitch/Distance into the clone's values. Volume and
        // distance depend only on role; pitch additionally includes the level scale.
        public static DeviceSoundCueValues ComputeCueValues(
            DeviceSoundLayerSpec layer,
            float maxDistanceScale,
            float baseVolumeMin,
            float baseVolumeMax,
            float basePitchMin,
            float basePitchMax,
            float baseMinDistance,
            float baseMaxDistance,
            int maxInstances)
        {
            DeviceSoundCueValues values = new DeviceSoundCueValues();
            if (!IsFinite(layer.VolumeScale) || layer.VolumeScale < 0f ||
                !IsFinite(layer.PitchScale) || layer.PitchScale <= 0f ||
                !IsFinite(maxDistanceScale) || maxDistanceScale < 0f ||
                maxInstances < 1)
                return values;
            if (!IsFinite(baseVolumeMin) || !IsFinite(baseVolumeMax) ||
                baseVolumeMin < 0f || baseVolumeMax < 0f ||
                !IsFinite(basePitchMin) || !IsFinite(basePitchMax) ||
                basePitchMin <= 0f || basePitchMax <= 0f ||
                !IsFinite(baseMinDistance) || !IsFinite(baseMaxDistance) ||
                baseMinDistance < 0f || baseMaxDistance <= 0f)
                return values;

            values.VolumeMin = baseVolumeMin * layer.VolumeScale;
            values.VolumeMax = baseVolumeMax * layer.VolumeScale;
            values.PitchMin = basePitchMin * layer.PitchScale;
            values.PitchMax = basePitchMax * layer.PitchScale;
            values.MinDistance = baseMinDistance;
            values.MaxDistance = baseMaxDistance * maxDistanceScale;
            values.MaxInstances = maxInstances;
            values.Loops = false;
            values.Spatial3D = true;
            values.ForceLinearFalloff = false;
            if (!IsFinite(values.VolumeMin) || !IsFinite(values.VolumeMax) ||
                !IsFinite(values.PitchMin) || !IsFinite(values.PitchMax) ||
                !IsFinite(values.MinDistance) || !IsFinite(values.MaxDistance))
                return default(DeviceSoundCueValues);
            values.Valid = true;
            return values;
        }

        public static string GetVacuumEjectCueName()
        {
            return DeviceSoundTuning.VacAcquireCueName;
        }

        // Vacuum ejection keeps the VacAcquire pitch and takes volume, distance and MaxInstances
        // from the original Accelerator cue. The caller copies that cue's Falloff separately, so
        // ForceLinearFalloff stays false here.
        public static DeviceSoundCueValues ComputeVacuumCueValues(
            float basePitchMin,
            float basePitchMax,
            float acceleratorVolumeMin,
            float acceleratorVolumeMax,
            float acceleratorMinDistance,
            float acceleratorMaxDistance,
            int acceleratorMaxInstances)
        {
            DeviceSoundCueValues values = new DeviceSoundCueValues();
            if (!IsFinite(basePitchMin) || !IsFinite(basePitchMax) ||
                basePitchMin <= 0f || basePitchMax <= 0f ||
                !IsFinite(acceleratorVolumeMin) || !IsFinite(acceleratorVolumeMax) ||
                acceleratorVolumeMin < 0f || acceleratorVolumeMax < 0f ||
                !IsFinite(acceleratorMinDistance) || !IsFinite(acceleratorMaxDistance) ||
                acceleratorMinDistance < 0f || acceleratorMaxDistance <= 0f ||
                acceleratorMaxInstances < 1)
                return values;

            values.VolumeMin = acceleratorVolumeMin;
            values.VolumeMax = acceleratorVolumeMax;
            values.PitchMin = basePitchMin * DeviceSoundTuning.VacuumPitchScale;
            values.PitchMax = basePitchMax * DeviceSoundTuning.VacuumPitchScale;
            values.MinDistance = acceleratorMinDistance;
            values.MaxDistance = acceleratorMaxDistance;
            values.MaxInstances = acceleratorMaxInstances;
            values.Loops = DeviceSoundTuning.VacuumLoops;
            values.Spatial3D = DeviceSoundTuning.VacuumSpatial3D;
            values.ForceLinearFalloff = false;
            if (!IsFinite(values.VolumeMin) || !IsFinite(values.VolumeMax) ||
                !IsFinite(values.PitchMin) || !IsFinite(values.PitchMax) ||
                !IsFinite(values.MinDistance) || !IsFinite(values.MaxDistance))
                return default(DeviceSoundCueValues);
            values.Valid = true;
            return values;
        }

        public static string GetButtonCueName()
        {
            return DeviceSoundTuning.ButtonPressLowCueName;
        }

        public static DeviceSoundCueValues ComputeButtonCueValues(
            float baseVolumeMin,
            float baseVolumeMax,
            float basePitchMin,
            float basePitchMax)
        {
            DeviceSoundCueValues values = new DeviceSoundCueValues();
            if (!IsFinite(baseVolumeMin) || !IsFinite(baseVolumeMax) ||
                baseVolumeMin < 0f || baseVolumeMax < 0f ||
                !IsFinite(basePitchMin) || !IsFinite(basePitchMax) ||
                basePitchMin <= 0f || basePitchMax <= 0f)
                return values;

            values.VolumeMin = baseVolumeMin * DeviceSoundTuning.ButtonVolumeScale;
            values.VolumeMax = baseVolumeMax * DeviceSoundTuning.ButtonVolumeScale;
            values.PitchMin = basePitchMin * DeviceSoundTuning.ButtonPitchScale;
            values.PitchMax = basePitchMax * DeviceSoundTuning.ButtonPitchScale;
            values.MinDistance = DeviceSoundTuning.ButtonMinDistance;
            values.MaxDistance = DeviceSoundTuning.ButtonMaxDistance;
            values.MaxInstances = DeviceSoundTuning.ButtonMaxInstances;
            values.Loops = DeviceSoundTuning.ButtonLoops;
            values.Spatial3D = DeviceSoundTuning.ButtonSpatial3D;
            values.ForceLinearFalloff = true;
            if (!IsFinite(values.VolumeMin) || !IsFinite(values.VolumeMax) ||
                !IsFinite(values.PitchMin) || !IsFinite(values.PitchMax))
                return default(DeviceSoundCueValues);
            values.Valid = true;
            return values;
        }

        // The button sound plays once only when the request was accepted, the switch was
        // applied and the capture flush completed. Rejected requests (cooldown, co-op,
        // inactive, missing model) and failed switches never play it.
        public static bool ShouldPlayButtonFeedback(
            bool requestAccepted,
            bool switchApplied,
            bool captureFlushed)
        {
            return requestAccepted && switchApplied && captureFlushed;
        }

        public static DeviceSoundCueValues ComputeVacuumRunCueValues(
            float baseVolumeMin,
            float baseVolumeMax,
            float basePitchMin,
            float basePitchMax)
        {
            DeviceSoundCueValues values = new DeviceSoundCueValues();
            if (!IsFinite(baseVolumeMin) || !IsFinite(baseVolumeMax) ||
                baseVolumeMin < 0f || baseVolumeMax < 0f ||
                !IsFinite(basePitchMin) || !IsFinite(basePitchMax) ||
                basePitchMin <= 0f || basePitchMax <= 0f)
                return values;

            values.VolumeMin = baseVolumeMin * DeviceSoundTuning.VacuumRunVolumeScale;
            values.VolumeMax = baseVolumeMax * DeviceSoundTuning.VacuumRunVolumeScale;
            values.PitchMin = basePitchMin * DeviceSoundTuning.VacuumRunPitchScale;
            values.PitchMax = basePitchMax * DeviceSoundTuning.VacuumRunPitchScale;
            values.MinDistance = DeviceSoundTuning.VacuumRunMinDistance;
            values.MaxDistance = DeviceSoundTuning.VacuumRunMaxDistance;
            values.MaxInstances = DeviceSoundTuning.VacuumRunMaxInstances;
            values.Loops = DeviceSoundTuning.VacuumRunLoops;
            values.Spatial3D = DeviceSoundTuning.VacuumRunSpatial3D;
            values.ForceLinearFalloff = true;
            if (!IsFinite(values.VolumeMin) || !IsFinite(values.VolumeMax) ||
                !IsFinite(values.PitchMin) || !IsFinite(values.PitchMax) ||
                !IsFinite(values.MaxDistance))
                return default(DeviceSoundCueValues);
            values.Valid = true;
            return values;
        }

        // A run loop may play only while suction is open, the vacuum is active and a listener
        // position exists. Any false value stops the loop.
        public static bool IsVacuumRunEligible(bool suctionActive, bool activeAndEnabled, bool listenerAvailable)
        {
            return suctionActive && activeAndEnabled && listenerAvailable;
        }

        public static bool IsVacuumRunCheckDue(double now, double nextCheckTime)
        {
            if (double.IsNaN(now) || double.IsInfinity(now))
                return false;
            if (double.IsNaN(nextCheckTime) || double.IsInfinity(nextCheckTime))
                return true;
            return now >= nextCheckTime;
        }

        public static double GetNextVacuumRunCheckTime(double now)
        {
            return now + DeviceSoundTuning.VacuumRunCheckIntervalSeconds;
        }

        // Picks at most maxSlots eligible vacuums, nearest first. Already playing vacuums keep
        // their slot until a non-playing challenger is closer than the farthest selected one by
        // more than hysteresisMeters; this in/out buffer stops rapid start/stop swaps. The
        // candidates list is sorted in place (caller-owned scratch) and desiredIds is reused,
        // so the periodic check allocates nothing.
        public static void SelectVacuumRunSlots(
            List<VacuumRunCandidate> candidates,
            IReadOnlyList<int> activeIds,
            int maxSlots,
            float hysteresisMeters,
            List<int> desiredIds)
        {
            if (desiredIds == null)
                return;
            desiredIds.Clear();
            if (candidates == null || candidates.Count == 0 || maxSlots <= 0 || activeIds == null)
                return;

            float hysteresis = IsFinite(hysteresisMeters) && hysteresisMeters > 0f ? hysteresisMeters : 0f;
            CompactAndSortCandidates(candidates);
            int count = candidates.Count;

            // Keep eligible active loops first, then fill free slots with the nearest others.
            for (int i = 0; i < count && desiredIds.Count < maxSlots; i++)
            {
                if (ContainsId(activeIds, candidates[i].Id))
                    desiredIds.Add(candidates[i].Id);
            }
            for (int i = 0; i < count && desiredIds.Count < maxSlots; i++)
            {
                int id = candidates[i].Id;
                if (!ContainsId(activeIds, id))
                    desiredIds.Add(id);
            }

            // Replace the farthest selected loop when a non-playing candidate beats it by more
            // than the hysteresis distance.
            for (int i = 0; i < count; i++)
            {
                int challengerId = candidates[i].Id;
                if (ContainsId(activeIds, challengerId) || ContainsId(desiredIds, challengerId))
                    continue;
                int farthestIndex = -1;
                float farthestDistance = float.NegativeInfinity;
                for (int d = 0; d < desiredIds.Count; d++)
                {
                    float distance = CandidateDistance(candidates, desiredIds[d]);
                    if (distance > farthestDistance)
                    {
                        farthestDistance = distance;
                        farthestIndex = d;
                    }
                }
                if (farthestIndex >= 0 && farthestDistance - candidates[i].Distance > hysteresis)
                    desiredIds[farthestIndex] = challengerId;
            }

            SortDesiredByCandidateOrder(candidates, desiredIds);
        }

        // Mirrors SECTR's Linear falloff: silence at or beyond MaxDistance, full volume at or
        // inside MinDistance, linear in between. Linear falloff is exactly 0 at MaxDistance.
        public static float ComputeDistanceAttenuation(float distance, float minDistance, float maxDistance)
        {
            if (!IsFinite(distance) || !IsFinite(minDistance) || !IsFinite(maxDistance) ||
                distance < 0f || minDistance < 0f || maxDistance <= 0f)
                return 0f;
            if (distance >= maxDistance)
                return 0f;
            if (distance <= minDistance)
                return 1f;
            if (maxDistance <= minDistance)
                return 0f;
            return (maxDistance - distance) / (maxDistance - minDistance);
        }

        private static void CompactAndSortCandidates(List<VacuumRunCandidate> candidates)
        {
            int count = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                VacuumRunCandidate candidate = candidates[i];
                if (!IsFinite(candidate.Distance) || candidate.Distance < 0f)
                    continue;
                candidates[count++] = candidate;
            }
            for (int i = 1; i < count; i++)
            {
                VacuumRunCandidate current = candidates[i];
                int j = i - 1;
                while (j >= 0 && CompareCandidates(candidates[j], current) > 0)
                {
                    candidates[j + 1] = candidates[j];
                    j--;
                }
                candidates[j + 1] = current;
            }
            if (candidates.Count > count)
                candidates.RemoveRange(count, candidates.Count - count);
        }

        private static int CompareCandidates(VacuumRunCandidate a, VacuumRunCandidate b)
        {
            if (a.Distance < b.Distance)
                return -1;
            if (a.Distance > b.Distance)
                return 1;
            if (a.Id < b.Id)
                return -1;
            if (a.Id > b.Id)
                return 1;
            return 0;
        }

        private static bool ContainsId(IReadOnlyList<int> ids, int id)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] == id)
                    return true;
            }
            return false;
        }

        private static float CandidateDistance(List<VacuumRunCandidate> candidates, int id)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Id == id)
                    return candidates[i].Distance;
            }
            return float.NaN;
        }

        private static void SortDesiredByCandidateOrder(List<VacuumRunCandidate> candidates, List<int> desiredIds)
        {
            for (int i = 1; i < desiredIds.Count; i++)
            {
                int currentId = desiredIds[i];
                float currentDistance = CandidateDistance(candidates, currentId);
                int j = i - 1;
                while (j >= 0)
                {
                    int previousId = desiredIds[j];
                    float previousDistance = CandidateDistance(candidates, previousId);
                    if (previousDistance < currentDistance ||
                        (previousDistance == currentDistance && previousId <= currentId))
                        break;
                    desiredIds[j + 1] = previousId;
                    j--;
                }
                desiredIds[j + 1] = currentId;
            }
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
