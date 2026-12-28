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
using UnityEngine;

namespace AcceleratorThings.Devices
{
    internal static class Triaccelerator
    {
        internal static void CreatePrefab(GadgetDefinition definition, Il2CppReferenceArray<UnityEngine.Object> objs, Material m)
        {
            GameObject triaccelerator = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("gadgetAccelerator"), EntryPoint.prefabParent);
            triaccelerator.transform.localPosition = Vector3.zero;
            triaccelerator.GetComponent<Gadget>().identType = definition;
            definition.prefab = triaccelerator;

            GameObject trimodel = triaccelerator.transform.GetChild(0).gameObject;
            GameObject triaccelTrigger = trimodel.transform.GetChild(2).gameObject;

            GameObject triaccelTriggerContainer = new GameObject("AcceleratorTriggers");
            triaccelTriggerContainer.transform.SetParent(trimodel.transform);
            triaccelTriggerContainer.transform.localPosition = triaccelTrigger.transform.localPosition;
            triaccelTriggerContainer.transform.localScale = new Vector3(1.4861f, 1.4861f, 1.4861f);

            SphereCollider triggerContainerCollider = triaccelTriggerContainer.AddComponent<SphereCollider>();
            triggerContainerCollider.isTrigger = true;
            triggerContainerCollider.center = new Vector3(0, 0, -0.5f);
            triggerContainerCollider.radius = 0.5f;
            triaccelTriggerContainer.AddComponent<DoubleAccelerator>();

            triaccelTrigger.transform.localEulerAngles += new Vector3(0, 60, 0);
            triaccelTrigger.transform.localPosition += new Vector3(0.65f, 0, 0.45f);
            UnityEngine.Object.DestroyImmediate(triaccelTrigger.GetComponent<SphereCollider>());

            GameObject triaccelTrigger2 = UnityEngine.Object.Instantiate(triaccelTrigger, trimodel.transform);
            triaccelTrigger2.transform.localEulerAngles -= new Vector3(0, 120, 0);
            triaccelTrigger2.transform.localPosition -= new Vector3(1.3f, 0, 0);

            GameObject triaccelCustomModel = UnityEngine.Object.Instantiate(objs.First(x => x.name == "triaccelerator").Cast<GameObject>());
            triaccelCustomModel.transform.SetParent(trimodel.transform);
            triaccelCustomModel.transform.localPosition = Vector3.zero;
            triaccelCustomModel.transform.localEulerAngles = Vector3.zero;
            foreach (MeshRenderer rend in triaccelCustomModel.GetComponentsInChildren<MeshRenderer>())
            {
                rend.materials = new Material[]
                {
                    m,
                    m
                };
            }
            ModelArt.SetRenderersLayer(triaccelCustomModel, trimodel.layer);

            trimodel.GetComponent<MeshCollider>().sharedMesh = objs.First(x => x.name == "triaccelerator_COL").Cast<GameObject>().GetComponent<MeshFilter>().mesh;
            UnityEngine.Object.Destroy(trimodel.GetComponent<MeshFilter>());
            UnityEngine.Object.Destroy(trimodel.GetComponent<MeshRenderer>());
            UnityEngine.Object.Destroy(trimodel.transform.FindChild("model_acceleratorDecals").gameObject);
        }
    }
}
