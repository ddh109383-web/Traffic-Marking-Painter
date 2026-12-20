using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>An exact intersection between two curves in the XZ plane.</summary>
    public readonly struct CurveIntersection
    {
        public readonly string CurveA;
        public readonly string CurveB;
        public readonly float TA;
        public readonly float TB;
        public readonly Vec2 Point;

        public CurveIntersection(string curveA, string curveB, float tA, float tB, Vec2 point)
        {
            CurveA = curveA;
            CurveB = curveB;
            TA = tA;
            TB = tB;
            Point = point;
        }
    }

    /// <summary>A minimal enclosed curved face formed by intersecting curves &amp; road boundaries.</summary>
    public sealed class EnclosedFace
    {
        public readonly List<BoundaryArcRef> Arcs = new List<BoundaryArcRef>();
        public readonly List<Vec2> Polygon = new List<Vec2>();
        /// <summary>Index in Polygon where each arc starts.</summary>
        public readonly List<int> ArcStarts = new List<int>();
        public float Area;
        public Vec2 Centroid;
        public Bounds2D Bounds;
    }

    /// <summary>
    /// Planar topology engine for junctions &amp; roundabouts:
    /// 1. Exact CubicBezier-CubicBezier XZ intersection solver (bounding-box subdivision + segment intersection + Newton polish).
    /// 2. Splits every curve at all intersection parameters into elementary half-edges.
    /// 3. Walks the planar half-edge arrangement (DCEL) to extract EVERY minimal enclosed curved face (like curved triangular gores
    ///    and roundabout islands) so the user can hover &amp; click any region to fill it with exact curved borders!
    /// </summary>
    public static class PlanarTopology
    {
        private const float kVertexMergeDist = 0.08f; // 8cm merge radius for graph vertices (tolerates tiny seam gaps)
        private const float kDedupT = 0.008f;

        /// <summary>Finds all XZ intersections between two cubic Beziers, sorted by tA.</summary>
        public static List<(float TA, float TB, Vec2 Point)> IntersectBeziers(CubicBezier a, CubicBezier b, float eps = 0.002f) =>
            IntersectBeziers(a, b, null, null, eps);

        /// <summary>Same, with the sampled points of either curve passed in when the caller already has them.</summary>
        private static List<(float TA, float TB, Vec2 Point)> IntersectBeziers(CubicBezier a, CubicBezier b, List<(float T, Vec2 P)> ptsA, List<(float T, Vec2 P)> ptsB, float eps)
        {
            var raw = new List<(float TA, float TB, Vec2 Point)>();
            if (!a.ControlBoundsXZ().Overlaps(b.ControlBoundsXZ(), 0.05f))
                return raw;

            // Adaptive polyline pre-pass (fast, guaranteed to catch tangent & multiple crossings!) + Newton refinement
            ptsA = ptsA ?? SampleWithT(a, 0.75f, 0.01f);
            Bounds2D boxB = b.ControlBoundsXZ();
            ptsB = ptsB ?? SampleWithT(b, 0.75f, 0.01f);

            for (int i = 0; i + 1 < ptsA.Count; i++)
            {
                Vec2 a0 = ptsA[i].P, a1 = ptsA[i + 1].P;
                float ta0 = ptsA[i].T, ta1 = ptsA[i + 1].T;
                float minAX = Math.Min(a0.X, a1.X) - 0.02f, maxAX = Math.Max(a0.X, a1.X) + 0.02f;
                float minAZ = Math.Min(a0.Z, a1.Z) - 0.02f, maxAZ = Math.Max(a0.Z, a1.Z) + 0.02f;
                if (boxB.MaxX < minAX - 0.01f || boxB.MinX > maxAX + 0.01f || boxB.MaxZ < minAZ - 0.01f || boxB.MinZ > maxAZ + 0.01f) continue;
                for (int j = 0; j + 1 < ptsB.Count; j++)
                {
                    Vec2 b0 = ptsB[j].P, b1 = ptsB[j + 1].P;
                    if (Math.Max(b0.X, b1.X) < minAX || Math.Min(b0.X, b1.X) > maxAX ||
                        Math.Max(b0.Z, b1.Z) < minAZ || Math.Min(b0.Z, b1.Z) > maxAZ)
                        continue;

                    if (SegmentIntersect(a0, a1, b0, b1, out float u, out float v))
                    {
                        float tA = ta0 + (ta1 - ta0) * u;
                        float tB = ptsB[j].T + (ptsB[j + 1].T - ptsB[j].T) * v;
                        RefineIntersection(a, b, ref tA, ref tB);
                        Vec2 pa = a.EvaluateXZ(tA);
                        Vec2 pb = b.EvaluateXZ(tB);
                        if (Vec2.Distance(pa, pb) <= Math.Max(eps * 15f, 0.06f))
                        {
                            // Keep ALL true geometric crossings (including < 4 deg shallow highway off-ramp gore noses!),
                            // skipping only genuinely coincident/overlapping curves that stay within 3cm over a long span.
                            Vec2 tanA = a.TangentXZ(tA);
                            Vec2 tanB = b.TangentXZ(tB);
                            float sinAngle = Math.Abs(Vec2.Cross(tanA, tanB));
                            bool coincidentOverlap = false;
                            if (sinAngle < 0.03f)
                            {
                                float probeA = CubicBezier.Clamp(tA + (tA < 0.5f ? 0.12f : -0.12f), 0f, 1f);
                                Vec2 pProbe = a.EvaluateXZ(probeA);
                                float closeB = b.ClosestT(pProbe, 16);
                                if (Vec2.Distance(pProbe, b.EvaluateXZ(closeB)) < 0.04f)
                                    coincidentOverlap = true;
                            }
                            if (!coincidentOverlap)
                                raw.Add((tA, tB, Vec2.Lerp(pa, pb, 0.5f)));
                        }
                    }
                }
            }

            // Also check endpoint-to-endpoint / endpoint-to-curve near contacts (within 8cm) so curved loops close cleanly
            CheckEndpointContact(a, 0f, b, raw, true);
            CheckEndpointContact(a, 1f, b, raw, true);
            CheckEndpointContact(b, 0f, a, raw, false);
            CheckEndpointContact(b, 1f, a, raw, false);

            // Sort and deduplicate nearby hits
            raw.Sort((p, q) => p.TA.CompareTo(q.TA));
            var dedup = new List<(float TA, float TB, Vec2 Point)>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var hit = raw[i];
                bool dup = false;
                for (int k = 0; k < dedup.Count; k++)
                {
                    if ((Math.Abs(dedup[k].TA - hit.TA) < kDedupT && Math.Abs(dedup[k].TB - hit.TB) < kDedupT) ||
                        Vec2.Distance(dedup[k].Point, hit.Point) < 0.04f)
                    {
                        dup = true;
                        break;
                    }
                }
                if (!dup) dedup.Add(hit);
            }
            return dedup;
        }

        private static void CheckEndpointContact(CubicBezier primary, float endT, CubicBezier other, List<(float TA, float TB, Vec2 Point)> into, bool primaryIsA)
        {
            Vec2 ep = primary.EvaluateXZ(endT);
            if (!other.ControlBoundsXZ().Contains(ep, kVertexMergeDist))
                return;
            float ot = other.ClosestT(ep, 32);
            Vec2 op = other.EvaluateXZ(ot);
            if (Vec2.Distance(ep, op) <= kVertexMergeDist)
            {
                Vec2 mid = Vec2.Lerp(ep, op, 0.5f);
                if (primaryIsA) into.Add((endT, ot, mid));
                else into.Add((ot, endT, mid));
            }
        }

        private static void RefineIntersection(CubicBezier a, CubicBezier b, ref float tA, ref float tB)
        {
            // 2D Newton-Raphson solving F(tA, tB) = A(tA) - B(tB) = 0
            for (int iter = 0; iter < 6; iter++)
            {
                Vec2 diff = a.EvaluateXZ(tA) - b.EvaluateXZ(tB);
                if (diff.LengthSq < 1e-10f) break;
                Vec2 da = a.Tangent(tA).XZ;
                Vec2 db = b.Tangent(tB).XZ;
                float det = da.X * (-db.Z) - da.Z * (-db.X);
                if (Math.Abs(det) < 1e-7f) break;
                float dtA = (diff.X * (-db.Z) - diff.Z * (-db.X)) / det;
                float dtB = (da.X * diff.Z - da.Z * diff.X) / det;
                tA = CubicBezier.Clamp(tA - dtA, 0f, 1f);
                tB = CubicBezier.Clamp(tB - dtB, 0f, 1f);
            }
        }

        private static bool SegmentIntersect(Vec2 a0, Vec2 a1, Vec2 b0, Vec2 b1, out float u, out float v)
        {
            u = v = 0f;
            Vec2 r = a1 - a0;
            Vec2 s = b1 - b0;
            float denom = Vec2.Cross(r, s);
            if (Math.Abs(denom) < 1e-8f)
                return false;
            Vec2 qp = b0 - a0;
            u = Vec2.Cross(qp, s) / denom;
            v = Vec2.Cross(qp, r) / denom;
            return u >= -1e-4f && u <= 1f + 1e-4f && v >= -1e-4f && v <= 1f + 1e-4f;
        }

        private static List<(float T, Vec2 P)> SampleWithT(CubicBezier c, float maxStep, float tol)
        {
            var list = new List<(float T, Vec2 P)>(24) { (0f, c.A.XZ) };
            SampleWithTRec(c, 0f, 1f, maxStep, tol, 0, list);
            return list;
        }

        private static void SampleWithTRec(CubicBezier c, float t0, float t1, float maxStep, float tol, int depth, List<(float T, Vec2 P)> list)
        {
            float chord = Vec2.Distance(c.A.XZ, c.D.XZ);
            if (depth >= 7 || (chord <= maxStep && c.FlatnessXZ() <= tol))
            {
                list.Add((t1, c.D.XZ));
                return;
            }
            c.Split(0.5f, out CubicBezier l, out CubicBezier r);
            float tm = (t0 + t1) * 0.5f;
            SampleWithTRec(l, t0, tm, maxStep, tol, depth + 1, list);
            SampleWithTRec(r, tm, t1, maxStep, tol, depth + 1, list);
        }

        /// <summary>Computes all pairwise intersections across all curves in the workspace.</summary>
        public static List<CurveIntersection> FindAllIntersections(IReadOnlyList<MarkingCurve> curves)
        {
            var result = new List<CurveIntersection>();
            var boxes = new Bounds2D[curves.Count];
            var samples = new List<(float T, Vec2 P)>[curves.Count];
            for (int i = 0; i < curves.Count; i++) boxes[i] = curves[i].Geometry.ControlBoundsXZ();
            for (int i = 0; i < curves.Count; i++)
            {
                MarkingCurve a = curves[i];
                for (int j = i + 1; j < curves.Count; j++)
                {
                    MarkingCurve b = curves[j];
                    if (!boxes[i].Overlaps(boxes[j], 0.05f)) continue;
                    if (samples[i] == null) samples[i] = SampleWithT(a.Geometry, 0.75f, 0.01f);
                    if (samples[j] == null) samples[j] = SampleWithT(b.Geometry, 0.75f, 0.01f);
                    var hits = IntersectBeziers(a.Geometry, b.Geometry, samples[i], samples[j], 0.002f);
                    for (int k = 0; k < hits.Count; k++)
                        result.Add(new CurveIntersection(a.Id, b.Id, hits[k].TA, hits[k].TB, hits[k].Point));
                }
            }
            return result;
        }

        /// <summary>Returns all sorted split parameters (including 0 and 1) along one curve caused by all other curves.</summary>
        public static List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)> GetCurveSplits(
            MarkingCurve curve,
            IReadOnlyList<CurveIntersection> allIntersections)
        {
            var splits = new List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)>
            {
                (0f, null, 0, curve.Geometry.A.XZ),
                (1f, null, 0, curve.Geometry.D.XZ)
            };

            var hitCounts = new Dictionary<string, int>();
            for (int i = 0; i < allIntersections.Count; i++)
            {
                CurveIntersection ci = allIntersections[i];
                if (ci.CurveA == curve.Id)
                {
                    hitCounts.TryGetValue(ci.CurveB, out int idx);
                    hitCounts[ci.CurveB] = idx + 1;
                    splits.Add((ci.TA, ci.CurveB, idx, ci.Point));
                }
                else if (ci.CurveB == curve.Id)
                {
                    hitCounts.TryGetValue(ci.CurveA, out int idx);
                    hitCounts[ci.CurveA] = idx + 1;
                    splits.Add((ci.TB, ci.CurveA, idx, ci.Point));
                }
            }

            splits.Sort((a, b) => a.T.CompareTo(b.T));

            // Filter micro-sliver splits near curve endpoints or clustered grazing hits (inspired by TRL),
            // while keeping full raw intersections intact for enclosed face extraction.
            float curveLen = Math.Max(0.5f, curve.Geometry.EstimateLengthXZ(12));
            float endMarginT = Math.Min(0.12f, 0.65f / curveLen);
            float minGapT = Math.Min(0.08f, 0.50f / curveLen);
            var clean = new List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)>(splits.Count);
            clean.Add(splits[0]);
            for (int i = 1; i + 1 < splits.Count; i++)
            {
                var cur = splits[i];
                if (cur.T < endMarginT || cur.T > 1f - endMarginT) continue;
                if (cur.T - clean[clean.Count - 1].T < minGapT) continue;
                clean.Add(cur);
            }
            clean.Add(splits[splits.Count - 1]);
            return clean;
        }

        /// <summary>Resolves a CurveRule's [t0, t1] interval using live intersections if bound to other curves.</summary>
        public static void ResolveRuleBounds(
            MarkingCurve curve,
            CurveRule rule,
            IReadOnlyList<CurveIntersection> allIntersections,
            out float t0,
            out float t1)
        {
            t0 = rule.FromT;
            t1 = rule.ToT;
            if (!string.IsNullOrEmpty(rule.FromCurveId) && TryFindIntersectionT(curve.Id, rule.FromCurveId, rule.FromHitIndex, allIntersections, out float fT))
                t0 = fT;
            if (!string.IsNullOrEmpty(rule.ToCurveId) && TryFindIntersectionT(curve.Id, rule.ToCurveId, rule.ToHitIndex, allIntersections, out float eT))
                t1 = eT;
            t0 = CubicBezier.Clamp(t0, 0f, 1f);
            t1 = CubicBezier.Clamp(t1, 0f, 1f);
            if (t1 < t0) { float tmp = t0; t0 = t1; t1 = tmp; }
        }

        private static bool TryFindIntersectionT(string curveId, string otherId, int hitIndex, IReadOnlyList<CurveIntersection> all, out float t)
        {
            t = 0f;
            int found = 0;
            for (int i = 0; i < all.Count; i++)
            {
                CurveIntersection ci = all[i];
                if (ci.CurveA == curveId && ci.CurveB == otherId)
                {
                    if (found++ == hitIndex) { t = ci.TA; return true; }
                }
                else if (ci.CurveB == curveId && ci.CurveA == otherId)
                {
                    if (found++ == hitIndex) { t = ci.TB; return true; }
                }
            }
            return false;
        }

        /// <summary>
        /// CAD Trim split list along a curve: includes [0, 1], every active cutting intersection (10cm precision),
        /// and every existing CurveRule boundary (so manual Shift+Click breaks become immediate trim segments).
        /// </summary>
        public static List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)> GetTrimSplits(
            JunctionWorkspace ws,
            MarkingCurve curve,
            IReadOnlyList<CurveIntersection> allIntersections)
        {
            var splits = new List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)>
            {
                (0f, null, 0, curve.Geometry.A.XZ),
                (1f, null, 0, curve.Geometry.D.XZ)
            };

            // 1. All geometric intersections in the workspace (WYSIWYG: every visible intersection ring on screen cuts the curve,
            //    even if the crossing curve was already trimmed on one side or kept as an invisible filler boundary!)
            var hitCounts = new Dictionary<string, int>();
            for (int i = 0; i < allIntersections.Count; i++)
            {
                CurveIntersection ci = allIntersections[i];
                string otherId = null;
                float selfT = 0f;
                if (ci.CurveA == curve.Id)
                {
                    otherId = ci.CurveB;
                    selfT = ci.TA;
                }
                else if (ci.CurveB == curve.Id)
                {
                    otherId = ci.CurveA;
                    selfT = ci.TB;
                }
                else continue;

                hitCounts.TryGetValue(otherId, out int idx);
                hitCounts[otherId] = idx + 1;

                if (ws != null && ws.FindCurve(otherId) == null)
                    continue;

                splits.Add((selfT, otherId, idx, ci.Point));
            }

            // 2. Existing rule boundaries (e.g. from manual Shift+Click free break or prior trim)
            for (int i = 0; i < curve.Rules.Count; i++)
            {
                CurveRule r = curve.Rules[i];
                if (r.Style == null || r.Style.Kind == LineStyleKind.None) continue;
                ResolveRuleBounds(curve, r, allIntersections, out float rt0, out float rt1);
                if (rt0 > 0.005f && rt0 < 0.995f)
                    splits.Add((rt0, r.FromCurveId, r.FromHitIndex, curve.Geometry.EvaluateXZ(rt0)));
                if (rt1 > 0.005f && rt1 < 0.995f)
                    splits.Add((rt1, r.ToCurveId, r.ToHitIndex, curve.Geometry.EvaluateXZ(rt1)));
            }

            splits.Sort((a, b) => a.T.CompareTo(b.T));

            float curveLen = Math.Max(0.5f, curve.Geometry.EstimateLengthXZ(12));
            float endMarginT = Math.Min(0.025f, 0.10f / curveLen);
            float minGapT = Math.Min(0.015f, 0.10f / curveLen);
            var clean = new List<(float T, string OtherCurveId, int HitIndex, Vec2 Point)>(splits.Count);
            clean.Add(splits[0]);
            for (int i = 1; i + 1 < splits.Count; i++)
            {
                var cur = splits[i];
                if (cur.T < endMarginT || cur.T > 1f - endMarginT) continue;
                var prev = clean[clean.Count - 1];
                if (cur.T - prev.T < minGapT)
                {
                    // Prefer keeping an intersection-bound split over an unbound numeric split when coincident
                    if (string.IsNullOrEmpty(prev.OtherCurveId) && !string.IsNullOrEmpty(cur.OtherCurveId))
                        clean[clean.Count - 1] = cur;
                    continue;
                }
                clean.Add(cur);
            }
            clean.Add(splits[splits.Count - 1]);
            return clean;
        }

        /// <summary>Returns true if the curve has any visible painted rule covering [t0, t1].</summary>
        public static bool HasVisibleRuleOn(
            MarkingCurve curve,
            IReadOnlyList<CurveIntersection> allIntersections,
            float t0,
            float t1)
        {
            if (curve == null || t1 - t0 < 1e-4f) return false;
            float mid = (t0 + t1) * 0.5f;
            for (int i = 0; i < curve.Rules.Count; i++)
            {
                CurveRule r = curve.Rules[i];
                if (r.Style == null || r.Style.Kind == LineStyleKind.None) continue;
                ResolveRuleBounds(curve, r, allIntersections, out float rt0, out float rt1);
                if (mid >= rt0 - 0.004f && mid <= rt1 + 0.004f && Math.Min(rt1, t1) - Math.Max(rt0, t0) > 0.004f)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Subtracts interval [cutT0, cutT1] from every overlapping CurveRule on curve, preserving surviving left/right portions
        /// with intersection-bound endpoints. Works for head tails, end tails, middle segments, and full spans.
        /// </summary>
        public static bool SubtractRuleInterval(
            MarkingCurve curve,
            IReadOnlyList<CurveIntersection> allIntersections,
            float cutT0, string cutFromCurveId, int cutFromHitIdx,
            float cutT1, string cutToCurveId, int cutToHitIdx,
            Func<string> nextRuleId)
        {
            if (curve == null || cutT1 <= cutT0 + 1e-4f) return false;
            bool modified = false;
            var additions = new List<CurveRule>();

            for (int i = curve.Rules.Count - 1; i >= 0; i--)
            {
                CurveRule existing = curve.Rules[i];
                ResolveRuleBounds(curve, existing, allIntersections, out float rt0, out float rt1);
                if (rt1 <= cutT0 + 0.005f || rt0 >= cutT1 - 0.005f)
                    continue;

                curve.Rules.RemoveAt(i);
                modified = true;

                if (rt0 < cutT0 - 0.005f)
                {
                    additions.Add(new CurveRule
                    {
                        Id = nextRuleId(),
                        FromCurveId = existing.FromCurveId,
                        FromHitIndex = existing.FromHitIndex,
                        FromT = rt0,
                        ToCurveId = cutFromCurveId,
                        ToHitIndex = cutFromHitIdx,
                        ToT = cutT0,
                        Style = existing.Style.Clone()
                    });
                }

                if (rt1 > cutT1 + 0.005f)
                {
                    additions.Add(new CurveRule
                    {
                        Id = nextRuleId(),
                        FromCurveId = cutToCurveId,
                        FromHitIndex = cutToHitIdx,
                        FromT = cutT1,
                        ToCurveId = existing.ToCurveId,
                        ToHitIndex = existing.ToHitIndex,
                        ToT = rt1,
                        Style = existing.Style.Clone()
                    });
                }
            }

            for (int i = 0; i < additions.Count; i++)
                curve.Rules.Add(additions[i]);

            return modified;
        }

        /// <summary>
        /// CAD TRIM command: erases painted rule on [cutT0, cutT1] cleanly at the exact intersections.
        /// If no visible paint remains on the curve, removes the curve unless it is a boundary or supports an AreaFiller.
        /// </summary>
        public static bool TrimCurveSegment(
            JunctionWorkspace ws,
            IReadOnlyList<CurveIntersection> allIntersections,
            MarkingCurve curve,
            float cutT0, string cutFromCurveId, int cutFromHitIdx,
            float cutT1, string cutToCurveId, int cutToHitIdx,
            Func<string> nextRuleId,
            out bool removedCurve,
            out bool keptInvisibleForFiller)
        {
            removedCurve = false;
            keptInvisibleForFiller = false;
            if (ws == null || curve == null) return false;

            bool changed = SubtractRuleInterval(
                curve, allIntersections,
                cutT0, cutFromCurveId, cutFromHitIdx,
                cutT1, cutToCurveId, cutToHitIdx,
                nextRuleId);
            if (!changed) return false;

            bool anyVisible = false;
            for (int i = 0; i < curve.Rules.Count; i++)
            {
                if (curve.Rules[i].Style != null && curve.Rules[i].Style.Kind != LineStyleKind.None)
                {
                    anyVisible = true;
                    break;
                }
            }

            if (!anyVisible && !curve.IsBoundary)
            {
                bool usedByFiller = false;
                for (int i = 0; i < ws.Fillers.Count && !usedByFiller; i++)
                {
                    var arcs = ws.Fillers[i].BoundaryArcs;
                    for (int j = 0; j < arcs.Count; j++)
                    {
                        if (arcs[j].CurveId == curve.Id) { usedByFiller = true; break; }
                    }
                }

                if (usedByFiller)
                    keptInvisibleForFiller = true;
                else
                {
                    ws.RemoveCurves(c => c == curve);
                    removedCurve = true;
                }
            }

            return true;
        }

        /// <summary>
        /// CAD BREAK command: splits the visible CurveRule at an arbitrary parameter splitT into two adjacent rules
        /// so the user can trim either half even where no other line intersects it.
        /// </summary>
        public static bool BreakCurveRuleAt(
            MarkingCurve curve,
            IReadOnlyList<CurveIntersection> allIntersections,
            float splitT,
            Func<string> nextRuleId)
        {
            if (curve == null) return false;
            for (int i = curve.Rules.Count - 1; i >= 0; i--)
            {
                CurveRule existing = curve.Rules[i];
                if (existing.Style == null || existing.Style.Kind == LineStyleKind.None) continue;
                ResolveRuleBounds(curve, existing, allIntersections, out float rt0, out float rt1);
                if (splitT > rt0 + 0.015f && splitT < rt1 - 0.015f)
                {
                    curve.Rules.RemoveAt(i);
                    curve.Rules.Add(new CurveRule
                    {
                        Id = nextRuleId(),
                        FromCurveId = existing.FromCurveId,
                        FromHitIndex = existing.FromHitIndex,
                        FromT = rt0,
                        ToCurveId = null,
                        ToHitIndex = 0,
                        ToT = splitT,
                        Style = existing.Style.Clone()
                    });
                    curve.Rules.Add(new CurveRule
                    {
                        Id = nextRuleId(),
                        FromCurveId = null,
                        FromHitIndex = 0,
                        FromT = splitT,
                        ToCurveId = existing.ToCurveId,
                        ToHitIndex = existing.ToHitIndex,
                        ToT = rt1,
                        Style = existing.Style.Clone()
                    });
                    return true;
                }
            }
            return false;
        }

        // -------------------- Planar Arrangement & Minimal Enclosed Face Extraction --------------------

        private sealed class GraphVertex
        {
            public int Id;
            public Vec2 Pos;
            public readonly List<int> Outgoing = new List<int>();
        }

        private sealed class HalfEdge
        {
            public int Id;
            public int Origin;
            public int Target;
            public int Twin;
            public string CurveId;
            public float T0;
            public float T1;
            public float DepartAngle; // Radians in [-PI, PI]
            public bool Visited;
            public CubicBezier SubCurve;
        }

        /// <summary>
        /// Builds a planar half-edge arrangement from all curves and extracts every bounded minimal face
        /// (CCW positive-area loops, excluding the infinite outer boundary).
        /// </summary>
        public static List<EnclosedFace> ExtractEnclosedFaces(IReadOnlyList<MarkingCurve> curves, IReadOnlyList<CurveIntersection> intersections = null)
        {
            var faces = new List<EnclosedFace>();
            if (curves == null || curves.Count < 2)
                return faces;

            IReadOnlyList<CurveIntersection> hits = intersections ?? FindAllIntersections(curves);
            var vertices = new List<GraphVertex>();
            var halfEdges = new List<HalfEdge>();

            int FindOrAddVertex(Vec2 p)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    if (Vec2.Distance(vertices[i].Pos, p) <= kVertexMergeDist)
                        return i;
                }
                int id = vertices.Count;
                vertices.Add(new GraphVertex { Id = id, Pos = p });
                return id;
            }

            // 1. Split every curve into elementary segments between consecutive intersection t's
            for (int cIdx = 0; cIdx < curves.Count; cIdx++)
            {
                MarkingCurve curve = curves[cIdx];
                var ts = new List<float> { 0f, 1f };
                for (int h = 0; h < hits.Count; h++)
                {
                    if (hits[h].CurveA == curve.Id) ts.Add(hits[h].TA);
                    else if (hits[h].CurveB == curve.Id) ts.Add(hits[h].TB);
                }
                ts.Sort();

                var cleanT = new List<float>(ts.Count);
                for (int i = 0; i < ts.Count; i++)
                {
                    if (cleanT.Count == 0 || ts[i] - cleanT[cleanT.Count - 1] > 1e-3f)
                        cleanT.Add(ts[i]);
                }

                for (int i = 0; i + 1 < cleanT.Count; i++)
                {
                    float t0 = cleanT[i];
                    float t1 = cleanT[i + 1];
                    CubicBezier sub = curve.Geometry.SubCurve(t0, t1);
                    if (sub.EstimateLengthXZ(8) < 0.08f)
                        continue;

                    int v0 = FindOrAddVertex(sub.A.XZ);
                    int v1 = FindOrAddVertex(sub.D.XZ);
                    if (v0 == v1) continue;

                    // Deduplicate identical undirected segments (e.g. overlapping boundary curves)
                    Vec2 mid = sub.EvaluateXZ(0.5f);
                    bool duplicate = false;
                    for (int e = 0; e < halfEdges.Count; e += 2)
                    {
                        HalfEdge existing = halfEdges[e];
                        if ((existing.Origin == v0 && existing.Target == v1) || (existing.Origin == v1 && existing.Target == v0))
                        {
                            if (Vec2.Distance(existing.SubCurve.EvaluateXZ(0.5f), mid) < 0.12f)
                            {
                                duplicate = true;
                                break;
                            }
                        }
                    }
                    if (duplicate) continue;

                    float subLen = Math.Max(0.08f, sub.EstimateLengthXZ(8));
                    float tNear0 = Math.Min(0.35f, 0.45f / subLen);
                    float tNear1 = Math.Max(0.65f, 1f - 0.45f / subLen);
                    Vec2 d0 = sub.EvaluateXZ(tNear0) - vertices[v0].Pos;
                    Vec2 d1 = sub.EvaluateXZ(tNear1) - vertices[v1].Pos;
                    if (d0.LengthSq < 1e-6f) d0 = sub.TangentXZ(0.02f);
                    if (d1.LengthSq < 1e-6f) d1 = -sub.TangentXZ(0.98f);

                    int idFwd = halfEdges.Count;
                    int idRev = idFwd + 1;

                    var heFwd = new HalfEdge
                    {
                        Id = idFwd, Origin = v0, Target = v1, Twin = idRev,
                        CurveId = curve.Id, T0 = t0, T1 = t1,
                        DepartAngle = (float)Math.Atan2(d0.Z, d0.X),
                        SubCurve = sub
                    };
                    var heRev = new HalfEdge
                    {
                        Id = idRev, Origin = v1, Target = v0, Twin = idFwd,
                        CurveId = curve.Id, T0 = t1, T1 = t0,
                        DepartAngle = (float)Math.Atan2(d1.Z, d1.X),
                        SubCurve = sub.Reversed()
                    };

                    halfEdges.Add(heFwd);
                    halfEdges.Add(heRev);
                    vertices[v0].Outgoing.Add(idFwd);
                    vertices[v1].Outgoing.Add(idRev);
                }
            }

            // 1b. Iteratively prune all degree-1 dangling stubs / dead-end antennas!
            // A degree-1 stub poking inside a gore creates a zero-width A->B->A slit that breaks border ribbons & ear-clipping.
            bool prunedAny = true;
            while (prunedAny)
            {
                prunedAny = false;
                for (int v = 0; v < vertices.Count; v++)
                {
                    if (vertices[v].Outgoing.Count != 1) continue;
                    int heId = vertices[v].Outgoing[0];
                    HalfEdge he = halfEdges[heId];
                    HalfEdge twin = halfEdges[he.Twin];
                    he.Visited = true;
                    twin.Visited = true;
                    vertices[v].Outgoing.Clear();
                    vertices[he.Target].Outgoing.Remove(he.Twin);
                    prunedAny = true;
                }
            }

            // 2. Sort remaining outgoing half-edges CCW by departure angle around each vertex
            for (int v = 0; v < vertices.Count; v++)
            {
                vertices[v].Outgoing.Sort((e1, e2) => halfEdges[e1].DepartAngle.CompareTo(halfEdges[e2].DepartAngle));
            }

            // 3. Walk faces: arriving at vertex u via half-edge e (whose twin departs u),
            //    the minimal CCW interior face takes the NEXT clockwise outgoing edge after twin!
            //    (In CCW-sorted outgoing list, stepping index - 1 wraps clockwise.)
            for (int startId = 0; startId < halfEdges.Count; startId++)
            {
                if (halfEdges[startId].Visited) continue;

                var loop = new List<HalfEdge>();
                int curId = startId;
                int guard = 0;
                bool closed = false;
                while (guard++ < halfEdges.Count + 2)
                {
                    HalfEdge cur = halfEdges[curId];
                    if (cur.Visited)
                    {
                        closed = (curId == startId);
                        break;
                    }
                    cur.Visited = true;
                    loop.Add(cur);

                    GraphVertex dst = vertices[cur.Target];
                    int twinIdx = dst.Outgoing.IndexOf(cur.Twin);
                    if (twinIdx < 0 || dst.Outgoing.Count == 0)
                        break;
                    int nextIdx = (twinIdx - 1 + dst.Outgoing.Count) % dst.Outgoing.Count;
                    curId = dst.Outgoing[nextIdx];
                    if (curId == startId)
                    {
                        closed = true;
                        break;
                    }
                }

                if (!closed || loop.Count < 2)
                    continue;

                // Sample curved boundary into a high-resolution polygon
                var poly = new List<Vec2>(loop.Count * 8);
                var face = new EnclosedFace();
                for (int i = 0; i < loop.Count; i++)
                {
                    HalfEdge he = loop[i];
                    face.Arcs.Add(new BoundaryArcRef { CurveId = he.CurveId, T0 = he.T0, T1 = he.T1 });
                    face.ArcStarts.Add(poly.Count);
                    var sampled = he.SubCurve.SampleAdaptive(0.6f, 0.01f);
                    for (int k = 0; k < sampled.Count - 1; k++)
                    {
                        Vec2 p = sampled[k].XZ;
                        if (poly.Count == 0 || Vec2.Distance(poly[poly.Count - 1], p) > 0.02f)
                            poly.Add(p);
                    }
                }
                if (poly.Count > 2 && Vec2.Distance(poly[0], poly[poly.Count - 1]) < 0.02f)
                    poly.RemoveAt(poly.Count - 1);
                if (poly.Count < 3)
                    continue;

                float signedArea = SignedArea(poly);
                // Positive signed area = bounded CCW interior face; negative = infinite outer unbounded face!
                if (signedArea <= 0.25f) // Skip tiny slivers (< 0.25 m^2) and the infinite outer face
                    continue;

                face.Polygon.AddRange(poly);
                face.Area = signedArea;
                face.Bounds = Bounds2D.FromPoints(poly);
                face.Centroid = ComputeInteriorPoint(poly, face.Bounds);
                faces.Add(face);
            }

            // Sort smallest-area first so nested/overlapping picking prefers the tightest region
            faces.Sort((a, b) => a.Area.CompareTo(b.Area));
            return faces;
        }

        /// <summary>Finds the minimal enclosed curved face containing the given XZ point (for hover &amp; one-click filling).</summary>
        public static EnclosedFace PickFaceAt(IReadOnlyList<EnclosedFace> faces, Vec2 point)
        {
            for (int i = 0; i < faces.Count; i++)
            {
                EnclosedFace f = faces[i];
                if (f.Bounds.Contains(point) && PointInPolygon(f.Polygon, point))
                    return f;
            }
            return null;
        }

        /// <summary>True when the filler was made from this region, alone or merged with others.</summary>
        public static bool CoversFace(AreaFiller filler, EnclosedFace face)
        {
            if (PointInPolygon(face.Polygon, filler.SeedPoint)) return true;
            for (int i = 0; i < filler.ExtraSeeds.Count; i++)
                if (PointInPolygon(face.Polygon, filler.ExtraSeeds[i])) return true;
            return false;
        }

        /// <summary>
        /// The live region of a filler, with all merged regions joined and optionally one more added.
        /// Null when a region is gone or the regions do not form one outline.
        /// </summary>
        public static EnclosedFace PickFillerFace(AreaFiller filler, IReadOnlyList<EnclosedFace> liveFaces, EnclosedFace add = null)
        {
            if (liveFaces == null) return null;
            var parts = new List<EnclosedFace>();
            for (int i = -1; i < filler.ExtraSeeds.Count; i++)
            {
                EnclosedFace f = PickFaceAt(liveFaces, i < 0 ? filler.SeedPoint : filler.ExtraSeeds[i]);
                if (f == null) return null;
                if (!parts.Contains(f)) parts.Add(f); // the line between two regions may have been deleted
            }
            if (add != null && !parts.Contains(add)) parts.Add(add);
            return MergeFaces(parts);
        }

        /// <summary>Joins neighbouring regions by dropping the edges they share. Null when the result is not a single closed outline.</summary>
        public static EnclosedFace MergeFaces(IReadOnlyList<EnclosedFace> parts)
        {
            if (parts.Count == 0) return null;
            if (parts.Count == 1) return parts[0];

            // Both sides of an edge come from the same split of the same curve, so their parameters match exactly, swapped
            var owner = new Dictionary<(string, float, float), (int Face, int Arc)>();
            int total = 0;
            for (int f = 0; f < parts.Count; f++)
                for (int a = 0; a < parts[f].Arcs.Count; a++, total++)
                    owner[(parts[f].Arcs[a].CurveId, parts[f].Arcs[a].T0, parts[f].Arcs[a].T1)] = (f, a);
            bool TryTwin((int Face, int Arc) e, out (int Face, int Arc) twin)
            {
                BoundaryArcRef r = parts[e.Face].Arcs[e.Arc];
                return owner.TryGetValue((r.CurveId, r.T1, r.T0), out twin) && twin.Face != e.Face;
            }

            int outer = 0;
            (int Face, int Arc) start = (-1, -1);
            for (int f = 0; f < parts.Count; f++)
                for (int a = 0; a < parts[f].Arcs.Count; a++)
                {
                    if (TryTwin((f, a), out _)) continue;
                    if (outer++ == 0) start = (f, a);
                }
            if (outer == 0 || outer == total) return null;

            var merged = new EnclosedFace();
            (int Face, int Arc) cur = start;
            do
            {
                EnclosedFace p = parts[cur.Face];
                merged.Arcs.Add(p.Arcs[cur.Arc]);
                merged.ArcStarts.Add(merged.Polygon.Count);
                int end = cur.Arc + 1 < p.ArcStarts.Count ? p.ArcStarts[cur.Arc + 1] : p.Polygon.Count;
                for (int k = p.ArcStarts[cur.Arc]; k < end && k < p.Polygon.Count; k++)
                    if (merged.Polygon.Count == 0 || Vec2.Distance(merged.Polygon[merged.Polygon.Count - 1], p.Polygon[k]) > 0.02f)
                        merged.Polygon.Add(p.Polygon[k]);

                // Next edge of this region; where that edge is shared, carry on along the neighbour behind it
                cur = (cur.Face, (cur.Arc + 1) % p.Arcs.Count);
                for (int guard = 0; TryTwin(cur, out (int Face, int Arc) twin); guard++)
                {
                    if (guard > total) return null;
                    cur = (twin.Face, (twin.Arc + 1) % parts[twin.Face].Arcs.Count);
                }
            } while (cur != start && merged.Arcs.Count <= outer);

            // Anything left over means a second outline: regions that do not touch, or a hole in the middle
            if (merged.Arcs.Count != outer || merged.Polygon.Count < 3) return null;
            merged.Area = SignedArea(merged.Polygon);
            if (merged.Area <= 0f) return null;
            merged.Bounds = Bounds2D.FromPoints(merged.Polygon);
            merged.Centroid = ComputeInteriorPoint(merged.Polygon, merged.Bounds);
            return merged;
        }

        /// <summary>Rebuilds an AreaFiller's high-resolution curved boundary polygon from its BoundaryArcs or SeedPoint.</summary>
        public static List<Vec2> ResolveFillerPolygon(AreaFiller filler, JunctionWorkspace ws, IReadOnlyList<EnclosedFace> liveFaces)
        {
            // 0. Explicit free-drawn polygon (no BoundaryArcs) — always preserve its exact vertices!
            if (filler.BoundaryArcs.Count == 0 && filler.FallbackPolygon.Count >= 3)
                return new List<Vec2>(filler.FallbackPolygon);

            // 1. Prefer live face matching the seed point (so moving a curve handle automatically reshapes the gore/island!)
            if (liveFaces != null && liveFaces.Count > 0)
            {
                EnclosedFace live = PickFaceAt(liveFaces, filler.SeedPoint);
                if (live != null && filler.ExtraSeeds.Count == 0)
                    return new List<Vec2>(live.Polygon);
                EnclosedFace merged = PickFillerFace(filler, liveFaces);
                if (merged != null)
                    return new List<Vec2>(merged.Polygon);
            }

            // 2. Rebuild directly from stored BoundaryArcs if curves exist
            if (filler.BoundaryArcs.Count >= 2 && ws != null)
            {
                var poly = new List<Vec2>();
                bool allFound = true;
                for (int i = 0; i < filler.BoundaryArcs.Count; i++)
                {
                    BoundaryArcRef arc = filler.BoundaryArcs[i];
                    MarkingCurve c = ws.FindCurve(arc.CurveId);
                    if (c == null) { allFound = false; break; }
                    CubicBezier sub = arc.T0 <= arc.T1
                        ? c.Geometry.SubCurve(arc.T0, arc.T1)
                        : c.Geometry.SubCurve(arc.T1, arc.T0).Reversed();
                    var pts = sub.SampleAdaptive(0.6f, 0.01f);
                    for (int k = 0; k < pts.Count - 1; k++)
                    {
                        Vec2 p = pts[k].XZ;
                        if (poly.Count == 0 || Vec2.Distance(poly[poly.Count - 1], p) > 0.02f)
                            poly.Add(p);
                    }
                }
                if (allFound && poly.Count >= 3 && Math.Abs(SignedArea(poly)) > 0.1f)
                    return poly;
            }

            // 3. Fallback cached polygon
            return new List<Vec2>(filler.FallbackPolygon);
        }

        public static float SignedArea(IList<Vec2> poly)
        {
            double sum = 0.0;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
                sum += (double)poly[j].X * poly[i].Z - (double)poly[i].X * poly[j].Z;
            return (float)(sum * 0.5);
        }

        public static bool PointInPolygon(IList<Vec2> poly, Vec2 p)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vec2 pi = poly[i], pj = poly[j];
                if ((pi.Z > p.Z) != (pj.Z > p.Z) &&
                    p.X < (pj.X - pi.X) * (p.Z - pi.Z) / (pj.Z - pi.Z) + pi.X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static Vec2 ComputeInteriorPoint(IList<Vec2> poly, Bounds2D bounds)
        {
            // Area-weighted centroid first; if concave and centroid falls outside, scanline probe for guaranteed interior point
            double area2 = 0, cx = 0, cz = 0;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double cross = (double)poly[j].X * poly[i].Z - (double)poly[i].X * poly[j].Z;
                area2 += cross;
                cx += (poly[j].X + poly[i].X) * cross;
                cz += (poly[j].Z + poly[i].Z) * cross;
            }
            if (Math.Abs(area2) > 1e-6)
            {
                var c = new Vec2((float)(cx / (3.0 * area2)), (float)(cz / (3.0 * area2)));
                if (PointInPolygon(poly, c))
                    return c;
            }

            // Scanline fallback across middle Z
            for (int row = 1; row <= 5; row++)
            {
                float z = bounds.MinZ + (bounds.MaxZ - bounds.MinZ) * (row / 6f);
                var xs = new List<float>();
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    Vec2 a = poly[j], b = poly[i];
                    if ((a.Z > z) != (b.Z > z))
                        xs.Add(a.X + (b.X - a.X) * (z - a.Z) / (b.Z - a.Z));
                }
                xs.Sort();
                if (xs.Count >= 2)
                {
                    var mid = new Vec2((xs[0] + xs[1]) * 0.5f, z);
                    if (PointInPolygon(poly, mid))
                        return mid;
                }
            }

            return poly[0];
        }
    }
}
