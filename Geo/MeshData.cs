using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Pure C# mesh builder (no UnityEngine dependency) supporting multiple colors/materials,
    /// world-space UV mapping, layer lifting, and post-drape area-weighted surface normal fitting.
    /// </summary>
    public sealed class MeshData
    {
        public readonly List<Vec3> Positions = new List<Vec3>();
        public readonly List<Vec3> Normals = new List<Vec3>();
        public readonly List<Vec2> Uvs = new List<Vec2>();
        public readonly List<int> Indices = new List<int>();

        public int VertexCount => Positions.Count;
        public int TriangleCount => Indices.Count / 3;

        public void Clear()
        {
            Positions.Clear();
            Normals.Clear();
            Uvs.Clear();
            Indices.Clear();
        }

        public int AddVertex(Vec3 pos, Vec3 normal, float u = 0f, float v = 0f)
        {
            int idx = Positions.Count;
            Positions.Add(pos);
            Normals.Add(normal);
            Uvs.Add(new Vec2(u, v));
            return idx;
        }

        public void AddTriangle(int a, int b, int c)
        {
            Indices.Add(a);
            Indices.Add(b);
            Indices.Add(c);
        }

        /// <summary>Adds a triangle wound to face the given normal (Unity left-handed CW when viewed from +normal).</summary>
        public void AddTriangleFacing(int a, int b, int c, Vec3 desiredNormal)
        {
            Vec3 ab = Positions[b] - Positions[a];
            Vec3 ac = Positions[c] - Positions[a];
            // In Unity left-handed coordinates, Cross(ab, ac) points in the front-face normal direction for CW winding.
            Vec3 n = Vec3.Cross(ab, ac);
            if (Vec3.Dot(n, desiredNormal) >= 0f)
            {
                Indices.Add(a);
                Indices.Add(b);
                Indices.Add(c);
            }
            else
            {
                Indices.Add(a);
                Indices.Add(c);
                Indices.Add(b);
            }
        }

        public void AddQuadFacing(int a, int b, int c, int d, Vec3 desiredNormal)
        {
            AddTriangleFacing(a, b, c, desiredNormal);
            AddTriangleFacing(a, c, d, desiredNormal);
        }

        public void Append(MeshData other, Vec3 offset)
        {
            if (other == null || other.VertexCount == 0)
                return;
            int baseIdx = Positions.Count;
            for (int i = 0; i < other.VertexCount; i++)
            {
                Positions.Add(other.Positions[i] + offset);
                Normals.Add(other.Normals[i]);
                Uvs.Add(other.Uvs[i]);
            }
            for (int i = 0; i < other.Indices.Count; i++)
                Indices.Add(baseIdx + other.Indices[i]);
        }

        /// <summary>
        /// Assigns continuous world-space UVs in tile units (e.g. 1 tile = 2m) so road paint grain
        /// flows seamlessly across all markings in a junction.
        /// </summary>
        public void ApplyWorldPlanarUv(float tileSizeMetres = 2.0f)
        {
            float inv = tileSizeMetres > 1e-4f ? 1f / tileSizeMetres : 0.5f;
            for (int i = 0; i < Positions.Count; i++)
            {
                Vec3 p = Positions[i];
                Vec3 n = Normals[i];
                bool flat = Math.Abs(n.Y) >= 0.5f;
                float u = (flat || Math.Abs(n.Z) >= Math.Abs(n.X) ? p.X : p.Z) * inv;
                float v = (flat ? p.Z : p.Y) * inv;
                Uvs[i] = new Vec2(u, v);
            }
        }

        /// <summary>
        /// Recomputes smooth upward vertex normals from draped triangle geometry so paint on sloped
        /// or crowned junctions/roundabouts receives accurate lighting.
        /// </summary>
        public void FitSurfaceNormals()
        {
            int count = Positions.Count;
            if (count == 0 || Indices.Count < 3)
                return;

            var acc = new Vec3[count];
            var isSideWall = new bool[count];

            for (int i = 0; i + 2 < Indices.Count; i += 3)
            {
                int a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
                if (Normals[a].Y < 0.5f || Normals[b].Y < 0.5f || Normals[c].Y < 0.5f)
                {
                    isSideWall[a] = isSideWall[b] = isSideWall[c] = true;
                    continue;
                }
                Vec3 cross = Vec3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
                if (cross.Y < 0f) cross = -cross;
                float len = cross.Length;
                if (len < 1e-10f || cross.Y < 0.5f * len)
                    continue;
                acc[a] = acc[a] + cross;
                acc[b] = acc[b] + cross;
                acc[c] = acc[c] + cross;
            }

            for (int i = 0; i < count; i++)
            {
                if (!isSideWall[i] && acc[i].LengthSq > 1e-12f)
                    Normals[i] = acc[i].Normalized();
            }
        }

        public void ComputeBounds(out Vec3 min, out Vec3 max)
        {
            if (Positions.Count == 0)
            {
                min = max = Vec3.Zero;
                return;
            }
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue;
            float x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i < Positions.Count; i++)
            {
                Vec3 p = Positions[i];
                if (p.X < x0) x0 = p.X;
                if (p.Y < y0) y0 = p.Y;
                if (p.Z < z0) z0 = p.Z;
                if (p.X > x1) x1 = p.X;
                if (p.Y > y1) y1 = p.Y;
                if (p.Z > z1) z1 = p.Z;
            }
            min = new Vec3(x0, y0, z0);
            max = new Vec3(x1, y1, z1);
        }
    }

    public enum MarkingColor
    {
        White = 0,
        Yellow = 1,
        Red = 2,             // Cycle track / red lane / red accent
        Green = 3,           // Bus / eco lane
        Blue = 4,            // Special zone / parking
        Asphalt = 5,         // Asphalt cover / dark patch
        Black = 6,           // Contrast outline / black stripes
        Concrete = 7,        // 3D raised island curb
        ShutoSkyBlue = 8,    // Shuto Expressway Bayshore Sky Blue (湾岸蓝)
        ShutoCoral = 9,      // Shuto Expressway Coral / Pink-Red (首都高珊瑚红)
        ShutoTerracotta = 10,// Shuto Expressway Ramp Brick-Orange (首都高砖橙)
        ShutoEmerald = 11,   // Shuto Expressway Emerald Green (首都高翠绿)
        ShutoPurple = 12,    // Shuto Expressway Route Purple (首都高紫)
        ShutoAmber = 13      // Shuto Expressway Caution Amber-Orange (首都高暖橙)
    }

    /// <summary>Bucketed meshes per color for one junction/roundabout.</summary>
    public sealed class JunctionMeshSet
    {
        public readonly Dictionary<MarkingColor, MeshData> ByColor = new Dictionary<MarkingColor, MeshData>();

        public MeshData GetOrCreate(MarkingColor color)
        {
            if (!ByColor.TryGetValue(color, out MeshData mesh))
            {
                mesh = new MeshData();
                ByColor[color] = mesh;
            }
            return mesh;
        }

        public int TotalVertices
        {
            get
            {
                int n = 0;
                foreach (MeshData m in ByColor.Values) n += m.VertexCount;
                return n;
            }
        }

        public int TotalTriangles
        {
            get
            {
                int n = 0;
                foreach (MeshData m in ByColor.Values) n += m.TriangleCount;
                return n;
            }
        }
    }
}
