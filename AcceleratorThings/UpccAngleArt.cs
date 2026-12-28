using System;
using System.Collections.Generic;
using System.Globalization;
using MelonLoader;
using UnityEngine;

namespace AcceleratorThings
{
    // Builds and caches the tilted Upccelerator meshes from the embedded baseline payload.
    // Every angle is built once per process and shared by all placed gadgets; 30 degrees is the
    // untouched baseline geometry and returns no replacement meshes. Any failure is reported
    // once and treated as unavailable so the switch keeps the original look at 30 degrees.
    internal static class UpccAngleArt
    {
        internal const string FileName = "upccelerator_angle.atm";
        private const string BodyMeshName = "body";
        private const string StripesMeshName = "stripes";
        private const string CollisionMeshName = "upccelerator_COL";

        internal sealed class AngleMeshes
        {
            internal Mesh Body;
            internal Mesh Stripes;
            internal Mesh Collision;
        }

        private static readonly Dictionary<int, AngleMeshes> angleCache = new Dictionary<int, AngleMeshes>();
        private static readonly HashSet<int> failedAngles = new HashSet<int>();
        // Intermediate visual meshes (body and stripes only) keyed by angle in tenths of a
        // degree, built lazily on first use and shared by every placed gadget.
        private static readonly Dictionary<int, AngleMeshes> visualCache = new Dictionary<int, AngleMeshes>();
        private static readonly HashSet<int> failedVisuals = new HashSet<int>();
        private static readonly List<UnityEngine.Object> keepAlive = new List<UnityEngine.Object>();

        private static bool loadAttempted;
        private static bool sourceValid;
        private static AtmMesh sourceBody;
        private static AtmMesh sourceStripes;
        private static AtmMesh sourceCollision;
        private static bool[] collisionFixedVertices;

        internal static bool TryGetSourceCounts(out int bodyVertexCount, out int stripeVertexCount)
        {
            bodyVertexCount = 0;
            stripeVertexCount = 0;
            if (!EnsureLoaded())
                return false;
            bodyVertexCount = sourceBody.VertexCount;
            stripeVertexCount = sourceStripes.VertexCount;
            return true;
        }

        internal static AngleMeshes Get(int angle)
        {
            if (!UpccAngleRules.IsTiltedAngle(angle))
                return null;
            if (!EnsureLoaded())
                return null;
            AngleMeshes cached;
            if (angleCache.TryGetValue(angle, out cached))
                return cached;
            if (failedAngles.Contains(angle))
                return null;

            List<Mesh> created = new List<Mesh>();
            try
            {
                string prefix = "UpccAngle_" + angle + "_";
                Mesh body;
                Mesh stripes;
                AddVisualMeshes(angle, prefix, created, out body, out stripes);

                float[] collisionPositions = BuildCollisionPositions(angle);
                Mesh collision = ModelArt.BuildMesh(sourceCollision, prefix, collisionPositions, null);
                if (collision == null)
                    throw new InvalidOperationException("collision mesh construction returned null");
                created.Add(collision);

                AngleMeshes result = new AngleMeshes();
                result.Body = body;
                result.Stripes = stripes;
                result.Collision = collision;
                return CommitMeshes(angleCache, angle, result, created);
            }
            catch (Exception e)
            {
                DestroyCreatedMeshes(created);
                failedAngles.Add(angle);
                WarnOnce("Building angle " + angle + " failed", e);
                return null;
            }
        }

        // Grid spacing for intermediate visual meshes based on the combined body and stripes
        // vertex count (1.5 degrees up to the vertex budget, 3 degrees above it).
        internal static double GetVisualGridStep()
        {
            if (!EnsureLoaded())
                return UpccAngleRules.VisualGridFineStep;
            return UpccAngleRules.VisualGridStep(sourceBody.VertexCount + sourceStripes.VertexCount);
        }

        // Visual-only meshes (body and stripes, no collision) for a non-formal grid angle
        // strictly between 15 and 60 degrees. The formal angles 15/30/45/60 use Get/baseline.
        internal static AngleMeshes GetIntermediate(double angle)
        {
            if (double.IsNaN(angle) || double.IsInfinity(angle))
                return null;
            if (angle <= UpccAngleRules.Angles[0] || angle >= UpccAngleRules.Angles[UpccAngleRules.Angles.Length - 1])
                return null;
            if (angle == 30.0 || angle == 45.0)
                return null;
            if (!EnsureLoaded())
                return null;
            int key = (int)Math.Round(angle * 10.0);
            AngleMeshes cached;
            if (visualCache.TryGetValue(key, out cached))
                return cached;
            if (failedVisuals.Contains(key))
                return null;

            List<Mesh> created = new List<Mesh>();
            try
            {
                string prefix = "UpccAngle_v" + key + "_";
                Mesh body;
                Mesh stripes;
                AddVisualMeshes(angle, prefix, created, out body, out stripes);

                AngleMeshes result = new AngleMeshes();
                result.Body = body;
                result.Stripes = stripes;
                return CommitMeshes(visualCache, key, result, created);
            }
            catch (Exception e)
            {
                DestroyCreatedMeshes(created);
                failedVisuals.Add(key);
                string label = ((double)key / 10.0).ToString("0.0", CultureInfo.InvariantCulture);
                WarnOnce("Building intermediate angle " + label + " failed", e);
                return null;
            }
        }

        private static void AddVisualMeshes(double angle, string prefix, List<Mesh> created,
            out Mesh body, out Mesh stripes)
        {
            float[] bodyPositions;
            float[] bodyNormals;
            BuildVisualVertexData(angle, sourceBody, out bodyPositions, out bodyNormals);
            body = ModelArt.BuildMesh(sourceBody, prefix, bodyPositions, bodyNormals);
            if (body == null)
                throw new InvalidOperationException("body mesh construction returned null");
            created.Add(body);

            float[] stripePositions;
            float[] stripeNormals;
            BuildVisualVertexData(angle, sourceStripes, out stripePositions, out stripeNormals);
            stripes = ModelArt.BuildMesh(sourceStripes, prefix, stripePositions, stripeNormals);
            if (stripes == null)
                throw new InvalidOperationException("stripes mesh construction returned null");
            created.Add(stripes);
        }

        private static AngleMeshes CommitMeshes(Dictionary<int, AngleMeshes> cache, int key,
            AngleMeshes result, List<Mesh> created)
        {
            cache[key] = result;
            for (int i = 0; i < created.Count; i++)
                keepAlive.Add(created[i]);
            return result;
        }

        private static void DestroyCreatedMeshes(List<Mesh> created)
        {
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i] != null)
                    UnityEngine.Object.Destroy(created[i]);
            }
        }

        private static bool EnsureLoaded()
        {
            if (loadAttempted)
                return sourceValid;
            loadAttempted = true;
            try
            {
                byte[] data = EntryPoint.GetAsset(FileName);
                AtmModel parsed = Atm1Reader.Parse(data);
                for (int i = 0; i < parsed.Meshes.Count; i++)
                {
                    AtmMesh mesh = parsed.Meshes[i];
                    if (mesh.Name == BodyMeshName && sourceBody == null)
                        sourceBody = mesh;
                    else if (mesh.Name == StripesMeshName && sourceStripes == null)
                        sourceStripes = mesh;
                    else if (mesh.Name == CollisionMeshName && sourceCollision == null)
                        sourceCollision = mesh;
                }
                if (sourceBody == null || sourceStripes == null || sourceCollision == null)
                    throw new InvalidOperationException("embedded angle payload is missing a required mesh");
                int fixedVertexCount;
                int rotatingVertexCount;
                collisionFixedVertices = UpccAngleRules.ClassifyCollisionFixedVertices(
                    sourceCollision.VertexCount,
                    sourceCollision.Positions,
                    sourceCollision.Indices,
                    out fixedVertexCount,
                    out rotatingVertexCount);
                if (collisionFixedVertices == null || fixedVertexCount <= 0 || rotatingVertexCount <= 0)
                    throw new InvalidOperationException("collision mesh does not have separate fixed and rotating parts");
                sourceValid = true;
                return true;
            }
            catch (Exception e)
            {
                sourceValid = false;
                WarnOnce("Loading embedded angle meshes failed", e);
                return false;
            }
        }

        private static void BuildVisualVertexData(double angle, AtmMesh source, out float[] positions, out float[] normals)
        {
            int vertexCount = source.VertexCount;
            positions = new float[vertexCount * 3];
            normals = new float[vertexCount * 3];
            for (int i = 0; i < vertexCount; i++)
            {
                int p = i * 3;
                float x = source.Positions[p];
                float y = source.Positions[p + 1];
                float z = source.Positions[p + 2];
                float weight = UpccAngleRules.NeckBlendWeight(x, y, z);
                float ox;
                float oy;
                float oz;
                UpccAngleRules.TransformVisualPosition(angle, x, y, z, out ox, out oy, out oz);
                positions[p] = ox;
                positions[p + 1] = oy;
                positions[p + 2] = oz;
                float nx = source.Normals[p];
                float ny = source.Normals[p + 1];
                float nz = source.Normals[p + 2];
                UpccAngleRules.TransformVisualNormal(angle, weight, nx, ny, nz, out ox, out oy, out oz);
                normals[p] = ox;
                normals[p + 1] = oy;
                normals[p + 2] = oz;
            }
        }

        private static float[] BuildCollisionPositions(int angle)
        {
            int vertexCount = sourceCollision.VertexCount;
            float[] positions = new float[vertexCount * 3];
            for (int i = 0; i < vertexCount; i++)
            {
                int p = i * 3;
                float x = sourceCollision.Positions[p];
                float y = sourceCollision.Positions[p + 1];
                float z = sourceCollision.Positions[p + 2];
                if (!collisionFixedVertices[i])
                    UpccAngleRules.PlaceRingPoint(angle, x, y, z, out x, out y, out z);
                positions[p] = x;
                positions[p + 1] = y;
                positions[p + 2] = z;
            }
            return positions;
        }

        private static void WarnOnce(string context, Exception e)
        {
            try
            {
                MelonLogger.Warning("[UpccAngleArt] " + context + ": " + e.GetType().Name + ": " + e.Message);
            }
            catch (Exception)
            {
            }
        }
    }
}
