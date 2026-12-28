using System;
using Il2Cpp;
using Il2CppInterop.Generator.Extensions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using Il2CppMonomiPark.SlimeRancher.Script.Util;
using Il2CppMonomiPark.SlimeRancher.Util;
using Il2CppMonomiPark.SlimeRancher.World;
using Il2CppSystem.Linq;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings.Devices
{
    internal static class Vaccelerator
    {
        internal static Material CreatePrefab(GadgetDefinition definition, Il2CppReferenceArray<UnityEngine.Object> objs)
        {
            GameObject vaccelerator = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("gadgetAccelerator"), EntryPoint.prefabParent);
            vaccelerator.transform.localPosition = Vector3.zero;
            vaccelerator.GetComponent<Gadget>().identType = definition;
            definition.prefab = vaccelerator;

            GameObject model = vaccelerator.GetComponentInChildren<MeshFilter>().gameObject;
            GameObject customModel = UnityEngine.Object.Instantiate(objs.First(x => x.name == "vaccelerator").Cast<GameObject>());

            customModel.hideFlags = HideFlags.HideAndDontSave;

            customModel.transform.SetParent(model.transform);
            customModel.transform.SetSiblingIndex(0);
            customModel.transform.localPosition = Vector3.zero;
            customModel.transform.localRotation = Quaternion.identity;

            Material m = model.GetComponent<MeshRenderer>().material;
            foreach (MeshRenderer childRenderer in customModel.GetComponentsInChildren<MeshRenderer>())
            {
                childRenderer.materials = new Material[]
                {
                    m,
                    m
                };
            }

            // Blueprint outline follows model_accelerator's layer on the visual body only; the
            // vacuum cone (layer 18) and the suction funnel added below keep their own layers.
            GameObject vaccer = customModel.transform.GetChild(2).gameObject;
            for (int i = 0; i < customModel.transform.childCount; i++)
            {
                Transform child = customModel.transform.GetChild(i);
                if (child.gameObject != vaccer)
                    ModelArt.SetRenderersLayer(child.gameObject, model.layer);
            }

            RotateObject rotator = customModel.transform.GetChild(0).gameObject.AddComponent<RotateObject>();
            rotator.Axis = rotator.transform.forward;
            rotator.Speed = 360;

            // I would rather attach this directly to the rotating part, but the entire game crashes when I do that
            // IL2CPP truly does steal one's lifeforce
            UnityEngine.Object.Destroy(model.transform.FindChild("model_acceleratorDecals").gameObject);

            GameObject funnel = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("plortCollector_funnel"));
            funnel.name = "VacceleratorSuctionFunnel";
            funnel.transform.parent = customModel.transform.GetChild(0);
            funnel.transform.localPosition = Vector3.zero;
            funnel.transform.localRotation = Quaternion.Euler(90, 180, 0);

            UnityEngine.Object.Destroy(model.GetComponent<MeshFilter>());
            UnityEngine.Object.Destroy(model.GetComponent<MeshRenderer>());

            // Keep the vanilla Accelerator entrance trigger so a closed Vaccelerator acts as a
            // normal accelerator. The switch enables it only while suction is off; the prefab
            // starts disabled and runtime gates it on the saved state.
            Accelerator entryAccelerator = vaccelerator.GetComponentInChildren<Accelerator>(true);
            Collider entryCollider = null;
            if (entryAccelerator != null)
            {
                SphereCollider entrySphere = entryAccelerator.GetComponent<SphereCollider>();
                entryCollider = entrySphere != null ? (Collider)entrySphere : entryAccelerator.GetComponent<Collider>();
            }
            if (entryCollider != null)
                entryCollider.enabled = false;
            else
                MelonLogger.Warning("[Vaccelerator] Entry Accelerator trigger collider was not found; suction switch cannot gate the vanilla entrance.");

            vaccer.AddComponent<TrackCollisions>();

            EntryPoint.vac = vaccer.AddComponent<GenericVacuum>();
            EntryPoint.vac.vacOrigin = vaccer.transform.FindChild("vac point");

            SiloActivator silo = vaccer.AddComponent<SiloActivator>();
            silo.enabled = false;
            vaccer.layer = 18; // VacCone (layer that allows interaction with silo activators)
            for (int i = 0; i < vaccer.transform.childCount; i++)
                vaccer.transform.GetChild(i).gameObject.layer = 18;

            // SiloCatcher.OnTriggerStay only ejects items when a ray from the silo trigger to the
            // vacuum Rigidbody's position is clear on layers Default and Gadget. This Rigidbody sat
            // inside the gadget's own model collider, so silos inside the suction cone never
            // ejected. model_accelerator is rotated 180 degrees around Y, so the suction cone and
            // the open air in front of the model are on model-local -Z. Move the Rigidbody 1m that
            // way (clear of the model collider) and shift its children back by the same offset so
            // the cone colliders and vac point keep their original world positions.
            if (vaccer.transform.localPosition == Vector3.zero)
            {
                Vector3 vacAnchorOffset = new Vector3(0f, 2.22f, -1f);
                for (int i = 0; i < vaccer.transform.childCount; i++)
                    vaccer.transform.GetChild(i).localPosition -= vacAnchorOffset;
                vaccer.transform.localPosition = vacAnchorOffset;
            }

            FitFunnelVisual(funnel, vaccelerator.transform, EntryPoint.vac.vacOrigin, EntryPoint.vac.maxVacDist);
            AttachSuctionSwitch(vaccelerator, m, model.layer);

            return m;
        }

        private static void AttachSuctionSwitch(GameObject vaccelerator, Material deviceMaterial, int bodyLayer)
        {
            try
            {
                // A-style bracket with the button head on anchor_button and the shared
                // interaction box, all in device-root metres.
                DeviceButtonVisual.AttachSideButton(
                    vaccelerator.transform,
                    deviceMaterial,
                    bodyLayer,
                    "button_a.atm",
                    "anchor_button",
                    new Vector3(-0.681f, 1.171f, 0.016f),
                    new Vector3(0.595f, 0.443f, 0.591f),
                    "SuctionButton",
                    "SuctionButtonInteractable",
                    "Vaccelerator");

                // Both components discover this instance's hierarchy at runtime after placement,
                // so no managed field bindings are stored on the inactive prefab instance.
                vaccelerator.AddComponent<VacceleratorSwitch>();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Vaccelerator] Suction switch setup failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        // Normalizes whichever plortCollector_funnel variant SRLookup returned onto the real
        // 9m capture cone. Only this instantiated clone's transform is edited; the shared mesh
        // and the trigger colliders are untouched.
        private static void FitFunnelVisual(GameObject funnel, Transform gadgetRoot, Transform vacOrigin, float maxVacDist)
        {
            if (funnel == null || gadgetRoot == null || vacOrigin == null)
                return;

            MeshFilter filter = funnel.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null)
                return;

            Bounds bounds = mesh.bounds;
            bool axisY = bounds.size.y > bounds.size.x * 1.5f && bounds.size.y > bounds.size.z * 1.5f;
            float meshLength = axisY ? bounds.size.y : bounds.size.z;
            float meshRadialExtent = axisY
                ? Mathf.Max(bounds.size.x, bounds.size.z) * 0.5f
                : Mathf.Max(bounds.size.x, bounds.size.y) * 0.5f;

            float targetLength = VacuumRedirectRules.CaptureReachAlongForward(maxVacDist);
            float targetRadius = VacuumRedirectRules.CaptureRadiusAtForwardReach(maxVacDist);
            float axialScale;
            float radialScale;
            if (!VacuumRedirectRules.TryComputeFunnelScale(
                    meshLength, meshRadialExtent, targetLength, targetRadius,
                    out axialScale, out radialScale))
                return;

            Vector3 scale = axisY
                ? new Vector3(radialScale, axialScale, radialScale)
                : new Vector3(radialScale, radialScale, axialScale);
            Quaternion axisRotation = axisY
                ? Quaternion.FromToRotation(Vector3.up, Vector3.forward)
                : Quaternion.identity;
            Quaternion desiredWorldRotation = gadgetRoot.rotation * axisRotation;

            funnel.transform.localScale = scale;
            funnel.transform.rotation = desiredWorldRotation;

            Vector3 nearWorld = gadgetRoot.TransformPoint(new Vector3(
                0f, VacuumRedirectRules.TriggerConeCenterRootY, VacuumRedirectRules.TriggerConeStartRootZ));

            Vector3 meshStartLocal = bounds.center;
            if (axisY)
                meshStartLocal.y = bounds.min.y;
            else
                meshStartLocal.z = bounds.min.z;

            Vector3 rotatedStart = desiredWorldRotation * Vector3.Scale(meshStartLocal, scale);
            funnel.transform.position = nearWorld - rotatedStart;
        }
    }
}
