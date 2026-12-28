using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AcceleratorThings
{
    internal sealed class ModelAsset
    {
        internal readonly Dictionary<string, Mesh> Meshes = new Dictionary<string, Mesh>();
        internal readonly Dictionary<string, AtmAnchor> Anchors = new Dictionary<string, AtmAnchor>();

        internal Mesh GetMesh(string name)
        {
            Mesh mesh;
            return name != null && Meshes.TryGetValue(name, out mesh) ? mesh : null;
        }

        internal AtmAnchor GetAnchor(string name)
        {
            AtmAnchor anchor;
            return name != null && Anchors.TryGetValue(name, out anchor) ? anchor : null;
        }
    }

    internal static class ModelArt
    {
        // Blueprint mode (GadgetsOverlayModeCustomPass) selects renderers by GameObject.layer.
        // Moves every mesh or skinned renderer under root onto the vanilla model_accelerator
        // layer so the custom body gets the placement outline. Callers pass only visual body
        // roots; FX, triggers, vacuum objects, interactables and bounds are not touched.
        internal static void SetRenderersLayer(GameObject root, int layer)
        {
            if (root == null)
                return;
            MeshRenderer[] meshRenderers = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < meshRenderers.Length; i++)
            {
                if (meshRenderers[i] != null)
                    meshRenderers[i].gameObject.layer = layer;
            }
            SkinnedMeshRenderer[] skinnedRenderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < skinnedRenderers.Length; i++)
            {
                if (skinnedRenderers[i] != null)
                    skinnedRenderers[i].gameObject.layer = layer;
            }
        }

        internal static Mesh BuildMesh(AtmMesh source, string namePrefix)
        {
            return BuildMesh(source, namePrefix, source.Positions, source.Normals);
        }

        // Same construction from replaced vertex data (for example a rotated copy of the
        // source mesh); null arrays keep the source positions or normals.
        internal static Mesh BuildMesh(AtmMesh source, string namePrefix, float[] positionData, float[] normalData)
        {
            float[] positionValues = positionData ?? source.Positions;
            float[] normalValues = normalData ?? source.Normals;
            int vertexCount = source.VertexCount;
            Vector3[] positions = new Vector3[vertexCount];
            Vector3[] normals = new Vector3[vertexCount];
            Vector2[] uv0 = new Vector2[vertexCount];
            Vector2[] uv1 = new Vector2[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                int p = i * 3;
                int uv = i * 2;
                positions[i] = new Vector3(positionValues[p], positionValues[p + 1], positionValues[p + 2]);
                normals[i] = new Vector3(normalValues[p], normalValues[p + 1], normalValues[p + 2]);
                uv0[i] = new Vector2(source.Uv0[uv], source.Uv0[uv + 1]);
                uv1[i] = new Vector2(source.Uv1[uv], source.Uv1[uv + 1]);
            }

            Mesh mesh = new Mesh();
            mesh.name = namePrefix + source.Name;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.SetVertices(new Il2CppStructArray<Vector3>(positions));
            mesh.SetNormals(new Il2CppStructArray<Vector3>(normals));
            mesh.SetUVs(0, new Il2CppStructArray<Vector2>(uv0));
            mesh.SetUVs(1, new Il2CppStructArray<Vector2>(uv1));
            mesh.SetTriangles(new Il2CppStructArray<int>(source.Indices), 0, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static ModelAsset LoadEmbeddedAsset(string fileName, string namePrefix,
            string[] requiredMeshes, string[] requiredAnchors, List<UnityEngine.Object> keepAlive)
        {
            byte[] data = EntryPoint.GetAsset(fileName);
            AtmModel parsed = Atm1Reader.Parse(data);
            ModelAsset asset = new ModelAsset();
            for (int i = 0; i < parsed.Meshes.Count; i++)
            {
                AtmMesh source = parsed.Meshes[i];
                Mesh built = BuildMesh(source, namePrefix);
                if (built == null)
                    continue;
                asset.Meshes[source.Name] = built;
                keepAlive.Add(built);
            }
            for (int i = 0; i < parsed.Anchors.Count; i++)
            {
                AtmAnchor anchor = parsed.Anchors[i];
                asset.Anchors[anchor.Name] = anchor;
            }
            if (requiredMeshes != null)
            {
                for (int i = 0; i < requiredMeshes.Length; i++)
                {
                    if (!asset.Meshes.ContainsKey(requiredMeshes[i]))
                        throw new InvalidOperationException("embedded ATM1 model is missing mesh '" + requiredMeshes[i] + "'");
                }
            }
            if (requiredAnchors != null)
            {
                for (int i = 0; i < requiredAnchors.Length; i++)
                {
                    if (!asset.Anchors.ContainsKey(requiredAnchors[i]))
                        throw new InvalidOperationException("embedded ATM1 model is missing anchor '" + requiredAnchors[i] + "'");
                }
            }
            return asset;
        }
    }
}
