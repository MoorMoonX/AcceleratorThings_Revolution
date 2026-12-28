using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    [RegisterTypeInIl2Cpp]
    public class GenericVacuum : SRBehaviour
    {
        public GenericVacuum(IntPtr ptr) : base(ptr) { }

        public GameObject destroyOnVacFX;
        public GameObject vacJointPrefab;

        public Transform vacOrigin;

        public float maxVacDist = VacuumRedirectRules.MaxVacDist;
        public float accelDist = VacuumRedirectRules.AccelDist;

        public float launchDelayBeforeRevac = VacuumRedirectRules.LaunchDelayBeforeRevac;

        public int layerMask = -1677738245;

        private const float OwnedPruneInterval = VacuumRedirectRules.OwnedPruneInterval;

        private TrackCollisions tracker;
        private Accelerator accel;
        private VacceleratorSwitch switchGate;
        private bool suctionOpen;

        private struct OwnedVac
        {
            public Vacuumable vacuumable;
            public Joint joint;
            public Rigidbody body;
            public VacuumPullProgress progress;
        }

        // Items held by this vacuum's own joint (keyed by Vacuumable instance id).
        private Dictionary<int, OwnedVac> ownedItems = new Dictionary<int, OwnedVac>();
        // Recently launched or dropped items and the Time.time when they may be captured again.
        private Dictionary<int, float> recentLaunched = new Dictionary<int, float>();
        private List<int> expiryScratch = new List<int>();
        private List<int> ownedKeysScratch = new List<int>();

        private float nextOwnedPruneTime;
        private HashSet<string> warned;
        private int runSoundId;

        public void OnEnable()
        {
            runSoundId = GetInstanceID();
            DeviceSoundRuntime.RegisterVacuumRun(runSoundId, this);
        }

        private void Start()
        {
            tracker = GetComponent<TrackCollisions>();
            accel = transform.parent.parent.GetComponentInChildren<Accelerator>();
            destroyOnVacFX = EntryPoint.destroyOnVacFX;
            vacJointPrefab = EntryPoint.vacJointPrefab;
            vacOrigin = transform.FindChild("vac point");
            nextOwnedPruneTime = Time.time + OwnedPruneInterval;
        }

        public void BindSwitch(VacceleratorSwitch gate)
        {
            switchGate = gate;
            suctionOpen = false;
            DeviceSoundRuntime.StopVacuumRun(runSoundId);
            ClearVac();
        }

        public void SetSuctionOpen(bool open)
        {
            if (!open)
            {
                suctionOpen = false;
                DeviceSoundRuntime.StopVacuumRun(runSoundId);
                ClearVac();
                return;
            }
            if (switchGate == null)
                return;
            suctionOpen = true;
        }

        public bool IsSuctionActive
        {
            get
            {
                try
                {
                    if (!suctionOpen || switchGate == null)
                        return false;
                    return switchGate.CanSuctionRun;
                }
                catch (Exception e)
                {
                    WarnOnce("suction-gate", "Suction gate query failed; treating suction as off", e);
                    return false;
                }
            }
        }

        private bool IsQueuedForLaunch(Rigidbody body)
        {
            try
            {
                if (accel == null || body == null)
                    return true;
                var queued = accel._objectsToLaunch;
                return queued == null || queued.Contains(body);
            }
            catch (Exception e)
            {
                WarnOnce("queue-query", "Launch queue query failed; treating item as queued", e);
                return true;
            }
        }

        // Only capture things the accelerator can actually launch (for example Tarr are
        // rejected by the vanilla CanLaunchObject check unless _allowTarr is set).
        private bool CanCaptureVacuumable(Vacuumable vacuumable)
        {
            if (accel == null || vacuumable == null)
                return false;
            try
            {
                return accel.CanLaunchObject(vacuumable.gameObject);
            }
            catch (Exception e)
            {
                WarnOnce("can-launch", "Launch eligibility query failed; refusing capture", e);
                return false;
            }
        }

        public void Update()
        {
            if (Time.timeScale == 0)
                return;

            if (!IsSuctionActive)
            {
                if (ownedItems.Count > 0 || recentLaunched.Count > 0)
                    ClearVac();
                return;
            }

            if (tracker == null)
                WarnNoTrackerOnce();
            if (accel == null)
                WarnNoAccelOnce();

            if (ownedItems.Count > 0 && Time.time >= nextOwnedPruneTime)
                PruneOwnedItems();

            if (tracker == null)
                return;

            // Scan every frame. The old 0.05s throttle could skip fast items that crossed
            // the trigger between scan ticks.
            foreach (GameObject inVac in tracker.CurrColliders())
                ProcessVacItem(inVac);
        }

        public void FixedUpdate()
        {
            if (!IsSuctionActive)
            {
                if (ownedItems.Count > 0 || recentLaunched.Count > 0)
                    ClearVac();
                return;
            }

            PruneRecentLaunched(Time.time);

            if (ownedItems.Count == 0)
                return;

            ownedKeysScratch.Clear();
            foreach (KeyValuePair<int, OwnedVac> pair in ownedItems)
                ownedKeysScratch.Add(pair.Key);

            for (int i = 0; i < ownedKeysScratch.Count; i++)
            {
                int id = ownedKeysScratch[i];
                OwnedVac entry;
                if (!ownedItems.TryGetValue(id, out entry))
                    continue;

                if (!IsEntryLinkValid(entry))
                {
                    if (HasOurCaptiveLink(entry) &&
                        (entry.vacuumable == null || !entry.vacuumable.enabled ||
                         !entry.vacuumable.gameObject.activeInHierarchy ||
                         entry.body == null || entry.body.isKinematic))
                    {
                        DropOwned(id, entry, true, true);
                    }
                    else
                    {
                        RemoveOwnedStale(id, entry);
                    }
                    continue;
                }

                if (vacOrigin == null)
                {
                    DropOwned(id, entry, true, true);
                    continue;
                }

                Vector3 itemPosition = entry.vacuumable.transform.position;
                float distance = Vector3.Distance(vacOrigin.position, itemPosition);
                if (VacuumRedirectRules.IsWithinLaunchDistance(distance, accelDist))
                {
                    if (accel == null)
                    {
                        WarnNoAccelOnce();
                        DropOwned(id, entry, true, true);
                        continue;
                    }
                    LaunchOwned(id, entry);
                    continue;
                }

                VacuumPullStep step = VacuumRedirectRules.AdvancePull(
                    ref entry.progress, distance, Time.fixedDeltaTime);
                ownedItems[id] = entry;
                if (step == VacuumPullStep.Blocked)
                {
                    DropOwned(id, entry, true, true);
                    continue;
                }

                float speed = VacuumRedirectRules.PullSpeedAtDistance(distance, maxVacDist);
                if (speed <= 0f)
                {
                    DropOwned(id, entry, true, true);
                    continue;
                }

                Vector3 toOrigin = vacOrigin.position - itemPosition;
                float magnitude = toOrigin.magnitude;
                if (magnitude <= 0.0001f)
                    continue;

                // Direct controlled velocity: gravity is disabled by Vacuumable.Capture, and
                // overwriting velocity each physics step removes residual inertia / spring lag.
                Vector3 direction = toOrigin / magnitude;
                if (entry.body != null)
                {
                    entry.body.WakeUp();
                    entry.body.linearVelocity = direction * speed;
                    entry.body.angularVelocity = Vector3.zero;
                }
            }
        }

        public void OnDisable()
        {
            DeviceSoundRuntime.UnregisterVacuumRun(runSoundId);
            ClearVac();
        }

        public void OnDestroy()
        {
            DeviceSoundRuntime.UnregisterVacuumRun(runSoundId);
            ClearVac();
        }

        public void ForceJoint(Vacuumable vacuumable)
        {
            if (!IsSuctionActive)
                return;
            if (vacuumable == null || vacOrigin == null)
                return;
            if (IsOwnedByThis(vacuumable))
                return;

            Rigidbody body = vacuumable._body;
            if (body == null)
                body = vacuumable.GetComponent<Rigidbody>();
            if (IsQueuedForLaunch(body))
                return;
            if (!CanCaptureVacuumable(vacuumable))
                return;

            Joint joint = CreateJoint(vacuumable, body);
            if (joint == null)
                return;

            vacuumable.Capture(joint);
            vacuumable.ClearVelocity();
            if (body != null)
                body.angularVelocity = Vector3.zero;

            int id = vacuumable.GetInstanceID();
            OwnedVac entry;
            if (ownedItems.TryGetValue(id, out entry))
            {
                entry.body = body;
                entry.progress = new VacuumPullProgress();
                ownedItems[id] = entry;
            }
        }

        // Releases items still held by this vacuum and clears all per-instance state.
        // Safe to call repeatedly (OnDisable, OnDestroy). Entries whose release fails stay
        // owned for the next retry; destroyed objects are dropped immediately.
        public void ClearVac()
        {
            if (ownedItems.Count > 0)
            {
                ownedKeysScratch.Clear();
                foreach (KeyValuePair<int, OwnedVac> pair in ownedItems)
                    ownedKeysScratch.Add(pair.Key);

                for (int i = 0; i < ownedKeysScratch.Count; i++)
                {
                    int id = ownedKeysScratch[i];
                    OwnedVac entry;
                    if (!ownedItems.TryGetValue(id, out entry))
                        continue;
                    ReleaseOwnedEntry(id, entry, true);
                }
            }

            recentLaunched.Clear();
            expiryScratch.Clear();
            ownedKeysScratch.Clear();
        }

        // Zeroes velocity (best effort), releases/destroys the held link, and removes the owned
        // entry only after the release call completes. Failures keep the entry for a later retry.
        private bool ReleaseOwnedEntry(int id, OwnedVac entry, bool zeroVelocity)
        {
            Vacuumable vacuumable = entry.vacuumable;
            Joint joint = entry.joint;
            Rigidbody body = entry.body;

            if (zeroVelocity && body != null)
            {
                try
                {
                    if (!body.isKinematic)
                    {
                        body.linearVelocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                    }
                }
                catch (Exception e)
                {
                    WarnOnce("clear-velocity", "Zeroing released item velocity failed", e);
                }
            }

            try
            {
                ReleaseOrDestroyLink(vacuumable, joint, body);
            }
            catch (Exception e)
            {
                WarnOnce("release", "Releasing a held item failed; keeping it for retry", e);
                return false;
            }

            ownedItems.Remove(id);
            return true;
        }

        private void ProcessVacItem(GameObject vacItem)
        {
            if (!IsSuctionActive)
                return;
            if (vacItem == null || vacOrigin == null)
                return;

            Vacuumable vacuumable = vacItem.GetComponent<Vacuumable>();
            if (vacuumable == null)
                vacuumable = vacItem.GetComponentInParent<Vacuumable>();
            if (vacuumable == null || !vacuumable.enabled || !vacuumable.gameObject.activeInHierarchy)
                return;

            int id = vacuumable.GetInstanceID();
            if (recentLaunched.ContainsKey(id))
                return;

            // Items owned by this vacuum are pulled and launched from FixedUpdate.
            if (IsOwnedByThis(vacuumable))
                return;

            // Bodies already queued by the vanilla entrance accelerators (which may still be
            // draining after the switch opened) must not be captured and launched twice.
            Rigidbody body = vacuumable._body;
            if (body == null)
                body = vacuumable.GetComponent<Rigidbody>();
            if (body == null)
                body = vacItem.GetComponent<Rigidbody>();
            if (IsQueuedForLaunch(body))
                return;
            if (!CanCaptureVacuumable(vacuumable))
                return;

            ConsumeNewVacItem(vacItem, vacuumable);
        }

        private void ConsumeNewVacItem(GameObject vacItem, Vacuumable vacuumable)
        {
            IdentifiableActor ident = vacItem.GetComponent<IdentifiableActor>();

            Vector3 origin = vacOrigin.position;
            Vector3 toItem = vacItem.transform.position - origin;
            float distance = toItem.magnitude;
            bool rayHit = false;
            bool rayHitTarget = false;

            if (distance > 0f && distance <= maxVacDist + 0.0001f &&
                Physics.Raycast(origin, toItem, out RaycastHit hitInfo, maxVacDist, layerMask))
            {
                rayHit = true;
                Rigidbody hitBody = hitInfo.rigidbody;
                rayHitTarget = hitBody != null &&
                    (hitBody.gameObject == vacItem ||
                     hitBody == vacuumable._body ||
                     hitBody.GetComponent<Vacuumable>() == vacuumable ||
                     hitBody.GetComponentInParent<Vacuumable>() == vacuumable);
            }

            if (rayHit && rayHitTarget && vacuumable.GetDestroyOnVac())
            {
                // Co-op: host and guest both skip the destroy branch entirely (no FX, no destroy,
                // and never fall into the capture else-branch).
                if (!CoopGuard.InSession)
                {
                    FXHelpers.SpawnAndPlayFX(destroyOnVacFX, vacItem.transform.position, vacItem.transform.rotation);
                    if (ident == null)
                        Destroyer.Destroy(vacItem, "GenericVacuum.ConsumeVacItem#1");
                    else
                        Destroyer.DestroyActor(vacItem, "GenericVacuum.ConsumeVacItem#2");
                }
                return;
            }

            VacuumCaptureDecision decision = VacuumRedirectRules.DecideCapture(
                distance,
                maxVacDist,
                rayHit,
                rayHitTarget,
                vacuumable.IsCaptive(),
                vacuumable.IsTornadoed());

            if (decision == VacuumCaptureDecision.BlockedByRay ||
                decision == VacuumCaptureDecision.HeldByOther)
                return;

            // Keep the existing tornado handling: only tornadoed captives are taken over.
            if (decision == VacuumCaptureDecision.TakeOverTornado)
                vacuumable.Release();

            if (vacuumable.IsCaptive())
                return;

            Rigidbody rb = vacuumable._body;
            if (rb == null)
                rb = vacItem.GetComponent<Rigidbody>();
            if (rb == null)
                return;

            if (rb.isKinematic)
            {
                vacuumable.Pending = true;
                return;
            }

            CaptureOwned(vacuumable, rb);
        }

        private void CaptureOwned(Vacuumable vacuumable, Rigidbody body)
        {
            if (vacuumable == null || body == null)
                return;

            Joint joint = CreateJoint(vacuumable, body);
            if (joint == null)
                return;

            vacuumable.Capture(joint);
            vacuumable.ClearVelocity();
            body.angularVelocity = Vector3.zero;

            int id = vacuumable.GetInstanceID();
            OwnedVac entry;
            if (ownedItems.TryGetValue(id, out entry))
            {
                entry.body = body;
                entry.progress = new VacuumPullProgress();
                ownedItems[id] = entry;
            }
        }

        private bool IsOwnedByThis(Vacuumable vacuumable)
        {
            if (vacuumable == null)
                return false;

            int id = vacuumable.GetInstanceID();
            OwnedVac entry;
            if (!ownedItems.TryGetValue(id, out entry))
                return false;

            if (entry.vacuumable != vacuumable || entry.joint == null || entry.body == null ||
                entry.joint.connectedBody != entry.body || vacuumable._body != entry.body)
            {
                if (!TryDestroyJoint(entry.joint, "Destroying an invalid held joint failed; keeping the entry"))
                    return true;
                ownedItems.Remove(id);
                return false;
            }

            return true;
        }

        private static bool IsEntryLinkValid(OwnedVac entry)
        {
            if (entry.vacuumable == null || entry.joint == null || entry.body == null)
                return false;
            if (entry.joint.connectedBody != entry.body)
                return false;
            if (entry.vacuumable._body != entry.body)
                return false;
            if (!entry.vacuumable.IsCaptive())
                return false;
            if (!entry.vacuumable.enabled || !entry.vacuumable.gameObject.activeInHierarchy)
                return false;
            if (entry.body.isKinematic)
                return false;
            return true;
        }

        private static bool HasOurCaptiveLink(OwnedVac entry)
        {
            return IsOursCaptiveLink(entry.vacuumable, entry.joint, entry.body);
        }

        private static bool IsOursCaptiveLink(Vacuumable vacuumable, Joint joint, Rigidbody body)
        {
            return vacuumable != null && joint != null && body != null &&
                joint.connectedBody == body &&
                vacuumable._body == body &&
                vacuumable.IsCaptive();
        }

        private static void ReleaseOrDestroyLink(Vacuumable vacuumable, Joint joint, Rigidbody body)
        {
            if (IsOursCaptiveLink(vacuumable, joint, body))
                vacuumable.Release();
            if (joint != null)
                DestroyJointObject(joint);
        }

        private bool TryDestroyJoint(Joint joint, string fault)
        {
            if (joint == null)
                return true;
            try
            {
                DestroyJointObject(joint);
                return true;
            }
            catch (Exception e)
            {
                WarnOnce("joint-destroy", fault, e);
                return false;
            }
        }

        private void RemoveOwnedStale(int id, OwnedVac entry)
        {
            if (!TryDestroyJoint(entry.joint, "Destroying a stale held joint failed; keeping the entry"))
                return;
            ownedItems.Remove(id);
        }

        private void DropOwned(int id, OwnedVac entry, bool zeroVelocity, bool cooldown)
        {
            Vacuumable vacuumable = entry.vacuumable;
            if (!ReleaseOwnedEntry(id, entry, zeroVelocity))
                return;

            if (cooldown && vacuumable != null)
                recentLaunched[vacuumable.GetInstanceID()] = Time.time + VacuumRedirectRules.BlockedRecaptureDelay;
        }

        private void LaunchOwned(int id, OwnedVac entry)
        {
            Vacuumable vacuumable = entry.vacuumable;
            Rigidbody body = entry.body;
            if (!ReleaseOwnedEntry(id, entry, true))
                return;

            if (vacuumable != null)
                recentLaunched[vacuumable.GetInstanceID()] = Time.time + launchDelayBeforeRevac;

            if (accel == null || body == null)
                return;

            SECTR_AudioCue originalCue = null;
            bool cueSwapped = false;
            try
            {
                originalCue = accel._itemAcceleratedCue;
                SECTR_AudioCue ejectCue = DeviceSoundRuntime.ResolveVacuumEjectCue(originalCue);
                accel._itemAcceleratedCue = ejectCue;
                cueSwapped = true;
            }
            catch (Exception e)
            {
                WarnOnce("launch-sound", "Vacuum launch sound swap failed; keeping the original cue", e);
            }

            try
            {
                accel.LaunchObject(body);
            }
            finally
            {
                if (cueSwapped)
                {
                    try
                    {
                        accel._itemAcceleratedCue = originalCue;
                    }
                    catch (Exception e)
                    {
                        WarnOnce("launch-sound", "Restoring the accelerator launch cue failed", e);
                    }
                }
            }
        }

        private void PruneRecentLaunched(float now)
        {
            if (recentLaunched.Count == 0)
                return;

            expiryScratch.Clear();
            foreach (KeyValuePair<int, float> pair in recentLaunched)
            {
                if (pair.Value <= now)
                    expiryScratch.Add(pair.Key);
            }
            for (int i = 0; i < expiryScratch.Count; i++)
                recentLaunched.Remove(expiryScratch[i]);
            expiryScratch.Clear();
        }

        // Low-frequency sweep so destroyed items or joints cannot stay in ownedItems forever.
        private void PruneOwnedItems()
        {
            nextOwnedPruneTime = Time.time + OwnedPruneInterval;
            ownedKeysScratch.Clear();
            foreach (KeyValuePair<int, OwnedVac> pair in ownedItems)
                ownedKeysScratch.Add(pair.Key);

            for (int i = 0; i < ownedKeysScratch.Count; i++)
            {
                int id = ownedKeysScratch[i];
                OwnedVac entry;
                if (!ownedItems.TryGetValue(id, out entry))
                    continue;
                if (IsEntryLinkValid(entry))
                    continue;

                if (HasOurCaptiveLink(entry))
                    DropOwned(id, entry, true, true);
                else
                    RemoveOwnedStale(id, entry);
            }
        }

        private void WarnNoAccelOnce()
        {
            if (!MarkWarned("no-accel"))
                return;
            MelonLogger.Warning($"[{nameof(GenericVacuum)}] Missing Accelerator component; launch skipped.");
        }

        private void WarnNoTrackerOnce()
        {
            if (!MarkWarned("no-tracker"))
                return;
            MelonLogger.Warning($"[{nameof(GenericVacuum)}] Missing TrackCollisions component; item search skipped.");
        }

        private bool MarkWarned(string key)
        {
            if (warned == null)
                warned = new HashSet<string>();
            return warned.Add(key);
        }

        private void WarnOnce(string key, string fault, Exception e)
        {
            if (!MarkWarned(key))
                return;
            try
            {
                MelonLogger.Warning("[" + nameof(GenericVacuum) + "] " + fault + ": " + e.GetType().Name + ": " + e.Message);
            }
            catch (Exception)
            {
            }
        }

        private Joint CreateJoint(Vacuumable vacuumable, Rigidbody body)
        {
            if (vacJointPrefab == null || vacOrigin == null)
                return null;

            GameObject jointPre = Instantiate(vacJointPrefab);
            jointPre.transform.position = vacuumable.transform.position;
            jointPre.transform.SetParent(vacOrigin);

            SpringJoint springJoint = jointPre.GetComponent<SpringJoint>();
            Joint joint = springJoint != null ? (Joint)springJoint : jointPre.GetComponent<Joint>();
            if (joint == null)
            {
                UnityEngine.Object.Destroy(jointPre);
                return null;
            }

            if (springJoint != null)
            {
                // The joint is only a captive marker now; it must not pull or constrain the item.
                springJoint.spring = 0f;
                springJoint.damper = 0f;
            }

            ownedItems[vacuumable.GetInstanceID()] = new OwnedVac
            {
                vacuumable = vacuumable,
                joint = joint,
                body = body,
                progress = new VacuumPullProgress()
            };

            return joint;
        }

        private static void DestroyJointObject(Joint joint)
        {
            if (joint == null)
                return;
            GameObject jointObject = joint.gameObject;
            if (jointObject != null)
                UnityEngine.Object.Destroy(jointObject);
        }
    }
}
