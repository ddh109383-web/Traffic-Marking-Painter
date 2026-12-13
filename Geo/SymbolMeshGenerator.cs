using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Generates 3D road-draped vector meshes for pavement symbols:
    /// - 11 road guide arrows (including merge &amp; roundabout arrows)
    /// - Hollow yield triangle
    /// - Arbitrary TrueType pavement text ("BUS", "停", "公交", "30", etc.) triangulated directly from system TTF/TTC fonts
    /// Supports optional curve-bending so arrows and text follow curved roundabout lanes smoothly!
    /// </summary>
    public static class SymbolMeshGenerator
    {
        private static TrueTypeFont s_LatinFont;
        private static TrueTypeFont s_CjkFont;
        private static bool s_FontsLoaded;

        private static void EnsureFonts()
        {
            if (s_FontsLoaded) return;
            s_FontsLoaded = true;
            s_LatinFont = TrueTypeFont.TryLoadSystemFont(preferCjk: false);
            s_CjkFont = TrueTypeFont.TryLoadSystemFont(preferCjk: true) ?? s_LatinFont;
        }

        public struct SymbolPlacement
        {
            public Vec3 Position;
            public float YawRad;
            public float T;
            public float TotalLength;
        }

        /// <summary>
        /// Computes N evenly arc-length spaced symbol placements along a lane or curve using centered equal cells
        /// s_i = (i + 0.5) / N * totalLength so arrows never clip segment ends and stay seamlessly periodic across consecutive segments.
        /// </summary>
        public static List<SymbolPlacement> ComputeEvenlySpacedAlongCurve(
            CubicBezier curve,
            int count,
            float yawOffsetRad,
            SurfaceField surface = null)
        {
            var result = new List<SymbolPlacement>();
            int n = count < 1 ? 1 : (count > 12 ? 12 : count);
            var arc = new BezierArcTable(curve, 64);
            float totalLen = arc.TotalLength;
            if (totalLen < 0.5f) return result;

            for (int i = 0; i < n; i++)
            {
                float s = ((i + 0.5f) / n) * totalLen;
                float t = arc.TAtS(s);
                Vec3 p = curve.Evaluate(t);
                if (surface != null)
                    p = new Vec3(p.X, surface.SampleY(p.X, p.Z, p.Y), p.Z);
                Vec2 tan = curve.TangentXZ(t);
                float yaw = (tan.LengthSq > 1e-6f ? (float)Math.Atan2(tan.X, tan.Z) : 0f) + yawOffsetRad;
                result.Add(new SymbolPlacement { Position = p, YawRad = yaw, T = t, TotalLength = totalLen });
            }
            return result;
        }

        public static void EmitSymbol(
            MarkingSymbol sym,
            JunctionWorkspace ws,
            SurfaceField surface,
            JunctionMeshSet output)
        {
            if (sym == null) return;

            // 1. Build 2D triangles in symbol local frame: X right, Z forward (+Z = direction of travel), centered at (0, 0)
            var localTris = new List<Vec2>();
            switch (sym.Kind)
            {
                case SymbolKind.YieldTriangle:
                    BuildYieldTriangle(sym.Width, sym.Length, localTris);
                    break;
                case SymbolKind.DiamondAhead:
                    BuildDiamondAhead(sym.Width, sym.Length, localTris);
                    break;
                case SymbolKind.ChevronArrowSingle:
                    BuildChevronArrowSingle(sym.Width, sym.Length, localTris);
                    break;
                case SymbolKind.SlowTriangle:
                    BuildSlowTriangle(sym.Width, sym.Length, localTris);
                    break;
                case SymbolKind.Text:
                    BuildTextTriangles(sym.Text ?? "BUS", sym.Width, sym.Length, localTris);
                    break;
                default:
                    BuildArrowTriangles(sym.Kind, sym.Width, sym.Length, localTris);
                    break;
            }
            if (localTris.Count < 3) return;

            // 2. Map local (x, z) to world XZ (either bent along HostCurve or rigid rotated at Position/YawRad)
            MarkingCurve host = (sym.BendAlongCurve && !string.IsNullOrEmpty(sym.HostCurveId) && ws != null)
                ? ws.FindCurve(sym.HostCurveId)
                : null;
            BezierArcTable arc = host != null ? new BezierArcTable(host.Geometry, 64) : null;
            float hostS = arc != null ? arc.SAtT(sym.HostT) : 0f;
            float sin = (float)Math.Sin(sym.YawRad);
            float cos = (float)Math.Cos(sym.YawRad);

            Vec2 MapToWorld(Vec2 local)
            {
                if (arc != null && arc.TotalLength > 0.5f)
                {
                    float s = hostS + local.Z;
                    float clampedS = CubicBezier.Clamp(s, 0f, arc.TotalLength);
                    float t = arc.TAtS(clampedS);
                    Vec2 p = host.Geometry.EvaluateXZ(t);
                    Vec2 tan = host.Geometry.TangentXZ(t);
                    float extra = s - clampedS;
                    Vec2 right = tan.Right();
                    return p + tan * extra + right * (sym.LateralOffset + local.X);
                }
                // Rigid transform: local +Z -> (sin, cos), local +X -> (cos, -sin)
                return new Vec2(
                    sym.Position.X + local.X * cos + local.Z * sin,
                    sym.Position.Z - local.X * sin + local.Z * cos);
            }

            MeshData mesh = output.GetOrCreate(sym.Color);
            float hintY = sym.Position.Y;
            float lift = SurfaceField.BasePaintLift + Math.Max(0, sym.Layer) * SurfaceField.LayerStepLift;

            for (int i = 0; i + 2 < localTris.Count; i += 3)
            {
                Vec2 wa = MapToWorld(localTris[i]);
                Vec2 wb = MapToWorld(localTris[i + 1]);
                Vec2 wc = MapToWorld(localTris[i + 2]);

                Vec3 va = surface != null ? surface.ProjectXZ(wa, hintY, sym.Layer) : new Vec3(wa, hintY + lift);
                Vec3 vb = surface != null ? surface.ProjectXZ(wb, hintY, sym.Layer) : new Vec3(wb, hintY + lift);
                Vec3 vc = surface != null ? surface.ProjectXZ(wc, hintY, sym.Layer) : new Vec3(wc, hintY + lift);

                int ia = mesh.AddVertex(va, Vec3.Up);
                int ib = mesh.AddVertex(vb, Vec3.Up);
                int ic = mesh.AddVertex(vc, Vec3.Up);
                mesh.AddTriangleFacing(ia, ib, ic, Vec3.Up);
            }
        }

        // -------------------- CS2-Authentic Road Guide Arrows (Smooth Curved Stems + Sleek Barbed Heads) --------------------

        private static void BuildArrowTriangles(SymbolKind kind, float width, float length, List<Vec2> outTris)
        {
            float w = Math.Max(0.4f, width);
            float l = Math.Max(1.0f, length);
            float shaftHalf = w * 0.105f; // Crisp slender CS2/MUTCD shaft width
            float headHalf = w * 0.34f;
            float headLen = l * 0.36f;
            float halfL = l * 0.5f;

            void AddRect(float x0, float z0, float x1, float z1)
            {
                var a = new Vec2(x0, z0); var b = new Vec2(x1, z0);
                var c = new Vec2(x1, z1); var d = new Vec2(x0, z1);
                outTris.Add(a); outTris.Add(c); outTris.Add(b);
                outTris.Add(a); outTris.Add(d); outTris.Add(c);
            }

            // Sleek CS2/MUTCD barbed arrowhead: slightly swept-back wing base for authentic vanilla silhouette
            void AddBarbedHead(Vec2 baseCenter, Vec2 dir, float hw, float hl, float barbRatio = 0.15f)
            {
                Vec2 d = dir.Normalized();
                Vec2 r = d.Right();
                Vec2 neck = baseCenter;
                Vec2 tip = baseCenter + d * hl;
                Vec2 back = d * (hl * barbRatio);
                Vec2 leftWing = baseCenter - r * hw - back;
                Vec2 rightWing = baseCenter + r * hw - back;
                outTris.Add(neck); outTris.Add(tip); outTris.Add(leftWing);
                outTris.Add(neck); outTris.Add(rightWing); outTris.Add(tip);
            }

            // Continuous miter-joined ribbon along a smooth polyline (zero outer-bend gaps!)
            void AddSmoothRibbon(IList<Vec2> pts, float hw)
            {
                int n = pts.Count;
                if (n < 2) return;
                var leftPts = new Vec2[n];
                var rightPts = new Vec2[n];
                for (int i = 0; i < n; i++)
                {
                    Vec2 d0 = i > 0 ? (pts[i] - pts[i - 1]).Normalized() : (pts[1] - pts[0]).Normalized();
                    Vec2 d1 = i + 1 < n ? (pts[i + 1] - pts[i]).Normalized() : d0;
                    Vec2 n0 = d0.Right();
                    Vec2 n1 = d1.Right();
                    Vec2 avg = n0 + n1;
                    if (avg.LengthSq < 1e-6f)
                    {
                        leftPts[i] = pts[i] - n1 * hw;
                        rightPts[i] = pts[i] + n1 * hw;
                    }
                    else
                    {
                        avg = avg.Normalized();
                        float cosH = Math.Max(0.45f, Vec2.Dot(avg, n1));
                        float mitre = Math.Min(hw * 1.6f, hw / cosH);
                        leftPts[i] = pts[i] - avg * mitre;
                        rightPts[i] = pts[i] + avg * mitre;
                    }
                }
                for (int i = 0; i + 1 < n; i++)
                {
                    outTris.Add(leftPts[i]); outTris.Add(rightPts[i + 1]); outTris.Add(rightPts[i]);
                    outTris.Add(leftPts[i]); outTris.Add(leftPts[i + 1]); outTris.Add(rightPts[i + 1]);
                }
            }

            List<Vec2> SampleCubic2D(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, int steps)
            {
                var list = new List<Vec2>(steps + 1);
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    float u = 1f - t;
                    float w0 = u * u * u;
                    float w1 = 3f * u * u * t;
                    float w2 = 3f * u * t * t;
                    float w3 = t * t * t;
                    list.Add(p0 * w0 + p1 * w1 + p2 * w2 + p3 * w3);
                }
                return list;
            }

            switch (kind)
            {
                case SymbolKind.ArrowStraight:
                {
                    float neckZ = halfL - headLen;
                    AddRect(-shaftHalf, -halfL, shaftHalf, neckZ + headLen * 0.08f);
                    AddBarbedHead(new Vec2(0f, neckZ), new Vec2(0f, 1f), headHalf, headLen);
                    break;
                }

                case SymbolKind.ArrowLeft:
                case SymbolKind.ArrowRight:
                {
                    float s = kind == SymbolKind.ArrowLeft ? -1f : 1f;
                    // Balanced offset opposite turn direction so the curved arrow sits optically centered in the lane
                    float stemX = -s * w * 0.16f;
                    float bendStartZ = -0.06f * l;
                    float headZ = 0.28f * l;
                    float sideHeadLen = Math.Min(w * 0.42f, l * 0.28f);
                    float sideHeadHw = Math.Min(l * 0.155f, w * 0.34f);
                    float neckX = s * (w * 0.50f - sideHeadLen);

                    var pts = new List<Vec2>(14) { new Vec2(stemX, -halfL) };
                    var arc = SampleCubic2D(
                        new Vec2(stemX, bendStartZ),
                        new Vec2(stemX, headZ),
                        new Vec2(stemX + s * Math.Abs(neckX - stemX) * 0.35f, headZ),
                        new Vec2(neckX + s * sideHeadLen * 0.06f, headZ),
                        10);
                    pts.AddRange(arc);
                    AddSmoothRibbon(pts, shaftHalf);
                    AddBarbedHead(new Vec2(neckX, headZ), new Vec2(s, 0f), sideHeadHw, sideHeadLen);
                    break;
                }

                case SymbolKind.ArrowStraightLeft:
                case SymbolKind.ArrowStraightRight:
                {
                    float s = kind == SymbolKind.ArrowStraightLeft ? -1f : 1f;
                    float stemX = -s * w * 0.13f;
                    float straightHeadLen = l * 0.34f;
                    float straightNeckZ = halfL - straightHeadLen;
                    AddRect(stemX - shaftHalf, -halfL, stemX + shaftHalf, straightNeckZ + straightHeadLen * 0.08f);
                    AddBarbedHead(new Vec2(stemX, straightNeckZ), new Vec2(0f, 1f), headHalf * 0.88f, straightHeadLen);

                    // Smooth tangential turn branch peeling off the vertical shaft to point cleanly sideways
                    float branchStartZ = -0.24f * l;
                    float branchZ = 0.06f * l;
                    float sideHeadLen = Math.Min(w * 0.36f, l * 0.24f);
                    float sideHeadHw = Math.Min(l * 0.135f, w * 0.29f);
                    float neckX = s * (w * 0.50f - sideHeadLen);
                    var branch = SampleCubic2D(
                        new Vec2(stemX, branchStartZ),
                        new Vec2(stemX, branchZ),
                        new Vec2(stemX + s * Math.Abs(neckX - stemX) * 0.32f, branchZ),
                        new Vec2(neckX + s * sideHeadLen * 0.06f, branchZ),
                        10);
                    AddSmoothRibbon(branch, shaftHalf * 0.92f);
                    AddBarbedHead(new Vec2(neckX, branchZ), new Vec2(s, 0f), sideHeadHw, sideHeadLen);
                    break;
                }

                case SymbolKind.ArrowLeftRight:
                {
                    float splitZ = -0.20f * l;
                    float headZ = 0.24f * l;
                    float sideHeadLen = Math.Min(w * 0.36f, l * 0.24f);
                    float sideHeadHw = Math.Min(l * 0.135f, w * 0.28f);
                    float neckAbsX = Math.Max(w * 0.10f, w * 0.50f - sideHeadLen);

                    AddRect(-shaftHalf, -halfL, shaftHalf, splitZ + shaftHalf * 0.5f);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float s = side;
                        var branch = SampleCubic2D(
                            new Vec2(0f, splitZ),
                            new Vec2(0f, headZ),
                            new Vec2(s * neckAbsX * 0.35f, headZ),
                            new Vec2(s * (neckAbsX + sideHeadLen * 0.06f), headZ),
                            10);
                        AddSmoothRibbon(branch, shaftHalf * 0.92f);
                        AddBarbedHead(new Vec2(s * neckAbsX, headZ), new Vec2(s, 0f), sideHeadHw, sideHeadLen);
                    }
                    break;
                }

                case SymbolKind.ArrowUTurn:
                {
                    float rx = w * 0.24f;
                    float archCenterZ = halfL - rx * 1.15f;
                    float uHeadLen = l * 0.28f;
                    float uHeadHw = w * 0.26f;
                    float neckZ = -0.06f * l;

                    var pts = new List<Vec2>(20) { new Vec2(rx, -halfL) };
                    for (int k = 0; k <= 12; k++)
                    {
                        double a = Math.PI * k / 12.0;
                        pts.Add(new Vec2((float)Math.Cos(a) * rx, archCenterZ + (float)Math.Sin(a) * rx * 1.15f));
                    }
                    pts.Add(new Vec2(-rx, neckZ - uHeadLen * 0.06f));
                    AddSmoothRibbon(pts, shaftHalf * 0.90f);
                    AddBarbedHead(new Vec2(-rx, neckZ), new Vec2(0f, -1f), uHeadHw, uHeadLen);
                    break;
                }

                case SymbolKind.ArrowMergeLeft:
                case SymbolKind.ArrowMergeRight:
                {
                    float s = kind == SymbolKind.ArrowMergeLeft ? -1f : 1f;
                    float mHeadLen = l * 0.32f;
                    var p0 = new Vec2(-s * w * 0.26f, -halfL);
                    var p1 = new Vec2(-s * w * 0.24f, -0.06f * l);
                    var p2 = new Vec2(-s * w * 0.04f, 0.14f * l);
                    var p3 = new Vec2(s * w * 0.20f, halfL - mHeadLen * 0.72f);
                    var pts = SampleCubic2D(p0, p1, p2, p3, 12);
                    AddSmoothRibbon(pts, shaftHalf);
                    Vec2 endDir = (pts[pts.Count - 1] - pts[pts.Count - 2]).Normalized();
                    AddBarbedHead(p3 - endDir * (mHeadLen * 0.06f), endDir, headHalf * 0.92f, mHeadLen);
                    break;
                }

                case SymbolKind.ArrowRoundaboutStraight:
                case SymbolKind.ArrowRoundaboutLeft:
                {
                    float bendX = kind == SymbolKind.ArrowRoundaboutLeft ? -w * 0.30f : -w * 0.14f;
                    float rHeadLen = l * 0.34f;
                    var p0 = new Vec2(0f, -halfL);
                    var p1 = new Vec2(bendX * 0.25f, -halfL * 0.18f);
                    var p2 = new Vec2(bendX * 0.82f, halfL * 0.24f);
                    var p3 = new Vec2(bendX, halfL - rHeadLen * 0.75f);
                    var pts = SampleCubic2D(p0, p1, p2, p3, 12);
                    AddSmoothRibbon(pts, shaftHalf);
                    Vec2 endDir = (pts[pts.Count - 1] - pts[pts.Count - 2]).Normalized();
                    AddBarbedHead(p3 - endDir * (rHeadLen * 0.06f), endDir, headHalf * 0.90f, rHeadLen);
                    break;
                }

                case SymbolKind.ArrowDiagonalRight:
                case SymbolKind.ArrowDiagonalLeft:
                {
                    float s = kind == SymbolKind.ArrowDiagonalLeft ? -1f : 1f;
                    const float invSqrt2 = 0.70710678f;
                    Vec2 diagDir = new Vec2(s * invSqrt2, invSqrt2);

                    float diagHeadLen = Math.Min(w * 0.46f, l * 0.30f);
                    float diagHeadHw = Math.Min(w * 0.33f, l * 0.16f);
                    float diagSpan = Math.Min(w * 0.42f, l * 0.28f);

                    float stemX = -s * w * 0.22f;
                    float neckZ = halfL - diagHeadLen * invSqrt2;
                    float neckX = stemX + s * diagSpan;
                    float cornerZ = neckZ - diagSpan;
                    float bendStartZ = Math.Max(-halfL * 0.45f, cornerZ - diagSpan * 0.85f);

                    var p0 = new Vec2(stemX, bendStartZ);
                    var corner = new Vec2(stemX, cornerZ);
                    var neck = new Vec2(neckX, neckZ);
                    var p1 = Vec2.Lerp(p0, corner, 0.62f);
                    var p2 = Vec2.Lerp(neck, corner, 0.62f);
                    var p3 = neck + diagDir * (diagHeadLen * 0.06f);

                    var pts = new List<Vec2>(14) { new Vec2(stemX, -halfL) };
                    pts.AddRange(SampleCubic2D(p0, p1, p2, p3, 10));
                    AddSmoothRibbon(pts, shaftHalf);
                    AddBarbedHead(neck, diagDir, diagHeadHw, diagHeadLen);
                    break;
                }

                case SymbolKind.ArrowStraightDiagonalRight:
                case SymbolKind.ArrowStraightDiagonalLeft:
                {
                    float s = kind == SymbolKind.ArrowStraightDiagonalLeft ? -1f : 1f;
                    const float invSqrt2 = 0.70710678f;
                    Vec2 diagDir = new Vec2(s * invSqrt2, invSqrt2);

                    float stemX = -s * w * 0.20f;
                    float straightHeadLen = l * 0.33f;
                    float straightNeckZ = halfL - straightHeadLen;
                    AddRect(stemX - shaftHalf, -halfL, stemX + shaftHalf, straightNeckZ + straightHeadLen * 0.08f);
                    AddBarbedHead(new Vec2(stemX, straightNeckZ), new Vec2(0f, 1f), headHalf * 0.86f, straightHeadLen);

                    float bHeadLen = Math.Min(w * 0.38f, l * 0.24f);
                    float bHeadHw = Math.Min(w * 0.27f, l * 0.135f);
                    float bSpan = Math.Min(w * 0.36f, l * 0.20f);
                    float branchStartZ = -0.34f * l;
                    float branchCornerZ = -0.14f * l;

                    var bp0 = new Vec2(stemX, branchStartZ);
                    var bCorner = new Vec2(stemX, branchCornerZ);
                    var bNeck = new Vec2(stemX + s * bSpan, branchCornerZ + bSpan);
                    var bp1 = Vec2.Lerp(bp0, bCorner, 0.62f);
                    var bp2 = Vec2.Lerp(bNeck, bCorner, 0.62f);
                    var bp3 = bNeck + diagDir * (bHeadLen * 0.06f);

                    var branch = SampleCubic2D(bp0, bp1, bp2, bp3, 10);
                    AddSmoothRibbon(branch, shaftHalf * 0.90f);
                    AddBarbedHead(bNeck, diagDir, bHeadHw, bHeadLen);
                    break;
                }
            }
        }

        private static void BuildYieldTriangle(float width, float length, List<Vec2> outTris)
        {
            float halfW = Math.Max(0.4f, width) * 0.5f;
            float halfL = Math.Max(1.0f, length) * 0.5f;
            float stroke = Math.Min(width * 0.16f, 0.18f);

            var outer = new List<Vec2>
            {
                new Vec2(-halfW, halfL),
                new Vec2(0f, -halfL),
                new Vec2(halfW, halfL)
            };
            var inner = FillerMeshGenerator.InsetPolygon(outer, stroke);
            if (inner == null)
            {
                outTris.AddRange(FillerMeshGenerator.TriangulateSimpleCCW(outer));
                return;
            }
            outTris.AddRange(FillerMeshGenerator.TriangulateWithHoles(outer, new List<IList<Vec2>> { inner }));
        }

        /// <summary>Japanese/Chinese elongated hollow crosswalk-ahead warning diamond (◇).</summary>
        private static void BuildDiamondAhead(float width, float length, List<Vec2> outTris)
        {
            float hw = Math.Max(0.45f, width * 0.42f);
            float hl = Math.Max(1.0f, length * 0.50f);
            float tX = Math.Min(hw * 0.40f, 0.24f);
            float tZ = Math.Min(hl * 0.34f, 0.48f);

            Vec2[] o = { new Vec2(0f, hl), new Vec2(hw, 0f), new Vec2(0f, -hl), new Vec2(-hw, 0f) };
            Vec2[] n = { new Vec2(0f, hl - tZ), new Vec2(hw - tX, 0f), new Vec2(0f, -(hl - tZ)), new Vec2(-(hw - tX), 0f) };
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                outTris.Add(o[i]); outTris.Add(o[j]); outTris.Add(n[j]);
                outTris.Add(o[i]); outTris.Add(n[j]); outTris.Add(n[i]);
            }
        }

        /// <summary>Standalone bold Shuto Expressway '>' directional chevron arrow.</summary>
        private static void BuildChevronArrowSingle(float width, float length, List<Vec2> outTris)
        {
            float cw = Math.Max(0.45f, width * 0.50f);
            float cd = Math.Max(0.65f, Math.Min(length * 0.55f, cw * 1.15f));
            float thick = Math.Max(0.18f, cd * 0.28f);

            Vec2 tipOuter = new Vec2(0f, cd * 0.5f + thick * 0.5f);
            Vec2 tipInner = new Vec2(0f, cd * 0.5f - thick * 0.5f);
            Vec2 lOuter = new Vec2(-cw, -cd * 0.5f + thick * 0.5f);
            Vec2 lInner = new Vec2(-cw, -cd * 0.5f - thick * 0.5f);
            Vec2 rOuter = new Vec2(cw, -cd * 0.5f + thick * 0.5f);
            Vec2 rInner = new Vec2(cw, -cd * 0.5f - thick * 0.5f);

            outTris.Add(lOuter); outTris.Add(tipOuter); outTris.Add(tipInner);
            outTris.Add(lOuter); outTris.Add(tipInner); outTris.Add(lInner);
            outTris.Add(tipOuter); outTris.Add(rOuter); outTris.Add(rInner);
            outTris.Add(tipOuter); outTris.Add(rInner); outTris.Add(tipInner);
        }

        /// <summary>Japanese double-outline slow/yield inverted triangle (徐行/前方优先道路).</summary>
        private static void BuildSlowTriangle(float width, float length, List<Vec2> outTris)
        {
            BuildYieldTriangle(width, length, outTris);
            BuildYieldTriangle(width * 0.56f, length * 0.56f, outTris);
        }

        // -------------------- Pavement Vector Text (TTF/TTC + Fallback) --------------------

        private static void BuildTextTriangles(string text, float boxWidth, float boxLength, List<Vec2> outTris)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            EnsureFonts();

            // Collect glyph triangulations
            var glyphs = new List<(List<Vec2> Tris, float Width, float MinX, float MinY, float MaxY)>();
            float totalUnits = 0f;
            float maxHeight = 1f;

            foreach (char ch in text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    glyphs.Add((null, 450f, 0f, 0f, 1000f));
                    totalUnits += 450f;
                    continue;
                }

                TrueTypeFont font = ch >= 0x2E80 ? s_CjkFont : (s_LatinFont ?? s_CjkFont);
                if (font != null && font.TryGetGlyph(ch, out TrueTypeFont.GlyphData gd) && gd.Contours.Count > 0)
                {
                    var gTris = TriangulateGlyph(gd);
                    if (gTris.Count >= 3)
                    {
                        float gw = Math.Max(100f, gd.MaxX - gd.MinX);
                        float gh = Math.Max(100f, gd.MaxY - gd.MinY);
                        if (gh > maxHeight) maxHeight = gh;
                        glyphs.Add((gTris, gw, gd.MinX, gd.MinY, gd.MaxY));
                        totalUnits += gw;
                        continue;
                    }
                }

                // Fallback blocky vector glyph if system font unavailable
                var fb = FallbackStrokeGlyph(ch);
                if (fb.Count >= 3)
                {
                    glyphs.Add((fb, 600f, 0f, 0f, 1000f));
                    if (1000f > maxHeight) maxHeight = 1000f;
                    totalUnits += 600f;
                }
            }

            if (glyphs.Count == 0 || totalUnits <= 1f) return;

            float charGapUnits = totalUnits / glyphs.Count * 0.14f;
            float fullUnits = totalUnits + charGapUnits * Math.Max(0, glyphs.Count - 1);
            float sx = Math.Max(0.4f, boxWidth) / fullUnits;
            float sz = Math.Max(0.6f, boxLength) / maxHeight;

            float curX = -boxWidth * 0.5f;
            for (int i = 0; i < glyphs.Count; i++)
            {
                var g = glyphs[i];
                if (g.Tris != null)
                {
                    float gHeight = Math.Max(1f, g.MaxY - g.MinY);
                    float yOff = (maxHeight - gHeight) * 0.5f;
                    for (int k = 0; k < g.Tris.Count; k++)
                    {
                        Vec2 p = g.Tris[k];
                        float wx = curX + (p.X - g.MinX) * sx;
                        float wz = -boxLength * 0.5f + (p.Z - g.MinY + yOff) * sz;
                        outTris.Add(new Vec2(wx, wz));
                    }
                }
                curX += (g.Width + charGapUnits) * sx;
            }
        }

        private static List<Vec2> TriangulateGlyph(TrueTypeFont.GlyphData gd)
        {
            var result = new List<Vec2>();
            int n = gd.Contours.Count;
            var areas = new float[n];
            int largest = 0;
            for (int i = 0; i < n; i++)
            {
                areas[i] = PlanarTopology.SignedArea(gd.Contours[i]);
                if (Math.Abs(areas[i]) > Math.Abs(areas[largest]))
                    largest = i;
            }

            bool outerSignPositive = areas[largest] > 0f;
            var outers = new List<int>();
            var holes = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (Math.Abs(areas[i]) < 1f) continue;
                if ((areas[i] > 0f) == outerSignPositive) outers.Add(i);
                else holes.Add(i);
            }

            var holesByOuter = new Dictionary<int, List<IList<Vec2>>>();
            foreach (int h in holes)
            {
                int owner = -1;
                float bestArea = float.MaxValue;
                Vec2 sample = gd.Contours[h][0];
                foreach (int o in outers)
                {
                    if (Math.Abs(areas[o]) < bestArea && PlanarTopology.PointInPolygon(gd.Contours[o], sample))
                    {
                        owner = o;
                        bestArea = Math.Abs(areas[o]);
                    }
                }
                if (owner < 0)
                {
                    outers.Add(h);
                }
                else
                {
                    if (!holesByOuter.TryGetValue(owner, out var list))
                        holesByOuter[owner] = list = new List<IList<Vec2>>();
                    list.Add(gd.Contours[h]);
                }
            }

            foreach (int o in outers)
            {
                holesByOuter.TryGetValue(o, out var ownHoles);
                result.AddRange(FillerMeshGenerator.TriangulateWithHoles(gd.Contours[o], ownHoles));
            }
            return result;
        }

        private static List<Vec2> FallbackStrokeGlyph(char ch)
        {
            // Minimal geometric fallback rectangle so even headless environments without fonts emit valid triangles
            var tris = new List<Vec2>();
            void R(float x0, float y0, float x1, float y1)
            {
                tris.Add(new Vec2(x0, y0)); tris.Add(new Vec2(x1, y1)); tris.Add(new Vec2(x1, y0));
                tris.Add(new Vec2(x0, y0)); tris.Add(new Vec2(x0, y1)); tris.Add(new Vec2(x1, y1));
            }
            char c = char.ToUpperInvariant(ch);
            if (c == 'B') { R(0, 0, 140, 1000); R(0, 860, 520, 1000); R(0, 440, 500, 570); R(0, 0, 520, 140); R(400, 520, 560, 920); R(400, 80, 580, 480); }
            else if (c == 'U') { R(0, 100, 140, 1000); R(440, 100, 580, 1000); R(60, 0, 520, 140); }
            else if (c == 'S') { R(40, 860, 560, 1000); R(0, 450, 140, 920); R(40, 440, 540, 570); R(440, 80, 580, 520); R(20, 0, 540, 140); }
            else { R(60, 0, 540, 140); R(60, 860, 540, 1000); R(60, 0, 190, 1000); R(410, 0, 540, 1000); }
            return tris;
        }
    }
}
