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
    internal static class Upccelerator
    {
        internal static void CreatePrefab(GadgetDefinition definition, Il2CppReferenceArray<UnityEngine.Object> objs, Material m)
        {
            GameObject upccelerator = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("gadgetAccelerator"), EntryPoint.prefabParent);
            upccelerator.transform.localPosition = Vector3.zero;
            upccelerator.GetComponent<Gadget>().identType = definition;
            definition.prefab = upccelerator;

            GameObject upmodel = upccelerator.transform.GetChild(0).gameObject;

            GameObject upaccelCustomModel = UnityEngine.Object.Instantiate(objs.First(x => x.name == "upccelerator").Cast<GameObject>());
            upaccelCustomModel.transform.SetParent(upmodel.transform);
            upaccelCustomModel.transform.localPosition = Vector3.zero;
            upaccelCustomModel.transform.localEulerAngles = Vector3.zero;
            foreach (MeshRenderer rend in upaccelCustomModel.GetComponentsInChildren<MeshRenderer>())
            {
                rend.materials = new Material[]
                {
                    m,
                    m
                };
            }
            ModelArt.SetRenderersLayer(upaccelCustomModel, upmodel.layer);

            Transform upccelTrigger = upmodel.transform.GetChild(2);
            upccelTrigger.localRotation = Quaternion.Euler(
                UpccAngleRules.TriggerLocalEulerX(UpccAngleRules.DefaultAngle), 0f, 0f);
            // Trigger transform = launch point; collider centre = fixed-height detection sphere.
            UpccAngleRules.LaunchPoint(UpccAngleRules.DefaultAngle,
                out float triggerX, out float triggerY, out float triggerZ);
            upccelTrigger.localPosition = new Vector3(triggerX, triggerY, triggerZ);
            SphereCollider triggerSphere = upccelTrigger.GetComponent<SphereCollider>();
            float triggerScale = upccelTrigger.localScale.x;
            triggerSphere.radius = UpccAngleRules.TriggerColliderRadius(triggerScale);
            UpccAngleRules.TriggerColliderLocalCenter(UpccAngleRules.DefaultAngle, triggerScale,
                out float centerX, out float centerY, out float centerZ);
            triggerSphere.center = new Vector3(centerX, centerY, centerZ);

            // 60 degree only ground zone: model-aligned child with a trigger box and a relay
            // forwarding to the accelerator on the trigger object. Inactive at the 30 degree
            // default and toggled together with the angle by UpccAngleSwitch.
            GameObject groundTrigger = new GameObject(UpccAngleSwitch.GroundTriggerName);
            groundTrigger.layer = upccelTrigger.gameObject.layer;
            groundTrigger.transform.SetParent(upmodel.transform, false);
            UpccAngleRules.GroundBoxLocalCenterAndSize(out float boxX, out float boxY, out float boxZ,
                out float boxSizeX, out float boxSizeY, out float boxSizeZ);
            groundTrigger.transform.localPosition = new Vector3(boxX, boxY, boxZ);
            groundTrigger.transform.localRotation = Quaternion.identity;
            groundTrigger.transform.localScale = Vector3.one;
            BoxCollider groundBox = groundTrigger.AddComponent<BoxCollider>();
            groundBox.isTrigger = true;
            groundBox.center = Vector3.zero;
            groundBox.size = new Vector3(boxSizeX, boxSizeY, boxSizeZ);
            groundTrigger.AddComponent<UpccGroundTriggerRelay>();
            groundTrigger.SetActive(false);

            Transform upfx = upccelerator.transform.GetChild(1);
            upfx.localEulerAngles += new Vector3(30, 0, 0);
            upfx.localPosition += new Vector3(0, -0.102f, 0.659f);

            upmodel.GetComponent<MeshCollider>().sharedMesh = objs.First(x => x.name == "upccelerator_COL").Cast<GameObject>().GetComponent<MeshFilter>().mesh;
            UnityEngine.Object.Destroy(upmodel.GetComponent<MeshFilter>());
            UnityEngine.Object.Destroy(upmodel.GetComponent<MeshRenderer>());
            UnityEngine.Object.Destroy(upmodel.transform.FindChild("model_acceleratorDecals").gameObject);

            AttachAngleSwitch(upccelerator, m, upmodel.layer);
        }

        private static void AttachAngleSwitch(GameObject upccelerator, Material deviceMaterial, int bodyLayer)
        {
            try
            {
                // A-style bracket with the button head on anchor_button and the shared
                // interaction box, all in device-root metres.
                DeviceButtonVisual.AttachSideButton(
                    upccelerator.transform,
                    deviceMaterial,
                    bodyLayer,
                    "button_a.atm",
                    "anchor_button",
                    new Vector3(-0.681f, 1.171f, 0.016f),
                    new Vector3(0.595f, 0.443f, 0.591f),
                    "AngleButton",
                    "AngleButtonInteractable",
                    "Upccelerator");

                // Discovers this instance's hierarchy and the embedded angle meshes at runtime,
                // so no managed field bindings are stored on the prefab instance.
                upccelerator.AddComponent<UpccAngleSwitch>();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Upccelerator] Angle switch setup failed; keeping the fixed 30 degree look: " +
                    e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
