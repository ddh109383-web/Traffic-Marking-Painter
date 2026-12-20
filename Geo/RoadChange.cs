using System;

namespace JunctionMarkings.Geo
{
    /// <summary>Decides what to do with a drawn area when the road under it was moved, and carries stored heights along.</summary>
    public static class RoadChange
    {
        private const float kSamePos = 0.005f;
        private const float kMaxShift = 4f;

        private static bool IsRoadAnchor(JunctionAnchor a) => a.Kind != AnchorKind.FreePoint && a.Kind != AnchorKind.CurvePoint;

        /// <summary>True when a fresh reading of the road gives the same surface and anchors, so nothing needs rebuilding.</summary>
        public static bool IsSameRoad(JunctionWorkspace old, SurfaceField oldSurface, JunctionWorkspace fresh, SurfaceField freshSurface) =>
            oldSurface != null && oldSurface.HasSameShape(freshSurface) && AnchorsMatch(old, fresh, kSamePos, false);

        /// <summary>
        /// True when every anchor and kerb line of the old reading still exists at about the same place. Anchor IDs are numbered by arm
        /// and lane, so after a lane or arm change the same ID can mean another spot and lines would jump.
        /// </summary>
        public static bool IsSameLayout(JunctionWorkspace old, JunctionWorkspace fresh)
        {
            if (old.Arms.Count != fresh.Arms.Count || !AnchorsMatch(old, fresh, kMaxShift, true)) return false;
            Vec2 moved = fresh.Center.XZ - old.Center.XZ;
            int oldCount = 0, freshCount = 0;
            foreach (MarkingCurve c in fresh.Curves)
                if (c.IsBoundary) freshCount++;
            foreach (MarkingCurve c in old.Curves)
            {
                if (!c.IsBoundary) continue;
                oldCount++;
                MarkingCurve f = fresh.FindCurve(c.Id);
                if (f == null || !IsNear(c.Geometry.EvaluateXZ(0.5f), f.Geometry.EvaluateXZ(0.5f), moved, kMaxShift)) return false;
            }
            return oldCount == freshCount;
        }

        private static bool AnchorsMatch(JunctionWorkspace old, JunctionWorkspace fresh, float tolerance, bool ignoreHeight)
        {
            Vec2 moved = ignoreHeight ? fresh.Center.XZ - old.Center.XZ : Vec2.Zero;
            int oldCount = 0, freshCount = 0;
            foreach (JunctionAnchor a in fresh.Anchors)
                if (IsRoadAnchor(a)) freshCount++;
            foreach (JunctionAnchor a in old.Anchors)
            {
                if (!IsRoadAnchor(a)) continue;
                oldCount++;
                JunctionAnchor f = fresh.FindAnchor(a.Id);
                if (f == null || f.Kind != a.Kind || !IsNear(a.DefaultPosition.XZ, f.DefaultPosition.XZ, moved, tolerance)) return false;
                if (!ignoreHeight && Math.Abs(a.DefaultPosition.Y - f.DefaultPosition.Y) > tolerance) return false;
            }
            return oldCount == freshCount;
        }

        // Either the spot stayed, or it moved along with the whole area
        private static bool IsNear(Vec2 from, Vec2 to, Vec2 moved, float tolerance) =>
            Vec2.Distance(from, to) <= tolerance || Vec2.Distance(from + moved, to) <= tolerance;

        /// <summary>
        /// Free points, fixed corridor curves and symbols store their own height. Lift or lower them with the road, or they would be
        /// matched to the wrong deck once the road has moved far enough.
        /// </summary>
        public static void CarryHeights(SavedJunctionDto dto, SurfaceField oldSurface, SurfaceField freshSurface, float centerDeltaY)
        {
            if (dto == null || oldSurface == null || freshSurface == null) return;
            float Delta(float x, float y, float z) =>
                freshSurface.SampleY(x, z, y + centerDeltaY) - oldSurface.SampleY(x, z, y);

            foreach (SavedAnchorDto a in dto.CustomAnchors) a.Y += Delta(a.X, a.Y, a.Z);
            foreach (SavedSymbolDto s in dto.Symbols) s.Y += Delta(s.X, s.Y, s.Z);
            foreach (SavedCurveDto c in dto.Curves)
            {
                float[] p = c.FixedPts;
                if (p == null || p.Length != 12) continue;
                // Handles can lie beside the road, so they follow the two ends instead of being sampled
                float start = Delta(p[0], p[1], p[2]), end = Delta(p[9], p[10], p[11]);
                p[1] += start;
                p[4] += start + (end - start) / 3f;
                p[7] += start + (end - start) * 2f / 3f;
                p[10] += end;
            }
        }
    }
}
