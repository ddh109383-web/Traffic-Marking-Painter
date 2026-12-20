using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Finds the end piece of a road's own lane line that reaches past the road/junction seam. The game squares lane-line ends off
    /// from the neighbouring lane instead of following a slanted seam, so on skewed junctions some ends stick into the junction area.
    /// </summary>
    public static class SeamCut
    {
        private const float kMinStub = 0.03f;

        /// <summary>
        /// Adds the cuts [0, start] and [end, 1] to the cuts a lane already has (another mod may cut the same lane).
        /// Returns false when they are already covered; otherwise <paramref name="spans"/> becomes the sorted, merged list.
        /// </summary>
        public static bool AddEndCuts(List<Vec2> spans, float start, float end)
        {
            const float eps = 1e-4f;
            bool needStart = start > 0f && !spans.Exists(s => s.X <= eps && s.Z >= start - eps);
            bool needEnd = end < 1f && !spans.Exists(s => s.X <= end + eps && s.Z >= 1f - eps);
            if (!needStart && !needEnd) return false;
            if (needStart) spans.Add(new Vec2(0f, Math.Min(1f, start)));
            if (needEnd) spans.Add(new Vec2(Math.Max(0f, end), 1f));
            spans.Sort((a, b) => a.X.CompareTo(b.X));
            int last = 0;
            for (int i = 1; i < spans.Count; i++)
            {
                if (spans[i].X <= spans[last].Z + eps)
                    spans[last] = new Vec2(spans[last].X, Math.Max(spans[last].Z, spans[i].Z));
                else
                    spans[++last] = spans[i];
            }
            spans.RemoveRange(last + 1, spans.Count - last - 1);
            return true;
        }

        /// <param name="towardJunction">Any direction that points from the road into the junction.</param>
        /// <param name="atStart">True when the piece to cut is [0, cutT], false when it is [cutT, 1].</param>
        public static bool TryCompute(in CubicBezier line, Vec2 seamA, Vec2 seamB, Vec2 towardJunction, out bool atStart, out float cutT)
        {
            atStart = false;
            cutT = 1f;
            Vec2 seam = seamB - seamA;
            float seamLen = seam.Length;
            if (seamLen < 0.5f || towardJunction.LengthSq < 1e-6f) return false;
            Vec2 normal = seam.Normalized().Left();
            if (Vec2.Dot(normal, towardJunction) < 0f) normal = -normal;

            CubicBezier curve = line;
            float Past(float t) => Vec2.Dot(curve.EvaluateXZ(t) - seamA, normal);

            // Only the end at this seam counts; a bent road can cross the infinite seam line again far away
            Vec2 seamMid = (seamA + seamB) * 0.5f;
            atStart = Vec2.DistanceSq(curve.EvaluateXZ(0f), seamMid) < Vec2.DistanceSq(curve.EvaluateXZ(1f), seamMid);
            float endT = atStart ? 0f : 1f;
            if (Vec2.Distance(curve.EvaluateXZ(endT), seamMid) > seamLen * 0.75f + 2f || Past(endT) <= kMinStub) return false;
            // Stop lines and crossings run across the road and stay whole
            if (Math.Abs(Vec2.Dot(curve.TangentXZ(endT), towardJunction.Normalized())) < 0.7f) return false;

            const int steps = 32;
            float outside = endT, inside = -1f;
            for (int i = 1; i <= steps; i++)
            {
                float t = atStart ? i / (float)steps : 1f - i / (float)steps;
                if (Past(t) <= 0f) { inside = t; break; }
                outside = t;
            }
            if (inside < 0f)
            {
                cutT = 1f - endT; // the whole piece lies past the seam
            }
            else
            {
                for (int i = 0; i < 20; i++)
                {
                    float m = (inside + outside) * 0.5f;
                    if (Past(m) <= 0f) inside = m; else outside = m;
                }
                cutT = inside;
            }
            CubicBezier stub = atStart ? curve.SubCurve(0f, cutT) : curve.SubCurve(cutT, 1f);
            return stub.EstimateLengthXZ(16) <= seamLen + 4f;
        }
    }
}
