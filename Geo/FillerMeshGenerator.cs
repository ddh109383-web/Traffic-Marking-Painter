using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Curved-boundary polygon triangulation (ear-clipping with hole bridging), Sutherland-Hodgman stripe clipping,
    /// and AreaFiller mesh generation:
    /// - Solid (red bike track, green bus zone, white triangular islands)
    /// - Hatch (dense diagonal parallel stripes with solid border -> Image 1 curved triangular gore!)
    /// - Chevron (V-shaped gore markings along major axis)
    /// - BoxGrid (crisscross no-stopping box)
    /// </summary>
    public static class FillerMeshGenerator
    {
        public static void EmitFiller(
            AreaFiller filler,
            IList<Vec2> boundaryPoly,
            float hintY,
            SurfaceField surface,
            JunctionMeshSet output)
        {
            if (filler == null || boundaryPoly == null || boundaryPoly.Count < 3)
                return;

            List<Vec2> clean = CleanCCW(boundaryPoly);
            if (clean.Count < 3 || PlanarTopology.SignedArea(clean) < 0.05f)
                return;

            List<Vec2> fillPoly = filler.Inset > 0.01f ? InsetPolygon(clean, filler.Inset) ?? clean : clean;
            MeshData fillMesh = output.GetOrCreate(filler.Color);
            int fillVertStart = fillMesh.VertexCount;

            switch (filler.Kind)
            {
                case FillerKind.Solid:
                    EmitSolidPolygon(fillPoly, hintY, filler.Layer, surface, fillMesh);
                    break;

                case FillerKind.Hatch:
                    EmitHatchedPolygon(fillPoly, filler.StripeWidth, filler.StripeSpacing, filler.AngleDeg, filler.Phase, hintY, filler.Layer, surface, fillMesh);
                    break;

                case FillerKind.Chevron:
                    EmitChevronPolygon(fillPoly, filler.StripeWidth, filler.StripeSpacing, filler.AngleDeg, filler.Phase, hintY, filler.Layer, surface, fillMesh);
                    break;

                case FillerKind.BoxGrid:
                    EmitHatchedPolygon(fillPoly, filler.StripeWidth, filler.StripeSpacing, filler.AngleDeg, filler.Phase, hintY, filler.Layer, surface, fillMesh);
                    EmitHatchedPolygon(fillPoly, filler.StripeWidth, filler.StripeSpacing, filler.AngleDeg + 90f, filler.Phase, hintY, filler.Layer, surface, fillMesh);
                    break;
            }

            float extraY = filler.HeightOffset > 1e-4f ? Math.Min(0.25f, filler.HeightOffset) : 0f;
            if (extraY > 0f)
            {
                for (int vi = fillVertStart; vi < fillMesh.Positions.Count; vi++)
                {
                    Vec3 p = fillMesh.Positions[vi];
                    fillMesh.Positions[vi] = new Vec3(p.X, p.Y + extraY, p.Z);
                }
            }

            if (filler.DrawBorder && filler.BorderWidth > 0.02f)
            {
                MeshData borderMesh = output.GetOrCreate(filler.BorderColor);
                int borderVertStart = borderMesh.VertexCount;
                EmitPolygonBorder(clean, filler.BorderWidth, hintY, Math.Max(filler.Layer, 1), surface, borderMesh);
                if (extraY > 0f)
                {
                    for (int vi = borderVertStart; vi < borderMesh.Positions.Count; vi++)
                    {
                        Vec3 p = borderMesh.Positions[vi];
                        borderMesh.Positions[vi] = new Vec3(p.X, p.Y + extraY, p.Z);
                    }
                }
            }
        }

        /// <summary>Fills a simple polygon (with optional grid subdivision so big curved islands hug road slopes).</summary>
        public static void EmitSolidPolygon(IList<Vec2> ccwPoly, float hintY, int layer, SurfaceField surface, MeshData mesh)
        {
            var tris = TriangulateSimpleCCW(ccwPoly);
            if (tris.Count == 0) return;

            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                EmitSubdividedTriangle(tris[i], tris[i + 1], tris[i + 2], 1.1f, hintY, layer, surface, mesh, 0);
            }
        }

        private static void EmitSubdividedTriangle(Vec2 a, Vec2 b, Vec2 c, float maxEdge, float hintY, int layer, SurfaceField surface, MeshData mesh, int depth)
        {
            float ab = Vec2.Distance(a, b);
            float bc = Vec2.Distance(b, c);
            float ca = Vec2.Distance(c, a);
            float longest = Math.Max(ab, Math.Max(bc, ca));
            if (depth >= 5 || longest <= maxEdge)
            {
                Vec3 va = surface != null ? surface.ProjectXZ(a, hintY, layer) : new Vec3(a, hintY + Lift(layer));
                Vec3 vb = surface != null ? surface.ProjectXZ(b, hintY, layer) : new Vec3(b, hintY + Lift(layer));
                Vec3 vc = surface != null ? surface.ProjectXZ(c, hintY, layer) : new Vec3(c, hintY + Lift(layer));
                int ia = mesh.AddVertex(va, Vec3.Up);
                int ib = mesh.AddVertex(vb, Vec3.Up);
                int ic = mesh.AddVertex(vc, Vec3.Up);
                mesh.AddTriangleFacing(ia, ib, ic, Vec3.Up);
                return;
            }

            if (ab >= bc && ab >= ca)
            {
                Vec2 m = Vec2.Lerp(a, b, 0.5f);
                EmitSubdividedTriangle(a, m, c, maxEdge, hintY, layer, surface, mesh, depth + 1);
                EmitSubdividedTriangle(m, b, c, maxEdge, hintY, layer, surface, mesh, depth + 1);
            }
            else if (bc >= ab && bc >= ca)
            {
                Vec2 m = Vec2.Lerp(b, c, 0.5f);
                EmitSubdividedTriangle(a, b, m, maxEdge, hintY, layer, surface, mesh, depth + 1);
                EmitSubdividedTriangle(a, m, c, maxEdge, hintY, layer, surface, mesh, depth + 1);
            }
            else
            {
                Vec2 m = Vec2.Lerp(c, a, 0.5f);
                EmitSubdividedTriangle(a, b, m, maxEdge, hintY, layer, surface, mesh, depth + 1);
                EmitSubdividedTriangle(m, b, c, maxEdge, hintY, layer, surface, mesh, depth + 1);
            }
        }

        /// <summary>
        /// Clips parallel hatching stripes cleanly against the exact triangulated curved polygon (Sutherland-Hodgman).
        /// Produces crisp edges right up to every curved side (Image 1!).
        /// </summary>
        public static void EmitHatchedPolygon(
            IList<Vec2> ccwPoly,
            float stripeWidth,
            float pitch,
            float angleDeg,
            float phase,
            float hintY,
            int layer,
            SurfaceField surface,
            MeshData mesh)
        {
            stripeWidth = Math.Max(0.05f, stripeWidth);
            pitch = Math.Max(stripeWidth + 0.05f, pitch);
            var areaTris = TriangulateSimpleCCW(ccwPoly);
            if (areaTris.Count == 0) return;

            double rad = angleDeg * Math.PI / 180.0;
            var dir = new Vec2((float)Math.Sin(rad), (float)Math.Cos(rad));   // Direction along stripes
            var perp = new Vec2((float)Math.Cos(rad), -(float)Math.Sin(rad)); // Direction across stripes

            float tMin = float.MaxValue, tMax = float.MinValue;
            float sMin = float.MaxValue, sMax = float.MinValue;
            for (int i = 0; i < ccwPoly.Count; i++)
            {
                float t = Vec2.Dot(ccwPoly[i], perp);
                float s = Vec2.Dot(ccwPoly[i], dir);
                if (t < tMin) tMin = t;
                if (t > tMax) tMax = t;
                if (s < sMin) sMin = s;
                if (s > sMax) sMax = s;
            }
            if (tMax <= tMin || sMax <= sMin) return;

            float half = stripeWidth * 0.5f;
            float startT = tMin + (((phase % pitch) + pitch) % pitch);
            var band = new List<Vec2>(4);
            var clipped = new List<Vec2>(8);
            var scratch = new List<Vec2>(8);

            // Guard against excessive stripe counts on huge areas
            int maxStripes = 400;
            int emitted = 0;
            for (float t = startT; t <= tMax + half && emitted < maxStripes; t += pitch, emitted++)
            {
                band.Clear();
                // Counter-clockwise rectangle covering the full stripe band
                band.Add(perp * (t - half) + dir * (sMin - 1f));
                band.Add(perp * (t + half) + dir * (sMin - 1f));
                band.Add(perp * (t + half) + dir * (sMax + 1f));
                band.Add(perp * (t - half) + dir * (sMax + 1f));
                if (PlanarTopology.SignedArea(band) < 0f)
                    band.Reverse();

                ClipConvexAgainstTriangles(band, areaTris, hintY, layer, surface, mesh, clipped, scratch);
            }
        }

        /// <summary>
        /// Emits symmetric V-chevron stripes pointing along angleDeg (ideal for exit/entry gores).
        /// </summary>
        public static void EmitChevronPolygon(
            IList<Vec2> ccwPoly,
            float stripeWidth,
            float pitch,
            float axisAngleDeg,
            float phase,
            float hintY,
            int layer,
            SurfaceField surface,
            MeshData mesh)
        {
            stripeWidth = Math.Max(0.08f, stripeWidth);
            pitch = Math.Max(stripeWidth * 1.4f, pitch);
            var areaTris = TriangulateSimpleCCW(ccwPoly);
            if (areaTris.Count == 0) return;

            double rad = axisAngleDeg * Math.PI / 180.0;
            var axis = new Vec2((float)Math.Sin(rad), (float)Math.Cos(rad));
            var right = axis.Right();

            // Find area-weighted centroid centerline rMid and exact V-apex coverage [aStart..aEnd]
            // A point (a_p, r_p) lies on a 45-deg V-chevron whose apex is at a = a_p + |r_p - rMid|.
            // Using a constant straight symmetry axis rMid guarantees uniform spacing on BOTH arms
            // (zero stripe pile-ups into solid blobs and zero empty holes on extreme concave boomerang gores!).
            Vec2 centroid = ComputeCentroid(ccwPoly);
            float rMid = Vec2.Dot(centroid, right);
            float aStart = float.MaxValue, aEnd = float.MinValue;
            float maxAbsR = 0f;
            for (int i = 0; i < ccwPoly.Count; i++)
            {
                float a = Vec2.Dot(ccwPoly[i], axis);
                float dr = Math.Abs(Vec2.Dot(ccwPoly[i], right) - rMid);
                if (dr > maxAbsR) maxAbsR = dr;
                float apexForPt = a + dr;
                if (apexForPt < aStart) aStart = apexForPt;
                if (apexForPt > aEnd) aEnd = apexForPt;
            }
            float armReach = Math.Max(2.0f, maxAbsR * 1.45f + stripeWidth * 2.5f);
            float halfW = stripeWidth * 0.5f;

            // Left arm goes (-right - axis) at 45 deg, right arm goes (+right - axis) at 45 deg
            Vec2 dirL = (-right - axis).Normalized();
            Vec2 dirR = (right - axis).Normalized();
            Vec2 perpL = dirL.Left();
            Vec2 perpR = dirR.Left();

            var arm = new List<Vec2>(4);
            var clipped = new List<Vec2>(8);
            var scratch = new List<Vec2>(8);
            float startA = (aStart - pitch) + (((phase % pitch) + pitch) % pitch);
            float endA = aEnd + pitch;
            int guard = 0;

            for (float a = startA; a <= endA && guard++ < 400; a += pitch)
            {
                Vec2 apex = axis * a + right * rMid;

                // Left V arm (clip strictly to left half-plane of center axis so arms meet cleanly in a sharp V)
                BuildArmQuad(apex, dirL, perpL, armReach, halfW, arm);
                ClipHalfPlane(arm, scratch, apex - axis * 50f, apex + axis * 50f);
                if (arm.Count >= 3)
                    ClipConvexAgainstTriangles(arm, areaTris, hintY, layer, surface, mesh, clipped, scratch);

                // Right V arm
                BuildArmQuad(apex, dirR, perpR, armReach, halfW, arm);
                ClipHalfPlane(arm, scratch, apex + axis * 50f, apex - axis * 50f);
                if (arm.Count >= 3)
                    ClipConvexAgainstTriangles(arm, areaTris, hintY, layer, surface, mesh, clipped, scratch);
            }
        }

        /// <summary>
        /// Computes the exact 0..360° compass bearing from polygon centroid toward its sharpest/farthest gore tip.
        /// </summary>
        public static float ComputeGoreTipAngleDeg(IList<Vec2> poly)
        {
            if (poly == null || poly.Count < 3) return 45f;
            Vec2 centroid = ComputeCentroid(poly);
            float bestDistSq = -1f;
            Vec2 bestTip = poly[0];
            for (int i = 0; i < poly.Count; i++)
            {
                float dSq = (poly[i] - centroid).LengthSq;
                if (dSq > bestDistSq)
                {
                    bestDistSq = dSq;
                    bestTip = poly[i];
                }
            }
            Vec2 dir = (bestTip - centroid).Normalized();
            if (dir.LengthSq < 1e-6f) return 45f;
            float deg = (float)(Math.Atan2(dir.X, dir.Z) * 180.0 / Math.PI);
            deg = ((deg % 360f) + 360f) % 360f;
            return (float)Math.Round(deg);
        }

        private static Vec2 ComputeCentroid(IList<Vec2> poly)
        {
            double a2 = 0, cx = 0, cz = 0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2 p = poly[i];
                Vec2 q = poly[(i + 1) % n];
                double cross = (double)p.X * q.Z - (double)q.X * p.Z;
                a2 += cross;
                cx += (p.X + q.X) * cross;
                cz += (p.Z + q.Z) * cross;
            }
            if (Math.Abs(a2) < 1e-6)
            {
                Vec2 avg = Vec2.Zero;
                for (int i = 0; i < n; i++) avg += poly[i];
                return n > 0 ? avg * (1f / n) : Vec2.Zero;
            }
            return new Vec2((float)(cx / (3.0 * a2)), (float)(cz / (3.0 * a2)));
        }

        private static void BuildArmQuad(Vec2 apex, Vec2 dir, Vec2 perp, float length, float halfW, List<Vec2> outQuad)
        {
            outQuad.Clear();
            Vec2 start = apex - dir * (halfW * 1.5f);
            Vec2 end = apex + dir * length;
            outQuad.Add(start - perp * halfW);
            outQuad.Add(end - perp * halfW);
            outQuad.Add(end + perp * halfW);
            outQuad.Add(start + perp * halfW);
            if (PlanarTopology.SignedArea(outQuad) < 0f)
                outQuad.Reverse();
        }

        /// <summary>Emits an inward-offset solid border ribbon hugging the closed curved polygon.</summary>
        public static void EmitPolygonBorder(IList<Vec2> ccwPoly, float width, float hintY, int layer, SurfaceField surface, MeshData mesh)
        {
            int n = ccwPoly.Count;
            if (n < 3 || width <= 1e-4f) return;

            var inner = new Vec2[n];
            for (int i = 0; i < n; i++)
            {
                Vec2 prev = ccwPoly[(i - 1 + n) % n];
                Vec2 cur = ccwPoly[i];
                Vec2 next = ccwPoly[(i + 1) % n];
                Vec2 e0 = (cur - prev).Normalized();
                Vec2 e1 = (next - cur).Normalized();
                // Inward of CCW polygon is Left() of each edge
                Vec2 n0 = e0.Left();
                Vec2 n1 = e1.Left();
                Vec2 bis = n0 + n1;
                if (bis.LengthSq < 1e-6f)
                {
                    inner[i] = cur + n1 * width;
                }
                else
                {
                    bis = bis.Normalized();
                    float cosHalf = Math.Max(0.25f, Vec2.Dot(bis, n1));
                    float mitre = Math.Min(width * 4f, width / cosHalf);
                    inner[i] = cur + bis * mitre;
                }
            }

            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Vec2 outA = ccwPoly[i], outB = ccwPoly[j];
                Vec2 inA = inner[i], inB = inner[j];
                float edgeLen = Math.Max(Vec2.Distance(outA, outB), Vec2.Distance(inA, inB));
                int steps = Math.Max(1, Math.Min(64, (int)Math.Ceiling(edgeLen / 1.5f)));

                Vec3 prevO = surface != null ? surface.ProjectXZ(outA, hintY, layer) : new Vec3(outA, hintY + Lift(layer));
                Vec3 prevI = surface != null ? surface.ProjectXZ(inA, hintY, layer) : new Vec3(inA, hintY + Lift(layer));
                for (int s = 1; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    Vec2 oPt = Vec2.Lerp(outA, outB, t);
                    Vec2 iPt = Vec2.Lerp(inA, inB, t);
                    Vec3 curO = surface != null ? surface.ProjectXZ(oPt, hintY, layer) : new Vec3(oPt, hintY + Lift(layer));
                    Vec3 curI = surface != null ? surface.ProjectXZ(iPt, hintY, layer) : new Vec3(iPt, hintY + Lift(layer));

                    int v0 = mesh.AddVertex(prevO, Vec3.Up);
                    int v1 = mesh.AddVertex(curO, Vec3.Up);
                    int v2 = mesh.AddVertex(curI, Vec3.Up);
                    int v3 = mesh.AddVertex(prevI, Vec3.Up);
                    mesh.AddQuadFacing(v0, v1, v2, v3, Vec3.Up);

                    prevO = curO;
                    prevI = curI;
                }
            }
        }

        private static void ClipConvexAgainstTriangles(
            List<Vec2> convexCCW,
            List<Vec2> areaTrisCCW,
            float hintY,
            int layer,
            SurfaceField surface,
            MeshData mesh,
            List<Vec2> piece,
            List<Vec2> scratch)
        {
            Bounds2D cBounds = Bounds2D.FromPoints(convexCCW);
            for (int i = 0; i + 2 < areaTrisCCW.Count; i += 3)
            {
                Vec2 ta = areaTrisCCW[i], tb = areaTrisCCW[i + 1], tc = areaTrisCCW[i + 2];
                float tMinX = Math.Min(ta.X, Math.Min(tb.X, tc.X));
                float tMaxX = Math.Max(ta.X, Math.Max(tb.X, tc.X));
                float tMinZ = Math.Min(ta.Z, Math.Min(tb.Z, tc.Z));
                float tMaxZ = Math.Max(ta.Z, Math.Max(tb.Z, tc.Z));
                if (tMaxX < cBounds.MinX || tMinX > cBounds.MaxX || tMaxZ < cBounds.MinZ || tMinZ > cBounds.MaxZ)
                    continue;

                piece.Clear();
                piece.AddRange(convexCCW);
                ClipHalfPlane(piece, scratch, ta, tb);
                if (piece.Count < 3) continue;
                ClipHalfPlane(piece, scratch, tb, tc);
                if (piece.Count < 3) continue;
                ClipHalfPlane(piece, scratch, tc, ta);
                if (piece.Count < 3) continue;
                if (PlanarTopology.SignedArea(piece) < 1e-5f) continue;

                for (int k = 1; k + 1 < piece.Count; k++)
                    EmitSubdividedTriangle(piece[0], piece[k], piece[k + 1], 1.5f, hintY, layer, surface, mesh, 0);
            }
        }

        /// <summary>Sutherland-Hodgman clip keeping points on the left of directed edge a -> b.</summary>
        private static void ClipHalfPlane(List<Vec2> poly, List<Vec2> scratch, Vec2 a, Vec2 b)
        {
            scratch.Clear();
            int n = poly.Count;
            if (n == 0) return;
            Vec2 ab = b - a;
            for (int i = 0; i < n; i++)
            {
                Vec2 p = poly[i];
                Vec2 q = poly[(i + 1) % n];
                float sp = Vec2.Cross(ab, p - a);
                float sq = Vec2.Cross(ab, q - a);
                bool pin = sp >= -1e-6f;
                bool qin = sq >= -1e-6f;
                if (pin) scratch.Add(p);
                if (pin != qin)
                {
                    float denom = sp - sq;
                    if (Math.Abs(denom) > 1e-10f)
                        scratch.Add(Vec2.Lerp(p, q, sp / denom));
                }
            }
            poly.Clear();
            poly.AddRange(scratch);
        }

        public static List<Vec2> CleanCCW(IList<Vec2> raw)
        {
            var pts = new List<Vec2>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                Vec2 p = raw[i];
                if (!p.IsFinite) continue;
                if (pts.Count == 0 || Vec2.Distance(pts[pts.Count - 1], p) > 0.005f)
                    pts.Add(p);
            }
            while (pts.Count > 1 && Vec2.Distance(pts[0], pts[pts.Count - 1]) <= 0.005f)
                pts.RemoveAt(pts.Count - 1);
            if (pts.Count >= 3 && PlanarTopology.SignedArea(pts) < 0f)
                pts.Reverse();
            return pts;
        }

        public static List<Vec2> InsetPolygon(IList<Vec2> ccwPoly, float distance)
        {
            int n = ccwPoly.Count;
            if (n < 3) return null;
            var res = new List<Vec2>(n);
            for (int i = 0; i < n; i++)
            {
                Vec2 prev = ccwPoly[(i - 1 + n) % n];
                Vec2 cur = ccwPoly[i];
                Vec2 next = ccwPoly[(i + 1) % n];
                Vec2 n0 = (cur - prev).Normalized().Left();
                Vec2 n1 = (next - cur).Normalized().Left();
                Vec2 bis = n0 + n1;
                if (bis.LengthSq < 1e-6f)
                    res.Add(cur + n1 * distance);
                else
                {
                    bis = bis.Normalized();
                    float cosHalf = Math.Max(0.25f, Vec2.Dot(bis, n1));
                    res.Add(cur + bis * Math.Min(distance * 4f, distance / cosHalf));
                }
            }
            return PlanarTopology.SignedArea(res) > 0.02f ? res : null;
        }

        /// <summary>
        /// Ear-clipping triangulation for a simple CCW polygon, optionally with CW holes (merged via visibility bridges).
        /// Returns flat list of triangle vertices (count = 3 * numTriangles), all CCW.
        /// </summary>
        public static List<Vec2> TriangulateWithHoles(IList<Vec2> outerCCW, IList<IList<Vec2>> holes = null)
        {
            var ring = CleanCCW(outerCCW);
            if (ring.Count < 3) return new List<Vec2>();

            if (holes != null && holes.Count > 0)
            {
                // Sort holes by rightmost X descending (classic Eberly hole-bridging algorithm)
                var holeList = new List<(List<Vec2> Loop, int MaxIdx, float MaxX)>();
                for (int h = 0; h < holes.Count; h++)
                {
                    var hl = CleanCCW(holes[h]);
                    if (hl.Count < 3) continue;
                    hl.Reverse(); // Make hole CW
                    int maxIdx = 0;
                    for (int i = 1; i < hl.Count; i++)
                        if (hl[i].X > hl[maxIdx].X) maxIdx = i;
                    holeList.Add((hl, maxIdx, hl[maxIdx].X));
                }
                holeList.Sort((a, b) => b.MaxX.CompareTo(a.MaxX));

                foreach (var h in holeList)
                {
                    ring = BridgeHole(ring, h.Loop, h.MaxIdx);
                }
            }

            return TriangulateSimpleCCW(ring);
        }

        private static List<Vec2> BridgeHole(List<Vec2> outer, List<Vec2> holeCW, int holeRightIdx)
        {
            Vec2 m = holeCW[holeRightIdx];
            // Find closest visible vertex on outer to the right (or globally closest valid bridge)
            int bestOuter = -1;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < outer.Count; i++)
            {
                Vec2 p = outer[i];
                if (p.X < m.X - 1e-4f) continue;
                float dSq = Vec2.DistanceSq(m, p);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestOuter = i;
                }
            }
            if (bestOuter < 0)
            {
                for (int i = 0; i < outer.Count; i++)
                {
                    float dSq = Vec2.DistanceSq(m, outer[i]);
                    if (dSq < bestDistSq) { bestDistSq = dSq; bestOuter = i; }
                }
            }
            if (bestOuter < 0) return outer;

            var merged = new List<Vec2>(outer.Count + holeCW.Count + 2);
            for (int i = 0; i <= bestOuter; i++) merged.Add(outer[i]);
            for (int k = 0; k < holeCW.Count; k++) merged.Add(holeCW[(holeRightIdx + k) % holeCW.Count]);
            merged.Add(holeCW[holeRightIdx]);
            for (int i = bestOuter; i < outer.Count; i++) merged.Add(outer[i]);
            return merged;
        }

        public static List<Vec2> TriangulateSimpleCCW(IList<Vec2> ccwPoly)
        {
            var result = new List<Vec2>();
            int n = ccwPoly.Count;
            if (n < 3) return result;
            if (n == 3)
            {
                result.Add(ccwPoly[0]);
                result.Add(ccwPoly[1]);
                result.Add(ccwPoly[2]);
                return result;
            }

            var idx = new List<int>(n);
            for (int i = 0; i < n; i++) idx.Add(i);

            // Collapse strictly collinear intermediate vertices along straight chords first:
            // eliminates ear-clipping deadlocks on 100+ vertex straight highway edges (triangle subdivision restores 3D draping!)
            bool strippedCollinear = true;
            while (strippedCollinear && idx.Count > 3)
            {
                strippedCollinear = false;
                for (int i = idx.Count - 1; i >= 0 && idx.Count > 3; i--)
                {
                    int m = idx.Count;
                    Vec2 a = ccwPoly[idx[(i - 1 + m) % m]];
                    Vec2 b = ccwPoly[idx[i]];
                    Vec2 c = ccwPoly[idx[(i + 1) % m]];
                    Vec2 ab = b - a;
                    Vec2 bc = c - b;
                    float chord = (c - a).Length;
                    if (chord > 1e-6f && Vec2.Dot(ab, bc) >= 0f && Math.Abs(Vec2.Cross(ab, bc)) / chord < 5e-4f)
                    {
                        idx.RemoveAt(i);
                        strippedCollinear = true;
                    }
                }
            }

            int guard = idx.Count * idx.Count * 2;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool earFound = false;
                int m = idx.Count;
                for (int i = 0; i < m; i++)
                {
                    int iPrev = idx[(i - 1 + m) % m];
                    int iCur = idx[i];
                    int iNext = idx[(i + 1) % m];
                    Vec2 a = ccwPoly[iPrev], b = ccwPoly[iCur], c = ccwPoly[iNext];

                    if (Vec2.Cross(b - a, c - a) <= 1e-7f)
                        continue;

                    bool containsAny = false;
                    for (int k = 0; k < m; k++)
                    {
                        int vk = idx[k];
                        if (vk == iPrev || vk == iCur || vk == iNext) continue;
                        Vec2 p = ccwPoly[vk];
                        if (PointInTriStrict(p, a, b, c))
                        {
                            containsAny = true;
                            break;
                        }
                    }

                    if (!containsAny)
                    {
                        result.Add(a);
                        result.Add(b);
                        result.Add(c);
                        idx.RemoveAt(i);
                        earFound = true;
                        break;
                    }
                }

                if (!earFound)
                {
                    // Pass 1 fallback: strip any newly-exposed collinear vertex without distorting the polygon
                    int collinearIdx = -1;
                    for (int i = 0; i < m; i++)
                    {
                        Vec2 a = ccwPoly[idx[(i - 1 + m) % m]];
                        Vec2 b = ccwPoly[idx[i]];
                        Vec2 c = ccwPoly[idx[(i + 1) % m]];
                        float chord = (c - a).Length;
                        if (chord < 1e-6f || (Vec2.Dot(b - a, c - b) >= 0f && Math.Abs(Vec2.Cross(b - a, c - b)) / chord < 2e-3f))
                        {
                            collinearIdx = i;
                            break;
                        }
                    }
                    if (collinearIdx >= 0)
                    {
                        idx.RemoveAt(collinearIdx);
                        continue;
                    }

                    // Pass 2 fallback: pick the SMALLEST positive-area convex ear (never chop across the polygon with the biggest chord!)
                    int best = -1;
                    float bestArea = float.MaxValue;
                    for (int i = 0; i < m; i++)
                    {
                        float area = Vec2.Cross(ccwPoly[idx[i]] - ccwPoly[idx[(i - 1 + m) % m]], ccwPoly[idx[(i + 1) % m]] - ccwPoly[idx[(i - 1 + m) % m]]);
                        if (area > 1e-8f && area < bestArea) { bestArea = area; best = i; }
                    }
                    if (best >= 0)
                    {
                        int p = idx[(best - 1 + m) % m], c = idx[best], nx = idx[(best + 1) % m];
                        result.Add(ccwPoly[p]);
                        result.Add(ccwPoly[c]);
                        result.Add(ccwPoly[nx]);
                        idx.RemoveAt(best);
                    }
                    else
                    {
                        idx.RemoveAt(0);
                    }
                }
            }

            if (idx.Count == 3)
            {
                Vec2 a = ccwPoly[idx[0]], b = ccwPoly[idx[1]], c = ccwPoly[idx[2]];
                if (Vec2.Cross(b - a, c - a) > 1e-8f)
                {
                    result.Add(a);
                    result.Add(b);
                    result.Add(c);
                }
            }
            return result;
        }

        private static bool PointInTriStrict(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
        {
            if (Vec2.DistanceSq(p, a) < 1e-9f || Vec2.DistanceSq(p, b) < 1e-9f || Vec2.DistanceSq(p, c) < 1e-9f)
                return false;
            float c1 = Vec2.Cross(b - a, p - a);
            float c2 = Vec2.Cross(c - b, p - b);
            float c3 = Vec2.Cross(a - c, p - c);
            return c1 >= -1e-6f && c2 >= -1e-6f && c3 >= -1e-6f;
        }

        private static float Lift(int layer) => SurfaceField.BasePaintLift + Math.Max(0, layer) * SurfaceField.LayerStepLift;
    }
}
