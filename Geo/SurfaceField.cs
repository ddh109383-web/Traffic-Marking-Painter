using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// High-precision 3D road elevation field for a junction or roundabout, constructed from sampled road surface quads/triangles
    /// (EdgeNodeGeometry + EdgeGeometry). Supports fast spatial-grid height projection, multi-level overpass filtering,
    /// and optional triangle clipping/draping so markings hug slopes, crowns, and warped roundabouts without floating or Z-fighting.
    /// </summary>
    public sealed class SurfaceField
    {
        public const float BasePaintLift = 0.008f;  // 8 mm above asphalt: razor-flush under vehicle tires even at bumper-cam POV
        public const float LayerStepLift = 0.003f;  // 3 mm between stacked layers (e.g. white lines over red/blue lane)
        public const float MaxVerticalDelta = 8.0f; // Ignore overpasses/tunnels farther than 8m vertically

        private struct TriPatch
        {
            public Vec2 A, B, C;
            public float PlaneA, PlaneB, PlaneC; // y = PlaneA * x + PlaneB * z + PlaneC
            public float MinX, MaxX, MinZ, MaxZ;
            public float MeanY;
            public bool IsFiller;
        }

        private struct HeightPin
        {
            public float X, Z;
            public float BaseY;
            public float Delta;
        }

        private readonly List<TriPatch> m_Patches = new List<TriPatch>();
        private readonly List<Vec3> m_RawPins = new List<Vec3>();
        private readonly List<HeightPin> m_Pins = new List<HeightPin>();
        private List<int>[] m_Grid;
        private TriPatch[] m_Arr; // m_Patches as of the last BuildIndex, so lookups can read patches by reference instead of copying them
        private float m_GridMinX, m_GridMinZ, m_CellSize = 4f;
        private int m_Cols, m_Rows;
        private float m_FallbackY;
        private bool m_Indexed;

        public int PatchCount => m_Patches.Count;

        public SurfaceField(float fallbackY = 0f)
        {
            m_FallbackY = fallbackY;
        }

        public void SetFallbackY(float y) => m_FallbackY = y;

        /// <summary>True when both fields were built from the same road triangles and height pins.</summary>
        public bool HasSameShape(SurfaceField other)
        {
            if (other == null || m_Patches.Count != other.m_Patches.Count || m_RawPins.Count != other.m_RawPins.Count) return false;
            for (int i = 0; i < m_Patches.Count; i++)
            {
                TriPatch p = m_Patches[i], q = other.m_Patches[i];
                if (!p.A.Equals(q.A) || !p.B.Equals(q.B) || !p.C.Equals(q.C) ||
                    p.PlaneA != q.PlaneA || p.PlaneB != q.PlaneB || p.PlaneC != q.PlaneC) return false;
            }
            for (int i = 0; i < m_RawPins.Count; i++)
                if (!m_RawPins[i].Equals(other.m_RawPins[i])) return false;
            return true;
        }

        public void AddQuad(Vec3 a, Vec3 b, Vec3 c, Vec3 d, bool isFiller = false)
        {
            AddTriangle(a, b, c, isFiller);
            AddTriangle(a, c, d, isFiller);
            // On warped/twisted elevated highway ramps & bridge Y-forks, one quad diagonal can sag several cm below
            // the opposite diagonal. Adding the cross-diagonal pair when non-planar (>2mm twist) lets SamplePatchY's
            // upper-envelope pass track the true convex bridge deck with 0.0mm change on flat city streets!
            float diagDiff = Math.Abs(0.5f * (a.Y + c.Y) - 0.5f * (b.Y + d.Y));
            if (diagDiff > 0.002f)
            {
                AddTriangle(a, b, d, isFiller);
                AddTriangle(b, c, d, isFiller);
            }
        }

        public void AddTriangle(Vec3 a, Vec3 b, Vec3 c, bool isFiller = false)
        {
            Vec2 pa = a.XZ, pb = b.XZ, pc = c.XZ;
            float area2 = Vec2.Cross(pb - pa, pc - pa);
            if (Math.Abs(area2) < 1e-5f)
                return;
            if (area2 < 0f)
            {
                // Make CCW in XZ so cross(edge, p - v) >= 0 means inside
                Vec3 tmp = b; b = c; c = tmp;
                Vec2 tmp2 = pb; pb = pc; pc = tmp2;
                area2 = -area2;
            }

            // Solve plane y = A*x + B*z + C
            float dx1 = pb.X - pa.X, dz1 = pb.Z - pa.Z, dy1 = b.Y - a.Y;
            float dx2 = pc.X - pa.X, dz2 = pc.Z - pa.Z, dy2 = c.Y - a.Y;
            float inv = 1f / area2;
            float pA = (dy1 * dz2 - dy2 * dz1) * inv;
            float pB = (dx1 * dy2 - dx2 * dy1) * inv;
            float pC = a.Y - pA * pa.X - pB * pa.Z;

            m_Patches.Add(new TriPatch
            {
                A = pa, B = pb, C = pc,
                PlaneA = pA, PlaneB = pB, PlaneC = pC,
                MinX = Math.Min(pa.X, Math.Min(pb.X, pc.X)),
                MaxX = Math.Max(pa.X, Math.Max(pb.X, pc.X)),
                MinZ = Math.Min(pa.Z, Math.Min(pb.Z, pc.Z)),
                MaxZ = Math.Max(pa.Z, Math.Max(pb.Z, pc.Z)),
                MeanY = (a.Y + b.Y + c.Y) * (1f / 3f),
                IsFiller = isFiller
            });
            m_Indexed = false;
        }

        /// <summary>Builds a regular surface strip between two parallel 3D Bezier curves (e.g. EdgeNodeGeometry left/right).</summary>
        public void AddBezierStrip(CubicBezier left, CubicBezier right, int steps = 16, float yOffset = 0f, bool isFiller = false)
        {
            int n = Math.Max(2, steps);
            Vec3 prevL = left.Evaluate(0f) + new Vec3(0f, yOffset, 0f);
            Vec3 prevR = right.Evaluate(0f) + new Vec3(0f, yOffset, 0f);
            for (int i = 1; i <= n; i++)
            {
                float t = i / (float)n;
                Vec3 curL = left.Evaluate(t) + new Vec3(0f, yOffset, 0f);
                Vec3 curR = right.Evaluate(t) + new Vec3(0f, yOffset, 0f);
                AddQuad(prevL, prevR, curR, curL, isFiller);
                prevL = curL;
                prevR = curR;
            }
        }

        /// <summary>
        /// Registers a real 3D height sample from CS2's own CarLane / SecondaryLane curve inside this node/edge.
        /// Any positive residual (2mm..45cm) above EdgeNodeGeometry automatically corrects warped elevated viaduct domes!
        /// </summary>
        public void AddHeightPin(Vec3 pt)
        {
            if (!pt.X.Equals(float.NaN) && !float.IsInfinity(pt.X) && !float.IsNaN(pt.Y) && !float.IsInfinity(pt.Y))
            {
                m_RawPins.Add(pt);
                m_Indexed = false;
            }
        }

        public void BuildIndex()
        {
            if (m_Patches.Count == 0)
            {
                m_Grid = null;
                m_Indexed = true;
                return;
            }

            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < m_Patches.Count; i++)
            {
                TriPatch p = m_Patches[i];
                if (p.MinX < minX) minX = p.MinX;
                if (p.MinZ < minZ) minZ = p.MinZ;
                if (p.MaxX > maxX) maxX = p.MaxX;
                if (p.MaxZ > maxZ) maxZ = p.MaxZ;
            }

            float spanX = Math.Max(1f, maxX - minX);
            float spanZ = Math.Max(1f, maxZ - minZ);
            // Cells stay at 2..4 m however long the corridor is: letting them grow with the span put ~35 patches under
            // every sample on 1 km corridors. Only the total cell budget can make them larger.
            m_CellSize = Math.Max(2f, Math.Min(4f, Math.Max(spanX, spanZ) / 32f));
            const float maxCells = 262144f;
            float cells = ((spanX + 1f) / m_CellSize + 1f) * ((spanZ + 1f) / m_CellSize + 1f);
            if (cells > maxCells) m_CellSize *= (float)Math.Sqrt(cells / maxCells);
            m_GridMinX = minX - 0.5f;
            m_GridMinZ = minZ - 0.5f;
            m_Cols = Math.Max(1, (int)Math.Ceiling((spanX + 1f) / m_CellSize));
            m_Rows = Math.Max(1, (int)Math.Ceiling((spanZ + 1f) / m_CellSize));
            m_Grid = new List<int>[m_Cols * m_Rows];

            for (int i = 0; i < m_Patches.Count; i++)
            {
                TriPatch p = m_Patches[i];
                int c0 = ClampCell((int)Math.Floor((p.MinX - m_GridMinX) / m_CellSize), m_Cols);
                int c1 = ClampCell((int)Math.Floor((p.MaxX - m_GridMinX) / m_CellSize), m_Cols);
                int r0 = ClampCell((int)Math.Floor((p.MinZ - m_GridMinZ) / m_CellSize), m_Rows);
                int r1 = ClampCell((int)Math.Floor((p.MaxZ - m_GridMinZ) / m_CellSize), m_Rows);
                for (int r = r0; r <= r1; r++)
                {
                    for (int c = c0; c <= c1; c++)
                    {
                        int idx = r * m_Cols + c;
                        if (m_Grid[idx] == null) m_Grid[idx] = new List<int>(8);
                        m_Grid[idx].Add(i);
                    }
                }
            }
            m_Arr = m_Patches.ToArray();
            m_Indexed = true;

            // Resolve true CarLane 3D height-correction pins against the indexed base patch surface.
            // Pins are collected ONLY from vehicle CarLanes inside junction Nodes (never sidewalks/curbs or regular
            // city-street segments), so allowing up to 35 cm corrects steep elevated bridge Y-fork domes with 0.0mm
            // impact on flat city streets!
            m_Pins.Clear();
            for (int i = 0; i < m_RawPins.Count; i++)
            {
                Vec3 pt = m_RawPins[i];
                float baseY = SamplePatchY(pt.X, pt.Z, pt.Y);
                float delta = pt.Y - baseY;
                if (delta <= 0.003f || delta > 0.35f)
                    continue;

                bool merged = false;
                for (int k = 0; k < m_Pins.Count; k++)
                {
                    HeightPin ex = m_Pins[k];
                    float dx = ex.X - pt.X, dz = ex.Z - pt.Z;
                    if (dx * dx + dz * dz < 0.64f && Math.Abs(ex.BaseY - baseY) <= 0.60f)
                    {
                        if (delta > ex.Delta)
                        {
                            ex.Delta = delta;
                            ex.BaseY = baseY;
                            m_Pins[k] = ex;
                        }
                        merged = true;
                        break;
                    }
                }
                if (!merged)
                    m_Pins.Add(new HeightPin { X = pt.X, Z = pt.Z, BaseY = baseY, Delta = delta });
            }
        }

        private static int ClampCell(int v, int max) => v < 0 ? 0 : v >= max ? max - 1 : v;

        /// <summary>
        /// Samples road surface height at (x, z), taking the highest overlapping same-deck patch and applying
        /// smooth real-engine SubLane 3D residual correction for warped/domed elevated highway ramps.
        /// </summary>
        public float SampleY(float x, float z, float hintY)
        {
            if (!m_Indexed) BuildIndex();
            float baseY = SamplePatchY(x, z, hintY);
            if (m_Pins.Count == 0)
                return baseY;

            const float radius = 12.0f;
            const float radiusSq = radius * radius;
            float sumW = 0f, sumWD = 0f, maxContrib = 0f;
            for (int i = 0; i < m_Pins.Count; i++)
            {
                HeightPin pin = m_Pins[i];
                if (Math.Abs(pin.BaseY - baseY) > 1.20f)
                    continue;
                float dx = x - pin.X;
                float dz = z - pin.Z;
                float dSq = dx * dx + dz * dz;
                if (dSq >= radiusSq)
                    continue;
                float d = (float)Math.Sqrt(dSq);
                float t = 1f - d / radius;
                float smooth = t * t * (3f - 2f * t);
                float w = smooth / (dSq + 0.75f);
                sumW += w;
                sumWD += w * pin.Delta;
                float contrib = pin.Delta * smooth;
                if (contrib > maxContrib) maxContrib = contrib;
            }

            if (sumW > 1e-6f)
            {
                float avg = sumWD / sumW;
                baseY += Math.Max(avg * 0.85f, maxContrib);
            }
            return baseY;
        }

        private float SamplePatchY(float x, float z, float hintY)
        {
            if (m_Grid == null || m_Patches.Count == 0)
                return float.IsNaN(hintY) ? m_FallbackY : hintY;

            float refY = float.IsNaN(hintY) ? m_FallbackY : hintY;
            int col = ClampCell((int)Math.Floor((x - m_GridMinX) / m_CellSize), m_Cols);
            int row = ClampCell((int)Math.Floor((z - m_GridMinZ) / m_CellSize), m_Rows);
            List<int> cell = m_Grid[row * m_Cols + col];

            bool found = false;
            bool foundPrimary = false;
            float bestY = refY;
            float bestDy = float.MaxValue;

            if (cell != null)
            {
                // Pass 1: find closest vertical level (preferring non-filler real road pieces over filler gores)
                for (int i = 0; i < cell.Count; i++)
                {
                    ref TriPatch p = ref m_Arr[cell[i]];
                    if (x < p.MinX - 1e-4f || x > p.MaxX + 1e-4f || z < p.MinZ - 1e-4f || z > p.MaxZ + 1e-4f)
                        continue;
                    if (!PointInTriCCW(x, z, p.A, p.B, p.C))
                        continue;
                    float y = p.PlaneA * x + p.PlaneB * z + p.PlaneC;
                    float dy = Math.Abs(y - refY);
                    if (dy > MaxVerticalDelta)
                        continue;
                    if (!p.IsFiller)
                    {
                        if (!foundPrimary || dy < bestDy)
                        {
                            foundPrimary = true;
                            bestDy = dy;
                            bestY = y;
                            found = true;
                        }
                    }
                    else if (!foundPrimary && dy < bestDy)
                    {
                        bestDy = dy;
                        bestY = y;
                        found = true;
                    }
                }

                // Pass 2: among ALL overlapping same-deck road patches (including Y-fork m_Middle gore fillers within ±0.80m
                // of the matched deck level), take the HIGHEST surface Y because CS2's GPU depth buffer always displays the
                // top overlapping asphalt triangle on skewed/warped highway ramps and multi-arm merges!
                if (found)
                {
                    float deckAnchorY = bestY;
                    for (int i = 0; i < cell.Count; i++)
                    {
                        ref TriPatch p = ref m_Arr[cell[i]];
                        if (x < p.MinX - 1e-4f || x > p.MaxX + 1e-4f || z < p.MinZ - 1e-4f || z > p.MaxZ + 1e-4f)
                            continue;
                        if (!PointInTriCCW(x, z, p.A, p.B, p.C))
                            continue;
                        float y = p.PlaneA * x + p.PlaneB * z + p.PlaneC;
                        if (Math.Abs(y - deckAnchorY) <= 0.80f && y > bestY)
                            bestY = y;
                    }
                }
            }

            if (found) return bestY;

            // Near-edge extrapolation (up to 2.5m) for minor seam gaps between segments and nodes
            float nearestDistSq = 2.5f * 2.5f;
            int r0 = Math.Max(0, row - 1), r1 = Math.Min(m_Rows - 1, row + 1);
            int c0 = Math.Max(0, col - 1), c1 = Math.Min(m_Cols - 1, col + 1);
            var pt = new Vec2(x, z);
            for (int r = r0; r <= r1; r++)
            {
                for (int c = c0; c <= c1; c++)
                {
                    List<int> list = m_Grid[r * m_Cols + c];
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        ref TriPatch p = ref m_Arr[list[i]];
                        float y = p.PlaneA * x + p.PlaneB * z + p.PlaneC;
                        if (Math.Abs(y - refY) > MaxVerticalDelta) continue;
                        float dSq = DistSqToTri(pt, p.A, p.B, p.C);
                        if (dSq < nearestDistSq)
                        {
                            nearestDistSq = dSq;
                            bestY = y;
                            found = true;
                        }
                    }
                }
            }

            return found ? bestY : refY;
        }

        public Vec3 ProjectPoint(Vec3 p, int layer = 1)
        {
            float y = SampleY(p.X, p.Z, p.Y);
            return new Vec3(p.X, y + BasePaintLift + Math.Max(0, layer) * LayerStepLift, p.Z);
        }

        public Vec3 ProjectXZ(Vec2 xz, float hintY, int layer = 1)
        {
            float y = SampleY(xz.X, xz.Z, hintY);
            return new Vec3(xz.X, y + BasePaintLift + Math.Max(0, layer) * LayerStepLift, xz.Z);
        }

        /// <summary>Projects all vertices in a MeshData onto the road surface + layer lift and fits normals.</summary>
        public void DrapeMeshInPlace(MeshData mesh, float hintY, int layer = 1)
        {
            float lift = BasePaintLift + Math.Max(0, layer) * LayerStepLift;
            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                Vec3 p = mesh.Positions[i];
                float baseY = SampleY(p.X, p.Z, float.IsNaN(hintY) ? p.Y : hintY);
                mesh.Positions[i] = new Vec3(p.X, baseY + lift + p.Y, p.Z);
            }
            mesh.FitSurfaceNormals();
        }

        private static bool PointInTriCCW(float x, float z, in Vec2 a, in Vec2 b, in Vec2 c)
        {
            const float eps = -1e-4f;
            float c1 = (b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X);
            if (c1 < eps) return false;
            float c2 = (c.X - b.X) * (z - b.Z) - (c.Z - b.Z) * (x - b.X);
            if (c2 < eps) return false;
            float c3 = (a.X - c.X) * (z - c.Z) - (a.Z - c.Z) * (x - c.X);
            return c3 >= eps;
        }

        private static float DistSqToTri(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
        {
            float d0 = DistSqSeg(p, a, b);
            float d1 = DistSqSeg(p, b, c);
            float d2 = DistSqSeg(p, c, a);
            return Math.Min(d0, Math.Min(d1, d2));
        }

        private static float DistSqSeg(Vec2 p, Vec2 a, Vec2 b)
        {
            Vec2 ab = b - a;
            float lenSq = ab.LengthSq;
            float t = lenSq > 1e-10f ? CubicBezier.Clamp(Vec2.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
            Vec2 proj = a + ab * t;
            return Vec2.DistanceSq(p, proj);
        }
    }
}
