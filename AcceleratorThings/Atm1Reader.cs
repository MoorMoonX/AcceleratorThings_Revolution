using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace AcceleratorThings
{
    // Raised when an embedded ATM1 payload is malformed or truncated.
    public sealed class AtmFormatException : Exception
    {
        public AtmFormatException(string message) : base(message)
        {
        }
    }

    public sealed class AtmAnchor
    {
        public string Name { get; private set; }
        // x, y, z in the model's Unity coordinates.
        public float[] Position { get; private set; }
        // x, y, z, w.
        public float[] Rotation { get; private set; }

        internal AtmAnchor(string name, float[] position, float[] rotation)
        {
            Name = name;
            Position = position;
            Rotation = rotation;
        }
    }

    public sealed class AtmMesh
    {
        public string Name { get; private set; }
        public int VertexCount { get; private set; }
        public int IndexCount { get; private set; }
        // Flat arrays: xyz per vertex, xy per UV, three indices per triangle.
        public float[] Positions { get; private set; }
        public float[] Normals { get; private set; }
        public float[] Uv0 { get; private set; }
        public float[] Uv1 { get; private set; }
        public int[] Indices { get; private set; }

        internal AtmMesh(string name, int vertexCount, int indexCount, float[] positions, float[] normals,
            float[] uv0, float[] uv1, int[] indices)
        {
            Name = name;
            VertexCount = vertexCount;
            IndexCount = indexCount;
            Positions = positions;
            Normals = normals;
            Uv0 = uv0;
            Uv1 = uv1;
            Indices = indices;
        }
    }

    public sealed class AtmModel
    {
        public IReadOnlyList<AtmMesh> Meshes { get; private set; }
        public IReadOnlyList<AtmAnchor> Anchors { get; private set; }

        internal AtmModel(List<AtmMesh> meshes, List<AtmAnchor> anchors)
        {
            Meshes = meshes;
            Anchors = anchors;
        }
    }

    // Strict reader for the little-endian ATM1 format produced by the model export script.
    // Pure C# with no Unity types so it can be compiled and tested offline.
    public static class Atm1Reader
    {
        private const int HeaderSize = 8;
        private const int MinMeshBytes = 1 + 1 + 8 + 40 + 6;
        private const int MinAnchorBytes = 1 + 1 + 28;
        private const int MaxVertexCount = 65535;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static AtmModel Parse(byte[] data)
        {
            if (data == null)
                throw new AtmFormatException("ATM1 data is null");
            if (data.Length < HeaderSize)
                throw new AtmFormatException("ATM1 header is truncated");
            if (data[0] != (byte)'A' || data[1] != (byte)'T' || data[2] != (byte)'M' || data[3] != (byte)'1')
                throw new AtmFormatException("ATM1 magic is invalid");

            int offset = 4;
            int meshCount = ReadUInt16(data, ref offset);
            int anchorCount = ReadUInt16(data, ref offset);
            long minimumLength = HeaderSize + (long)meshCount * MinMeshBytes + (long)anchorCount * MinAnchorBytes;
            if (data.Length < minimumLength)
                throw new AtmFormatException("ATM1 payload is truncated for its declared counts");

            List<AtmMesh> meshes = new List<AtmMesh>(meshCount);
            for (int i = 0; i < meshCount; i++)
                meshes.Add(ReadMesh(data, ref offset, i));

            List<AtmAnchor> anchors = new List<AtmAnchor>(anchorCount);
            for (int i = 0; i < anchorCount; i++)
                anchors.Add(ReadAnchor(data, ref offset, i));

            if (offset != data.Length)
                throw new AtmFormatException("ATM1 payload has trailing data");

            return new AtmModel(meshes, anchors);
        }

        private static AtmMesh ReadMesh(byte[] data, ref int offset, int meshIndex)
        {
            string name = ReadName(data, ref offset, "mesh", meshIndex);
            uint vertexCountRaw = ReadUInt32(data, ref offset);
            uint indexCountRaw = ReadUInt32(data, ref offset);
            if (vertexCountRaw == 0 || vertexCountRaw > MaxVertexCount)
                throw new AtmFormatException("ATM1 mesh '" + name + "' has an invalid vertex count");
            if (indexCountRaw < 3 || indexCountRaw % 3 != 0 || indexCountRaw > int.MaxValue)
                throw new AtmFormatException("ATM1 mesh '" + name + "' has an invalid index count");

            int vertexCount = (int)vertexCountRaw;
            int indexCount = (int)indexCountRaw;
            float[] positions = ReadFloats(data, ref offset, checked(vertexCount * 3), "positions", name);
            float[] normals = ReadFloats(data, ref offset, checked(vertexCount * 3), "normals", name);
            float[] uv0 = ReadFloats(data, ref offset, checked(vertexCount * 2), "uv0", name);
            float[] uv1 = ReadFloats(data, ref offset, checked(vertexCount * 2), "uv1", name);

            long indexBytes = (long)indexCount * 2;
            if (offset + indexBytes > data.Length)
                throw new AtmFormatException("ATM1 mesh '" + name + "' indices are truncated");
            int[] indices = new int[indexCount];
            for (int i = 0; i < indexCount; i++)
            {
                int index = ReadUInt16(data, ref offset);
                if (index >= vertexCount)
                    throw new AtmFormatException("ATM1 mesh '" + name + "' index " + index + " is out of range");
                indices[i] = index;
            }

            return new AtmMesh(name, vertexCount, indexCount, positions, normals, uv0, uv1, indices);
        }

        private static AtmAnchor ReadAnchor(byte[] data, ref int offset, int anchorIndex)
        {
            string name = ReadName(data, ref offset, "anchor", anchorIndex);
            float[] position = ReadFloats(data, ref offset, 3, "position", name);
            float[] rotation = ReadFloats(data, ref offset, 4, "rotation", name);
            double lengthSquared = 0.0;
            for (int i = 0; i < 4; i++)
                lengthSquared += (double)rotation[i] * rotation[i];
            if (lengthSquared < 1e-12)
                throw new AtmFormatException("ATM1 anchor '" + name + "' has a zero rotation quaternion");
            return new AtmAnchor(name, position, rotation);
        }

        private static string ReadName(byte[] data, ref int offset, string kind, int index)
        {
            EnsureRemaining(data, offset, 1, "ATM1 " + kind + " " + index + " name length is truncated");
            int length = data[offset++];
            if (length == 0)
                throw new AtmFormatException("ATM1 " + kind + " " + index + " name is empty");
            EnsureRemaining(data, offset, length, "ATM1 " + kind + " " + index + " name is truncated");
            try
            {
                string name = StrictUtf8.GetString(data, offset, length);
                offset += length;
                return name;
            }
            catch (DecoderFallbackException)
            {
                throw new AtmFormatException("ATM1 " + kind + " " + index + " name is not valid UTF-8");
            }
        }

        private static float[] ReadFloats(byte[] data, ref int offset, int count, string field, string owner)
        {
            long bytes = (long)count * 4;
            EnsureRemaining(data, offset, bytes, "ATM1 '" + owner + "' " + field + " are truncated");
            float[] values = new float[count];
            for (int i = 0; i < count; i++)
            {
                float value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4));
                offset += 4;
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new AtmFormatException("ATM1 '" + owner + "' " + field + " contains a non-finite value");
                values[i] = value;
            }
            return values;
        }

        private static int ReadUInt16(byte[] data, ref int offset)
        {
            EnsureRemaining(data, offset, 2, "ATM1 payload is truncated");
            int value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
            offset += 2;
            return value;
        }

        private static uint ReadUInt32(byte[] data, ref int offset)
        {
            EnsureRemaining(data, offset, 4, "ATM1 payload is truncated");
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            offset += 4;
            return value;
        }

        private static void EnsureRemaining(byte[] data, int offset, long count, string message)
        {
            if (offset < 0 || count < 0 || offset > data.Length || count > data.Length - offset)
                throw new AtmFormatException(message);
        }
    }
}
