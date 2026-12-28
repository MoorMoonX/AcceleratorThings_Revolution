using System;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Shared side-button builder used by the Accelefilter reverse button and the
    // Vaccelerator suction button. It mounts the A-style bracket from an embedded ATM1
    // payload (body mesh with the device material, plus its COL mesh as a solid collider),
    // places the native green button head on the bracket's anchor, and adds the interaction
    // box. When the bracket cannot be loaded it keeps the original primitive cone/cylinder
    // layout so the button keeps working. The bracket and fallback stand are siblings of
    // buttonRoot, never children, so per-device brightness only affects the button head.
    internal static class DeviceButtonVisual
    {
        private const float FallbackRootX = -1.45f;
        private const float FallbackRootZ = 0.02f;
        private const float FallbackHeadY = 1.2f;
        private const float FallbackTargetY = 1.35f;
        private const float FallbackStandY = 0.6f;

        internal static void AttachSideButton(
            Transform deviceRoot,
            Material deviceMaterial,
            int bodyLayer,
            string bracketFile,
            string anchorName,
            Vector3 interactionCenter,
            Vector3 interactionSize,
            string buttonRootName,
            string interactableName,
            string logTag)
        {
            string tag = string.IsNullOrEmpty(logTag) ? "DeviceButton" : logTag;
            string prefix = "[" + tag + "]";

            // The button root stays at the device origin so anchor, mount and interaction
            // values are all in device-root metres. It holds only the button head and its
            // interaction target: VacceleratorSwitch copies and dims the renderers under it.
            GameObject buttonRoot = new GameObject(buttonRootName);
            buttonRoot.transform.SetParent(deviceRoot, false);
            buttonRoot.transform.localPosition = Vector3.zero;
            buttonRoot.transform.localRotation = Quaternion.identity;
            buttonRoot.transform.localScale = Vector3.one;

            ModelAsset bracket = DeviceButtonArt.LoadButtonBracket(bracketFile, anchorName);
            bool bracketMounted = false;
            Vector3 headPosition = Vector3.zero;
            Quaternion headRotation = Quaternion.identity;
            if (bracket != null)
            {
                int dot = bracketFile.LastIndexOf('.');
                string colName = (dot > 0 ? bracketFile.Substring(0, dot) : bracketFile) + "_COL";
                Mesh bodyMesh = bracket.GetMesh("body");
                Mesh colMesh = bracket.GetMesh(colName);
                AtmAnchor anchor = bracket.GetAnchor(anchorName);
                if (bodyMesh != null && colMesh != null && anchor != null)
                {
                    GameObject stand = null;
                    try
                    {
                        stand = new GameObject("ButtonStand");
                        stand.layer = bodyLayer;
                        stand.transform.SetParent(deviceRoot, false);
                        stand.transform.localPosition = new Vector3(
                            DeviceButtonRules.BracketMountX,
                            DeviceButtonRules.BracketMountY,
                            DeviceButtonRules.BracketMountZ);
                        stand.transform.localRotation = Quaternion.identity;
                        stand.transform.localScale = Vector3.one;

                        MeshFilter standFilter = stand.AddComponent<MeshFilter>();
                        standFilter.sharedMesh = bodyMesh;
                        MeshRenderer standRenderer = stand.AddComponent<MeshRenderer>();
                        standRenderer.sharedMaterial = deviceMaterial;

                        GameObject standColliderObject = new GameObject("ButtonStand_COL");
                        standColliderObject.layer = bodyLayer;
                        standColliderObject.transform.SetParent(stand.transform, false);
                        standColliderObject.transform.localPosition = Vector3.zero;
                        standColliderObject.transform.localRotation = Quaternion.identity;
                        standColliderObject.transform.localScale = Vector3.one;
                        MeshCollider standCollider = standColliderObject.AddComponent<MeshCollider>();
                        standCollider.convex = false;
                        standCollider.isTrigger = false;
                        standCollider.sharedMesh = colMesh;

                        headPosition = stand.transform.localPosition + new Vector3(
                            anchor.Position[0], anchor.Position[1], anchor.Position[2]);
                        headRotation = NormalizeQuaternion(new Quaternion(
                            anchor.Rotation[0], anchor.Rotation[1], anchor.Rotation[2], anchor.Rotation[3]));
                        bracketMounted = true;
                    }
                    catch (Exception e)
                    {
                        MelonLogger.Warning(prefix + " Building the button bracket failed; using the fallback stand: " + e.GetType().Name);
                        if (stand != null)
                            UnityEngine.Object.DestroyImmediate(stand);
                        headPosition = Vector3.zero;
                        headRotation = Quaternion.identity;
                    }
                }
            }

            GameObject visual = new GameObject("ButtonVisual");
            visual.transform.SetParent(buttonRoot.transform, false);
            visual.transform.localScale = Vector3.one;
            if (bracketMounted)
            {
                visual.transform.localPosition = headPosition;
                visual.transform.localRotation = headRotation;
            }
            else
            {
                visual.transform.localPosition = new Vector3(FallbackRootX, FallbackHeadY, FallbackRootZ);
                visual.transform.localRotation = Quaternion.identity;
            }

            Material accent = null;
            bool visualCreated = false;
            GameObject donor = FindNativeButtonBase();
            if (donor != null)
            {
                try
                {
                    GameObject clone = UnityEngine.Object.Instantiate(donor, visual.transform);
                    clone.name = "NativeButtonBase";
                    clone.transform.localPosition = Vector3.zero;
                    clone.transform.localRotation = Quaternion.identity;
                    clone.transform.localScale = Vector3.one;
                    StripButtonComponents(clone);
                    clone.SetActive(true);
                    visualCreated = true;
                    MeshRenderer renderer = clone.GetComponentInChildren<MeshRenderer>(true);
                    if (renderer != null)
                        accent = renderer.sharedMaterial;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning(prefix + " Native button clone failed; using fallback button: " + e.GetType().Name);
                    accent = null;
                }
            }

            if (!visualCreated)
            {
                accent = CreateTintedMaterial(deviceMaterial, new Color(0.22f, 0.78f, 0.32f, 1f));
                Material baseMaterial = CreateTintedMaterial(deviceMaterial, new Color(0.12f, 0.15f, 0.13f, 1f));
                CreatePrimitivePart(visual.transform, "ButtonBase", PrimitiveType.Cylinder,
                    new Vector3(0f, -0.06f, 0f), Quaternion.identity, new Vector3(0.42f, 0.06f, 0.42f), baseMaterial);
                CreatePrimitivePart(visual.transform, "ButtonCap", PrimitiveType.Cylinder,
                    new Vector3(0f, 0.12f, 0f), Quaternion.identity, new Vector3(0.30f, 0.12f, 0.30f), accent);
                MelonLogger.Msg(prefix + " Native green button prefab not loaded; using fallback button visual.");
            }
            if (accent == null)
                accent = CreateTintedMaterial(deviceMaterial, new Color(0.22f, 0.78f, 0.32f, 1f));

            if (!bracketMounted)
            {
                CreatePrimitivePart(deviceRoot, "ButtonStand", PrimitiveType.Cylinder,
                    new Vector3(FallbackRootX, FallbackStandY, FallbackRootZ), Quaternion.identity,
                    new Vector3(0.16f, 0.6f, 0.16f), accent);
            }

            GameObject buttonTarget = new GameObject(interactableName);
            buttonTarget.transform.SetParent(buttonRoot.transform, false);
            buttonTarget.layer = DeviceButtonInteractable.InteractionLayer;
            // Solid box on RaycastOnly: the native UIDetector sphere cast collects every hit in
            // its mask (including the device's Bounds capsule), then picks the interactable among
            // them. The box only has to stay visible to that mask and blocks nothing itself.
            Vector3 boxSize;
            if (bracketMounted)
            {
                buttonTarget.transform.localPosition = interactionCenter;
                boxSize = interactionSize;
            }
            else
            {
                buttonTarget.transform.localPosition = new Vector3(FallbackRootX, FallbackTargetY, FallbackRootZ);
                boxSize = new Vector3(0.55f, 0.6f, 0.55f);
            }
            buttonTarget.transform.localRotation = Quaternion.identity;
            BoxCollider buttonCollider = buttonTarget.AddComponent<BoxCollider>();
            buttonCollider.isTrigger = false;
            buttonCollider.center = Vector3.zero;
            buttonCollider.size = boxSize;
            buttonTarget.AddComponent<DeviceButtonInteractable>();
        }

        private static Quaternion NormalizeQuaternion(Quaternion q)
        {
            float length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (length <= 1e-6f)
                return Quaternion.identity;
            float inv = 1f / length;
            return new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
        }

        internal static GameObject FindNativeButtonBase()
        {
            try
            {
                GameObject[] objects = Resources.FindObjectsOfTypeAll<GameObject>();
                if (objects == null)
                    return null;
                GameObject best = null;
                bool bestPreferred = false;
                for (int i = 0; i < objects.Length; i++)
                {
                    GameObject go = objects[i];
                    if (go == null || go.name != "button_base")
                        continue;
                    if (go.transform.FindChild("button_button") == null)
                        continue;
                    if (go.GetComponent<MeshFilter>() == null || go.GetComponent<MeshRenderer>() == null)
                        continue;
                    Transform parent = go.transform.parent;
                    string parentName = parent != null ? parent.name : string.Empty;
                    bool preferred = parentName.IndexOf("techActivator", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (best == null || (preferred && !bestPreferred))
                    {
                        best = go;
                        bestPreferred = preferred;
                        if (preferred)
                            break;
                    }
                }
                return best;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static void StripButtonComponents(GameObject clone)
        {
            Collider[] colliders = clone.GetComponentsInChildren<Collider>(true);
            if (colliders != null)
                for (int i = 0; i < colliders.Length; i++)
                    if (colliders[i] != null)
                        UnityEngine.Object.DestroyImmediate(colliders[i]);
            Animator[] animators = clone.GetComponentsInChildren<Animator>(true);
            if (animators != null)
                for (int i = 0; i < animators.Length; i++)
                    if (animators[i] != null)
                        UnityEngine.Object.DestroyImmediate(animators[i]);
            Rigidbody[] bodies = clone.GetComponentsInChildren<Rigidbody>(true);
            if (bodies != null)
                for (int i = 0; i < bodies.Length; i++)
                    if (bodies[i] != null)
                        UnityEngine.Object.DestroyImmediate(bodies[i]);
            MonoBehaviour[] behaviours = clone.GetComponentsInChildren<MonoBehaviour>(true);
            if (behaviours != null)
                for (int i = 0; i < behaviours.Length; i++)
                    if (behaviours[i] != null)
                        UnityEngine.Object.DestroyImmediate(behaviours[i]);
        }

        internal static GameObject CreatePrimitivePart(
            Transform parent,
            string name,
            PrimitiveType type,
            Vector3 localPosition,
            Quaternion localRotation,
            Vector3 localScale,
            Material material)
        {
            GameObject part = GameObject.CreatePrimitive(type);
            part.name = name;
            Collider collider = part.GetComponent<Collider>();
            if (collider != null)
                UnityEngine.Object.DestroyImmediate(collider);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            part.transform.localRotation = localRotation;
            part.transform.localScale = localScale;
            if (material != null)
            {
                MeshRenderer renderer = part.GetComponent<MeshRenderer>();
                if (renderer != null)
                    renderer.sharedMaterial = material;
            }
            return part;
        }

        internal static Material CreateTintedMaterial(Material template, Color color)
        {
            try
            {
                Material material = template != null ? new Material(template) : null;
                if (material == null)
                {
                    Shader shader = Shader.Find("HDRP/Lit");
                    if (shader == null)
                        shader = Shader.Find("Standard");
                    if (shader == null)
                        return null;
                    material = new Material(shader);
                }
                material.hideFlags = HideFlags.HideAndDontSave;
                if (material.HasProperty(MaterialIds.BaseColor))
                    material.SetColor(MaterialIds.BaseColor, color);
                if (material.HasProperty(MaterialIds.Color))
                    material.SetColor(MaterialIds.Color, color);
                material.color = color;
                return material;
            }
            catch (Exception)
            {
                return template;
            }
        }
    }
}
