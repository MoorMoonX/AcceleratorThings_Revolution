using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AcceleratorThings
{
    // Scene changes, save loads and returning to the main menu stop every running loop so no
    // loop sound survives leaving the scene. Vacuums that stay enabled re-evaluate on the next
    // low-frequency check and restart when their suction is still open.
    [HarmonyPatch]
    internal static class DeviceSoundLifecyclePatch
    {
        [HarmonyPatch(typeof(AutoSaveDirector), "BeginLoad")]
        [HarmonyPrefix]
        private static void BeginLoadPrefix()
        {
            DeviceSoundRuntime.StopAllRunLoops("begin-load");
        }

        [HarmonyPatch(typeof(AutoSaveDirector), "StartNewGame")]
        [HarmonyPostfix]
        private static void StartNewGamePostfix()
        {
            DeviceSoundRuntime.StopAllRunLoops("start-new-game");
        }

        [HarmonyPatch(typeof(SceneLoader), "LoadMainMenuSceneGroup")]
        [HarmonyPrefix]
        private static void LoadMainMenuPrefix()
        {
            DeviceSoundRuntime.StopAllRunLoops("load-main-menu");
        }

        [HarmonyPatch(typeof(SceneLoader), "LoadSceneGroup")]
        [HarmonyPrefix]
        private static void LoadSceneGroupPrefix()
        {
            DeviceSoundRuntime.StopAllRunLoops("load-scene-group");
        }
    }

    // Local-only device sounds built from copies of existing game cues.
    // Every cue is cloned once, given HideAndDontSave, and cached across scene changes. The
    // clone's Template is cleared so SECTR_AudioCue.SourceCue returns the clone itself (using
    // the clone's Volume/Pitch/Distance/MaxInstances); the original cue and its Bus are never
    // modified. Any failure warns once and falls back to the original cue or silence.
    internal static class DeviceSoundRuntime
    {
        private struct RunLoopEntry
        {
            public GenericVacuum Vacuum;
            public SECTR_AudioCueInstance Instance;
            public bool Playing;
        }

        private static bool initialized;
        private const float FailureRetrySeconds = 10f;
        private const int FailedVacuumEjectKey = 1;
        private const int FailedButtonKey = 2;
        private const int FailedRunKey = 3;

        private static readonly HashSet<string> warnedPlaces = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> missingSources = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<int, SECTR_AudioCue> bigClones = new Dictionary<int, SECTR_AudioCue>();
        private static SECTR_AudioCue vacuumEjectClone;
        private static SECTR_AudioCue buttonClone;
        private static SECTR_AudioCue vacuumRunClone;
        private static readonly HashSet<int> failedBigKeys = new HashSet<int>();
        private static readonly HashSet<int> failedSimpleKeys = new HashSet<int>();
        private static float failureRetryAt;
        private static SECTR_AudioCue cachedAcceleratorSource;
        private static SECTR_AudioCue cachedImpactSource;

        private static readonly Dictionary<int, RunLoopEntry> runLoops = new Dictionary<int, RunLoopEntry>();
        private static readonly List<int> runLoopIdScratch = new List<int>();
        private static readonly List<VacuumRunCandidate> runCandidatesScratch = new List<VacuumRunCandidate>();
        private static readonly List<int> runActiveScratch = new List<int>();
        private static readonly List<int> runDesiredScratch = new List<int>();
        private static float nextRunCheckTime;
        private static float runPlayRetryAt;

        internal static void Initialize()
        {
            if (initialized)
                return;
            initialized = true;
        }

        // Failure records share one retry deadline. The deadline starts on the first failure and
        // later failures never extend it; successful clone caches and warning dedup are kept.
        private static void RecordFailure<T>(HashSet<T> failures, T key)
        {
            failures.Add(key);
            if (failureRetryAt <= 0f)
                failureRetryAt = Time.unscaledTime + FailureRetrySeconds;
        }

        private static void ClearExpiredFailures()
        {
            if (failureRetryAt <= 0f || Time.unscaledTime < failureRetryAt)
                return;
            ClearFailureCache();
        }

        private static void ClearFailureCache()
        {
            missingSources.Clear();
            failedBigKeys.Clear();
            failedSimpleKeys.Clear();
            failureRetryAt = 0f;
        }

        // Resolves the cue to play for a launch. primary is swapped into the Bigccelerator's
        // Accelerator._itemAcceleratedCue by the launch hook; overlay is played next to it.
        // On any failure primary stays the original cue and overlay stays null.
        internal static void ResolveBigSounds(
            SECTR_AudioCue acceleratorSource,
            float multiplier,
            DeviceSoundRole role,
            out SECTR_AudioCue primary,
            out SECTR_AudioCue overlay)
        {
            primary = acceleratorSource;
            overlay = null;
            try
            {
                EnsureInitialized();
                int level = DeviceSoundRules.LevelFromMultiplier(multiplier);

                SECTR_AudioCue resolvedPrimary;
                if (!TryGetBigLayerCue(role, level, 0, acceleratorSource, out resolvedPrimary) ||
                    resolvedPrimary == null)
                {
                    primary = acceleratorSource;
                    overlay = null;
                    return;
                }
                primary = resolvedPrimary;

                SECTR_AudioCue resolvedOverlay;
                if (TryGetBigLayerCue(role, level, 1, acceleratorSource, out resolvedOverlay))
                    overlay = resolvedOverlay;
            }
            catch (Exception e)
            {
                WarnOnce("resolve-big", "big accelerator sound lookup failed; falling back to the original cue", e);
                primary = acceleratorSource;
                overlay = null;
            }
        }

        internal static void PlayPlayerLaunch(SECTR_AudioCue originalCue, Vector3 position, float multiplier)
        {
            try
            {
                SECTR_AudioCue primary;
                SECTR_AudioCue overlay;
                ResolveBigSounds(originalCue, multiplier, DeviceSoundRole.Player, out primary, out overlay);
                if (primary != null)
                    SECTR_AudioSystem.Play(primary, position, false);
                if (overlay != null)
                    SECTR_AudioSystem.Play(overlay, position, false);
            }
            catch (Exception e)
            {
                WarnOnce("play-player", "player accelerator sound failed; falling back to the original cue", e);
                TryPlayOriginal(originalCue, position, "play-player-original");
            }
        }

        internal static void PlayOverlay(SECTR_AudioCue overlayCue, Vector3 position)
        {
            if (overlayCue == null)
                return;
            try
            {
                SECTR_AudioSystem.Play(overlayCue, position, false);
            }
            catch (Exception e)
            {
                WarnOnce("play-overlay", "overlay sound failed; keeping the primary cue", e);
            }
        }

        // Vacuum ejection sound: called right before Accelerator.LaunchObject. Returns the
        // VacAcquire clone carrying originalCue's volume, distance, falloff and MaxInstances so
        // every ejection plays as loud and as far as the vanilla Accelerator cue. Any failure
        // returns originalCue so the ejection still plays the vanilla sound instead of going
        // silent. A null originalCue returns null.
        internal static SECTR_AudioCue ResolveVacuumEjectCue(SECTR_AudioCue originalCue)
        {
            if (originalCue == null)
                return null;
            try
            {
                EnsureInitialized();
                SECTR_AudioCue cue;
                if (!TryGetVacuumEjectCue(originalCue, out cue) || cue == null)
                    return originalCue;
                return cue;
            }
            catch (Exception e)
            {
                WarnOnce("resolve-vacuum-eject", "vacuum eject sound lookup failed; falling back to the original cue", e);
                return originalCue;
            }
        }

        // Called only after a direction switch completed successfully. Missing cues fall back
        // to silence; no original button cue is played here.
        internal static void PlayButtonSound(Vector3 position)
        {
            try
            {
                EnsureInitialized();
                PlayButtonCue(position);
            }
            catch (Exception e)
            {
                WarnOnce("play-button", "button sound failed; continuing silently", e);
            }
        }

        internal static void RegisterVacuumRun(int id, GenericVacuum vacuum)
        {
            try
            {
                if (id == 0 || vacuum == null)
                    return;
                EnsureInitialized();
                RunLoopEntry entry;
                if (runLoops.TryGetValue(id, out entry))
                {
                    entry.Vacuum = vacuum;
                    runLoops[id] = entry;
                    return;
                }
                runLoops[id] = new RunLoopEntry { Vacuum = vacuum };
            }
            catch (Exception e)
            {
                WarnOnce("register-vacuum-run", "registering vacuum run sound failed; suction is unaffected", e);
            }
        }

        internal static void UnregisterVacuumRun(int id)
        {
            try
            {
                if (!initialized || id == 0)
                    return;
                StopRunLoop(id);
                runLoops.Remove(id);
            }
            catch (Exception e)
            {
                WarnOnce("unregister-vacuum-run", "unregistering vacuum run sound failed; suction is unaffected", e);
            }
        }

        internal static void StopVacuumRun(int id)
        {
            try
            {
                if (!initialized || id == 0)
                    return;
                StopRunLoop(id);
            }
            catch (Exception e)
            {
                WarnOnce("stop-vacuum-run", "stopping vacuum run sound failed; suction is unaffected", e);
            }
        }

        // Stops every playing loop without unregistering vacuums (used on scene/save changes).
        internal static void StopAllRunLoops(string where)
        {
            try
            {
                if (!initialized)
                    return;
                StopAllRunLoopsInternal();
            }
            catch (Exception e)
            {
                WarnOnce("stop-all-run:" + where, "stopping vacuum run sounds failed; suction is unaffected", e);
            }
        }

        internal static void Tick()
        {
            try
            {
                if (!initialized)
                    return;
                MaintainRunLoops();
            }
            catch (Exception e)
            {
                WarnOnce("tick", "sound update failed; continuing", e);
            }
        }

        // Low-frequency check (~0.25 s) for the continuous vacuum run loops. Vacuums register
        // themselves, so no scene scan or per-vacuum polling happens here.
        private static void MaintainRunLoops()
        {
            try
            {
                float now = Time.unscaledTime;
                if (!DeviceSoundRules.IsVacuumRunCheckDue(now, nextRunCheckTime))
                    return;
                nextRunCheckTime = (float)DeviceSoundRules.GetNextVacuumRunCheckTime(now);
                RefreshRunLoops(now);
            }
            catch (Exception e)
            {
                WarnOnce("vacuum-run-tick", "vacuum run sound update failed; suction is unaffected", e);
            }
        }

        private static void RefreshRunLoops(float now)
        {
            if (runLoops.Count == 0)
                return;

            Camera camera = Camera.main;
            bool listenerAvailable = camera != null;
            Vector3 listenerPosition = listenerAvailable ? camera.transform.position : Vector3.zero;

            runCandidatesScratch.Clear();
            runActiveScratch.Clear();
            runLoopIdScratch.Clear();
            foreach (KeyValuePair<int, RunLoopEntry> pair in runLoops)
                runLoopIdScratch.Add(pair.Key);

            for (int i = 0; i < runLoopIdScratch.Count; i++)
            {
                int id = runLoopIdScratch[i];
                RunLoopEntry entry;
                if (!runLoops.TryGetValue(id, out entry))
                    continue;
                GenericVacuum vacuum = entry.Vacuum;
                if (vacuum == null)
                {
                    StopRunLoop(id);
                    runLoops.Remove(id);
                    continue;
                }

                if (entry.Playing && !IsInstanceActive(entry.Instance))
                {
                    entry.Playing = false;
                    entry.Instance = default(SECTR_AudioCueInstance);
                    runLoops[id] = entry;
                }

                bool activeAndEnabled = vacuum.isActiveAndEnabled;
                bool suctionActive = activeAndEnabled && vacuum.IsSuctionActive;
                bool eligible = DeviceSoundRules.IsVacuumRunEligible(suctionActive, activeAndEnabled, listenerAvailable);
                if (!eligible)
                {
                    StopRunLoop(id);
                    continue;
                }

                Vector3 position;
                if (!TryGetRunPosition(vacuum, out position))
                {
                    StopRunLoop(id);
                    continue;
                }

                runCandidatesScratch.Add(new VacuumRunCandidate
                {
                    Id = id,
                    Distance = Vector3.Distance(position, listenerPosition),
                });
                if (entry.Playing)
                    runActiveScratch.Add(id);
            }

            DeviceSoundRules.SelectVacuumRunSlots(
                runCandidatesScratch,
                runActiveScratch,
                DeviceSoundTuning.VacuumRunMaxInstances,
                DeviceSoundTuning.VacuumRunHysteresisMeters,
                runDesiredScratch);

            for (int i = 0; i < runActiveScratch.Count; i++)
            {
                int id = runActiveScratch[i];
                if (!ContainsId(runDesiredScratch, id))
                    StopRunLoop(id);
            }

            if (now < runPlayRetryAt)
                return;
            for (int i = 0; i < runDesiredScratch.Count; i++)
            {
                int id = runDesiredScratch[i];
                RunLoopEntry entry;
                if (!runLoops.TryGetValue(id, out entry) || entry.Playing)
                    continue;
                StartRunLoop(id, entry, now);
            }
        }

        private static void StartRunLoop(int id, RunLoopEntry entry, float now)
        {
            try
            {
                SECTR_AudioCue cue;
                if (!TryGetVacuumRunCue(out cue) || cue == null)
                    return;
                Vector3 position;
                if (!TryGetRunPosition(entry.Vacuum, out position))
                    return;
                SECTR_AudioCueInstance instance = SECTR_AudioSystem.Play(cue, position, true);
                if (!IsInstanceActive(instance))
                {
                    // A loop stopped in this same tick can still count against MaxInstances
                    // until SECTR releases it. Retry on the next check instead of throttling
                    // every run loop for FailureRetrySeconds.
                    WarnOnce("play-vacuum-run", "vacuum run sound did not start; retrying on the next check");
                    return;
                }
                entry.Instance = instance;
                entry.Playing = true;
                runLoops[id] = entry;
            }
            catch (Exception e)
            {
                runPlayRetryAt = now + FailureRetrySeconds;
                WarnOnce("play-vacuum-run", "vacuum run sound failed to start; continuing silently", e);
            }
        }

        private static void StopRunLoop(int id)
        {
            RunLoopEntry entry;
            if (!runLoops.TryGetValue(id, out entry) || !entry.Playing)
                return;
            entry.Playing = false;
            SECTR_AudioCueInstance instance = entry.Instance;
            entry.Instance = default(SECTR_AudioCueInstance);
            runLoops[id] = entry;
            try
            {
                if (IsInstanceActive(instance))
                    instance.Stop(true);
            }
            catch (Exception e)
            {
                WarnOnce("stop-vacuum-run-instance", "stopping a vacuum run sound failed; suction is unaffected", e);
            }
        }

        private static void StopAllRunLoopsInternal()
        {
            if (runLoops.Count == 0)
                return;
            runLoopIdScratch.Clear();
            foreach (KeyValuePair<int, RunLoopEntry> pair in runLoops)
                runLoopIdScratch.Add(pair.Key);
            for (int i = 0; i < runLoopIdScratch.Count; i++)
                StopRunLoop(runLoopIdScratch[i]);
        }

        private static bool TryGetRunPosition(GenericVacuum vacuum, out Vector3 position)
        {
            position = Vector3.zero;
            try
            {
                if (vacuum == null)
                    return false;
                Transform origin = vacuum.vacOrigin;
                position = origin != null ? origin.position : vacuum.transform.position;
                return IsFiniteVector(position);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsFiniteVector(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private static bool ContainsId(List<int> ids, int id)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] == id)
                    return true;
            }
            return false;
        }

        private static void PlayButtonCue(Vector3 position)
        {
            SECTR_AudioCue cue;
            if (!TryGetButtonCue(out cue) || cue == null)
                return;
            SECTR_AudioSystem.Play(cue, position, false);
        }

        private static bool TryGetBigLayerCue(
            DeviceSoundRole role,
            int level,
            int layerIndex,
            SECTR_AudioCue acceleratorSource,
            out SECTR_AudioCue cue)
        {
            cue = null;
            int key = DeviceSoundRules.MakeBigCloneKey(role, level, layerIndex);
            SECTR_AudioCue cached;
            if (bigClones.TryGetValue(key, out cached))
            {
                if (cached != null)
                {
                    cue = cached;
                    return true;
                }
                bigClones.Remove(key);
            }
            ClearExpiredFailures();
            if (failedBigKeys.Contains(key))
                return false;

            DeviceSoundLayerSpec spec = DeviceSoundRules.GetLayerSpec(role, level, layerIndex);
            SECTR_AudioCue source = ResolveBigSource(spec.Source, acceleratorSource);
            if (source == null)
            {
                WarnOnce(
                    "missing-big-source:" + (int)spec.Source,
                    "original sound cue '" +
                    (spec.Source == DeviceSoundSource.Impact ? DeviceSoundTuning.ImpactCueName : DeviceSoundTuning.AcceleratorCueName) +
                    "' was not found; falling back to the original cue");
                return false;
            }

            SECTR_AudioCue clone = CreateClone(source, "big-" + (int)role + "-" + level + "-" + layerIndex);
            if (clone == null)
            {
                RecordFailure(failedBigKeys, key);
                WarnOnce("clone-big:" + key, "creating a cloned big cue failed; falling back to the original cue");
                return false;
            }

            DeviceSoundProfile profile = DeviceSoundRules.GetProfile(role, level);
            Vector2 baseVolume = clone.Volume;
            Vector2 basePitch = clone.Pitch;
            float baseMinDistance = clone.MinDistance;
            float baseMaxDistance = clone.MaxDistance;
            DeviceSoundCueValues values = DeviceSoundRules.ComputeCueValues(
                spec,
                profile.MaxDistanceScale,
                baseVolume.x,
                baseVolume.y,
                basePitch.x,
                basePitch.y,
                baseMinDistance,
                baseMaxDistance,
                DeviceSoundTuning.MaxInstancesPerClone);
            if (!values.Valid)
            {
                RecordFailure(failedBigKeys, key);
                WarnOnce("invalid-big-values:" + key, "source cue values were invalid; falling back to the original cue");
                DestroyClone(clone);
                return false;
            }

            ApplyValues(clone, values);
            bigClones[key] = clone;
            cue = clone;
            return true;
        }

        private static SECTR_AudioCue ResolveBigSource(DeviceSoundSource kind, SECTR_AudioCue acceleratorSource)
        {
            if (kind == DeviceSoundSource.Accelerator)
            {
                // A live source passed by the caller always wins over a cached name failure.
                if (acceleratorSource != null)
                    return acceleratorSource;
                if (cachedAcceleratorSource != null)
                    return cachedAcceleratorSource;
                if (missingSources.Contains(DeviceSoundTuning.AcceleratorCueName))
                    return null;
                cachedAcceleratorSource = FindCueByName(DeviceSoundTuning.AcceleratorCueName);
                if (cachedAcceleratorSource == null)
                    RecordFailure(missingSources, DeviceSoundTuning.AcceleratorCueName);
                return cachedAcceleratorSource;
            }
            if (cachedImpactSource != null)
                return cachedImpactSource;
            if (missingSources.Contains(DeviceSoundTuning.ImpactCueName))
                return null;
            cachedImpactSource = FindCueByName(DeviceSoundTuning.ImpactCueName);
            if (cachedImpactSource == null)
                RecordFailure(missingSources, DeviceSoundTuning.ImpactCueName);
            return cachedImpactSource;
        }

        // The VacAcquire clone is built once from the first accelerator cue seen; all devices
        // use the same original Accelerator cue, so the copied volume, distance and concurrency
        // are identical for every vacuum.
        private static bool TryGetVacuumEjectCue(SECTR_AudioCue originalCue, out SECTR_AudioCue cue)
        {
            cue = vacuumEjectClone;
            if (cue != null)
                return true;
            ClearExpiredFailures();
            if (failedSimpleKeys.Contains(FailedVacuumEjectKey))
                return false;

            string cueName = DeviceSoundRules.GetVacuumEjectCueName();
            if (missingSources.Contains(cueName))
                return false;

            SECTR_AudioCue source = FindVacuumSource(cueName);
            if (source == null)
            {
                RecordFailure(missingSources, cueName);
                WarnOnce("missing-vacuum-source:" + cueName, "original sound cue '" + cueName + "' was not found; vacuum eject sound falls back to the original cue");
                return false;
            }

            SECTR_AudioCue clone = CreateClone(source, "vac-" + cueName);
            if (clone == null)
            {
                RecordFailure(failedSimpleKeys, FailedVacuumEjectKey);
                WarnOnce("clone-vacuum:" + cueName, "creating a cloned vacuum cue failed; vacuum eject sound falls back to the original cue");
                return false;
            }

            // Same Template resolution as CreateClone: the effective cue is SourceCue if set.
            SECTR_AudioCue acceleratorCue = originalCue.SourceCue;
            if (acceleratorCue == null)
                acceleratorCue = originalCue;

            Vector2 basePitch = clone.Pitch;
            Vector2 acceleratorVolume = acceleratorCue.Volume;
            DeviceSoundCueValues values = DeviceSoundRules.ComputeVacuumCueValues(
                basePitch.x,
                basePitch.y,
                acceleratorVolume.x,
                acceleratorVolume.y,
                acceleratorCue.MinDistance,
                acceleratorCue.MaxDistance,
                acceleratorCue.MaxInstances);
            if (!values.Valid)
            {
                RecordFailure(failedSimpleKeys, FailedVacuumEjectKey);
                WarnOnce("invalid-vacuum-values:" + cueName, "source cue values were invalid; vacuum eject sound falls back to the original cue");
                DestroyClone(clone);
                return false;
            }

            ApplyValues(clone, values);
            clone.Falloff = acceleratorCue.Falloff;
            vacuumEjectClone = clone;
            cue = clone;
            return true;
        }

        private static bool TryGetVacuumRunCue(out SECTR_AudioCue cue)
        {
            cue = vacuumRunClone;
            if (cue != null)
                return true;
            ClearExpiredFailures();
            if (failedSimpleKeys.Contains(FailedRunKey))
                return false;

            string cueName = DeviceSoundTuning.VacRunCueName;
            if (missingSources.Contains(cueName))
                return false;

            SECTR_AudioCue source = FindVacuumSource(cueName);
            if (source == null)
            {
                RecordFailure(missingSources, cueName);
                WarnOnce("missing-vacuum-source:" + cueName, "original sound cue '" + cueName + "' was not found; vacuum run sound falls back to silent");
                return false;
            }

            SECTR_AudioCue clone = CreateClone(source, "vac-run");
            if (clone == null)
            {
                RecordFailure(failedSimpleKeys, FailedRunKey);
                WarnOnce("clone-vacuum-run", "creating a cloned vacuum run cue failed; vacuum run sound falls back to silent");
                return false;
            }

            Vector2 baseVolume = clone.Volume;
            Vector2 basePitch = clone.Pitch;
            DeviceSoundCueValues values = DeviceSoundRules.ComputeVacuumRunCueValues(
                baseVolume.x, baseVolume.y, basePitch.x, basePitch.y);
            if (!values.Valid)
            {
                RecordFailure(failedSimpleKeys, FailedRunKey);
                WarnOnce("invalid-vacuum-run-values", "source cue values were invalid; vacuum run sound falls back to silent");
                DestroyClone(clone);
                return false;
            }

            ApplyValues(clone, values);
            vacuumRunClone = clone;
            cue = clone;
            return true;
        }

        private static bool TryGetButtonCue(out SECTR_AudioCue cue)
        {
            cue = buttonClone;
            if (cue != null)
                return true;
            ClearExpiredFailures();
            if (failedSimpleKeys.Contains(FailedButtonKey))
                return false;

            string cueName = DeviceSoundRules.GetButtonCueName();
            if (missingSources.Contains(cueName))
                return false;

            SECTR_AudioCue source = FindCueByName(cueName);
            if (source == null)
            {
                RecordFailure(missingSources, cueName);
                WarnOnce("missing-button-source:" + cueName, "original sound cue '" + cueName + "' was not found; button sound falls back to silent");
                return false;
            }

            SECTR_AudioCue clone = CreateClone(source, "button-" + cueName);
            if (clone == null)
            {
                RecordFailure(failedSimpleKeys, FailedButtonKey);
                WarnOnce("clone-button:" + cueName, "creating a cloned button cue failed; button sound falls back to silent");
                return false;
            }

            Vector2 baseVolume = clone.Volume;
            Vector2 basePitch = clone.Pitch;
            DeviceSoundCueValues values = DeviceSoundRules.ComputeButtonCueValues(
                baseVolume.x, baseVolume.y, basePitch.x, basePitch.y);
            if (!values.Valid)
            {
                RecordFailure(failedSimpleKeys, FailedButtonKey);
                WarnOnce("invalid-button-values:" + cueName, "source cue values were invalid; button sound falls back to silent");
                DestroyClone(clone);
                return false;
            }

            ApplyValues(clone, values);
            buttonClone = clone;
            cue = clone;
            return true;
        }

        private static SECTR_AudioCue FindVacuumSource(string cueName)
        {
            SECTR_AudioCue cue = FindCueByName(cueName);
            if (cue != null)
                return cue;
            if (cueName != DeviceSoundTuning.VacRunCueName)
                return null;

            // Fallback: the vacuum gun component references VacRunCue directly.
            try
            {
                VacuumItem[] items = Resources.FindObjectsOfTypeAll<VacuumItem>();
                if (items != null)
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        VacuumItem item = items[i];
                        if (item != null && item.VacRunCue != null)
                            return item.VacRunCue;
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("vacuum-item-lookup", "vacuum item cue lookup failed", e);
            }
            return null;
        }

        private static SECTR_AudioCue FindCueByName(string name)
        {
            SECTR_AudioCue[] cues = Resources.FindObjectsOfTypeAll<SECTR_AudioCue>();
            if (cues == null)
                return null;
            for (int i = 0; i < cues.Length; i++)
            {
                SECTR_AudioCue cue = cues[i];
                if (cue != null && cue.name == name)
                    return cue;
            }
            return null;
        }

        private static SECTR_AudioCue CreateClone(SECTR_AudioCue source, string tag)
        {
            if (source == null)
                return null;

            SECTR_AudioCue clone = null;
            try
            {
                // SourceCue follows Template when one is set; clone the effective cue so the copy
                // carries the real clips and parameters.
                SECTR_AudioCue effective = source.SourceCue;
                if (effective == null)
                    effective = source;

                clone = Object.Instantiate(effective);
                if (clone == null)
                    return null;

                clone.name = effective.name + " [AT " + tag + "]";
                clone.hideFlags = HideFlags.HideAndDontSave;
                // Template must be null so clone.SourceCue returns clone and SECTR reads the clone's
                // own Volume/Pitch/Distance/MaxInstances. The original's Template and Bus are untouched.
                clone.Template = null;
                return clone;
            }
            catch (Exception e)
            {
                DestroyClone(clone);
                WarnOnce("clone-create:" + tag, "creating a cloned sound cue failed", e);
                return null;
            }
        }

        private static void ApplyValues(SECTR_AudioCue clone, DeviceSoundCueValues values)
        {
            clone.Volume = new Vector2(values.VolumeMin, values.VolumeMax);
            clone.Pitch = new Vector2(values.PitchMin, values.PitchMax);
            clone.MinDistance = values.MinDistance;
            clone.MaxDistance = values.MaxDistance;
            clone.MaxInstances = values.MaxInstances;
            clone.Loops = values.Loops;
            clone.Spatialization = values.Spatial3D
                ? SECTR_AudioCue.Spatializations.Local3D
                : SECTR_AudioCue.Spatializations.Simple2D;
            if (values.ForceLinearFalloff)
                clone.Falloff = SECTR_AudioCue.FalloffTypes.Linear;
        }

        private static bool IsInstanceActive(SECTR_AudioCueInstance instance)
        {
            try
            {
                return instance.Active;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryPlayOriginal(SECTR_AudioCue originalCue, Vector3 position, string warnKey)
        {
            try
            {
                if (originalCue != null)
                    SECTR_AudioSystem.Play(originalCue, position, false);
            }
            catch (Exception e)
            {
                WarnOnce(warnKey, "fallback original cue playback failed", e);
            }
        }

        private static void DestroyClone(SECTR_AudioCue clone)
        {
            try
            {
                if (clone != null)
                    Object.Destroy(clone);
            }
            catch
            {
            }
        }

        private static void EnsureInitialized()
        {
            if (!initialized)
                Initialize();
        }

        private static void WarnOnce(string where, string message)
        {
            WarnOnce(where, message, null);
        }

        private static void WarnOnce(string where, string message, Exception e)
        {
            if (!warnedPlaces.Add(where ?? string.Empty))
                return;
            try
            {
                if (e == null)
                    MelonLogger.Warning("[DeviceSounds] " + where + ": " + message);
                else
                    MelonLogger.Warning("[DeviceSounds] " + where + ": " + message + " (" + e.GetType().Name + ": " + e.Message + ")");
            }
            catch
            {
            }
        }
    }
}
