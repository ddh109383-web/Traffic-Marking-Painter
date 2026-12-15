using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Generates an initial intelligent marking skeleton directly from a junction or roundabout's
    /// extracted BoundaryAnchors, Arms, and real CS2 SubLane paths:
    /// - Vanilla Roundabout / Multi-Node Roundabout: ring lane dividers (dashed), entry yield shark-teeth,
    ///   zebra crosswalks on arms, gore fillers between diverging mouths, and curved roundabout lane arrows.
    /// - Standard Intersection: through/left guide lines along SubLanes, stop/yield bars, zebra crosswalks,
    ///   and directional lane arrows.
    /// Every generated element is an ordinary editable curve/rule/filler/symbol!
    /// </summary>
    public static class AutoSkeleton
    {
        public static void Generate(JunctionWorkspace ws, bool clearExisting = true)
        {
            if (ws == null) return;

            if (clearExisting)
            {
                ws.Curves.RemoveAll(c => !c.IsBoundary);
                ws.Fillers.Clear();
                ws.Symbols.Clear();
                ws.Anchors.RemoveAll(a => a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint);
            }

            int seq = 1;
            string NextId(string prefix) => ws.AllocateId($"{prefix}_auto", ref seq);

            bool isRoundabout = ws.IsVanillaRoundabout || ws.IsMultiNodeCluster || HasRoundaboutLanes(ws);

            // 1. Crosswalks & Yield/Stop lines at every road arm seam
            foreach (ArmInfo arm in ws.Arms)
            {
                var armEdges = FindArmAnchors(ws, arm.ArmIndex, AnchorKind.RoadEdge);
                var armDividers = FindArmAnchors(ws, arm.ArmIndex, AnchorKind.LaneDivider);

                // Crosswalk across the arm if wide enough
                if (armEdges.Count >= 2)
                {
                    JunctionAnchor leftEdge = armEdges[0];
                    JunctionAnchor rightEdge = armEdges[armEdges.Count - 1];
                    float width = Vec3.DistanceXZ(leftEdge.Position, rightEdge.Position);
                    if (width >= 4.5f)
                    {
                        var cw = new MarkingCurve
                        {
                            Id = NextId("cw"),
                            StartAnchorId = leftEdge.Id,
                            EndAnchorId = rightEdge.Id,
                            IsStraight = true
                        };
                        cw.Rules.Add(new CurveRule
                        {
                            Id = NextId("r"),
                            FromT = 0.04f,
                            ToT = 0.96f,
                            Style = new LineStyle
                            {
                                Kind = LineStyleKind.Crosswalk,
                                Color = MarkingColor.White,
                                Width = 0.45f,
                                GapLength = 0.55f,
                                CrosswalkLength = 2.8f,
                                Layer = 1
                            }
                        });
                        ws.Curves.Add(cw);
                    }
                }

                // Yield shark-teeth (for roundabouts) or Stop bar (for regular junctions) across incoming lanes
                if (arm.IncomingLaneSlots.Count > 0)
                {
                    var incomingDivs = CollectIncomingSpanAnchors(ws, arm);
                    if (incomingDivs.Start != null && incomingDivs.End != null &&
                        Vec3.DistanceXZ(incomingDivs.Start.Position, incomingDivs.End.Position) >= 2.0f)
                    {
                        // Offset slightly inward from the crosswalk seam via two free anchors
                        Vec3 off = new Vec3(arm.InwardDir.X * 1.9f, 0f, arm.InwardDir.Z * 1.9f);
                        var a0 = new JunctionAnchor
                        {
                            Id = NextId("pt"),
                            Kind = AnchorKind.FreePoint,
                            ArmIndex = -1,
                            Position = incomingDivs.Start.Position + off,
                            InwardDir = arm.InwardDir
                        };
                        var a1 = new JunctionAnchor
                        {
                            Id = NextId("pt"),
                            Kind = AnchorKind.FreePoint,
                            ArmIndex = -1,
                            Position = incomingDivs.End.Position + off,
                            InwardDir = arm.InwardDir
                        };
                        ws.Anchors.Add(a0);
                        ws.Anchors.Add(a1);

                        var bar = new MarkingCurve
                        {
                            Id = NextId("bar"),
                            StartAnchorId = a0.Id,
                            EndAnchorId = a1.Id,
                            IsStraight = true
                        };
                        bar.Rules.Add(new CurveRule
                        {
                            Id = NextId("r"),
                            FromT = 0f,
                            ToT = 1f,
                            Style = isRoundabout
                                ? new LineStyle
                                {
                                    Kind = LineStyleKind.SharkTeeth,
                                    Color = MarkingColor.White,
                                    SharkBase = 0.45f,
                                    SharkHeight = 0.60f,
                                    SharkGap = 0.25f,
                                    Layer = 1
                                }
                                : new LineStyle
                                {
                                    Kind = LineStyleKind.StopLine,
                                    Color = MarkingColor.White,
                                    Width = 0.32f,
                                    Layer = 1
                                }
                        });
                        ws.Curves.Add(bar);
                    }
                }
            }

            // 2. Roundabout circulatory ring dividers OR Junction guide lines from real SubLane hints
            if (isRoundabout && ws.RoundaboutInnerRadius > 1.0f)
            {
                EmitVanillaRoundaboutRings(ws, NextId);
            }
            else
            {
                EmitSubLaneGuideCurves(ws, isRoundabout, NextId);
            }

            // 3. Rebuild curve geometries & find intersections
            ws.RebuildCurveGeometries();

            // 4. Add directional arrows along real lane paths (or on arm entries)
            EmitLaneArrows(ws, isRoundabout, NextId);

            // 5. Auto-detect small triangular gore islands (1.5 m^2 to 45 m^2) formed near boundary edges and fill with crisp hatching
            var hits = PlanarTopology.FindAllIntersections(ws.Curves);
            var faces = PlanarTopology.ExtractEnclosedFaces(ws.Curves, hits);
            int goreCount = 0;
            foreach (EnclosedFace f in faces)
            {
                if (goreCount >= 6) break;
                if (f.Area < 2.0f || f.Area > 55.0f) continue;
                // Prefer triangular/wedge shapes (3 to 4 boundary arcs) that touch at least one kerb boundary
                bool touchesBoundary = false;
                for (int i = 0; i < f.Arcs.Count; i++)
                {
                    MarkingCurve c = ws.FindCurve(f.Arcs[i].CurveId);
                    if (c != null && c.IsBoundary) { touchesBoundary = true; break; }
                }
                if (!touchesBoundary || f.Arcs.Count > 4) continue;
                // Avoid filling a face that is crossed right through its center by a real car lane
                if (IsOccupiedByCarLane(ws, f.Centroid)) continue;

                var filler = new AreaFiller
                {
                    Id = NextId("fill"),
                    Kind = FillerKind.Hatch,
                    Color = MarkingColor.White,
                    BorderColor = MarkingColor.White,
                    DrawBorder = true,
                    BorderWidth = 0.16f,
                    StripeWidth = 0.35f,
                    StripeSpacing = 0.90f,
                    AngleDeg = 45f,
                    Layer = 0,
                    SeedPoint = f.Centroid
                };
                filler.BoundaryArcs.AddRange(f.Arcs);
                filler.FallbackPolygon.AddRange(f.Polygon);
                ws.Fillers.Add(filler);
                goreCount++;
            }
        }

        private static void EmitVanillaRoundaboutRings(JunctionWorkspace ws, Func<string, string> nextId)
        {
            // Group extracted deterministic concentric ring anchors (rb_r{ringIdx}_{angIdx})
            var ringsByIdx = new SortedDictionary<int, List<JunctionAnchor>>();
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Id == null || !a.Id.StartsWith("rb_r", StringComparison.Ordinal)) continue;
                int us = a.Id.IndexOf('_', 4);
                if (us <= 4) continue;
                if (!int.TryParse(a.Id.Substring(4, us - 4), out int ri)) continue;
                if (!ringsByIdx.TryGetValue(ri, out var list))
                    ringsByIdx[ri] = list = new List<JunctionAnchor>();
                list.Add(a);
            }

            if (ringsByIdx.Count >= 2)
            {
                Vec2 c = ws.Center.XZ;
                var ringList = new List<(int Idx, float MeanR, List<JunctionAnchor> Anchors)>();
                foreach (var kv in ringsByIdx)
                {
                    if (kv.Value.Count < 4) continue;
                    kv.Value.Sort((a, b) =>
                        Math.Atan2(a.Position.Z - c.Z, a.Position.X - c.X)
                            .CompareTo(Math.Atan2(b.Position.Z - c.Z, b.Position.X - c.X)));
                    float sumR = 0f;
                    for (int ai = 0; ai < kv.Value.Count; ai++)
                        sumR += Vec2.Distance(kv.Value[ai].Position.XZ, c);
                    ringList.Add((kv.Key, sumR / kv.Value.Count, kv.Value));
                }

                if (ringList.Count >= 2)
                {
                    // Emit inner curb solid ring (ring 0) + dashed circulatory lane dividers for interior rings
                    int lastIdx = ringList.Count - 1;
                    for (int r = 0; r < ringList.Count; r++)
                    {
                        bool isInnerCurb = r == 0;
                        bool isOutermost = r == lastIdx && ringList.Count >= 3;
                        // Skip outermost bike-edge/outer-curb circle when 3+ rings exist (so we don't draw a full circle blocking arm mouths!)
                        if (isOutermost) continue;

                        var anchors = ringList[r].Anchors;
                        for (int i = 0; i < anchors.Count; i++)
                        {
                            JunctionAnchor a0 = anchors[i];
                            JunctionAnchor a1 = anchors[(i + 1) % anchors.Count];
                            var curve = new MarkingCurve
                            {
                                Id = nextId(isInnerCurb ? "curb" : "ringc"),
                                StartAnchorId = a0.Id,
                                EndAnchorId = a1.Id,
                                IsBoundary = false
                            };
                            curve.Rules.Add(new CurveRule
                            {
                                Id = nextId("r"),
                                FromT = 0f,
                                ToT = 1f,
                                Style = isInnerCurb
                                    ? new LineStyle
                                    {
                                        Kind = LineStyleKind.Solid,
                                        Color = MarkingColor.White,
                                        Width = 0.16f,
                                        Layer = 1
                                    }
                                    : new LineStyle
                                    {
                                        Kind = LineStyleKind.Dashed,
                                        Color = MarkingColor.White,
                                        Width = 0.15f,
                                        DashLength = 2.0f,
                                        GapLength = 2.0f,
                                        Layer = 1
                                    }
                            });
                            ws.Curves.Add(curve);
                        }
                    }

                    // Emit crisp curved white-hatched triangular entry gore islands at every 2-way arm mouth!
                    float outerRingR = ringList[ringList.Count - 1].MeanR;
                    EmitRoundaboutEntryGores(ws, outerRingR, nextId);
                    return;
                }
            }

            // Fallback for synthetic workspaces without extracted rb_r* anchors: 4-quarter circular dashed divider
            float ringR = ws.RoundaboutInnerRadius + 3.4f;
            float outerR = Math.Max(ringR + 3.2f, ws.Radius * 0.72f);
            if (ringR >= outerR - 0.8f) return;

            const float k = 0.55228475f; // Classic cubic Bezier quarter-circle constant
            var pts = new JunctionAnchor[4];
            Vec2[] dirs = { new Vec2(1, 0), new Vec2(0, 1), new Vec2(-1, 0), new Vec2(0, -1) };
            Vec2[] tans = { new Vec2(0, 1), new Vec2(-1, 0), new Vec2(0, -1), new Vec2(1, 0) };

            for (int i = 0; i < 4; i++)
            {
                pts[i] = new JunctionAnchor
                {
                    Id = nextId("ring"),
                    Kind = AnchorKind.FreePoint,
                    ArmIndex = -1,
                    Position = new Vec3(ws.Center.X + dirs[i].X * ringR, ws.Center.Y, ws.Center.Z + dirs[i].Z * ringR),
                    InwardDir = tans[i]
                };
                ws.Anchors.Add(pts[i]);
            }

            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4;
                Vec3 a = pts[i].Position;
                Vec3 d = pts[next].Position;
                Vec3 b = new Vec3(a.X + tans[i].X * (ringR * k), a.Y, a.Z + tans[i].Z * (ringR * k));
                Vec3 cc = new Vec3(d.X - tans[next].X * (ringR * k), d.Y, d.Z - tans[next].Z * (ringR * k));

                var curve = new MarkingCurve
                {
                    Id = nextId("ringc"),
                    StartAnchorId = pts[i].Id,
                    EndAnchorId = pts[next].Id,
                    IsBoundary = false,
                    Geometry = new CubicBezier(a, b, cc, d),
                    StartHandleScale = 1f,
                    EndHandleScale = 1f
                };
                CubicBezier autoConn = CubicBezier.Connect(a, tans[i], d, -tans[next]);
                curve.StartHandleOffset = (b - autoConn.B).XZ;
                curve.EndHandleOffset = (cc - autoConn.C).XZ;

                curve.Rules.Add(new CurveRule
                {
                    Id = nextId("r"),
                    FromT = 0f,
                    ToT = 1f,
                    Style = new LineStyle
                    {
                        Kind = LineStyleKind.Dashed,
                        Color = MarkingColor.White,
                        Width = 0.15f,
                        DashLength = 2.0f,
                        GapLength = 2.0f,
                        Layer = 1
                    }
                });
                ws.Curves.Add(curve);
            }
        }

        private static void EmitRoundaboutEntryGores(JunctionWorkspace ws, float outerRingR, Func<string, string> nextId)
        {
            Vec2 c = ws.Center.XZ;
            for (int i = 0; i < ws.Arms.Count; i++)
            {
                ArmInfo arm = ws.Arms[i];
                if (arm.IncomingLaneSlots.Count == 0 || arm.OutgoingLaneSlots.Count == 0) continue;

                // Find arm centerline divider anchor
                JunctionAnchor centerA = null;
                float bestDist = float.MaxValue;
                for (int k = 0; k < ws.Anchors.Count; k++)
                {
                    JunctionAnchor a = ws.Anchors[k];
                    if (a.ArmIndex != arm.ArmIndex || a.Kind != AnchorKind.LaneDivider) continue;
                    float d = Vec2.Distance(a.Position.XZ, arm.SeamCenter.XZ);
                    if (a.IsIncoming && a.IsOutgoing) d -= 2.0f;
                    if (d < bestDist) { bestDist = d; centerA = a; }
                }
                if (centerA == null) continue;

                // Find left & right flanking anchors on the outer circulatory ring (rb_g* or rb_s* within ±25° of armAngle)
                Vec2 dArm = centerA.Position.XZ - c;
                if (dArm.Length < outerRingR + 1.2f) continue;
                double armAng = Math.Atan2(dArm.Z, dArm.X);

                JunctionAnchor leftA = ws.FindAnchor($"rb_g{arm.ArmIndex}_L");
                JunctionAnchor rightA = ws.FindAnchor($"rb_g{arm.ArmIndex}_R");
                if (leftA == null || rightA == null)
                {
                    float bestNeg = float.MaxValue, bestPos = float.MaxValue;
                    for (int k = 0; k < ws.Anchors.Count; k++)
                    {
                        JunctionAnchor a = ws.Anchors[k];
                        if (a.ArmIndex >= 0 || a.Id == null || (!a.Id.StartsWith("rb_s", StringComparison.Ordinal) && !a.Id.StartsWith("rb_g", StringComparison.Ordinal)))
                            continue;
                        float r = Vec2.Distance(a.Position.XZ, c);
                        if (Math.Abs(r - outerRingR) > 1.8f) continue;
                        double da = Math.Atan2(a.Position.Z - c.Z, a.Position.X - c.X) - armAng;
                        while (da <= -Math.PI) da += Math.PI * 2.0;
                        while (da > Math.PI) da -= Math.PI * 2.0;
                        if (da < -0.05 && da > -0.45 && (float)Math.Abs(da) < bestNeg)
                        {
                            bestNeg = (float)Math.Abs(da);
                            if (leftA == null) leftA = a;
                        }
                        else if (da > 0.05 && da < 0.45 && (float)Math.Abs(da) < bestPos)
                        {
                            bestPos = (float)Math.Abs(da);
                            if (rightA == null) rightA = a;
                        }
                    }
                }
                if (leftA == null || rightA == null || leftA == rightA) continue;

                // Build the 3 enclosing curved edges of the entry gore triangle
                var cLeft = new MarkingCurve { Id = nextId("goreL"), StartAnchorId = centerA.Id, EndAnchorId = leftA.Id };
                var cRight = new MarkingCurve { Id = nextId("goreR"), StartAnchorId = centerA.Id, EndAnchorId = rightA.Id };
                var cBase = new MarkingCurve { Id = nextId("goreB"), StartAnchorId = leftA.Id, EndAnchorId = rightA.Id };
                var solidWhite = new LineStyle { Kind = LineStyleKind.Solid, Color = MarkingColor.White, Width = 0.16f, Layer = 1 };
                cLeft.Rules.Add(new CurveRule { Id = nextId("r"), Style = solidWhite.Clone() });
                cRight.Rules.Add(new CurveRule { Id = nextId("r"), Style = solidWhite.Clone() });
                cBase.Rules.Add(new CurveRule { Id = nextId("r"), Style = solidWhite.Clone() });
                ws.Curves.Add(cLeft);
                ws.Curves.Add(cRight);
                ws.Curves.Add(cBase);

                // Sample curved gore polygon immediately and add crisp white hatched filler
                CubicBezier bL = ws.ConnectAnchors(centerA.Position, centerA.InwardDir, leftA.Position, leftA.InwardDir);
                CubicBezier bR = ws.ConnectAnchors(centerA.Position, centerA.InwardDir, rightA.Position, rightA.InwardDir);
                CubicBezier bB = ws.ConnectAnchors(leftA.Position, leftA.InwardDir, rightA.Position, rightA.InwardDir);
                var poly = new List<Vec2>(28);
                for (int s = 0; s < 8; s++) poly.Add(bL.EvaluateXZ(s / 8f));
                for (int s = 0; s < 8; s++) poly.Add(bB.EvaluateXZ(s / 8f));
                for (int s = 0; s < 8; s++) poly.Add(bR.EvaluateXZ(1f - s / 8f));
                poly = FillerMeshGenerator.CleanCCW(poly);
                float area = PlanarTopology.SignedArea(poly);
                if (poly.Count >= 3 && area >= 1.2f && area <= 60.0f)
                {
                    Vec2 centroid = Vec2.Zero;
                    for (int p = 0; p < poly.Count; p++) centroid += poly[p];
                    centroid *= 1f / poly.Count;

                    // Orient hatch stripes perpendicular to the arm inward direction (crisp European/Chinese roundabout look!)
                    float armDeg = (float)(Math.Atan2(arm.InwardDir.X, arm.InwardDir.Z) * 180.0 / Math.PI);
                    float stripeDeg = ((armDeg + 90f) % 360f + 360f) % 360f;
                    var filler = new AreaFiller
                    {
                        Id = nextId("gorefill"),
                        Kind = FillerKind.Hatch,
                        Color = MarkingColor.White,
                        BorderColor = MarkingColor.White,
                        DrawBorder = true,
                        BorderWidth = 0.16f,
                        StripeWidth = 0.30f,
                        StripeSpacing = 0.80f,
                        AngleDeg = stripeDeg,
                        Layer = 0,
                        SeedPoint = centroid
                    };
                    filler.BoundaryArcs.Add(new BoundaryArcRef { CurveId = cLeft.Id, T0 = 0f, T1 = 1f });
                    filler.BoundaryArcs.Add(new BoundaryArcRef { CurveId = cBase.Id, T0 = 0f, T1 = 1f });
                    filler.BoundaryArcs.Add(new BoundaryArcRef { CurveId = cRight.Id, T0 = 1f, T1 = 0f });
                    filler.FallbackPolygon.AddRange(poly);
                    ws.Fillers.Add(filler);
                }
            }
        }

        private static void EmitSubLaneGuideCurves(JunctionWorkspace ws, bool isRoundabout, Func<string, string> nextId)
        {
            // Connect matching boundary lane dividers that run parallel to real SubLane paths (e.g. turning guide lines)
            var addedPairs = new HashSet<string>();
            for (int i = 0; i < ws.LanePaths.Count; i++)
            {
                LanePathHint lp = ws.LanePaths[i];
                if (lp.IsBikeLane) continue;
                float len = lp.Curve.EstimateLengthXZ(16);
                if (len < 4.0f) continue;

                // Left boundary of this turning lane (offset by -width/2)
                float halfW = Math.Max(1.2f, lp.Width * 0.5f);
                Vec2 startLeft = lp.Curve.A.XZ + lp.Curve.TangentXZ(0.02f).Left() * halfW;
                Vec2 endLeft = lp.Curve.D.XZ + lp.Curve.TangentXZ(0.98f).Left() * halfW;

                JunctionAnchor a0 = FindNearestBoundaryAnchor(ws, startLeft, 1.4f);
                JunctionAnchor a1 = FindNearestBoundaryAnchor(ws, endLeft, 1.4f);
                if (a0 == null || a1 == null || a0.Id == a1.Id || a0.ArmIndex == a1.ArmIndex)
                    continue;

                string pairKey = string.CompareOrdinal(a0.Id, a1.Id) < 0 ? a0.Id + "|" + a1.Id : a1.Id + "|" + a0.Id;
                if (!addedPairs.Add(pairKey)) continue;

                // Only auto-add curved turning guides or roundabout ring connections (avoid cluttering every straight-through crossing)
                float dot = Vec2.Dot(a0.InwardDir, -a1.InwardDir);
                bool isTurn = dot < 0.75f;
                if (!isTurn && !isRoundabout && !lp.IsRoundaboutRing)
                    continue;

                var curve = new MarkingCurve
                {
                    Id = nextId("guide"),
                    StartAnchorId = a0.Id,
                    EndAnchorId = a1.Id
                };
                curve.Rules.Add(new CurveRule
                {
                    Id = nextId("r"),
                    FromT = 0f,
                    ToT = 1f,
                    Style = new LineStyle
                    {
                        Kind = LineStyleKind.Dashed,
                        Color = MarkingColor.White,
                        Width = 0.15f,
                        DashLength = 2.0f,
                        GapLength = 2.0f,
                        Layer = 1
                    }
                });
                ws.Curves.Add(curve);
            }
        }

        private static void EmitLaneArrows(JunctionWorkspace ws, bool isRoundabout, Func<string, string> nextId)
        {
            if (isRoundabout && ws.RoundaboutInnerRadius > 1.0f)
            {
                // Place 4 curved circulatory arrows around the ring
                float r = ws.RoundaboutInnerRadius + 1.8f;
                for (int i = 0; i < 4; i++)
                {
                    double a = i * Math.PI * 0.5 + Math.PI * 0.25;
                    Vec2 pos = new Vec2(ws.Center.X + (float)Math.Cos(a) * r, ws.Center.Z + (float)Math.Sin(a) * r);
                    Vec2 tan = new Vec2(-(float)Math.Sin(a), (float)Math.Cos(a));
                    ws.Symbols.Add(new MarkingSymbol
                    {
                        Id = nextId("sym"),
                        Kind = SymbolKind.ArrowRoundaboutStraight,
                        Color = MarkingColor.White,
                        Position = new Vec3(pos, ws.Center.Y),
                        YawRad = (float)Math.Atan2(tan.X, tan.Z),
                        Width = 1.4f,
                        Length = 3.2f,
                        Layer = 1
                    });
                }
                return;
            }

            // Place arrows on incoming arm lane centers
            var used = new HashSet<string>();
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind != AnchorKind.LaneCenter || !a.IsIncoming) continue;
                if (!used.Add(a.Id)) continue;
                Vec2 p = a.Position.XZ - a.InwardDir * 3.5f;
                ws.Symbols.Add(new MarkingSymbol
                {
                    Id = nextId("sym"),
                    Kind = SymbolKind.ArrowStraight,
                    Color = MarkingColor.White,
                    Position = new Vec3(p, a.Position.Y),
                    YawRad = (float)Math.Atan2(a.InwardDir.X, a.InwardDir.Z),
                    Width = 1.4f,
                    Length = 3.2f,
                    Layer = 1
                });
            }
        }

        private static bool HasRoundaboutLanes(JunctionWorkspace ws)
        {
            for (int i = 0; i < ws.LanePaths.Count; i++)
                if (ws.LanePaths[i].IsRoundaboutRing) return true;
            return false;
        }

        private static bool IsOccupiedByCarLane(JunctionWorkspace ws, Vec2 pt)
        {
            for (int i = 0; i < ws.LanePaths.Count; i++)
            {
                LanePathHint lp = ws.LanePaths[i];
                float t = lp.Curve.ClosestT(pt, 20);
                if (Vec2.Distance(lp.Curve.EvaluateXZ(t), pt) < lp.Width * 0.42f)
                    return true;
            }
            return false;
        }

        private static List<JunctionAnchor> FindArmAnchors(JunctionWorkspace ws, int armIndex, AnchorKind kind)
        {
            var list = new List<JunctionAnchor>();
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                if (ws.Anchors[i].ArmIndex == armIndex && ws.Anchors[i].Kind == kind)
                    list.Add(ws.Anchors[i]);
            }
            list.Sort((a, b) => a.LaneSlot.CompareTo(b.LaneSlot));
            return list;
        }

        private static (JunctionAnchor Start, JunctionAnchor End) CollectIncomingSpanAnchors(JunctionWorkspace ws, ArmInfo arm)
        {
            JunctionAnchor first = null, last = null;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.ArmIndex != arm.ArmIndex || !a.IsIncoming) continue;
                if (a.Kind != AnchorKind.LaneDivider && a.Kind != AnchorKind.RoadEdge) continue;
                if (first == null || a.LaneSlot < first.LaneSlot) first = a;
                if (last == null || a.LaneSlot > last.LaneSlot) last = a;
            }
            return (first, last);
        }

        private static JunctionAnchor FindNearestBoundaryAnchor(JunctionWorkspace ws, Vec2 pt, float maxDist)
        {
            JunctionAnchor best = null;
            float bestD = maxDist;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind != AnchorKind.LaneDivider && a.Kind != AnchorKind.RoadEdge) continue;
                float d = Vec2.Distance(a.Position.XZ, pt);
                if (d < bestD)
                {
                    bestD = d;
                    best = a;
                }
            }
            return best;
        }
    }
}
