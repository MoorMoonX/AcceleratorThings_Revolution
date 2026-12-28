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
    internal static class Bigccelerator
    {
        internal static void CreatePrefab(GadgetDefinition definition, Il2CppReferenceArray<UnityEngine.Object> objs, Material m)
        {
            GameObject bigccelerator = UnityEngine.Object.Instantiate(SRLookup.Get<GameObject>("gadgetAccelerator"), EntryPoint.prefabParent);
            bigccelerator.transform.localPosition = Vector3.zero;
            bigccelerator.GetComponent<Gadget>().identType = definition;
            definition.prefab = bigccelerator;

            GameObject bigmodel = bigccelerator.transform.GetChild(0).gameObject;

            GameObject bigccelCustomModel = UnityEngine.Object.Instantiate(objs.First(x => x.name == "bigccelerator").Cast<GameObject>());
            bigccelCustomModel.transform.SetParent(bigmodel.transform);
            bigccelCustomModel.transform.localPosition = Vector3.zero;
            bigccelCustomModel.transform.localEulerAngles = Vector3.zero;
            foreach (MeshRenderer rend in bigccelCustomModel.GetComponentsInChildren<MeshRenderer>())
            {
                rend.materials = new Material[]
                {
                    m,
                    m
                };
            }
            ModelArt.SetRenderersLayer(bigccelCustomModel, bigmodel.layer);

            Transform bigccelTrigger = bigmodel.transform.GetChild(2);
            bigccelTrigger.localPosition += new Vector3(0, 0.5f, 0);
            bigccelTrigger.localScale = new Vector3(2, 2, 2);
            Accelerator bigccelComponent = bigccelTrigger.GetComponent<Accelerator>();
            bigccelComponent._acceleratableTypeGroup = SRLookup.Get<IdentifiableTypeGroup>("IdentifiableTypesGroup");
            bigccelComponent._allowTarr = true;
            bigccelComponent._accelerationForce = new Vector3(0, 0, 50);
            PlayerAccelerator bigccelPlayer = bigccelTrigger.gameObject.AddComponent<PlayerAccelerator>();
            bigccelPlayer.launchedCue = bigccelComponent._itemAcceleratedCue;

            Transform bigfx = bigccelerator.transform.GetChild(1);
            bigfx.localPosition += new Vector3(0, 0.5f, 0);
            bigfx.localScale = new Vector3(2, 2, 2);

            bigmodel.GetComponent<MeshCollider>().sharedMesh = objs.First(x => x.name == "bigccelerator_COL").Cast<GameObject>().GetComponentInChildren<MeshFilter>().mesh;
            UnityEngine.Object.Destroy(bigmodel.GetComponent<MeshFilter>());
            UnityEngine.Object.Destroy(bigmodel.GetComponent<MeshRenderer>());
            UnityEngine.Object.Destroy(bigmodel.transform.FindChild("model_acceleratorDecals").gameObject);
        }
    }
}
