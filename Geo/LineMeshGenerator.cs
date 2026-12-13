using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Generates 3D road-draped meshes for every LineStyleKind along a CubicBezier sub-interval [t0, t1]:
    /// Solid, Dashed, DoubleSolid, DoubleDashed, SolidDashed, DashedSolid, ThickDashed,
    /// SharkTeeth (yield triangles), Crosswalk (zebra), BikeCrossing, StopLine, and RaisedCurb3D.
    /// </summary>
    public static class LineMeshGenerator
    {
        public static void EmitRule(
            CubicBezier fullCurve,
            float t0,
            float t1,
            LineStyle style,
            SurfaceField surface,
            JunctionMeshSet output,
            float phaseOffsetMeters = 0f)
        {
            if (style == null || style.Kind == LineStyleKind.None || t1 - t0 < 1e-4f)
                return;

            CubicBezier sub = fullCurve.SubCurve(t0, t1);
            if (Math.Abs(style.LateralOffset) > 1e-4f)
                sub = OffsetBezierLateral(sub, style.LateralOffset);
            float approxLen = sub.EstimateLengthXZ(24);
            if (approxLen < 0.05f)
                return;

            MeshData target = output.GetOrCreate(style.Color);
            float hintY = (sub.A.Y + sub.D.Y) * 0.5f;
            float phase = style.Phase + phaseOffsetMeters;

            switch (style.Kind)
            {
                case LineStyleKind.Solid:
                    EmitContinuousRibbon(sub, 0f, style.Width, style.Layer, surface, target);
                    break;

                case LineStyleKind.StopLine:
                    EmitContinuousRibbon(sub, 0f, Math.Max(0.25f, style.Width), style.Layer, surface, target);
                    break;

                case LineStyleKind.Dashed:
                    EmitDashedRibbon(sub, 0f, style.Width, style.DashLength, style.GapLength, phase, style.Layer, surface, target);
                    break;

                case LineStyleKind.ThickDashed:
                    EmitDashedRibbon(sub, 0f, Math.Max(0.35f, style.Width), Math.Max(1.5f, style.DashLength), Math.Max(1.5f, style.GapLength), phase, style.Layer, surface, target);
                    break;

                case LineStyleKind.DoubleSolid:
                {
                    float off = (style.Width + style.DoubleGap) * 0.5f;
                    EmitContinuousRibbon(sub, -off, style.Width, style.Layer, surface, target);
                    EmitContinuousRibbon(sub, off, style.Width, style.Layer, surface, target);
                    break;
                }

                case LineStyleKind.DoubleDashed:
                {
                    float off = (style.Width + style.DoubleGap) * 0.5f;
                    EmitDashedRibbon(sub, -off, style.Width, style.DashLength, style.GapLength, phase, style.Layer, surface, target);
                    EmitDashedRibbon(sub, off, style.Width, style.DashLength, style.GapLength, phase, style.Layer, surface, target);
                    break;
                }

                case LineStyleKind.SolidDashed:
                case LineStyleKind.DashedSolid:
                {
                    bool solidLeft = (style.Kind == LineStyleKind.SolidDashed) ^ style.FlipSide;
                    float off = (style.Width + style.DoubleGap) * 0.5f;
                    if (solidLeft)
                    {
                        EmitContinuousRibbon(sub, -off, style.Width, style.Layer, surface, target);
                        EmitDashedRibbon(sub, off, style.Width, style.DashLength, style.GapLength, phase, style.Layer, surface, target);
                    }
                    else
                    {
                        EmitDashedRibbon(sub, -off, style.Width, style.DashLength, style.GapLength, phase, style.Layer, surface, target);
                        EmitContinuousRibbon(sub, off, style.Width, style.Layer, surface, target);
                    }
                    break;
                }

                case LineStyleKind.SharkTeeth:
                    EmitSharkTeeth(sub, style, surface, target);
                    break;

                case LineStyleKind.Crosswalk:
                    EmitCrosswalk(sub, style, surface, target);
                    break;

                case LineStyleKind.BikeCrossing:
                    EmitBikeCrossing(sub, style, surface, output, hintY);
                    break;

                case LineStyleKind.RaisedCurb3D:
                    EmitRaisedCurb3D(sub, style, surface, output.GetOrCreate(style.Color == MarkingColor.White ? MarkingColor.Concrete : style.Color));
                    break;

                case LineStyleKind.ShutoBlockLane:
                    EmitShutoBlockLane(sub, style, phase, surface, target);
                    break;

                case LineStyleKind.ShutoChevronLane:
                    EmitShutoChevronLane(sub, style, phase, surface, output);
                    break;

                case LineStyleKind.ColoredLaneBand:
                    EmitColoredLaneBand(sub, style, surface, output);
                    break;

                case LineStyleKind.ShutoEdgeBlocks:
                    EmitShutoEdgeBlocks(sub, style, phase, surface, target);
                    break;

                case LineStyleKind.SpeedReductionTeeth:
                    EmitSpeedReductionTeeth(sub, style, phase, surface, target);
                    break;

                case LineStyleKind.RumbleStripBars:
                    EmitRumbleStripBars(sub, style, phase, surface, target);
                    break;
                case LineStyleKind.ShutoShoulderHatch:
                    EmitShutoShoulderHatch(sub, style, phase, surface, target);
                    break;
            }
        }

        private static void EmitContinuousRibbon(CubicBezier curve, float lateralOffset, float width, int layer, SurfaceField surface, MeshData mesh)
        {
            var pts = SampleOffsetCurve(curve, lateralOffset, 0.75f, 0.012f);
            EmitRibbonFromPoints(pts, width, layer, surface, mesh);
        }

        private static void EmitDashedRibbon(CubicBezier curve, float lateralOffset, float width, float dashLen, float gapLen, float phase, int layer, SurfaceField surface, MeshData mesh)
        {
            dashLen = Math.Max(0.15f, dashLen);
            gapLen = Math.Max(0.10f, gapLen);
            float period = dashLen + gapLen;
            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < 0.05f) return;

            float offset = ((phase % period) + period) % period;
            float s = -offset;
            while (s < total)
            {
                float s0 = Math.Max(0f, s);
                float s1 = Math.Min(total, s + dashLen);
                if (s1 - s0 >= 0.06f)
                {
                    float t0 = arc.TAtS(s0);
                    float t1 = arc.TAtS(s1);
                    CubicBezier piece = curve.SubCurve(t0, t1);
                    var pts = SampleOffsetCurve(piece, lateralOffset, 0.75f, 0.012f);
                    EmitRibbonFromPoints(pts, width, layer, surface, mesh);
                }
                s += period;
            }
        }

        /// <summary>
        /// Emits Dutch/EU/international yield shark-teeth (isosceles triangles) spaced along any straight or curved line.
        /// Base sits along the curve; apex points toward approaching traffic (right side, or left when FlipSide is true).
        /// </summary>
        private static void EmitSharkTeeth(CubicBezier curve, LineStyle style, SurfaceField surface, MeshData mesh)
        {
            float baseW = Math.Max(0.20f, style.SharkBase);
            float height = Math.Max(0.25f, style.SharkHeight);
            float gap = Math.Max(0.08f, style.SharkGap);
            float pitch = baseW + gap;
            float sideSign = style.FlipSide ? -1f : 1f;

            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < baseW * 0.6f) return;

            int count = Math.Max(1, (int)Math.Floor((total + gap) / pitch));
            float actualPitch = count > 1 ? (total - baseW) / (count - 1) : 0f;
            float startS = count == 1 ? total * 0.5f : baseW * 0.5f;

            for (int i = 0; i < count; i++)
            {
                float sCenter = startS + i * actualPitch;
                float s0 = Math.Max(0f, sCenter - baseW * 0.5f);
                float s1 = Math.Min(total, sCenter + baseW * 0.5f);
                if (s1 - s0 < 0.12f) continue;

                float t0 = arc.TAtS(s0);
                float tM = arc.TAtS(sCenter);
                float t1 = arc.TAtS(s1);

                Vec3 p0 = curve.Evaluate(t0);
                Vec3 pM = curve.Evaluate(tM);
                Vec3 p1 = curve.Evaluate(t1);
                Vec2 tan = curve.TangentXZ(tM);
                Vec2 dir = tan.Right() * sideSign;
                Vec3 apex = new Vec3(pM.X + dir.X * height, pM.Y, pM.Z + dir.Z * height);

                Vec3 v0 = surface != null ? surface.ProjectPoint(p0, style.Layer) : Lift(p0, style.Layer);
                Vec3 v1 = surface != null ? surface.ProjectPoint(p1, style.Layer) : Lift(p1, style.Layer);
                Vec3 v2 = surface != null ? surface.ProjectPoint(apex, style.Layer) : Lift(apex, style.Layer);

                int i0 = mesh.AddVertex(v0, Vec3.Up);
                int i1 = mesh.AddVertex(v1, Vec3.Up);
                int i2 = mesh.AddVertex(v2, Vec3.Up);
                mesh.AddTriangleFacing(i0, i1, i2, Vec3.Up);
            }
        }

        /// <summary>
        /// Emits a zebra crosswalk spanning along the curve, with stripes perpendicular to the curve.
        /// Works cleanly even on curved or skewed junction mouths (like Image 2!).
        /// </summary>
        private static void EmitCrosswalk(CubicBezier curve, LineStyle style, SurfaceField surface, MeshData mesh)
        {
            float stripeW = Math.Max(0.25f, style.Width > 0.25f ? style.Width : 0.45f);
            float desiredGap = Math.Max(0.25f, style.GapLength > 0.25f ? Math.Min(style.GapLength, 1.0f) : 0.55f);
            float stripeLen = Math.Max(1.5f, style.CrosswalkLength);
            float halfLen = stripeLen * 0.5f;

            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < stripeW) return;

            int count = Math.Max(1, (int)Math.Floor((total + desiredGap) / (stripeW + desiredGap)));
            float pitch = count > 1 ? (total - stripeW) / (count - 1) : 0f;
            float startS = count == 1 ? total * 0.5f : stripeW * 0.5f;

            // Subdivide stripe along its length (every ~1.5m) so it hugs crowned roads
            int lenSteps = Math.Max(1, (int)Math.Ceiling(stripeLen / 1.5f));

            for (int i = 0; i < count; i++)
            {
                float sCenter = startS + i * pitch;
                float t = arc.TAtS(sCenter);
                Vec3 center = curve.Evaluate(t);
                Vec2 along = curve.TangentXZ(t);
                Vec2 across = along.Right();
                float halfW = stripeW * 0.5f;

                int prevL = -1, prevR = -1;
                for (int k = 0; k <= lenSteps; k++)
                {
                    float offsetAlong = -halfLen + stripeLen * (k / (float)lenSteps);
                    Vec3 mid = new Vec3(center.X + across.X * offsetAlong, center.Y, center.Z + across.Z * offsetAlong);
                    Vec3 pL = new Vec3(mid.X - along.X * halfW, mid.Y, mid.Z - along.Z * halfW);
                    Vec3 pR = new Vec3(mid.X + along.X * halfW, mid.Y, mid.Z + along.Z * halfW);

                    Vec3 vL = surface != null ? surface.ProjectPoint(pL, style.Layer) : Lift(pL, style.Layer);
                    Vec3 vR = surface != null ? surface.ProjectPoint(pR, style.Layer) : Lift(pR, style.Layer);

                    int idxL = mesh.AddVertex(vL, Vec3.Up);
                    int idxR = mesh.AddVertex(vR, Vec3.Up);
                    if (prevL >= 0)
                        mesh.AddQuadFacing(prevL, prevR, idxR, idxL, Vec3.Up);
                    prevL = idxL;
                    prevR = idxR;
                }
            }
        }

        /// <summary>
        /// Emits a Dutch/Chinese bicycle crossing: optional colored strip base (e.g. Red) + two parallel dashed border lines.
        /// </summary>
        private static void EmitBikeCrossing(CubicBezier curve, LineStyle style, SurfaceField surface, JunctionMeshSet output, float hintY)
        {
            float stripW = Math.Max(1.6f, style.CrosswalkLength);
            float borderW = Math.Max(0.08f, Math.Min(0.20f, style.Width));
            float half = stripW * 0.5f;

            // Colored pavement band on layer 0 (under white dashes)
            if (style.SecondaryColor != style.Color)
            {
                MeshData baseMesh = output.GetOrCreate(style.SecondaryColor);
                EmitContinuousRibbon(curve, 0f, stripW, Math.Max(0, style.Layer - 1), surface, baseMesh);
            }

            // Two dashed borders (e.g. 0.5m on / 0.5m off square blocks)
            MeshData borderMesh = output.GetOrCreate(style.Color);
            float dash = Math.Max(0.35f, Math.Min(style.DashLength, 1.2f));
            float gap = Math.Max(0.35f, Math.Min(style.GapLength, 1.2f));
            EmitDashedRibbon(curve, -half + borderW * 0.5f, borderW, dash, gap, style.Phase, style.Layer, surface, borderMesh);
            EmitDashedRibbon(curve, half - borderW * 0.5f, borderW, dash, gap, style.Phase, style.Layer, surface, borderMesh);
        }

        /// <summary>
        /// Emits a low 3D raised physical curb/island block along the curve (like the white bus-lane separator curb in Image 2).
        /// </summary>
        private static void EmitRaisedCurb3D(CubicBezier curve, LineStyle style, SurfaceField surface, MeshData mesh)
        {
            float w = Math.Max(0.18f, style.Width);
            float h = Math.Max(0.06f, Math.Min(0.25f, style.CurbHeight));
            float bevel = Math.Min(w * 0.22f, 0.04f);
            float halfBot = w * 0.5f;
            float halfTop = Math.Max(0.04f, halfBot - bevel);

            var pts = curve.SampleAdaptive(0.8f, 0.015f);
            if (pts.Count < 2) return;

            int n = pts.Count;
            var botL = new Vec3[n];
            var botR = new Vec3[n];
            var topL = new Vec3[n];
            var topR = new Vec3[n];

            for (int i = 0; i < n; i++)
            {
                Vec2 tan;
                if (i == 0) tan = (pts[1].XZ - pts[0].XZ).Normalized();
                else if (i == n - 1) tan = (pts[i].XZ - pts[i - 1].XZ).Normalized();
                else tan = ((pts[i].XZ - pts[i - 1].XZ).Normalized() + (pts[i + 1].XZ - pts[i].XZ).Normalized()).Normalized();
                Vec2 right = tan.Right();
                float lx = pts[i].X - right.X * halfBot;
                float lz = pts[i].Z - right.Z * halfBot;
                float rx = pts[i].X + right.X * halfBot;
                float rz = pts[i].Z + right.Z * halfBot;
                float y0 = surface != null ? surface.SampleY(pts[i].X, pts[i].Z, pts[i].Y) : pts[i].Y;
                float yL = surface != null ? surface.SampleY(lx, lz, y0) : y0;
                float yR = surface != null ? surface.SampleY(rx, rz, y0) : y0;
                // Embed curb skirt 4 cm into asphalt so crowned/banked road decks never leave a daylight gap underneath
                float yBotL = Math.Min(y0, yL) - 0.04f;
                float yBotR = Math.Min(y0, yR) - 0.04f;
                botL[i] = new Vec3(lx, yBotL, lz);
                botR[i] = new Vec3(rx, yBotR, rz);
                topL[i] = new Vec3(pts[i].X - right.X * halfTop, y0 + h, pts[i].Z - right.Z * halfTop);
                topR[i] = new Vec3(pts[i].X + right.X * halfTop, y0 + h, pts[i].Z + right.Z * halfTop);
            }

            // Top face
            for (int i = 0; i + 1 < n; i++)
            {
                int a = mesh.AddVertex(topL[i], Vec3.Up);
                int b = mesh.AddVertex(topR[i], Vec3.Up);
                int c = mesh.AddVertex(topR[i + 1], Vec3.Up);
                int d = mesh.AddVertex(topL[i + 1], Vec3.Up);
                mesh.AddQuadFacing(a, b, c, d, Vec3.Up);

                // Left side wall
                Vec3 nL = Vec3.Cross(topL[i] - botL[i], botL[i + 1] - botL[i]).Normalized();
                int l0 = mesh.AddVertex(botL[i], nL);
                int l1 = mesh.AddVertex(topL[i], nL);
                int l2 = mesh.AddVertex(topL[i + 1], nL);
                int l3 = mesh.AddVertex(botL[i + 1], nL);
                mesh.AddQuadFacing(l0, l1, l2, l3, nL);

                // Right side wall
                Vec3 nR = Vec3.Cross(botR[i + 1] - botR[i], topR[i] - botR[i]).Normalized();
                int r0 = mesh.AddVertex(botR[i], nR);
                int r1 = mesh.AddVertex(botR[i + 1], nR);
                int r2 = mesh.AddVertex(topR[i + 1], nR);
                int r3 = mesh.AddVertex(topR[i], nR);
                mesh.AddQuadFacing(r0, r1, r2, r3, nR);
            }

            // Start & End caps
            AddEndCap(mesh, botL[0], botR[0], topR[0], topL[0], new Vec3((pts[0].XZ - pts[1].XZ).Normalized(), 0f));
            AddEndCap(mesh, botR[n - 1], botL[n - 1], topL[n - 1], topR[n - 1], new Vec3((pts[n - 1].XZ - pts[n - 2].XZ).Normalized(), 0f));
        }

        private static void AddEndCap(MeshData mesh, Vec3 a, Vec3 b, Vec3 c, Vec3 d, Vec3 n)
        {
            int i0 = mesh.AddVertex(a, n);
            int i1 = mesh.AddVertex(b, n);
            int i2 = mesh.AddVertex(c, n);
            int i3 = mesh.AddVertex(d, n);
            mesh.AddQuadFacing(i0, i1, i2, i3, n);
        }

        /// <summary>
        /// Tokyo Shuto Expressway dual-edge chunky colored square/block guidance bands along both edges of a lane
        /// (e.g. Bayshore Sky Blue on left lane, Coral Pink on middle/right lane).
        /// </summary>
        /// <summary>
        /// Exact 4-point cubic parallel offset (matches t = 0, 1/3, 2/3, 1 to 0.0mm on straight roads, arcs, and S-curves).
        /// </summary>
        public static CubicBezier OffsetBezierLateral(CubicBezier b, float lateralOffset)
        {
            if (Math.Abs(lateralOffset) < 1e-5f) return b;
            Vec3 Shift(float t)
            {
                Vec3 p = b.Evaluate(t);
                Vec2 r = b.TangentXZ(t).Right();
                return new Vec3(p.X + r.X * lateralOffset, p.Y, p.Z + r.Z * lateralOffset);
            }
            Vec3 p0 = Shift(0f);
            Vec3 q1 = Shift(1f / 3f);
            Vec3 q2 = Shift(2f / 3f);
            Vec3 p3 = Shift(1f);
            // Closed-form inverse of cubic Bezier evaluation at t = 1/3 and t = 2/3
            Vec3 p1 = (p0 * -5f + q1 * 18f - q2 * 9f + p3 * 2f) * (1f / 6f);
            Vec3 p2 = (p0 * 2f - q1 * 9f + q2 * 18f - p3 * 5f) * (1f / 6f);
            return new CubicBezier(p0, p1, p2, p3);
        }

        private static float ResolveEndWidth(LineStyle style, float startW, float minW, float maxW)
        {
            if (style.EndLaneWidth > 0.05f)
                return Math.Max(minW, Math.Min(maxW, style.EndLaneWidth));
            return startW;
        }

        private static void EmitShutoBlockLane(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, MeshData mesh)
        {
            float startW = Math.Max(1.6f, style.CrosswalkLength);
            float endW = ResolveEndWidth(style, startW, 1.6f, 6.0f);
            float blockW = Math.Max(0.24f, Math.Min(0.65f, style.Width >= 0.22f ? style.Width : 0.38f));
            float dash = Math.Max(0.40f, Math.Min(1.8f, style.DashLength <= 1.6f ? style.DashLength : 0.85f));
            float gap = Math.Max(0.35f, Math.Min(1.8f, style.GapLength <= 1.6f ? style.GapLength : 0.85f));
            float off0 = Math.Max(0.35f, startW * 0.5f - blockW * 0.5f - 0.14f);
            float off1 = Math.Max(0.35f, endW * 0.5f - blockW * 0.5f - 0.14f);
            EmitTaperedDashedRibbon(curve, -off0, -off1, blockW, dash, gap, phase, style.Layer, surface, mesh);
            EmitTaperedDashedRibbon(curve, +off0, +off1, blockW, dash, gap, phase, style.Layer, surface, mesh);
        }

        /// <summary>
        /// Single-edge chunky Shuto Expressway colored dashed square blocks (for custom mixed-color lane edges).
        /// </summary>
        private static void EmitShutoEdgeBlocks(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, MeshData mesh)
        {
            float blockW = Math.Max(0.24f, Math.Min(0.65f, style.Width >= 0.22f ? style.Width : 0.38f));
            float dash = Math.Max(0.40f, Math.Min(1.8f, style.DashLength <= 1.6f ? style.DashLength : 0.85f));
            float gap = Math.Max(0.35f, Math.Min(1.8f, style.GapLength <= 1.6f ? style.GapLength : 0.85f));
            EmitDashedRibbon(curve, 0f, blockW, dash, gap, phase, style.Layer, surface, mesh);
        }

        /// <summary>
        /// Shuto / Japanese elevated ramp painted lane: full-width colored asphalt band (Layer 0) +
        /// crisp white solid side borders + auto-spaced directional white '>' chevron arrows along the curve (Layer 1)!
        /// </summary>
        private static void EmitShutoChevronLane(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, JunctionMeshSet output)
        {
            float startW = Math.Max(1.4f, style.CrosswalkLength);
            float endW = ResolveEndWidth(style, startW, 1.4f, 6.0f);
            float borderW = Math.Max(0.08f, Math.Min(0.60f, style.Width));
            int baseLayer = Math.Max(0, style.Layer - 1);
            int topLayer = Math.Max(2, style.Layer + 1);

            // 1. Colored full-lane asphalt base (supports independent start -> end taper for flared merge ramps!)
            MeshData baseMesh = output.GetOrCreate(style.Color);
            EmitTaperedContinuousRibbon(curve, 0f, 0f, startW, endW, baseLayer, surface, baseMesh);

            // 2. Crisp white solid side borders smoothly following the tapered edges
            MeshData whiteMesh = output.GetOrCreate(MarkingColor.White);
            float bOff0 = Math.Max(0.25f, startW * 0.5f - borderW * 0.5f);
            float bOff1 = Math.Max(0.25f, endW * 0.5f - borderW * 0.5f);
            EmitTaperedContinuousRibbon(curve, -bOff0, -bOff1, borderW, borderW, topLayer, surface, whiteMesh);
            EmitTaperedContinuousRibbon(curve, +bOff0, +bOff1, borderW, borderW, topLayer, surface, whiteMesh);

            // 3. Repeated directional white '>' chevron arrows scaled dynamically to local lane width
            float pitch = Math.Max(2.0f, Math.Min(12.0f, style.GapLength >= 2.0f ? style.GapLength : 4.2f));
            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < 1.2f) return;

            float dirSign = style.FlipSide ? -1f : 1f;
            float rem = ((phase % pitch) + pitch) % pitch;
            float sStart = pitch * 0.5f - rem;
            while (sStart < 0.55f) sStart += pitch;

            for (float s = sStart; s <= total - 0.55f; s += pitch)
            {
                float u = s / total;
                float localW = startW + (endW - startW) * u;
                float innerSpan = Math.Max(0.9f, localW - borderW * 2f);
                float cw = Math.Min(innerSpan * 0.36f, 1.12f);
                float cd = cw * 0.88f;
                float thick = Math.Max(0.20f, cw * 0.30f);

                float t = arc.TAtS(s);
                Vec3 center = curve.Evaluate(t);
                Vec2 fwd = curve.TangentXZ(t) * dirSign;
                Vec2 right = fwd.Right();

                // Outer & inner chevron apexes and wing tips (sharp '>' shape)
                Vec2 tipOuter = center.XZ + fwd * (cd * 0.5f + thick * 0.5f);
                Vec2 tipInner = center.XZ + fwd * (cd * 0.5f - thick * 0.5f);
                Vec2 leftOuter = center.XZ - right * cw - fwd * (cd * 0.5f - thick * 0.5f);
                Vec2 leftInner = center.XZ - right * cw - fwd * (cd * 0.5f + thick * 0.5f);
                Vec2 rightOuter = center.XZ + right * cw - fwd * (cd * 0.5f - thick * 0.5f);
                Vec2 rightInner = center.XZ + right * cw - fwd * (cd * 0.5f + thick * 0.5f);

                EmitProjectedQuad(leftOuter, tipOuter, tipInner, leftInner, center.Y, topLayer, surface, whiteMesh);
                EmitProjectedQuad(tipOuter, rightOuter, rightInner, tipInner, center.Y, topLayer, surface, whiteMesh);
            }
        }

        /// <summary>
        /// Full-width colored route/priority lane pavement band (Layer 0, like blue/red Shuto expressway ramps).
        /// Supports independent start -> end taper; FlipSide adds crisp white solid side borders on Layer 2.
        /// </summary>
        private static void EmitColoredLaneBand(CubicBezier curve, LineStyle style, SurfaceField surface, JunctionMeshSet output)
        {
            float startW = Math.Max(1.2f, style.CrosswalkLength);
            float endW = ResolveEndWidth(style, startW, 1.2f, 6.0f);
            int baseLayer = Math.Max(0, style.Layer - 1);
            MeshData baseMesh = output.GetOrCreate(style.Color);
            EmitTaperedContinuousRibbon(curve, 0f, 0f, startW, endW, baseLayer, surface, baseMesh);

            if (style.FlipSide)
            {
                float borderW = Math.Max(0.08f, Math.Min(0.60f, style.Width));
                float bOff0 = Math.Max(0.25f, startW * 0.5f - borderW * 0.5f);
                float bOff1 = Math.Max(0.25f, endW * 0.5f - borderW * 0.5f);
                MeshData whiteMesh = output.GetOrCreate(MarkingColor.White);
                int topLayer = Math.Max(2, style.Layer + 1);
                EmitTaperedContinuousRibbon(curve, -bOff0, -bOff1, borderW, borderW, topLayer, surface, whiteMesh);
                EmitTaperedContinuousRibbon(curve, +bOff0, +bOff1, borderW, borderW, topLayer, surface, whiteMesh);
            }
        }

        /// <summary>
        /// Longitudinal optical speed-reduction sawtooth blocks along both sides of a lane (Japanese/Chinese expressway fishbone marking).
        /// </summary>
        private static void EmitSpeedReductionTeeth(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, MeshData mesh)
        {
            float startW = Math.Max(1.6f, style.CrosswalkLength);
            float endW = ResolveEndWidth(style, startW, 1.6f, 6.0f);
            float toothLen = Math.Max(0.30f, Math.Min(0.90f, style.SharkBase));
            float toothDepth = Math.Max(0.25f, Math.Min(0.60f, style.Width >= 0.24f ? style.Width : 0.38f));
            float pitch = Math.Max(0.90f, Math.Min(3.5f, style.GapLength <= 3.5f ? style.GapLength : 1.45f));

            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < toothLen) return;

            float rem = ((phase % pitch) + pitch) % pitch;
            float sStart = pitch * 0.5f - rem;
            while (sStart < toothLen * 0.5f) sStart += pitch;

            for (float s = sStart; s <= total - toothLen * 0.5f; s += pitch)
            {
                float u = s / total;
                float localW = startW + (endW - startW) * u;
                float edgeOff = Math.Max(0.55f, localW * 0.5f - 0.14f);

                float t = arc.TAtS(s);
                Vec3 c = curve.Evaluate(t);
                Vec2 fwd = curve.TangentXZ(t);
                Vec2 right = fwd.Right();
                float halfBase = toothLen * 0.5f;
                float halfTip = toothLen * 0.25f;

                // Left side inward-pointing trapezoid tooth
                Vec2 lBase0 = c.XZ - right * edgeOff - fwd * halfBase;
                Vec2 lBase1 = c.XZ - right * edgeOff + fwd * halfBase;
                Vec2 lTip1 = c.XZ - right * (edgeOff - toothDepth) + fwd * halfTip;
                Vec2 lTip0 = c.XZ - right * (edgeOff - toothDepth) - fwd * halfTip;
                EmitProjectedQuad(lBase0, lBase1, lTip1, lTip0, c.Y, style.Layer, surface, mesh);

                // Right side inward-pointing trapezoid tooth
                Vec2 rBase0 = c.XZ + right * edgeOff - fwd * halfBase;
                Vec2 rBase1 = c.XZ + right * edgeOff + fwd * halfBase;
                Vec2 rTip1 = c.XZ + right * (edgeOff - toothDepth) + fwd * halfTip;
                Vec2 rTip0 = c.XZ + right * (edgeOff - toothDepth) - fwd * halfTip;
                EmitProjectedQuad(rTip0, rTip1, rBase1, rBase0, c.Y, style.Layer, surface, mesh);
            }
        }

        /// <summary>
        /// Transverse rumble / deceleration warning stripe bars across a lane (sharp curve / toll / merge approach).
        /// </summary>
        private static void EmitRumbleStripBars(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, MeshData mesh)
        {
            float startW = Math.Max(1.4f, style.CrosswalkLength);
            float endW = ResolveEndWidth(style, startW, 1.4f, 6.0f);
            float barThick = Math.Max(0.20f, Math.Min(0.60f, style.Width >= 0.20f ? style.Width : 0.34f));
            float pitch = Math.Max(0.85f, Math.Min(4.5f, style.GapLength <= 4.5f ? style.GapLength : 1.65f));

            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < barThick) return;

            float rem = ((phase % pitch) + pitch) % pitch;
            float sStart = pitch * 0.5f - rem;
            while (sStart < barThick * 0.5f) sStart += pitch;

            for (float s = sStart; s <= total - barThick * 0.5f; s += pitch)
            {
                float u = s / total;
                float localW = startW + (endW - startW) * u;
                float halfSpan = Math.Max(0.35f, localW * 0.5f - 0.18f);

                float t = arc.TAtS(s);
                Vec3 c = curve.Evaluate(t);
                Vec2 fwd = curve.TangentXZ(t);
                Vec2 right = fwd.Right();
                Vec2 a = c.XZ - right * halfSpan - fwd * (barThick * 0.5f);
                Vec2 b = c.XZ + right * halfSpan - fwd * (barThick * 0.5f);
                Vec2 d = c.XZ + right * halfSpan + fwd * (barThick * 0.5f);
                Vec2 e = c.XZ - right * halfSpan + fwd * (barThick * 0.5f);
                EmitProjectedQuad(a, b, d, e, c.Y, style.Layer, surface, mesh);
            }
        }

        /// <summary>
        /// Tokyo Shuto Expressway curved emergency shoulder hatched band ('ゼブラ路肩'):
        /// two continuous parallel/tapered rails with constant-width Euclidean diagonal hatch bars
        /// clipped cleanly against the exact curved inner &amp; outer rail quads (zero over-stretching on tight U-bends,
        /// zero black gaps at half-edge seams, and continuous multi-segment phase!).
        /// </summary>
        private static void EmitShutoShoulderHatch(CubicBezier curve, LineStyle style, float phase, SurfaceField surface, MeshData mesh)
        {
            float startW = Math.Max(0.35f, Math.Min(4.5f, style.CrosswalkLength));
            float endW = ResolveEndWidth(style, startW, 0.35f, 4.5f);
            float borderW = Math.Max(0.08f, Math.Min(0.35f, style.Width));
            float sideSign = style.FlipSide ? -1f : 1f;
            float stripeW = Math.Max(0.10f, Math.Min(0.85f, style.DashLength >= 0.10f && style.DashLength <= 0.90f ? style.DashLength : 0.28f));
            float pitch = Math.Max(0.55f, Math.Min(4.00f, style.GapLength >= 0.55f ? style.GapLength : 1.25f));

            // 1. Inner & outer continuous boundary rails (taper smoothly when startW != endW!)
            EmitContinuousRibbon(curve, 0f, borderW, style.Layer, surface, mesh);
            EmitTaperedContinuousRibbon(curve, sideSign * startW, sideSign * endW, borderW, borderW, style.Layer, surface, mesh);

            // 2. Sample inner & outer rail polylines finely so even tight R=2m U-bends form smooth, non-stretched strip quads
            float baseLen = curve.EstimateLengthXZ(32);
            if (baseLen < 0.15f || Math.Max(startW, endW) <= borderW + 0.05f) return;

            int samples = Math.Max(16, Math.Min(220, (int)Math.Ceiling(baseLen / 0.35f)));
            var inPts = new Vec2[samples + 1];
            var outPts = new Vec2[samples + 1];
            var midPts = new Vec2[samples + 1];
            var midY = new float[samples + 1];
            var sMid = new float[samples + 1];
            var wAt = new float[samples + 1];

            for (int i = 0; i <= samples; i++)
            {
                float t = i / (float)samples;
                Vec3 c = curve.Evaluate(t);
                Vec2 right = curve.TangentXZ(t).Right();
                float wLocal = startW + (endW - startW) * t;
                float innerLat = borderW * 0.38f;
                float outerLat = Math.Max(borderW * 0.45f, wLocal - borderW * 0.38f);

                inPts[i] = c.XZ + right * (sideSign * innerLat);
                outPts[i] = c.XZ + right * (sideSign * outerLat);
                midPts[i] = (inPts[i] + outPts[i]) * 0.5f;
                midY[i] = c.Y;
                wAt[i] = outerLat - innerLat;
                sMid[i] = i == 0 ? 0f : sMid[i - 1] + Vec2.Distance(midPts[i - 1], midPts[i]);
            }

            float totalMid = sMid[samples];
            if (totalMid < 0.15f) return;

            // Build exact CCW strip triangles for each segment [i..i+1] along the curved band
            var quadTris = new List<(Vec2 A, Vec2 B, Vec2 C, float S0, float S1, float HintY)>(samples * 2);
            for (int i = 0; i < samples; i++)
            {
                float s0 = sMid[i], s1 = sMid[i + 1];
                float hy = (midY[i] + midY[i + 1]) * 0.5f;
                AddBandTri(inPts[i], inPts[i + 1], outPts[i + 1], s0, s1, hy, quadTris);
                AddBandTri(inPts[i], outPts[i + 1], outPts[i], s0, s1, hy, quadTris);
            }
            if (quadTris.Count == 0) return;

            // 3. Emit exact constant-width (stripeW) 45-deg diagonal bars stepped by true mid-band arc length sMid,
            //    and clip each bar strictly against local curved band triangles (zero curvature stretching!)
            float maxW = Math.Max(startW, endW);
            float margin = maxW * 1.15f + stripeW;
            float rem = ((phase % pitch) + pitch) % pitch;
            float firstS = -rem - (float)Math.Ceiling(margin / pitch) * pitch;
            float lastS = totalMid + margin;

            var barQuad = new List<Vec2>(4);
            var piece = new List<Vec2>(8);
            var scratch = new List<Vec2>(8);
            int curSeg = 0;

            for (float s = firstS; s <= lastS; s += pitch)
            {
                float sClamped = CubicBezier.Clamp(s, 0f, totalMid);
                while (curSeg + 1 < samples && sMid[curSeg + 1] < sClamped)
                    curSeg++;

                float segSpan = sMid[curSeg + 1] - sMid[curSeg];
                float frac = segSpan > 1e-5f ? CubicBezier.Clamp((sClamped - sMid[curSeg]) / segSpan, 0f, 1f) : 0f;
                Vec2 mid = Vec2.Lerp(midPts[curSeg], midPts[curSeg + 1], frac);
                Vec2 pIn = Vec2.Lerp(inPts[curSeg], inPts[curSeg + 1], frac);
                Vec2 pOut = Vec2.Lerp(outPts[curSeg], outPts[curSeg + 1], frac);

                Vec2 fwd = (midPts[curSeg + 1] - midPts[curSeg]).Normalized();
                if (fwd.LengthSq < 1e-6f) fwd = curve.TangentXZ(curSeg / (float)samples);
                // Extrapolate smoothly past seam ends (s < 0 or s > totalMid) so slanted bars close cleanly across seams
                if (s < 0f) mid += fwd * s;
                else if (s > totalMid) mid += fwd * (s - totalMid);

                Vec2 across = (pOut - pIn).Normalized();
                if (across.LengthSq < 1e-6f) across = fwd.Right() * sideSign;
                // 45-deg slant (0.72 longitudinal skew per 1.0 lateral width) with EXACT Euclidean thickness = stripeW!
                Vec2 barDir = (across + fwd * 0.72f).Normalized();
                Vec2 barPerp = barDir.Left();
                float wLocal = wAt[curSeg] + (wAt[curSeg + 1] - wAt[curSeg]) * frac;
                float halfLen = Math.Max(0.8f, wLocal * 1.15f + stripeW);
                float halfW = stripeW * 0.5f;

                barQuad.Clear();
                barQuad.Add(mid - barDir * halfLen - barPerp * halfW);
                barQuad.Add(mid + barDir * halfLen - barPerp * halfW);
                barQuad.Add(mid + barDir * halfLen + barPerp * halfW);
                barQuad.Add(mid - barDir * halfLen + barPerp * halfW);
                if (PlanarTopology.SignedArea(barQuad) < 0f)
                    barQuad.Reverse();

                float sWinMin = s - (wLocal * 1.25f + stripeW);
                float sWinMax = s + (wLocal * 1.25f + stripeW);
                Bounds2D barBounds = Bounds2D.FromPoints(barQuad);

                for (int ti = 0; ti < quadTris.Count; ti++)
                {
                    var tri = quadTris[ti];
                    if (tri.S1 < sWinMin) continue;
                    if (tri.S0 > sWinMax) break;
                    float tMinX = Math.Min(tri.A.X, Math.Min(tri.B.X, tri.C.X));
                    float tMaxX = Math.Max(tri.A.X, Math.Max(tri.B.X, tri.C.X));
                    float tMinZ = Math.Min(tri.A.Z, Math.Min(tri.B.Z, tri.C.Z));
                    float tMaxZ = Math.Max(tri.A.Z, Math.Max(tri.B.Z, tri.C.Z));
                    if (tMaxX < barBounds.MinX || tMinX > barBounds.MaxX || tMaxZ < barBounds.MinZ || tMinZ > barBounds.MaxZ)
                        continue;

                    piece.Clear();
                    piece.AddRange(barQuad);
                    ClipConvexEdge(piece, scratch, tri.A, tri.B);
                    if (piece.Count < 3) continue;
                    ClipConvexEdge(piece, scratch, tri.B, tri.C);
                    if (piece.Count < 3) continue;
                    ClipConvexEdge(piece, scratch, tri.C, tri.A);
                    if (piece.Count < 3 || PlanarTopology.SignedArea(piece) < 1e-5f) continue;

                    int baseIdx = -1;
                    int prevIdx = -1;
                    for (int k = 0; k < piece.Count; k++)
                    {
                        Vec2 pt = piece[k];
                        Vec3 v3 = surface != null
                            ? surface.ProjectXZ(pt, tri.HintY, style.Layer)
                            : Lift(new Vec3(pt.X, tri.HintY, pt.Z), style.Layer);
                        int vi = mesh.AddVertex(v3, Vec3.Up);
                        if (baseIdx < 0) baseIdx = vi;
                        else if (prevIdx >= 0 && prevIdx != baseIdx)
                            mesh.AddTriangleFacing(baseIdx, prevIdx, vi, Vec3.Up);
                        prevIdx = vi;
                    }
                }
            }
        }

        private static void AddBandTri(Vec2 a, Vec2 b, Vec2 c, float s0, float s1, float hintY, List<(Vec2 A, Vec2 B, Vec2 C, float S0, float S1, float HintY)> list)
        {
            float area2 = Vec2.Cross(b - a, c - a);
            if (Math.Abs(area2) < 1e-5f) return;
            if (area2 < 0f)
                list.Add((a, c, b, s0, s1, hintY));
            else
                list.Add((a, b, c, s0, s1, hintY));
        }

        private static void ClipConvexEdge(List<Vec2> poly, List<Vec2> scratch, Vec2 a, Vec2 b)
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

        private static void EmitTaperedContinuousRibbon(
            CubicBezier curve,
            float startOff,
            float endOff,
            float startW,
            float endW,
            int layer,
            SurfaceField surface,
            MeshData mesh)
        {
            if (Math.Abs(startOff - endOff) < 1e-4f && Math.Abs(startW - endW) < 1e-4f)
            {
                EmitContinuousRibbon(curve, startOff, startW, layer, surface, mesh);
                return;
            }
            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < 0.05f) return;

            int steps = Math.Max(4, (int)Math.Ceiling(total / 0.75f));
            float maxW = Math.Max(startW, endW);
            int cols = maxW > 0.75f ? Math.Max(2, Math.Min(10, (int)Math.Ceiling(maxW / 0.65f))) : 1;
            if (cols > 1 && (cols & 1) != 0) cols++;

            int[] prevRow = null;
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                float t = arc.TAtS(u * total);
                Vec3 center = curve.Evaluate(t);
                Vec2 right = curve.TangentXZ(t).Right();
                float off = startOff + (endOff - startOff) * u;
                float half = (startW + (endW - startW) * u) * 0.5f;

                int[] curRow = new int[cols + 1];
                for (int c = 0; c <= cols; c++)
                {
                    float frac = -1f + 2f * (c / (float)cols);
                    float lat = off + half * frac;
                    Vec3 p = new Vec3(center.X + right.X * lat, center.Y, center.Z + right.Z * lat);
                    Vec3 v = surface != null ? surface.ProjectPoint(p, layer) : Lift(p, layer);
                    curRow[c] = mesh.AddVertex(v, Vec3.Up);
                }
                if (prevRow != null)
                {
                    for (int c = 0; c < cols; c++)
                        mesh.AddQuadFacing(prevRow[c], prevRow[c + 1], curRow[c + 1], curRow[c], Vec3.Up);
                }
                prevRow = curRow;
            }
        }

        private static void EmitTaperedDashedRibbon(
            CubicBezier curve,
            float startOff,
            float endOff,
            float width,
            float dashLen,
            float gapLen,
            float phase,
            int layer,
            SurfaceField surface,
            MeshData mesh)
        {
            if (Math.Abs(startOff - endOff) < 1e-4f)
            {
                EmitDashedRibbon(curve, startOff, width, dashLen, gapLen, phase, layer, surface, mesh);
                return;
            }
            dashLen = Math.Max(0.15f, dashLen);
            gapLen = Math.Max(0.10f, gapLen);
            float period = dashLen + gapLen;
            var arc = new BezierArcTable(curve, 64);
            float total = arc.TotalLength;
            if (total < 0.05f) return;

            float s = ((phase % period) + period) % period;
            if (s > dashLen) s -= period;
            for (; s < total; s += period)
            {
                float s0 = Math.Max(0f, s);
                float s1 = Math.Min(total, s + dashLen);
                if (s1 - s0 < 0.05f) continue;

                float u0 = s0 / total, u1 = s1 / total;
                float t0 = arc.TAtS(s0), t1 = arc.TAtS(s1);
                Vec3 c0 = curve.Evaluate(t0), c1 = curve.Evaluate(t1);
                Vec2 r0 = curve.TangentXZ(t0).Right(), r1 = curve.TangentXZ(t1).Right();
                float off0 = startOff + (endOff - startOff) * u0;
                float off1 = startOff + (endOff - startOff) * u1;
                float hw = width * 0.5f;

                Vec2 a = c0.XZ + r0 * (off0 - hw);
                Vec2 b = c0.XZ + r0 * (off0 + hw);
                Vec2 d = c1.XZ + r1 * (off1 + hw);
                Vec2 e = c1.XZ + r1 * (off1 - hw);
                EmitProjectedQuad(a, b, d, e, (c0.Y + c1.Y) * 0.5f, layer, surface, mesh);
            }
        }

        private static void EmitProjectedQuad(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, float hintY, int layer, SurfaceField surface, MeshData mesh)
        {
            Vec3 v0 = surface != null ? surface.ProjectXZ(p0, hintY, layer) : Lift(new Vec3(p0, hintY), layer);
            Vec3 v1 = surface != null ? surface.ProjectXZ(p1, hintY, layer) : Lift(new Vec3(p1, hintY), layer);
            Vec3 v2 = surface != null ? surface.ProjectXZ(p2, hintY, layer) : Lift(new Vec3(p2, hintY), layer);
            Vec3 v3 = surface != null ? surface.ProjectXZ(p3, hintY, layer) : Lift(new Vec3(p3, hintY), layer);
            int i0 = mesh.AddVertex(v0, Vec3.Up);
            int i1 = mesh.AddVertex(v1, Vec3.Up);
            int i2 = mesh.AddVertex(v2, Vec3.Up);
            int i3 = mesh.AddVertex(v3, Vec3.Up);
            mesh.AddQuadFacing(i0, i1, i2, i3, Vec3.Up);
        }

        public readonly struct StylePreviewSpec
        {
            public readonly float CenterStartOff;
            public readonly float CenterEndOff;
            public readonly float CenterStrokeWidth;
            public readonly bool HasSideRails;
            public readonly float Rail1StartOff;
            public readonly float Rail1EndOff;
            public readonly bool HasSecondRail;
            public readonly float Rail2StartOff;
            public readonly float Rail2EndOff;
            public readonly float RailStrokeWidth;

            public StylePreviewSpec(
                float centerStartOff, float centerEndOff, float centerStrokeWidth,
                bool hasSideRails, float rail1StartOff, float rail1EndOff,
                bool hasSecondRail, float rail2StartOff, float rail2EndOff,
                float railStrokeWidth)
            {
                CenterStartOff = centerStartOff;
                CenterEndOff = centerEndOff;
                CenterStrokeWidth = centerStrokeWidth;
                HasSideRails = hasSideRails;
                Rail1StartOff = rail1StartOff;
                Rail1EndOff = rail1EndOff;
                HasSecondRail = hasSecondRail;
                Rail2StartOff = rail2StartOff;
                Rail2EndOff = rail2EndOff;
                RailStrokeWidth = railStrokeWidth;
            }
        }

        /// <summary>
        /// Computes exact 3D overlay preview offsets and stroke widths matching EmitRule for any LineStyle,
        /// honoring CrosswalkLength (start width), EndLaneWidth (tapered end width), LateralOffset, DoubleGap, Width, and FlipSide.
        /// </summary>
        public static StylePreviewSpec ComputePreviewSpec(LineStyle style, float autoLaneWidth = 0f, float u0 = 0f, float u1 = 1f)
        {
            if (style == null)
                return new StylePreviewSpec(0f, 0f, 0.16f, false, 0f, 0f, false, 0f, 0f, 0.14f);

            float lat = style.LateralOffset;
            LineStyleKind k = style.Kind;

            bool isFullLane = k == LineStyleKind.ShutoBlockLane ||
                              k == LineStyleKind.ShutoChevronLane ||
                              k == LineStyleKind.ColoredLaneBand ||
                              k == LineStyleKind.SpeedReductionTeeth ||
                              k == LineStyleKind.RumbleStripBars;
            if (isFullLane)
            {
                bool useAuto = style.EndLaneWidth <= 0.05f && Math.Abs(style.CrosswalkLength - 3.2f) < 0.05f && autoLaneWidth > 1.8f;
                float minW = k == LineStyleKind.ShutoBlockLane ? 1.6f : 1.4f;
                float rawStart = useAuto ? autoLaneWidth : Math.Max(minW, style.CrosswalkLength);
                float rawEnd = ResolveEndWidth(style, rawStart, minW, 6.0f);
                float w0 = rawStart + (rawEnd - rawStart) * u0;
                float w1 = rawStart + (rawEnd - rawStart) * u1;
                return new StylePreviewSpec(
                    lat, lat, 0.14f,
                    true, lat - w0 * 0.5f, lat - w1 * 0.5f,
                    true, lat + w0 * 0.5f, lat + w1 * 0.5f,
                    0.14f);
            }

            if (k == LineStyleKind.ShutoShoulderHatch)
            {
                float rawStart = Math.Max(0.35f, Math.Min(4.5f, style.CrosswalkLength));
                float rawEnd = ResolveEndWidth(style, rawStart, 0.35f, 4.5f);
                float side = style.FlipSide ? -1f : 1f;
                float w0 = rawStart + (rawEnd - rawStart) * u0;
                float w1 = rawStart + (rawEnd - rawStart) * u1;
                return new StylePreviewSpec(
                    lat, lat, Math.Max(0.10f, Math.Min(0.35f, style.Width)),
                    true, lat + side * w0, lat + side * w1,
                    false, 0f, 0f,
                    0.14f);
            }

            if (k == LineStyleKind.Crosswalk || k == LineStyleKind.BikeCrossing)
            {
                float hw = Math.Max(0.5f, style.CrosswalkLength * 0.5f);
                return new StylePreviewSpec(
                    lat, lat, 0.12f,
                    true, lat - hw, lat - hw,
                    true, lat + hw, lat + hw,
                    0.12f);
            }

            if (k == LineStyleKind.DoubleSolid || k == LineStyleKind.DoubleDashed ||
                k == LineStyleKind.SolidDashed || k == LineStyleKind.DashedSolid)
            {
                float sw = Math.Max(0.08f, Math.Min(0.60f, style.Width));
                float half = (sw + Math.Max(0.06f, style.DoubleGap)) * 0.5f;
                return new StylePreviewSpec(
                    lat, lat, 0.08f,
                    true, lat - half, lat - half,
                    true, lat + half, lat + half,
                    Math.Max(0.09f, sw));
            }

            float lineW = Math.Max(0.10f, Math.Min(0.65f, style.Width));
            return new StylePreviewSpec(lat, lat, lineW, false, 0f, 0f, false, 0f, 0f, 0.12f);
        }

        public static List<Vec3> SampleOffsetCurve(CubicBezier curve, float lateralOffset, float maxStep, float tol)
        {
            return SampleTaperedOffsetCurve(curve, lateralOffset, lateralOffset, maxStep, tol);
        }

        public static List<Vec3> SampleTaperedOffsetCurve(CubicBezier curve, float startOffset, float endOffset, float maxStep, float tol)
        {
            var pts = curve.SampleAdaptive(maxStep, tol);
            if ((Math.Abs(startOffset) < 1e-4f && Math.Abs(endOffset) < 1e-4f) || pts.Count < 2)
                return pts;

            float totalLen = 0f;
            var cum = new float[pts.Count];
            for (int i = 1; i < pts.Count; i++)
            {
                totalLen += Vec2.Distance(pts[i - 1].XZ, pts[i].XZ);
                cum[i] = totalLen;
            }
            float invTotal = totalLen > 1e-4f ? 1f / totalLen : 0f;

            var offset = new List<Vec3>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                Vec2 tan;
                if (i == 0) tan = (pts[1].XZ - pts[0].XZ).Normalized();
                else if (i == pts.Count - 1) tan = (pts[i].XZ - pts[i - 1].XZ).Normalized();
                else
                {
                    Vec2 d0 = (pts[i].XZ - pts[i - 1].XZ).Normalized();
                    Vec2 d1 = (pts[i + 1].XZ - pts[i].XZ).Normalized();
                    tan = (d0 + d1).Normalized();
                }
                float frac = totalLen > 1e-4f ? cum[i] * invTotal : i / (float)(pts.Count - 1);
                float off = startOffset + (endOffset - startOffset) * frac;
                Vec2 r = tan.Right() * off;
                offset.Add(new Vec3(pts[i].X + r.X, pts[i].Y, pts[i].Z + r.Z));
            }
            return offset;
        }

        public static void EmitRibbonFromPoints(IList<Vec3> pts, float width, int layer, SurfaceField surface, MeshData mesh)
        {
            if (pts == null || pts.Count < 2 || width <= 1e-4f)
                return;
            float half = width * 0.5f;
            // Subdivide wide lane bands (>= 0.75m) into an EVEN number of columns so there is always a vertex
            // running dead-center along the lane crown, hugging convex ridges & warped Y-fork ramps with zero tearing!
            int cols = width > 0.75f ? Math.Max(2, Math.Min(10, (int)Math.Ceiling(width / 0.65f))) : 1;
            if (cols > 1 && (cols & 1) != 0) cols++;
            int[] prevRow = null;

            for (int i = 0; i < pts.Count; i++)
            {
                Vec2 tan;
                float miter = 1f;
                if (i == 0)
                {
                    tan = (pts[1].XZ - pts[0].XZ).Normalized();
                }
                else if (i == pts.Count - 1)
                {
                    tan = (pts[i].XZ - pts[i - 1].XZ).Normalized();
                }
                else
                {
                    Vec2 d0 = (pts[i].XZ - pts[i - 1].XZ).Normalized();
                    Vec2 d1 = (pts[i + 1].XZ - pts[i].XZ).Normalized();
                    Vec2 avg = d0 + d1;
                    tan = avg.LengthSq > 1e-6f ? avg.Normalized() : d1;
                    float cosHalf = Math.Max(0.45f, Vec2.Dot(tan, d1));
                    miter = 1f / cosHalf;
                }

                Vec2 right = tan.Right() * (half * miter);
                int[] curRow = new int[cols + 1];
                for (int c = 0; c <= cols; c++)
                {
                    float frac = -1f + 2f * (c / (float)cols);
                    Vec3 p = new Vec3(pts[i].X + right.X * frac, pts[i].Y, pts[i].Z + right.Z * frac);
                    Vec3 v = surface != null ? surface.ProjectPoint(p, layer) : Lift(p, layer);
                    curRow[c] = mesh.AddVertex(v, Vec3.Up);
                }
                if (prevRow != null)
                {
                    for (int c = 0; c < cols; c++)
                        mesh.AddQuadFacing(prevRow[c], prevRow[c + 1], curRow[c + 1], curRow[c], Vec3.Up);
                }
                prevRow = curRow;
            }
        }

        private static Vec3 Lift(Vec3 p, int layer) =>
            new Vec3(p.X, p.Y + SurfaceField.BasePaintLift + Math.Max(0, layer) * SurfaceField.LayerStepLift, p.Z);
    }
}
