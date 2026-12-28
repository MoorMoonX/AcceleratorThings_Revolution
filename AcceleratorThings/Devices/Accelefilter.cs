using System;
using Il2Cpp;
using Il2CppInterop.Generator.Extensions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.Script.Util;
using Il2CppMonomiPark.SlimeRancher.Util;
using Il2CppMonomiPark.SlimeRancher.World;
using Il2CppSystem.Linq;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings.Devices
{
    internal static class Accelefilter
    {
        internal static void CreatePrefab(GadgetDefinition definition, Il2CppReferenceArray<UnityEngine.Object> objs, Material m)
        {
            GameObject accelefilter = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("gadgetAccelerator"), EntryPoint.prefabParent);
            accelefilter.transform.localPosition = Vector3.zero;
            accelefilter.GetComponent<Gadget>().identType = definition;
            definition.prefab = accelefilter;

            GameObject filtermodel = accelefilter.transform.GetChild(0).gameObject;
            GameObject filterTrigger = filtermodel.transform.GetChild(2).gameObject;

            GameObject filterTriggerContainer = new GameObject("AcceleratorTriggers");
            filterTriggerContainer.transform.SetParent(filtermodel.transform);
            filterTriggerContainer.transform.localPosition = filterTrigger.transform.localPosition;
            filterTriggerContainer.transform.localScale = new Vector3(1.4861f, 1.4861f, 1.4861f);

            SphereCollider filterContainerCollider = filterTriggerContainer.AddComponent<SphereCollider>();
            filterContainerCollider.isTrigger = true;
            filterContainerCollider.center = new Vector3(0, 0, -0.413f);
            filterContainerCollider.radius = 0.5f;
            filterTriggerContainer.AddComponent<FilterAccelerator>();

            filterTrigger.transform.localPosition += new Vector3(0, 0, 0.467f);
            UnityEngine.Object.DestroyImmediate(filterTrigger.GetComponent<SphereCollider>());

            GameObject filterTrigger2 = UnityEngine.Object.Instantiate(filterTrigger, filtermodel.transform);
            filterTrigger2.transform.localEulerAngles -= new Vector3(0, 90, 0);
            filterTrigger2.transform.localPosition -= new Vector3(1.098f, 0, 0.485f);

            GameObject filterCustomModel = UnityEngine.Object.Instantiate(objs.First(x => x.name == "accelefilter").Cast<GameObject>());
            filterCustomModel.transform.SetParent(filtermodel.transform);
            filterCustomModel.transform.localPosition = Vector3.zero;
            filterCustomModel.transform.localEulerAngles = Vector3.zero;
            foreach (MeshRenderer rend in filterCustomModel.GetComponentsInChildren<MeshRenderer>())
            {
                rend.materials = new Material[]
                {
                    m,
                    m
                };
            }
            ModelArt.SetRenderersLayer(filterCustomModel, filtermodel.layer);

            GameObject decorItemDisplay = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("decorItemDisplay"), filtermodel.transform);
            UnityEngine.Object.Destroy(decorItemDisplay.GetComponent<Gadget>());
            UnityEngine.Object.Destroy(decorItemDisplay.GetComponent<RegionMember>());
            decorItemDisplay.transform.localScale = new Vector3(0.75f, 0.75f, 0.75f);
            decorItemDisplay.transform.localPosition = new Vector3(0, 1.8f, 0);
            Transform decorItemDisplayModel = decorItemDisplay.transform.FindChild("model_techItemDisplay");
            UnityEngine.Object.Destroy(decorItemDisplayModel.transform.FindChild("techItemDisplay_decals").gameObject);
            UnityEngine.Object.Destroy(decorItemDisplay.transform.FindChild("techDepositorPort_inputOutput").gameObject);
            Transform itemDisplayBase = decorItemDisplayModel.FindChild("techItemDisplay_base");
            itemDisplayBase.GetComponent<MeshFilter>().mesh =
                objs.First(x => x.name == "accelefilter_itembase").Cast<GameObject>().GetComponent<MeshFilter>().mesh;
            ModelArt.SetRenderersLayer(itemDisplayBase.gameObject, filtermodel.layer);
            decorItemDisplayModel.FindChild("ItemAttachPoint/ItemAttachPoint_offset").localScale = new Vector3(0.933f, 0.933f, 0.933f);
            decorItemDisplay.transform.FindChild("triggerDeposit").localPosition = new Vector3(0, 2.2f, 0);
            decorItemDisplay.transform.FindChild("triggerDeposit").localEulerAngles = new Vector3(-90, 0, 0);

            filtermodel.GetComponent<MeshCollider>().sharedMesh = objs.First(x => x.name == "accelefilter_COL").Cast<GameObject>().GetComponent<MeshFilter>().mesh;
            UnityEngine.Object.Destroy(filtermodel.GetComponent<MeshFilter>());
            UnityEngine.Object.Destroy(filtermodel.GetComponent<MeshRenderer>());
            UnityEngine.Object.Destroy(decorItemDisplay.GetComponentInChildren<CapsuleCollider>());
            UnityEngine.Object.Destroy(filtermodel.transform.FindChild("model_acceleratorDecals").gameObject);

            AttachSidePortInsert(filtermodel, filterCustomModel.transform, m);
            AttachReverseDirection(accelefilter, m, filtermodel.layer);
        }

        // Adds the visual-only lining to the filter model's side port. The model node already
        // carries the game's 180 degree yaw and the payload is authored in model coordinates,
        // so local zero at 0 degrees lines up with the port. It then moves under the shell so it
        // follows the direction-switch turn. A load failure leaves the port as is.
        private static void AttachSidePortInsert(GameObject filtermodel, Transform shell, Material deviceMaterial)
        {
            try
            {
                ModelAsset insert = SidePortInsertArt.LoadModel();
                if (insert == null)
                    return;
                Mesh mesh = insert.GetMesh("body");
                if (mesh == null)
                    return;
                GameObject sidePort = new GameObject("SidePortInsert");
                sidePort.layer = filtermodel.layer;
                sidePort.transform.SetParent(filtermodel.transform, false);
                sidePort.transform.localPosition = Vector3.zero;
                sidePort.transform.localRotation = Quaternion.identity;
                sidePort.transform.localScale = Vector3.one;
                sidePort.transform.SetParent(shell, true);
                MeshFilter filter = sidePort.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                MeshRenderer renderer = sidePort.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = deviceMaterial;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Accelefilter] Side-port insert setup failed; keeping the original side port: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void AttachReverseDirection(GameObject accelefilter, Material deviceMaterial, int bodyLayer)
        {
            try
            {
                Transform fxTransform = accelefilter.transform.FindChild("FX_Accelerator");
                if (fxTransform == null && accelefilter.transform.childCount > 1)
                    fxTransform = accelefilter.transform.GetChild(1);
                if (fxTransform == null)
                    MelonLogger.Warning("[Accelefilter] FX_Accelerator was not found; reverse direction will not rotate its FX.");

                // A-style bracket with the button head on anchor_button and the shared
                // interaction box, all in device-root metres.
                DeviceButtonVisual.AttachSideButton(
                    accelefilter.transform,
                    deviceMaterial,
                    bodyLayer,
                    "button_a.atm",
                    "anchor_button",
                    new Vector3(-0.681f, 1.171f, 0.016f),
                    new Vector3(0.595f, 0.443f, 0.591f),
                    "ReverseDirectionButton",
                    "ReverseDirectionInteractable",
                    "Accelefilter");

                // Both components discover this instance's hierarchy at runtime after placement,
                // so no managed field bindings are stored on the inactive prefab instance.
                accelefilter.AddComponent<DeviceDirectionFlip>();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[Accelefilter] Reverse direction setup failed: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
