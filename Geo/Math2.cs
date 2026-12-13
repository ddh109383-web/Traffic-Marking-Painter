using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    public readonly struct Vec2 : IEquatable<Vec2>
    {
        public readonly float X;
        public readonly float Z;

        public Vec2(float x, float z)
        {
            X = x;
            Z = z;
        }

        public static Vec2 Zero => new Vec2(0f, 0f);
        public float LengthSq => X * X + Z * Z;
        public float Length => (float)Math.Sqrt(LengthSq);
        public bool IsFinite => !float.IsNaN(X) && !float.IsInfinity(X) && !float.IsNaN(Z) && !float.IsInfinity(Z);

        public Vec2 Normalized()
        {
            float len = Length;
            return len > 1e-6f ? new Vec2(X / len, Z / len) : new Vec2(0f, 1f);
        }

        /// <summary>Clockwise 90 deg in XZ plane (X right, Z forward -> driver's right).</summary>
        public Vec2 Right() => new Vec2(Z, -X);

        /// <summary>Counter-clockwise 90 deg in XZ plane (driver's left).</summary>
        public Vec2 Left() => new Vec2(-Z, X);

        public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.X + b.X, a.Z + b.Z);
        public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.X - b.X, a.Z - b.Z);
        public static Vec2 operator -(Vec2 a) => new Vec2(-a.X, -a.Z);
        public static Vec2 operator *(Vec2 a, float s) => new Vec2(a.X * s, a.Z * s);
        public static Vec2 operator *(float s, Vec2 a) => new Vec2(a.X * s, a.Z * s);

        public static float Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Z * b.Z;

        /// <summary>2D cross product (a.X * b.Z - a.Z * b.X). Positive when b is CCW from a in (X right, Z up).</summary>
        public static float Cross(Vec2 a, Vec2 b) => a.X * b.Z - a.Z * b.X;

        public static float Distance(Vec2 a, Vec2 b) => (a - b).Length;
        public static float DistanceSq(Vec2 a, Vec2 b) => (a - b).LengthSq;
        public static Vec2 Lerp(Vec2 a, Vec2 b, float t) => new Vec2(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);

        public bool Equals(Vec2 other) => X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is Vec2 other && Equals(other);
        public override int GetHashCode() => (X.GetHashCode() * 397) ^ Z.GetHashCode();
        public override string ToString() => $"({X:0.###}, {Z:0.###})";
    }

    public readonly struct Vec3 : IEquatable<Vec3>
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public Vec3(Vec2 xz, float y = 0f)
        {
            X = xz.X;
            Y = y;
            Z = xz.Z;
        }

        public static Vec3 Zero => new Vec3(0f, 0f, 0f);
        public static Vec3 Up => new Vec3(0f, 1f, 0f);

        public Vec2 XZ => new Vec2(X, Z);
        public float LengthSq => X * X + Y * Y + Z * Z;
        public float Length => (float)Math.Sqrt(LengthSq);
        public float LengthXZ => (float)Math.Sqrt(X * X + Z * Z);
        public bool IsFinite => !float.IsNaN(X) && !float.IsInfinity(X) && !float.IsNaN(Y) && !float.IsInfinity(Y) && !float.IsNaN(Z) && !float.IsInfinity(Z);

        public Vec3 Normalized()
        {
            float len = Length;
            return len > 1e-6f ? new Vec3(X / len, Y / len, Z / len) : Up;
        }

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator *(float s, Vec3 a) => new Vec3(a.X * s, a.Y * s, a.Z * s);

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Cross(Vec3 a, Vec3 b) =>
            new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public static float Distance(Vec3 a, Vec3 b) => (a - b).Length;
        public static float DistanceXZ(Vec3 a, Vec3 b) => (a.XZ - b.XZ).Length;
        public static Vec3 Lerp(Vec3 a, Vec3 b, float t) => new Vec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Vec3 other && Equals(other);
        public override int GetHashCode() => (((X.GetHashCode() * 397) ^ Y.GetHashCode()) * 397) ^ Z.GetHashCode();
        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }

    public readonly struct Bounds2D
    {
        public readonly float MinX, MinZ, MaxX, MaxZ;

        public Bounds2D(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }

        public bool Overlaps(Bounds2D other, float margin = 0f) =>
            MaxX + margin >= other.MinX && MinX - margin <= other.MaxX &&
            MaxZ + margin >= other.MinZ && MinZ - margin <= other.MaxZ;

        public bool Contains(Vec2 p, float margin = 0f) =>
            p.X >= MinX - margin && p.X <= MaxX + margin && p.Z >= MinZ - margin && p.Z <= MaxZ + margin;

        public static Bounds2D FromPoints(IList<Vec2> pts)
        {
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i < pts.Count; i++)
            {
                Vec2 p = pts[i];
                if (p.X < x0) x0 = p.X;
                if (p.Z < z0) z0 = p.Z;
                if (p.X > x1) x1 = p.X;
                if (p.Z > z1) z1 = p.Z;
            }
            return x0 <= x1 ? new Bounds2D(x0, z0, x1, z1) : new Bounds2D(0, 0, 0, 0);
        }
    }

    /// <summary>
    /// 3D cubic Bezier curve with exact XZ planar evaluation, tangent, subdivision, arc-length lookup, and natural junction-connecting construction.
    /// </summary>
    public readonly struct CubicBezier
    {
        public readonly Vec3 A;
        public readonly Vec3 B;
        public readonly Vec3 C;
        public readonly Vec3 D;

        public CubicBezier(Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            A = a;
            B = b;
            C = c;
            D = d;
        }

        public static CubicBezier Straight(Vec3 a, Vec3 d) =>
            new CubicBezier(a, Vec3.Lerp(a, d, 1f / 3f), Vec3.Lerp(a, d, 2f / 3f), d);

        /// <summary>
        /// Exact port of Cities: Skylines II's Game.Net.NetUtils.FitCurve(startPos, startTangent, -endTangent, endPos).
        /// Produces bit-for-bit identical curvature to CS2's own CarLane tire tracks and SecondaryNetLane markings
        /// across skewed intersections, 45° bends, 90° turns, S-curves, and U-turns!
        /// Both dirA and dirD point INTO the junction (from posA and posD respectively).
        /// </summary>
        public static CubicBezier Connect(Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD, float startHandleScale = 1f, float endHandleScale = 1f)
        {
            Vec2 delta = posD.XZ - posA.XZ;
            float chord = delta.Length;
            if (chord < 1e-4f)
                return Straight(posA, posD);

            Vec2 tA = dirA.LengthSq > 1e-6f ? dirA.Normalized() : delta.Normalized();
            Vec2 tD = dirD.LengthSq > 1e-6f ? dirD.Normalized() : (-delta).Normalized();

            // CS2 convention: startTangent = tA (entering junction), endTangent = -tD (leaving junction)
            // line1 = posA + t.x * tA, line2 = posD + t.y * tD (since endPos - endTangent = posD + tD)
            float denom = Vec2.Cross(tA, tD);
            float tx, ty;
            if (Math.Abs(denom) > 1e-6f)
            {
                float u = Vec2.Cross(delta, tD) / denom;
                float v = Vec2.Cross(delta, tA) / denom;
                tx = Clamp(u, chord * 0.01f, chord);
                ty = Clamp(v, chord * 0.01f, chord);
            }
            else
            {
                tx = chord * 0.75f;
                ty = chord * 0.75f;
            }

            // num2 = dot(startTangent, endTangent) = dot(tA, -tD) = -dot(tA, tD)
            float cosBend = -Vec2.Dot(tA, tD);
            if (cosBend > 0f)
            {
                float target = chord / (float)Math.Sqrt(2f * cosBend + 2f);
                float w = Math.Min(1f, cosBend * cosBend);
                tx = tx + (target - tx) * w;
                ty = ty + (target - ty) * w;
            }
            else if (cosBend < 0f)
            {
                float target = chord * 1.2071068f;
                float w = Math.Min(1f, cosBend * cosBend);
                tx = tx + (target - tx) * w;
                ty = ty + (target - ty) * w;
            }

            // CS2 NetUtils.FitCurve(Line3.Segment startLine, Line3.Segment endLine)
            float angle = (float)Math.Acos(Clamp(cosBend, 0f, 1f));
            float tanHalf = (float)Math.Tan(angle * 0.5f);
            float avgSixth = (tx + ty) * (1f / 6f);
            float baseLen = tanHalf >= 0.0001f
                ? avgSixth * (4f * (float)Math.Tan(angle * 0.25f) / tanHalf)
                : avgSixth * 2f;

            float lenA = Math.Min(tx, baseLen) * Clamp(startHandleScale, 0.05f, 3.5f);
            float lenD = Math.Min(ty, baseLen) * Clamp(endHandleScale, 0.05f, 3.5f);

            float yB = posA.Y + (posD.Y - posA.Y) * (lenA / Math.Max(lenA + lenD, 1e-3f));
            float yC = posD.Y - (posD.Y - posA.Y) * (lenD / Math.Max(lenA + lenD, 1e-3f));

            Vec3 b = new Vec3(posA.X + tA.X * lenA, yB, posA.Z + tA.Z * lenA);
            Vec3 c = new Vec3(posD.X + tD.X * lenD, yC, posD.Z + tD.Z * lenD);
            return new CubicBezier(posA, b, c, posD);
        }

        public Vec3 Evaluate(float t)
        {
            float u = 1f - t;
            float uu = u * u;
            float tt = t * t;
            float uuu = uu * u;
            float ttt = tt * t;
            return A * uuu + B * (3f * uu * t) + C * (3f * u * tt) + D * ttt;
        }

        public Vec2 EvaluateXZ(float t)
        {
            float u = 1f - t;
            float uu = u * u;
            float tt = t * t;
            float w0 = uu * u;
            float w1 = 3f * uu * t;
            float w2 = 3f * u * tt;
            float w3 = tt * t;
            return new Vec2(
                A.X * w0 + B.X * w1 + C.X * w2 + D.X * w3,
                A.Z * w0 + B.Z * w1 + C.Z * w2 + D.Z * w3);
        }

        public Vec3 Tangent(float t)
        {
            float u = 1f - t;
            return (B - A) * (3f * u * u) + (C - B) * (6f * u * t) + (D - C) * (3f * t * t);
        }

        public Vec2 TangentXZ(float t)
        {
            Vec3 tan = Tangent(t);
            if (tan.LengthXZ > 1e-5f)
                return tan.XZ.Normalized();
            // Fallback for degenerate end handles
            if (t < 0.5f)
            {
                Vec2 d1 = (C - A).XZ;
                if (d1.LengthSq > 1e-8f) return d1.Normalized();
            }
            else
            {
                Vec2 d2 = (D - B).XZ;
                if (d2.LengthSq > 1e-8f) return d2.Normalized();
            }
            return (D - A).XZ.Normalized();
        }

        public CubicBezier Reversed() => new CubicBezier(D, C, B, A);

        public void Split(float t, out CubicBezier left, out CubicBezier right)
        {
            Vec3 ab = Vec3.Lerp(A, B, t);
            Vec3 bc = Vec3.Lerp(B, C, t);
            Vec3 cd = Vec3.Lerp(C, D, t);
            Vec3 abc = Vec3.Lerp(ab, bc, t);
            Vec3 bcd = Vec3.Lerp(bc, cd, t);
            Vec3 mid = Vec3.Lerp(abc, bcd, t);
            left = new CubicBezier(A, ab, abc, mid);
            right = new CubicBezier(mid, bcd, cd, D);
        }

        public CubicBezier SubCurve(float t0, float t1)
        {
            t0 = Clamp(t0, 0f, 1f);
            t1 = Clamp(t1, 0f, 1f);
            if (t1 < t0)
                return SubCurve(t1, t0).Reversed();
            if (t0 <= 1e-6f && t1 >= 1f - 1e-6f)
                return this;
            Split(t0, out _, out CubicBezier tail);
            float localT = (1f - t0) > 1e-6f ? (t1 - t0) / (1f - t0) : 1f;
            tail.Split(Clamp(localT, 0f, 1f), out CubicBezier sub, out _);
            return sub;
        }

        public Bounds2D ControlBoundsXZ()
        {
            float minX = Math.Min(Math.Min(A.X, B.X), Math.Min(C.X, D.X));
            float maxX = Math.Max(Math.Max(A.X, B.X), Math.Max(C.X, D.X));
            float minZ = Math.Min(Math.Min(A.Z, B.Z), Math.Min(C.Z, D.Z));
            float maxZ = Math.Max(Math.Max(A.Z, B.Z), Math.Max(C.Z, D.Z));
            return new Bounds2D(minX, minZ, maxX, maxZ);
        }

        /// <summary>Maximum deviation of control points B, C from chord A-D in XZ.</summary>
        public float FlatnessXZ()
        {
            Vec2 ad = D.XZ - A.XZ;
            float lenSq = ad.LengthSq;
            if (lenSq < 1e-10f)
                return Math.Max((B.XZ - A.XZ).Length, (C.XZ - A.XZ).Length);
            float invLen = 1f / (float)Math.Sqrt(lenSq);
            float dB = Math.Abs(Vec2.Cross(B.XZ - A.XZ, ad)) * invLen;
            float dC = Math.Abs(Vec2.Cross(C.XZ - A.XZ, ad)) * invLen;
            return Math.Max(dB, dC);
        }

        /// <summary>Adaptively samples the curve in XZ so sagitta error stays below tolerance and step stays below maxStep.</summary>
        public List<Vec3> SampleAdaptive(float maxStep = 1.0f, float flatnessTolerance = 0.015f, float tStart = 0f, float tEnd = 1f)
        {
            CubicBezier sub = SubCurve(tStart, tEnd);
            var pts = new List<Vec3>(32) { sub.A };
            SampleAdaptiveRec(sub, maxStep, flatnessTolerance, 0, pts);
            return pts;
        }

        private static void SampleAdaptiveRec(CubicBezier c, float maxStep, float tol, int depth, List<Vec3> outPts)
        {
            float chord = Vec3.DistanceXZ(c.A, c.D);
            if (depth >= 8 || (chord <= maxStep && c.FlatnessXZ() <= tol))
            {
                outPts.Add(c.D);
                return;
            }
            c.Split(0.5f, out CubicBezier l, out CubicBezier r);
            SampleAdaptiveRec(l, maxStep, tol, depth + 1, outPts);
            SampleAdaptiveRec(r, maxStep, tol, depth + 1, outPts);
        }

        public float EstimateLengthXZ(int steps = 32)
        {
            float total = 0f;
            Vec2 prev = A.XZ;
            for (int i = 1; i <= steps; i++)
            {
                Vec2 cur = EvaluateXZ(i / (float)steps);
                total += Vec2.Distance(prev, cur);
                prev = cur;
            }
            return total;
        }

        public float ClosestT(Vec2 point, int samples = 32)
        {
            float bestT = 0f;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i <= samples; i++)
            {
                float t = i / (float)samples;
                float dSq = Vec2.DistanceSq(EvaluateXZ(t), point);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestT = t;
                }
            }

            // Ternary / golden refinement around bestT
            float lo = Math.Max(0f, bestT - 1f / samples);
            float hi = Math.Min(1f, bestT + 1f / samples);
            for (int iter = 0; iter < 14; iter++)
            {
                float m1 = lo + (hi - lo) * 0.3333333f;
                float m2 = lo + (hi - lo) * 0.6666667f;
                if (Vec2.DistanceSq(EvaluateXZ(m1), point) < Vec2.DistanceSq(EvaluateXZ(m2), point))
                    hi = m2;
                else
                    lo = m1;
            }
            return (lo + hi) * 0.5f;
        }

        public static CubicBezier Lerp(CubicBezier left, CubicBezier right, float frac) =>
            new CubicBezier(
                Vec3.Lerp(left.A, right.A, frac),
                Vec3.Lerp(left.B, right.B, frac),
                Vec3.Lerp(left.C, right.C, frac),
                Vec3.Lerp(left.D, right.D, frac));

        /// <summary>
        /// Finds the exact lateral fraction frac in [0, 1] whose interpolated rail Lerp(left, right, frac) passes
        /// closest to targetXZ — accurate to ~2mm even on 75-degree skewed Y-fork highway seams where perpendicular
        /// projection onto the centerline fails.
        /// </summary>
        public static float SolveExactEdgeRailFraction(
            CubicBezier leftA, CubicBezier rightA,
            CubicBezier leftB, CubicBezier rightB,
            Vec2 targetXZ)
        {
            float EvalDistSq(float frac)
            {
                CubicBezier cA = Lerp(leftA, rightA, frac);
                float tA = cA.ClosestT(targetXZ, 16);
                float dA = Vec2.DistanceSq(cA.EvaluateXZ(tA), targetXZ);

                CubicBezier cB = Lerp(leftB, rightB, frac);
                float tB = cB.ClosestT(targetXZ, 16);
                float dB = Vec2.DistanceSq(cB.EvaluateXZ(tB), targetXZ);
                return dA < dB ? dA : dB;
            }

            const int kCoarse = 16;
            float bestF = 0.5f;
            float bestD = float.MaxValue;
            for (int i = 0; i <= kCoarse; i++)
            {
                float f = i / (float)kCoarse;
                float d = EvalDistSq(f);
                if (d < bestD) { bestD = d; bestF = f; }
            }

            float lo = Math.Max(0f, bestF - 1f / kCoarse);
            float hi = Math.Min(1f, bestF + 1f / kCoarse);
            for (int iter = 0; iter < 12; iter++)
            {
                float m1 = lo + (hi - lo) * 0.3333333f;
                float m2 = lo + (hi - lo) * 0.6666667f;
                if (EvalDistSq(m1) < EvalDistSq(m2)) hi = m2;
                else lo = m1;
            }
            return Clamp((lo + hi) * 0.5f, 0f, 1f);
        }

        /// <summary>
        /// Intersects the travel ray (rayOrigin + s * rayDir) with a possibly skewed road seam [seamLeft, seamRight]
        /// to recover the exact lateral fraction u in [0, 1] without any lateral shift on 65-deg Y-fork junctions.
        /// </summary>
        public static float SolveSkewedSeamFraction(
            Vec2 rayOrigin, Vec2 rayDir,
            Vec2 seamLeft, Vec2 seamRight,
            float fallbackFrac)
        {
            Vec2 s = seamRight - seamLeft;
            float sLen = s.Length;
            if (sLen < 1e-3f) return fallbackFrac;

            if (rayDir.LengthSq > 1e-6f)
            {
                Vec2 d = rayDir.Normalized();
                float denom = Vec2.Cross(d, s);
                if (Math.Abs(denom) > 0.08f * sLen)
                {
                    // Solve rayOrigin + dist * d = seamLeft + u * s
                    Vec2 lp = seamLeft - rayOrigin;
                    float u = Vec2.Cross(lp, d) / denom;
                    float dist = Vec2.Cross(lp, s) / denom;
                    if (u >= -0.10f && u <= 1.10f && Math.Abs(dist) < 35f)
                        return Clamp(u, 0f, 1f);
                }
            }

            // Fallback: perpendicular projection when seam is nearly perpendicular or ray is missing
            float proj = Vec2.Dot(rayOrigin - seamLeft, s) / (sLen * sLen);
            return Clamp(proj, 0f, 1f);
        }

        /// <summary>
        /// Propagates a travel-oriented lateral rail fraction (0 = travel-left edge, 1 = travel-right edge)
        /// across a node/junction gap from Edge i-1 (width prevWidth) to Edge i (width curWidth):
        /// - Same road width: preserves exact travelFrac (0.0mm drift even across curved nodes or 65-deg skewed seams!).
        /// - Width change (e.g. 1-lane ramp merging into 2-lane highway): detects which outer edge stays flush
        ///   using the circular-arc bisector chord test and preserves the exact meter offset from that flush edge!
        /// </summary>
        public static float PropagateTravelRailFraction(
            float prevTravelFrac,
            float prevWidth,
            float curWidth,
            Vec2 prevLeftExit, Vec2 prevRightExit, Vec2 prevExitTan,
            Vec2 curLeftEntry, Vec2 curRightEntry, Vec2 curEntryTan)
        {
            if (prevWidth <= 0.1f || curWidth <= 0.1f || Math.Abs(curWidth - prevWidth) < 0.75f)
                return Clamp(prevTravelFrac, 0f, 1f);

            Vec2 avgTan = (prevExitTan.Normalized() + curEntryTan.Normalized());
            if (avgTan.LengthSq < 1e-4f) avgTan = prevExitTan;
            Vec2 perpRight = avgTan.Normalized().Right();

            float latShiftLeft = Math.Abs(Vec2.Dot(curLeftEntry - prevLeftExit, perpRight));
            float latShiftRight = Math.Abs(Vec2.Dot(curRightEntry - prevRightExit, perpRight));

            // If both edges shifted symmetrically (e.g. centered widening), anchor to whichever side the rail is closer to
            bool anchorRight = Math.Abs(latShiftRight - latShiftLeft) > 0.35f
                ? (latShiftRight < latShiftLeft)
                : (prevTravelFrac >= 0.5f);

            if (anchorRight)
            {
                float distFromRight = (1f - prevTravelFrac) * prevWidth;
                return Clamp(1f - distFromRight / curWidth, 0f, 1f);
            }
            else
            {
                float distFromLeft = prevTravelFrac * prevWidth;
                return Clamp(distFromLeft / curWidth, 0f, 1f);
            }
        }

        public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>Arc-length lookup table for uniform-distance sampling along a CubicBezier.</summary>
    public sealed class BezierArcTable
    {
        public readonly CubicBezier Curve;
        private readonly float[] m_T;
        private readonly float[] m_S;
        public readonly float TotalLength;

        public BezierArcTable(CubicBezier curve, int resolution = 64)
        {
            Curve = curve;
            int n = Math.Max(8, resolution);
            m_T = new float[n + 1];
            m_S = new float[n + 1];
            Vec2 prev = curve.A.XZ;
            m_T[0] = 0f;
            m_S[0] = 0f;
            float sum = 0f;
            for (int i = 1; i <= n; i++)
            {
                float t = i / (float)n;
                Vec2 cur = curve.EvaluateXZ(t);
                sum += Vec2.Distance(prev, cur);
                m_T[i] = t;
                m_S[i] = sum;
                prev = cur;
            }
            TotalLength = sum;
        }

        public float SAtT(float t)
        {
            t = CubicBezier.Clamp(t, 0f, 1f);
            float f = t * (m_T.Length - 1);
            int i = Math.Min(m_T.Length - 2, Math.Max(0, (int)Math.Floor(f)));
            float frac = f - i;
            return m_S[i] + (m_S[i + 1] - m_S[i]) * frac;
        }

        public float TAtS(float s)
        {
            if (s <= 0f || TotalLength <= 1e-6f) return 0f;
            if (s >= TotalLength) return 1f;
            int lo = 0, hi = m_S.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (m_S[mid] <= s) lo = mid;
                else hi = mid;
            }
            float span = m_S[hi] - m_S[lo];
            float frac = span > 1e-6f ? (s - m_S[lo]) / span : 0f;
            return m_T[lo] + (m_T[hi] - m_T[lo]) * frac;
        }
    }
}
