using System;
using System.Collections.Generic;
using JunctionMarkings.Geo;

namespace JunctionMarkings.Tests
{
    internal static class Program
    {
        private static int s_Passed;
        private static int s_Failed;

        private static void Check(bool cond, string name)
        {
            if (cond)
            {
                s_Passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            else
            {
                s_Failed++;
                Console.WriteLine("  [FAIL] " + name);
            }
        }

        private static int Main()
        {
            Console.WriteLine("=== JunctionMarkings Pure Geo & Topology Test Suite ===");
            TestBezierAndIntersections();
            TestImage1CurvedTriangularGore();
            TestImage2TurboRoundaboutAndStyles();
            TestSlopedSurfaceFieldAndNormals();
            TestTrueTypeTextAndArrows();
            TestAutoSkeletonJunctionAndRoundabout();
            TestExternalSaveCodecAndMatching();
            TestReferenceCurveSnapAndUIsland();
            TestBezierPenToolBellyPullAndSplit();
            TestShutoExpresswayAndRoadSegmentSuite();
            TestJunctionListOrdering();
            TestDoubleLineSubAnchorsAndAlignment();
            TestSaveGuardProtectionAndUnmatchedPreservation();
            TestLiveStylePreviewSpecAndTaper();
            TestHybridJunctionEdgeSerializationAndKey();
            TestApplyStyleToMultiRuleAndEmptyRuleId();
            TestUniqueIdAllocationAndDuplicateSaveHealing();
            TestStyleTemplateStore();
            TestVanillaRoundaboutRingAnchorsAndRouting();
            TestDiagonalExitArrows();
            TestMeshBudgetAndDashPhase();
            TestChevronArrowWidth();
            TestRaisedCurbIsSolid();
            TestDeletedCurvesLeaveNoPoints();
            TestSeamCut();
            TestYieldBars();
            TestEndCutsKeepOthers();
            TestRoadChange();
            TestMergedFiller();

            Console.WriteLine($"=== Summary: {s_Passed} passed, {s_Failed} failed ===");
            return s_Failed == 0 ? 0 : 1;
        }

        private static void TestMergedFiller()
        {
            // Three 10 m squares in a row, split by two lines, plus one far away
            var ws = new JunctionWorkspace { Center = Vec3.Zero };
            int n = 0;
            MarkingCurve Line(float x0, float z0, float x1, float z1)
            {
                var c = new MarkingCurve { Id = "l" + n++, IsBoundary = true, Geometry = CubicBezier.Straight(new Vec3(x0, 0f, z0), new Vec3(x1, 0f, z1)) };
                ws.Curves.Add(c);
                return c;
            }
            Line(0f, 0f, 30f, 0f); Line(0f, 10f, 30f, 10f); Line(0f, 0f, 0f, 10f); Line(30f, 0f, 30f, 10f);
            MarkingCurve split = Line(10f, 0f, 10f, 10f);
            Line(20f, 0f, 20f, 10f);
            Line(50f, 0f, 60f, 0f); Line(60f, 0f, 60f, 10f); Line(60f, 10f, 50f, 10f); Line(50f, 10f, 50f, 0f);
            List<EnclosedFace> faces = PlanarTopology.ExtractEnclosedFaces(ws.Curves);
            EnclosedFace At(float x) => PlanarTopology.PickFaceAt(faces, new Vec2(x, 5f));
            Check(faces.Count == 4, $"Split strip gives 4 regions (got {faces.Count})");

            var filler = new AreaFiller { Id = "f", SeedPoint = new Vec2(5f, 5f) };
            EnclosedFace two = PlanarTopology.PickFillerFace(filler, faces, At(15f));
            Check(two != null && Math.Abs(two.Area - 200f) < 0.5f && !two.Arcs.Exists(a => a.CurveId == split.Id), "Two neighbours merge into one outline without the line between them");
            Check(PlanarTopology.PickFillerFace(filler, faces, At(25f)) == null && PlanarTopology.PickFillerFace(filler, faces, At(55f)) == null, "Regions that do not share an edge are not merged");

            filler.ExtraSeeds.Add(new Vec2(15f, 5f));
            EnclosedFace three = PlanarTopology.PickFillerFace(filler, faces, At(25f));
            Check(three != null && Math.Abs(three.Area - 300f) < 0.5f, "A third region can join a merged filler");
            filler.BoundaryArcs.AddRange(two.Arcs);
            filler.FallbackPolygon.AddRange(two.Polygon);
            Check(PlanarTopology.CoversFace(filler, At(5f)) && PlanarTopology.CoversFace(filler, At(15f)) && !PlanarTopology.CoversFace(filler, At(25f)), "A merged filler owns both of its regions");

            ws.Fillers.Add(filler);
            SavedJunctionDto dto = JunctionStoreCodec.Export(ws);
            var loaded = new JunctionWorkspace { Center = Vec3.Zero };
            loaded.Curves.AddRange(ws.Curves);
            JunctionStoreCodec.ApplyToWorkspace(dto, loaded);
            float Area(JunctionWorkspace w, List<EnclosedFace> live) => Math.Abs(PlanarTopology.SignedArea(PlanarTopology.ResolveFillerPolygon(w.Fillers[0], w, live)));
            Check(loaded.Fillers[0].ExtraSeeds.Count == 1 && Math.Abs(Area(loaded, faces) - 200f) < 0.5f, "A merged filler survives save and load");
            Check(Math.Abs(Area(ws, null) - 200f) < 0.5f, "A merged filler can be rebuilt from its stored outline");

            ws.Curves.Remove(split);
            Check(Math.Abs(Area(ws, PlanarTopology.ExtractEnclosedFaces(ws.Curves)) - 200f) < 0.5f, "Deleting the line in between keeps the merged area");

            // A ring of four regions around a fifth would need an outline with a hole
            var ring = new JunctionWorkspace();
            void Add(float x0, float z0, float x1, float z1) => ring.Curves.Add(new MarkingCurve { Id = "r" + ring.Curves.Count, IsBoundary = true, Geometry = CubicBezier.Straight(new Vec3(x0, 0f, z0), new Vec3(x1, 0f, z1)) });
            Add(0f, 0f, 30f, 0f); Add(30f, 0f, 30f, 30f); Add(30f, 30f, 0f, 30f); Add(0f, 30f, 0f, 0f);
            Add(10f, 10f, 20f, 10f); Add(20f, 10f, 20f, 20f); Add(20f, 20f, 10f, 20f); Add(10f, 20f, 10f, 10f);
            Add(0f, 0f, 10f, 10f); Add(30f, 0f, 20f, 10f); Add(30f, 30f, 20f, 20f); Add(0f, 30f, 10f, 20f);
            List<EnclosedFace> rf = PlanarTopology.ExtractEnclosedFaces(ring.Curves);
            var around = rf.FindAll(f => f.Area > 150f);
            Check(around.Count == 4 && PlanarTopology.MergeFaces(around) == null && Math.Abs(PlanarTopology.MergeFaces(rf).Area - 900f) < 1f, "A ring with a hole is refused; with the middle it merges");
        }

        private static void TestRoadChange()
        {
            (JunctionWorkspace Ws, SurfaceField Surface) Road(float startY, float endY, float shiftX = 0f, int lanes = 3, bool swapped = false)
            {
                var ws = new JunctionWorkspace { Center = new Vec3(shiftX, (startY + endY) * 0.5f, 20f) };
                for (int i = 0; i < lanes; i++)
                {
                    int slot = swapped ? lanes - 1 - i : i;
                    var p = new Vec3(shiftX - 5f + slot * 5f, startY, 0f);
                    ws.Anchors.Add(new JunctionAnchor { Id = "a0_d_" + i, Kind = AnchorKind.LaneDivider, Position = p, DefaultPosition = p, InwardDir = new Vec2(0f, 1f) });
                }
                ws.Curves.Add(new MarkingCurve { Id = "b_1", IsBoundary = true, Geometry = CubicBezier.Straight(new Vec3(shiftX - 6f, startY, 0f), new Vec3(shiftX - 6f, endY, 40f)) });
                var s = new SurfaceField(ws.Center.Y);
                s.AddBezierStrip(CubicBezier.Straight(new Vec3(shiftX - 8f, startY, 0f), new Vec3(shiftX - 8f, endY, 40f)), CubicBezier.Straight(new Vec3(shiftX + 8f, startY, 0f), new Vec3(shiftX + 8f, endY, 40f)));
                s.BuildIndex();
                return (ws, s);
            }

            var old = Road(0f, 0f);
            var same = Road(0f, 0f);
            var raised = Road(12f, 16f);
            Check(RoadChange.IsSameRoad(old.Ws, old.Surface, same.Ws, same.Surface), "Reading an untouched road again reports no change");
            Check(!RoadChange.IsSameRoad(old.Ws, old.Surface, raised.Ws, raised.Surface) && RoadChange.IsSameLayout(old.Ws, raised.Ws), "A raised road is a change with the same layout");
            Check(RoadChange.IsSameLayout(old.Ws, Road(0f, 0f, 30f).Ws), "A junction moved sideways as a whole keeps its layout");
            Check(!RoadChange.IsSameLayout(old.Ws, Road(0f, 0f, 0f, 4).Ws) && !RoadChange.IsSameLayout(old.Ws, Road(0f, 0f, 0f, 3, true).Ws), "Added lanes or swapped anchor numbers are a different layout");

            old.Ws.Anchors.Add(new JunctionAnchor { Id = "free_1", Kind = AnchorKind.FreePoint, Position = new Vec3(1f, 0f, 20f) });
            old.Ws.Curves.Add(new MarkingCurve { Id = "c_1", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 40f)) });
            old.Ws.Symbols.Add(new MarkingSymbol { Id = "s_1", Position = new Vec3(2f, 0f, 10f) });
            SavedJunctionDto dto = JunctionStoreCodec.Export(old.Ws);
            RoadChange.CarryHeights(dto, old.Surface, raised.Surface, raised.Ws.Center.Y - old.Ws.Center.Y);
            JunctionStoreCodec.ApplyToWorkspace(dto, raised.Ws);
            CubicBezier g = raised.Ws.FindCurve("c_1").Geometry;
            Check(Math.Abs(g.A.Y - 12f) < 0.01f && Math.Abs(g.Evaluate(0.5f).Y - 14f) < 0.01f && Math.Abs(g.D.Y - 16f) < 0.01f, "Fixed curves follow a road raised by more than 8 m");
            Check(Math.Abs(raised.Ws.FindAnchor("free_1").Position.Y - 14f) < 0.01f && Math.Abs(raised.Ws.Symbols[0].Position.Y - 13f) < 0.01f, "Free points and symbols follow the raised road");
            Check(raised.Ws.FindAnchor("a0_d_1").Position.Y == 12f, "Road anchors take the height of the new road");
        }

        private static void TestBezierAndIntersections()
        {
            // Two perpendicular arcs crossing cleanly at center
            var c1 = CubicBezier.Connect(new Vec3(-10, 0, 0), new Vec2(1, 0.2f), new Vec3(10, 0, 0), new Vec2(-1, 0.2f));
            var c2 = CubicBezier.Connect(new Vec3(0, 0, -10), new Vec2(0.2f, 1), new Vec3(0, 0, 10), new Vec2(0.2f, -1));
            var hits = PlanarTopology.IntersectBeziers(c1, c2);
            Check(hits.Count == 1, $"Bezier crossing count == 1 (got {hits.Count})");
            if (hits.Count == 1)
            {
                Vec2 pa = c1.EvaluateXZ(hits[0].TA);
                Vec2 pb = c2.EvaluateXZ(hits[0].TB);
                Check(Vec2.Distance(pa, pb) < 0.005f, $"Intersection precision < 5mm (got {Vec2.Distance(pa, pb) * 1000f:0.0}mm)");
            }

            // Straight line intersecting an arc twice
            var arc = new CubicBezier(new Vec3(-10, 0, 0), new Vec3(-10, 0, 12), new Vec3(10, 0, 12), new Vec3(10, 0, 0));
            var chord = CubicBezier.Straight(new Vec3(-12, 0, 4), new Vec3(12, 0, 4));
            var twoHits = PlanarTopology.IntersectBeziers(arc, chord);
            Check(twoHits.Count == 2, $"Line-arc double crossing == 2 (got {twoHits.Count})");
        }

        private static void TestImage1CurvedTriangularGore()
        {
            // Simulate Image 1: three curved Bezier sides meeting to enclose a flared gore island
            var ws = new JunctionWorkspace { Key = "test_gore", Center = new Vec3(0, 10, 0), Radius = 30f };
            var leftSide = new CubicBezier(new Vec3(0, 10, 22), new Vec3(-3.5f, 10, 10), new Vec3(-7.5f, 10, -2), new Vec3(-11, 10, -14));
            var rightSide = new CubicBezier(new Vec3(0, 10, 22), new Vec3(1.5f, 10, 10), new Vec3(4.5f, 10, -2), new Vec3(9, 10, -14));
            var bottomArc = new CubicBezier(new Vec3(-11, 10, -14), new Vec3(-4, 10, -12), new Vec3(3, 10, -12), new Vec3(9, 10, -14));

            ws.Curves.Add(new MarkingCurve { Id = "left", IsBoundary = true, Geometry = leftSide });
            ws.Curves.Add(new MarkingCurve { Id = "right", IsBoundary = true, Geometry = rightSide });
            ws.Curves.Add(new MarkingCurve { Id = "bottom", IsBoundary = true, Geometry = bottomArc });

            var hits = PlanarTopology.FindAllIntersections(ws.Curves);
            var faces = PlanarTopology.ExtractEnclosedFaces(ws.Curves, hits);
            Check(faces.Count == 1, $"Image 1 curved triangular gore detected as 1 enclosed face (got {faces.Count})");
            if (faces.Count == 0) return;

            EnclosedFace gore = faces[0];
            Check(gore.Arcs.Count == 3 && gore.Area > 150f && gore.Area < 420f,
                $"Curved gore has 3 curved arcs and realistic area ({gore.Area:0.0} m^2)");

            // Hover inside the gore and click to fill with dense white diagonal hatching + solid border
            EnclosedFace picked = PlanarTopology.PickFaceAt(faces, gore.Centroid);
            Check(picked == gore, "PickFaceAt(centroid) selects exact curved gore face");

            var filler = new AreaFiller
            {
                Id = "gore_hatch",
                Kind = FillerKind.Hatch,
                Color = MarkingColor.White,
                BorderColor = MarkingColor.White,
                DrawBorder = true,
                BorderWidth = 0.20f,
                StripeWidth = 0.40f,
                StripeSpacing = 0.95f,
                AngleDeg = 55f,
                SeedPoint = gore.Centroid
            };
            filler.BoundaryArcs.AddRange(gore.Arcs);
            ws.Fillers.Add(filler);

            var surface = new SurfaceField(10f);
            surface.AddQuad(new Vec3(-20, 10, -20), new Vec3(20, 10, -20), new Vec3(20, 10, 30), new Vec3(-20, 10, 30));
            var built = JunctionMesher.Build(ws, surface);
            Check(built.Meshes.ByColor.ContainsKey(MarkingColor.White), "Gore hatch emitted white paint mesh");
            MeshData white = built.Meshes.ByColor[MarkingColor.White];
            Check(white.TriangleCount > 100, $"Dense curved gore hatching emitted plenty of triangles ({white.TriangleCount})");

            // Verify every hatched vertex stays strictly within gore bounding box (zero leakage!)
            int outsideCount = 0;
            for (int i = 0; i < white.Positions.Count; i++)
            {
                Vec2 p = white.Positions[i].XZ;
                if (!gore.Bounds.Contains(p, 0.25f)) outsideCount++;
            }
            Check(outsideCount == 0, $"Zero vertices leaked outside curved gore boundary (outside={outsideCount})");
        }

        private static void TestImage2TurboRoundaboutAndStyles()
        {
            // Simulate Image 2: roundabout ring with intersection-trimmed Solid/Dashed rules, SharkTeeth, Crosswalk, Red BikeCrossing & 3D Curb
            var ws = new JunctionWorkspace { Key = "test_rb", Center = Vec3.Zero, Radius = 25f, IsVanillaRoundabout = true, RoundaboutInnerRadius = 8f };
            var a0 = new JunctionAnchor { Id = "a0", Kind = AnchorKind.LaneDivider, Position = new Vec3(-12, 0, 0), InwardDir = new Vec2(0, 1) };
            var a1 = new JunctionAnchor { Id = "a1", Kind = AnchorKind.LaneDivider, Position = new Vec3(12, 0, 0), InwardDir = new Vec2(0, 1) };
            var a2 = new JunctionAnchor { Id = "a2", Kind = AnchorKind.LaneDivider, Position = new Vec3(0, 0, -14), InwardDir = new Vec2(0, 1) };
            var a3 = new JunctionAnchor { Id = "a3", Kind = AnchorKind.LaneDivider, Position = new Vec3(0, 0, 14), InwardDir = new Vec2(0, -1) };
            ws.Anchors.AddRange(new[] { a0, a1, a2, a3 });

            var ringArc = new MarkingCurve { Id = "ring", StartAnchorId = "a0", EndAnchorId = "a1" };
            var crossLine = new MarkingCurve { Id = "entry", StartAnchorId = "a2", EndAnchorId = "a3", IsStraight = true };

            // Intersection-bound split rules on ringArc: [0 .. crossLine] = SolidDashed, [crossLine .. 1] = Dashed
            ringArc.Rules.Add(new CurveRule
            {
                Id = "r1", FromT = 0f, ToCurveId = "entry", ToHitIndex = 0, ToT = 0.5f,
                Style = new LineStyle { Kind = LineStyleKind.SolidDashed, Color = MarkingColor.White, Width = 0.15f }
            });
            ringArc.Rules.Add(new CurveRule
            {
                Id = "r2", FromCurveId = "entry", FromHitIndex = 0, FromT = 0.5f, ToT = 1f,
                Style = new LineStyle { Kind = LineStyleKind.Dashed, Color = MarkingColor.White, Width = 0.15f, DashLength = 2f, GapLength = 2f }
            });

            // Shark teeth + Crosswalk + BikeCrossing + RaisedCurb3D along test chords
            crossLine.Rules.Add(new CurveRule { Id = "r3", FromT = 0.05f, ToT = 0.30f, Style = new LineStyle { Kind = LineStyleKind.SharkTeeth, Color = MarkingColor.White } });
            crossLine.Rules.Add(new CurveRule { Id = "r4", FromT = 0.35f, ToT = 0.55f, Style = new LineStyle { Kind = LineStyleKind.Crosswalk, Color = MarkingColor.White } });
            crossLine.Rules.Add(new CurveRule { Id = "r5", FromT = 0.60f, ToT = 0.80f, Style = new LineStyle { Kind = LineStyleKind.BikeCrossing, Color = MarkingColor.White, SecondaryColor = MarkingColor.Red } });
            crossLine.Rules.Add(new CurveRule { Id = "r6", FromT = 0.82f, ToT = 0.98f, Style = new LineStyle { Kind = LineStyleKind.RaisedCurb3D, Color = MarkingColor.Concrete } });

            ws.Curves.Add(ringArc);
            ws.Curves.Add(crossLine);

            var built = JunctionMesher.Build(ws, null);
            Check(built.Intersections.Count == 1, $"Roundabout arc & entry line intersected once (got {built.Intersections.Count})");
            Check(built.Meshes.ByColor.ContainsKey(MarkingColor.White), "White paint bucket generated");
            Check(built.Meshes.ByColor.ContainsKey(MarkingColor.Red), "Red bike-crossing base generated");
            Check(built.Meshes.ByColor.ContainsKey(MarkingColor.Concrete), "3D raised concrete curb generated");
            Check(built.Meshes.TotalTriangles > 60, $"Rich roundabout styles emitted {built.Meshes.TotalTriangles} triangles");
        }

        private static void TestSlopedSurfaceFieldAndNormals()
        {
            // 10% slope rising along +Z: y = 5 + 0.1 * z
            var surface = new SurfaceField(5f);
            surface.AddQuad(new Vec3(-20, 3f, -20), new Vec3(20, 3f, -20), new Vec3(20, 7f, 20), new Vec3(-20, 7f, 20));
            surface.BuildIndex();

            float yAt10 = surface.SampleY(0f, 10f, 5f);
            Check(Math.Abs(yAt10 - 6.0f) < 0.01f, $"SurfaceField 10% slope Y at z=10 is 6.0 (got {yAt10:0.000})");

            var ws = new JunctionWorkspace { Key = "slope", Center = new Vec3(0, 5, 0) };
            ws.Anchors.Add(new JunctionAnchor { Id = "s0", Kind = AnchorKind.FreePoint, Position = new Vec3(0, 3, -10), InwardDir = new Vec2(0, 1) });
            ws.Anchors.Add(new JunctionAnchor { Id = "s1", Kind = AnchorKind.FreePoint, Position = new Vec3(0, 7, 10), InwardDir = new Vec2(0, -1) });
            var c = new MarkingCurve { Id = "sc", StartAnchorId = "s0", EndAnchorId = "s1", IsStraight = true };
            c.Rules.Add(new CurveRule { Id = "sr", Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.2f, Layer = 1 } });
            ws.Curves.Add(c);

            var built = JunctionMesher.Build(ws, surface);
            MeshData white = built.Meshes.ByColor[MarkingColor.White];
            // Fitted surface normal on y = 5 + 0.1*z should tilt backward (-Z component around -0.0995)
            Vec3 midNormal = white.Normals[white.VertexCount / 2];
            Check(midNormal.Y > 0.98f && midNormal.Z < -0.08f, $"Fitted normal follows 10% road slope (got {midNormal})");
        }

        private static void TestTrueTypeTextAndArrows()
        {
            var ws = new JunctionWorkspace { Key = "syms", Center = Vec3.Zero };
            ws.Symbols.Add(new MarkingSymbol { Id = "t1", Kind = SymbolKind.Text, Text = "BUS", Color = MarkingColor.White, Position = new Vec3(0, 0, 0), Width = 1.8f, Length = 2.4f });
            ws.Symbols.Add(new MarkingSymbol { Id = "t2", Kind = SymbolKind.Text, Text = "停", Color = MarkingColor.White, Position = new Vec3(4, 0, 0), Width = 1.2f, Length = 2.5f });
            ws.Symbols.Add(new MarkingSymbol { Id = "a1", Kind = SymbolKind.ArrowRoundaboutLeft, Color = MarkingColor.White, Position = new Vec3(-4, 0, 0), Width = 1.6f, Length = 3.5f });
            ws.Symbols.Add(new MarkingSymbol { Id = "y1", Kind = SymbolKind.YieldTriangle, Color = MarkingColor.White, Position = new Vec3(0, 0, 5), Width = 1.2f, Length = 2.6f });

            var built = JunctionMesher.Build(ws, null);
            MeshData white = built.Meshes.ByColor[MarkingColor.White];
            Check(white.TriangleCount > 50, $"TrueType 'BUS' + '停' + RoundaboutArrow + YieldTriangle generated {white.TriangleCount} triangles");
        }

        private static void TestAutoSkeletonJunctionAndRoundabout()
        {
            var rb = new JunctionWorkspace
            {
                Key = "auto_rb",
                Center = Vec3.Zero,
                Radius = 22f,
                IsVanillaRoundabout = true,
                RoundaboutInnerRadius = 9f
            };
            // 4 arms around the roundabout
            Vec2[] dirs = { new Vec2(0, -1), new Vec2(-1, 0), new Vec2(0, 1), new Vec2(1, 0) };
            for (int arm = 0; arm < 4; arm++)
            {
                Vec2 inward = dirs[arm];
                Vec2 pos = -inward * 18f;
                Vec2 right = inward.Right();
                rb.Arms.Add(new ArmInfo { ArmIndex = arm, SeamCenter = new Vec3(pos, 0), InwardDir = inward, TotalWidth = 12f, IncomingLaneSlots = { 0, 1 } });
                rb.Anchors.Add(new JunctionAnchor { Id = $"a{arm}_1_0", Kind = AnchorKind.RoadEdge, ArmIndex = arm, LaneSlot = 0, Position = new Vec3(pos - right * 6f, 0), InwardDir = inward, IsOutgoing = true });
                rb.Anchors.Add(new JunctionAnchor { Id = $"a{arm}_0_1", Kind = AnchorKind.LaneDivider, ArmIndex = arm, LaneSlot = 1, Position = new Vec3(pos, 0), InwardDir = inward, IsIncoming = true, IsOutgoing = true });
                rb.Anchors.Add(new JunctionAnchor { Id = $"a{arm}_1_2", Kind = AnchorKind.RoadEdge, ArmIndex = arm, LaneSlot = 2, Position = new Vec3(pos + right * 6f, 0), InwardDir = inward, IsIncoming = true });
            }

            AutoSkeleton.Generate(rb, clearExisting: true);
            var built = JunctionMesher.Build(rb, null);
            Check(rb.Curves.Count >= 12, $"Roundabout AutoSkeleton generated ring + crosswalks + shark-teeth ({rb.Curves.Count} curves)");
            Check(rb.Symbols.Count == 4, $"Roundabout AutoSkeleton generated 4 circulatory arrows (got {rb.Symbols.Count})");
            Check(built.Meshes.TotalTriangles > 80, $"AutoSkeleton meshed cleanly ({built.Meshes.TotalTriangles} tris)");
        }

        private static void TestExternalSaveCodecAndMatching()
        {
            var ws = new JunctionWorkspace { Key = "N_100_200_4", Center = new Vec3(25f, 12f, 50f), Radius = 18f };
            ws.Arms.Add(new ArmInfo { ArmIndex = 0, InwardDir = new Vec2(1, 0) });
            ws.Arms.Add(new ArmInfo { ArmIndex = 1, InwardDir = new Vec2(0, 1) });
            ws.Anchors.Add(new JunctionAnchor { Id = "a0_0_0", Kind = AnchorKind.LaneDivider, ArmIndex = 0, Position = new Vec3(15, 12, 50), DefaultPosition = new Vec3(15, 12, 50), InwardDir = new Vec2(1, 0) });
            ws.Anchors.Add(new JunctionAnchor { Id = "a1_0_0", Kind = AnchorKind.LaneDivider, ArmIndex = 1, Position = new Vec3(25, 12, 40), DefaultPosition = new Vec3(25, 12, 40), InwardDir = new Vec2(0, 1) });
            ws.Anchors[0].Position = new Vec3(15.6f, 12f, 49.4f);
            ws.AnchorOffsets["a0_0_0"] = new Vec2(0.6f, -0.6f);
            var c = new MarkingCurve { Id = "c_1", StartAnchorId = "a0_0_0", EndAnchorId = "a1_0_0" };
            c.Rules.Add(new CurveRule { Id = "r_1", Style = new LineStyle { Kind = LineStyleKind.SharkTeeth, Color = MarkingColor.Yellow } });
            ws.Curves.Add(c);

            SavedJunctionDto dto = JunctionStoreCodec.Export(ws);
            float exactScore = JunctionStoreCodec.MatchScore(dto, new Vec3(25.2f, 12f, 49.9f), new List<float> { 0f, 90f });
            float farScore = JunctionStoreCodec.MatchScore(dto, new Vec3(100f, 12f, 50f), new List<float> { 0f, 90f });
            Check(exactScore > 0.90f && farScore == 0f, $"Geometric junction signature match score works (near={exactScore:0.00}, far={farScore:0.00})");

            var restored = new JunctionWorkspace { Key = ws.Key, Center = ws.Center, Radius = ws.Radius };
            restored.Anchors.Add(new JunctionAnchor { Id = "a0_0_0", Kind = AnchorKind.LaneDivider, ArmIndex = 0, Position = new Vec3(15, 12, 50), DefaultPosition = new Vec3(15, 12, 50), InwardDir = new Vec2(1, 0) });
            restored.Anchors.Add(new JunctionAnchor { Id = "a1_0_0", Kind = AnchorKind.LaneDivider, ArmIndex = 1, Position = new Vec3(25, 12, 40), DefaultPosition = new Vec3(25, 12, 40), InwardDir = new Vec2(0, 1) });
            JunctionStoreCodec.ApplyToWorkspace(dto, restored);
            Check(restored.Curves.Count == 1 && restored.Curves[0].Rules[0].Style.Kind == LineStyleKind.SharkTeeth,
                "SavedJunctionDto round-trip preserves curve & SharkTeeth rule");
            Check(Vec2.Distance(restored.FindAnchor("a0_0_0").Position.XZ, new Vec2(15.6f, 49.4f)) < 0.001f,
                "SavedJunctionDto round-trip preserves manual anchor calibration offset");

            // Longitudinal setback->mouth connection stays straight along road without looping through junction
            CubicBezier sbCurve = restored.ConnectAnchors(new Vec3(0f, 0f, -8f), new Vec2(0f, 1f), new Vec3(0f, 0f, 0f), new Vec2(0f, 1f));
            float sbMidZ = sbCurve.EvaluateXZ(0.5f).Z;
            Check(Math.Abs(sbMidZ - (-4f)) < 0.05f, $"Setback->mouth longitudinal connection runs smoothly along road (midZ={sbMidZ:0.00}m vs -4.00m)");
        }

        private static void TestReferenceCurveSnapAndUIsland()
        {
            // 1. Direct snap to native CS2 SecondaryNetLane Bezier (e.g. skewed white road edge)
            var ws = new JunctionWorkspace { Key = "snap_test", Center = Vec3.Zero, Radius = 25f };
            var nativeEdge = new CubicBezier(
                new Vec3(-6f, 0f, 15f),
                new Vec3(-5.8f, 0f, 4f),
                new Vec3(-1.2f, 0f, -6f),
                new Vec3(0f, 0f, -15f));
            ws.ReferenceCurves.Add(new ReferenceCurve { Curve = nativeEdge, Priority = 0 });

            CubicBezier snapped = ws.ConnectAnchors(new Vec3(-6f, 0f, 15f), new Vec2(0, -1), new Vec3(0f, 0f, -15f), new Vec2(0, 1));
            float midErr = Vec2.Distance(snapped.EvaluateXZ(0.5f), nativeEdge.EvaluateXZ(0.5f));
            Check(midErr < 0.005f, $"ConnectAnchors snaps exactly to native CS2 curve (midErr={midErr * 1000f:0.0}mm)");

            // 2. U-shaped center island 2-segment curb chain (left inner edge -> U-nose -> right inner edge)
            var uWs = new JunctionWorkspace { Key = "u_island", Center = Vec3.Zero, Radius = 20f };
            Vec3 leftEdge = new Vec3(-5f, 0f, 0f);
            Vec3 rightEdge = new Vec3(5f, 0f, 0f);
            Vec3 noseApex = new Vec3(0f, 0f, -7f);
            uWs.ReferenceCurves.Add(new ReferenceCurve { Curve = CubicBezier.Straight(leftEdge, noseApex), Priority = 1 });
            uWs.ReferenceCurves.Add(new ReferenceCurve { Curve = CubicBezier.Straight(noseApex, rightEdge), Priority = 1 });

            CubicBezier uCurve = uWs.ConnectAnchors(leftEdge, new Vec2(0, -1), rightEdge, new Vec2(0, -1));
            float noseErr = Vec2.Distance(uCurve.EvaluateXZ(0.5f), noseApex.XZ);
            Check(noseErr < 0.01f, $"ConnectAnchors hugs U-island curb apex cleanly (noseErr={noseErr * 1000f:0.0}mm)");

            // 3. Regression: 45-deg highway off-ramp + far downstream 50m merge apex MUST NOT create a self-intersecting lasso loop!
            var rampWs = new JunctionWorkspace { Key = "ramp_merge", Center = Vec3.Zero, Radius = 60f };
            Vec3 rampA = new Vec3(-14f, 0f, 10f);
            Vec3 hwyD = new Vec3(0f, 0f, 15f);
            Vec3 farMerge = new Vec3(0f, 0f, -45f);
            rampWs.ReferenceCurves.Add(new ReferenceCurve { Curve = CubicBezier.Straight(rampA, farMerge), Priority = 0 });
            rampWs.ReferenceCurves.Add(new ReferenceCurve { Curve = CubicBezier.Straight(hwyD, farMerge), Priority = 0 });
            CubicBezier rampCurve = rampWs.ConnectAnchors(rampA, new Vec2(0.65f, -0.76f), hwyD, new Vec2(0f, -1f));
            float minZ = rampCurve.EvaluateXZ(0.5f).Z;
            Check(minZ > 0f, $"Acute off-ramp curve stays near gore nose without 50m lasso overshoot (midZ={minZ:0.0}m)");

            // 4. Parallel CarLane offset: lane divider (+1.75m right of a real skewed turning CarLane) hugs the exact tire track!
            var carWs = new JunctionWorkspace { Key = "car_parallel", Center = Vec3.Zero, Radius = 30f };
            // Realistic skewed CS2 CarLane curving from south incoming (0, -16) to east outgoing (18, 2) with asymmetric belly
            var carLane = new CubicBezier(
                new Vec3(0f, 0f, -16f),
                new Vec3(0f, 0f, -2f),
                new Vec3(6f, 0f, 2f),
                new Vec3(18f, 0f, 2f));
            carWs.LanePaths.Add(new LanePathHint { Curve = carLane, Width = 3.5f });

            Vec3 divA = new Vec3(1.75f, 0f, -16f);  // +1.75m right of CarLane start (tan=(0,1), right=(1,0))
            Vec3 divD = new Vec3(18f, 0f, 0.25f);   // +1.75m right of CarLane end (tan=(1,0), right=(0,-1))
            CubicBezier fitted = carWs.ConnectAnchors(divA, new Vec2(0f, 1f), divD, new Vec2(-1f, 0f));
            CubicBezier generic = CubicBezier.Connect(divA, new Vec2(0f, 1f), divD, new Vec2(-1f, 0f));
            Vec2 trueMid = carLane.EvaluateXZ(0.5f) + carLane.TangentXZ(0.5f).Right() * 1.75f;
            float parallelErr = Vec2.Distance(fitted.EvaluateXZ(fitted.ClosestT(trueMid, 32)), trueMid);
            float genericErr = Vec2.Distance(generic.EvaluateXZ(generic.ClosestT(trueMid, 32)), trueMid);
            Check(parallelErr < 0.14f && parallelErr < genericErr * 0.15f,
                $"ConnectAnchors hugs parallel offset of native CarLane tire track (err={parallelErr * 1000f:0.0}mm vs generic={genericErr * 1000f:0.0}mm)");

            // 5. Direct CarLane centerline match (green dot -> green dot) reproduces native CarLane to < 1mm!
            CubicBezier centerFit = carWs.ConnectAnchors(carLane.A, new Vec2(0f, 1f), carLane.D, new Vec2(-1f, 0f));
            float centerErr = Vec2.Distance(centerFit.EvaluateXZ(0.5f), carLane.EvaluateXZ(0.5f));
            Check(centerErr < 0.002f, $"ConnectAnchors reproduces native CarLane centerline exactly (err={centerErr * 1000f:0.0}mm)");

            // 6. Asymmetric highway Y-ramp U-island (short ramp leg + long highway leg, like user Screenshot 1)
            var asymWs = new JunctionWorkspace { Key = "asym_u", Center = Vec3.Zero, Radius = 30f };
            Vec3 rEdge = new Vec3(-12f, 0f, -2f);
            Vec3 hEdge = new Vec3(0f, 0f, 14f);
            Vec3 uNose = new Vec3(-5.5f, 0f, -6.5f);
            asymWs.ReferenceCurves.Add(new ReferenceCurve
            {
                Curve = new CubicBezier(rEdge, new Vec3(-9.5f, 0f, -5.5f), new Vec3(-7.2f, 0f, -6.8f), uNose),
                Priority = 0
            });
            asymWs.ReferenceCurves.Add(new ReferenceCurve
            {
                Curve = new CubicBezier(uNose, new Vec3(-1.2f, 0f, -5.2f), new Vec3(0f, 0f, 3f), hEdge),
                Priority = 0
            });
            CubicBezier asymCurve = asymWs.ConnectAnchors(rEdge, new Vec2(0.60f, -0.80f), hEdge, new Vec2(0f, -1f));
            float uNoseDist = Vec2.Distance(asymCurve.EvaluateXZ(asymCurve.ClosestT(uNose.XZ, 32)), uNose.XZ);
            Check(uNoseDist < 0.65f, $"Asymmetric highway U-island hugs tight nose without void-cutting (noseDist={uNoseDist:0.00}m)");

            // 7. Regression for user Figure 3 & 4: two boundaries of the SAME lane across a 45-deg skewed intersection MUST stay parallel and NEVER cross!
            Vec2 dirSW = new Vec2(0.65f, 0.76f).Normalized();
            Vec2 dirE = new Vec2(-1f, 0f);
            Vec3 whiteA = new Vec3(2.5f, 0f, -2.5f), whiteD = new Vec3(26f, 0f, 18.5f);
            Vec3 yellowA = whiteA - new Vec3(dirSW.Right(), 0f) * 3.5f;
            Vec3 yellowD = whiteD - new Vec3((-dirE).Right(), 0f) * 3.5f;
            CubicBezier vanillaWhite = CubicBezier.Connect(whiteA, dirSW, whiteD, dirE);
            var fig3Ws = new JunctionWorkspace { Key = "fig3_parallel", Center = Vec3.Zero, Radius = 40f };
            fig3Ws.ReferenceCurves.Add(new ReferenceCurve { Curve = vanillaWhite, Priority = 0 });
            CubicBezier parallelYellow = fig3Ws.ConnectAnchors(yellowA, dirSW, yellowD, dirE);
            var crossHits = PlanarTopology.IntersectBeziers(vanillaWhite, parallelYellow);
            float midSep = Vec2.Distance(parallelYellow.EvaluateXZ(0.5f), vanillaWhite.EvaluateXZ(vanillaWhite.ClosestT(parallelYellow.EvaluateXZ(0.5f), 32)));
            Check(crossHits.Count == 0 && Math.Abs(midSep - 3.5f) < 0.25f,
                $"Skewed 45-deg lane boundaries stay strictly parallel without crossing (hits={crossHits.Count}, midSep={midSep:0.00}m vs 3.50m)");
        }

        private static void TestBezierPenToolBellyPullAndSplit()
        {
            var ws = new JunctionWorkspace { Key = "pen_test", Center = Vec3.Zero, Radius = 25f };
            ws.Anchors.Add(new JunctionAnchor { Id = "a0", Kind = AnchorKind.RoadEdge, Position = new Vec3(-10, 0, 0), InwardDir = new Vec2(1, 0) });
            ws.Anchors.Add(new JunctionAnchor { Id = "a1", Kind = AnchorKind.RoadEdge, Position = new Vec3(0, 0, 10), InwardDir = new Vec2(0, -1) });
            var c = new MarkingCurve { Id = "c1", StartAnchorId = "a0", EndAnchorId = "a1" };
            c.Rules.Add(new CurveRule { Id = "r1", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.DoubleSolid, Color = MarkingColor.Yellow } });
            ws.Curves.Add(c);
            ws.RebuildCurveGeometries();

            // 1. Direct belly pull at t=0.4 by (+2.5, -1.5) moves P(0.4) to exact target
            Vec2 before = c.Geometry.EvaluateXZ(0.4f);
            Vec2 delta = new Vec2(2.5f, -1.5f);
            JunctionWorkspace.ComputeBellyPullOffsets(0.4f, delta, c.StartHandleOffset, c.EndHandleOffset, out Vec2 ns, out Vec2 ne);
            c.StartHandleOffset = ns;
            c.EndHandleOffset = ne;
            ws.RebuildCurveGeometries();
            float pullErr = Vec2.Distance(c.Geometry.EvaluateXZ(0.4f), before + delta);
            Check(pullErr < 0.002f, $"Direct curve-belly pull hits exact target (err={pullErr * 1000f:0.0}mm)");

            // 2. De Casteljau SplitCurve at t=0.5 preserves exact shape (0.0mm jump) and rules
            Vec2 sampleQuarter = c.Geometry.EvaluateXZ(0.25f);
            Vec2 sampleMid = c.Geometry.EvaluateXZ(0.50f);
            Vec2 sampleThreeQ = c.Geometry.EvaluateXZ(0.75f);
            int seq = 10;
            bool ok = ws.SplitCurve("c1", 0.5f, p => $"{p}_{seq++}", out string lId, out string rId, out string midId);
            Check(ok && ws.Curves.Count == 2 && ws.FindAnchor(midId) != null, "SplitCurve created 2 curves + shared draggable FreePoint");

            MarkingCurve lc = ws.FindCurve(lId);
            MarkingCurve rc = ws.FindCurve(rId);
            float errL = Vec2.Distance(lc.Geometry.EvaluateXZ(0.5f), sampleQuarter);
            float errM = Vec2.Distance(lc.Geometry.D.XZ, sampleMid);
            float errR = Vec2.Distance(rc.Geometry.EvaluateXZ(0.5f), sampleThreeQ);
            Check(Math.Max(errL, Math.Max(errM, errR)) < 0.005f, $"SplitCurve preserves exact geometry with 0.0mm jump (maxErr={Math.Max(errL, Math.Max(errM, errR)) * 1000f:0.0}mm)");
            Check(lc.Rules.Count == 1 && rc.Rules.Count == 1 && lc.Rules[0].Style.Kind == LineStyleKind.DoubleSolid, "SplitCurve preserves DoubleSolid rule on both halves");
        }

        private static void TestShutoExpresswayAndRoadSegmentSuite()
        {
            var surf = new SurfaceField(10f);
            surf.BuildIndex();
            var viaduct = new CubicBezier(
                new Vec3(0f, 10f, 0f),
                new Vec3(20f, 10f, 2f),
                new Vec3(40f, 10f, 6f),
                new Vec3(60f, 10f, 12f));

            // 1. ShutoBlockLane (dual-edge Wangan sky-blue blocks)
            var set1 = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.ShutoBlockLane, Color = MarkingColor.ShutoSkyBlue, CrosswalkLength = 3.5f }, surf, set1);
            Check(set1.ByColor.ContainsKey(MarkingColor.ShutoSkyBlue) && set1.ByColor[MarkingColor.ShutoSkyBlue].VertexCount >= 40,
                $"ShutoBlockLane generates dual-edge sky-blue block mesh (verts={set1.TotalVertices})");

            // 2. ShutoChevronLane (Terracotta band + white side borders + white '>' chevrons)
            var set2 = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.ShutoChevronLane, Color = MarkingColor.ShutoTerracotta, CrosswalkLength = 3.5f, GapLength = 4.2f }, surf, set2);
            Check(set2.ByColor.ContainsKey(MarkingColor.ShutoTerracotta) && set2.ByColor.ContainsKey(MarkingColor.White) &&
                  set2.ByColor[MarkingColor.White].VertexCount >= 80,
                $"ShutoChevronLane generates terracotta base + white borders & chevrons (totalVerts={set2.TotalVertices})");

            // 3. ColoredLaneBand + White Borders (FlipSide=true), ShutoEdgeBlocks, SpeedReductionTeeth, RumbleStripBars
            var set3 = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.ColoredLaneBand, Color = MarkingColor.ShutoCoral, CrosswalkLength = 3.5f, FlipSide = true }, surf, set3);
            Check(set3.ByColor.ContainsKey(MarkingColor.ShutoCoral) && set3.ByColor.ContainsKey(MarkingColor.White),
                $"ColoredLaneBand with white borders emits both coral base and white edge ribbons (verts={set3.TotalVertices})");

            var set4 = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.ShutoEdgeBlocks, Color = MarkingColor.ShutoEmerald }, surf, set4);
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.SpeedReductionTeeth, Color = MarkingColor.White, CrosswalkLength = 3.5f }, surf, set4);
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.RumbleStripBars, Color = MarkingColor.ShutoAmber, CrosswalkLength = 3.5f }, surf, set4);
            Check(set4.ByColor.ContainsKey(MarkingColor.ShutoEmerald) && set4.ByColor.ContainsKey(MarkingColor.White) && set4.ByColor.ContainsKey(MarkingColor.ShutoAmber),
                $"ShutoEdgeBlocks, SpeedReductionTeeth & RumbleStripBars all emit valid meshes (verts={set4.TotalVertices})");

            // 3b. ShutoShoulderHatch (curved Tokyo Shuto hatched emergency shoulder)
            var setSh = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(viaduct, 0f, 1f, new LineStyle { Kind = LineStyleKind.ShutoShoulderHatch, Color = MarkingColor.White, CrosswalkLength = 1.25f, DashLength = 0.28f, GapLength = 1.25f }, surf, setSh);
            Check(setSh.ByColor.ContainsKey(MarkingColor.White) && setSh.TotalVertices >= 180,
                $"ShutoShoulderHatch emits curved dual rails + diagonal hatch bars (verts={setSh.TotalVertices})");

            // 4. Japanese pavement symbols: DiamondAhead, ChevronArrowSingle, SlowTriangle
            var symSet = new JunctionMeshSet();
            SymbolMeshGenerator.EmitSymbol(new MarkingSymbol { Kind = SymbolKind.DiamondAhead, Color = MarkingColor.White, Position = new Vec3(10, 10, 0), Width = 1.6f, Length = 3.8f }, null, surf, symSet);
            SymbolMeshGenerator.EmitSymbol(new MarkingSymbol { Kind = SymbolKind.ChevronArrowSingle, Color = MarkingColor.White, Position = new Vec3(20, 10, 0), Width = 2.0f, Length = 2.2f }, null, surf, symSet);
            SymbolMeshGenerator.EmitSymbol(new MarkingSymbol { Kind = SymbolKind.SlowTriangle, Color = MarkingColor.White, Position = new Vec3(30, 10, 0), Width = 1.8f, Length = 3.2f }, null, surf, symSet);
            Check(symSet.TotalVertices >= 36, $"Japanese pavement symbols (DiamondAhead, ChevronArrowSingle, SlowTriangle) emit valid geometry (verts={symSet.TotalVertices})");

            // 5. Road segment workspace + FromT/ToT sub-range trim + E_ key & EdgeCentersXYZ save/load round-trip
            var roadWs = new JunctionWorkspace
            {
                Center = new Vec3(30f, 10f, 6f),
                Radius = 35f,
                IsRoadSegment = true
            };
            roadWs.SegmentCenters.Add(new Vec3(15f, 10f, 3f));
            roadWs.SegmentCenters.Add(new Vec3(45f, 10f, 9f));
            roadWs.Key = JunctionStoreCodec.BuildKey(roadWs.Center, 2, false, isRoadSegment: true);
            roadWs.Anchors.Add(new JunctionAnchor { Id = "a0_2_1", Kind = AnchorKind.LaneCenter, ArmIndex = 0, Position = viaduct.A, DefaultPosition = viaduct.A, InwardDir = new Vec2(1, 0) });
            roadWs.Anchors.Add(new JunctionAnchor { Id = "a1_2_1", Kind = AnchorKind.LaneCenter, ArmIndex = 1, Position = viaduct.D, DefaultPosition = viaduct.D, InwardDir = new Vec2(-1, 0) });
            var laneCurve = new MarkingCurve { Id = "c_1", StartAnchorId = "a0_2_1", EndAnchorId = "a1_2_1" };
            laneCurve.Rules.Add(new CurveRule
            {
                Id = "r_1",
                FromT = 0.25f,
                ToT = 0.75f,
                Style = new LineStyle { Kind = LineStyleKind.ColoredLaneBand, Color = MarkingColor.ShutoSkyBlue, CrosswalkLength = 3.2f }
            });
            roadWs.Curves.Add(laneCurve);

            var built = JunctionMesher.Build(roadWs, surf);
            MeshData blueMesh = built.Meshes.ByColor[MarkingColor.ShutoSkyBlue];
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < blueMesh.Positions.Count; i++)
            {
                if (blueMesh.Positions[i].X < minX) minX = blueMesh.Positions[i].X;
                if (blueMesh.Positions[i].X > maxX) maxX = blueMesh.Positions[i].X;
            }
            Check(minX > 12f && maxX < 48f, $"FromT/ToT range trim (25%..75%) accurately clips 60m lane band to [{minX:0.0}..{maxX:0.0}m]");

            SavedJunctionDto dto = JunctionStoreCodec.Export(roadWs);
            Check(dto.IsRoadSegment && dto.Key.StartsWith("E_", StringComparison.Ordinal) && dto.EdgeCentersXYZ.Count == 6,
                $"Road segment export emits E_ key & EdgeCentersXYZ ({dto.Key}, coords={dto.EdgeCentersXYZ.Count})");
            Check(Math.Abs(dto.Curves[0].Rules[0].FromT - 0.25f) < 1e-4f && Math.Abs(dto.Curves[0].Rules[0].ToT - 0.75f) < 1e-4f,
                "Road segment export preserves FromT/ToT rule trim range");

            // 6. Skewed Y-fork convex ridge & overlapping deck height test (prevents asphalt tearing through wide bands!)
            var ridgeSurf = new SurfaceField(10f);
            // Left slope rising to center ridge y=10.25 at x=0, right slope descending back to y=10.00 at x=+3
            ridgeSurf.AddQuad(new Vec3(-3f, 10f, 0f), new Vec3(0f, 10.25f, 0f), new Vec3(0f, 10.25f, 20f), new Vec3(-3f, 10f, 20f));
            ridgeSurf.AddQuad(new Vec3(0f, 10.25f, 0f), new Vec3(3f, 10f, 0f), new Vec3(3f, 10f, 20f), new Vec3(0f, 10.25f, 20f));
            // Also add a lower overlapping deck piece at y=10.05 (must NOT sink paint!) and an elevated overpass at y=20.0 (must ignore!)
            ridgeSurf.AddQuad(new Vec3(-3f, 10.05f, 0f), new Vec3(3f, 10.05f, 0f), new Vec3(3f, 10.05f, 20f), new Vec3(-3f, 10.05f, 20f));
            ridgeSurf.AddQuad(new Vec3(-3f, 20.0f, 0f), new Vec3(3f, 20.0f, 0f), new Vec3(3f, 20.0f, 20f), new Vec3(-3f, 20.0f, 20f));
            ridgeSurf.BuildIndex();
            float sampleRidge = ridgeSurf.SampleY(0f, 10f, 10.02f);
            Check(Math.Abs(sampleRidge - 10.25f) < 0.005f, $"SurfaceField picks highest same-deck overlapping patch (got {sampleRidge:0.000} vs 10.250, ignoring 20m overpass)");

            var ridgeBand = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(CubicBezier.Straight(new Vec3(0, 10, 0), new Vec3(0, 10, 20)), 0f, 1f,
                new LineStyle { Kind = LineStyleKind.ColoredLaneBand, Color = MarkingColor.ShutoCoral, CrosswalkLength = 4.2f }, ridgeSurf, ridgeBand);
            float maxBandY = float.MinValue;
            foreach (var p in ridgeBand.ByColor[MarkingColor.ShutoCoral].Positions)
                if (p.Y > maxBandY) maxBandY = p.Y;
            Check(maxBandY >= 10.255f, $"Wide 4.2m lane band subdivides across width and clears convex ridge peak (maxY={maxBandY:0.000}m)");

            // 7. Shallow 3-degree off-ramp gore crossing + dangling boundary antenna pruning test (fixes left-gore spike!)
            var goreCurves = new List<MarkingCurve>
            {
                // Straight highway edge from z=0 to z=35 at x=0
                new MarkingCurve { Id = "hwy", Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 35)) },
                // Shallow off-ramp curving from (0.2, 4) across x=0 at ~3.5 deg out to (-8, 35)
                new MarkingCurve { Id = "ramp", Geometry = new CubicBezier(new Vec3(0.3f, 0, 2f), new Vec3(-0.3f, 0, 12f), new Vec3(-2.5f, 0, 24f), new Vec3(-8f, 0, 35f)) },
                // Top mouth closing the gore from (-8, 35) to (0, 35)
                new MarkingCurve { Id = "top", IsBoundary = true, Geometry = CubicBezier.Straight(new Vec3(-8f, 0, 35f), new Vec3(0f, 0, 35f)) },
                // Dangling dead-end boundary stub poking INTO the middle of the gore (must be pruned, zero spike!)
                new MarkingCurve { Id = "stub", IsBoundary = true, Geometry = CubicBezier.Straight(new Vec3(-4f, 0, 35f), new Vec3(-1.5f, 0, 24f)) }
            };
            var goreFaces = PlanarTopology.ExtractEnclosedFaces(goreCurves);
            Check(goreFaces.Count == 1 && goreFaces[0].Area > 35f,
                $"Shallow 3.5-deg off-ramp gore with dangling stub extracts 1 clean spike-free face (count={goreFaces.Count}, area={(goreFaces.Count > 0 ? goreFaces[0].Area : 0f):0.0}m^2)");

            // 8. Independent start -> end tapered lane width test (e.g. 2.4m -> 4.0m flared merge ramp!)
            var taperSet = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(CubicBezier.Straight(new Vec3(0, 10, 0), new Vec3(0, 10, 20)), 0f, 1f,
                new LineStyle { Kind = LineStyleKind.ShutoChevronLane, Color = MarkingColor.ShutoTerracotta, CrosswalkLength = 2.4f, EndLaneWidth = 4.0f, Width = 0.20f }, surf, taperSet);
            MeshData tBase = taperSet.ByColor[MarkingColor.ShutoTerracotta];
            float startHalf = 0f, endHalf = 0f;
            for (int i = 0; i < tBase.Positions.Count; i++)
            {
                Vec3 p = tBase.Positions[i];
                if (p.Z < 0.2f && Math.Abs(p.X) > startHalf) startHalf = Math.Abs(p.X);
                if (p.Z > 19.8f && Math.Abs(p.X) > endHalf) endHalf = Math.Abs(p.X);
            }
            Check(Math.Abs(startHalf - 1.2f) < 0.05f && Math.Abs(endHalf - 2.0f) < 0.05f,
                $"Tapered ShutoChevronLane smoothly widens from start={startHalf * 2f:0.00}m to end={endHalf * 2f:0.00}m");

            // 9. FixedGeometry + StrokeGroupId export/import round-trip (0.0mm curve fidelity on 90-deg curved viaducts!)
            var fixWs = new JunctionWorkspace { Key = "E_10_20_2", Center = new Vec3(10, 15, 20), IsRoadSegment = true };
            var curvedHalf = new CubicBezier(new Vec3(0, 15, 0), new Vec3(0, 15, 12), new Vec3(8, 15, 20), new Vec3(20, 15, 20));
            var fixCurve = new MarkingCurve { Id = "c_fx1", UseFixedGeometry = true, StrokeGroupId = "sg_1", Geometry = curvedHalf };
            fixCurve.Rules.Add(new CurveRule { Id = "r_fx1", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.ShutoChevronLane, Color = MarkingColor.ShutoTerracotta } });
            fixWs.Curves.Add(fixCurve);
            SavedJunctionDto fixDto = JunctionStoreCodec.Export(fixWs);
            var fixLive = new JunctionWorkspace { Key = "E_10_20_2", Center = new Vec3(10, 15, 20), IsRoadSegment = true };
            JunctionStoreCodec.ApplyToWorkspace(fixDto, fixLive);
            float midDiff = Vec2.Distance(fixLive.Curves[0].Geometry.EvaluateXZ(0.5f), curvedHalf.EvaluateXZ(0.5f));
            Check(fixLive.Curves.Count == 1 && fixLive.Curves[0].UseFixedGeometry && fixLive.Curves[0].StrokeGroupId == "sg_1" && midDiff < 0.001f,
                $"FixedGeometry + StrokeGroupId round-trips curved viaduct spline to 0.0mm (err={midDiff * 1000f:0.0}mm)");

            // 10. CAD Trim (head tail, middle gap, end tail) + Filler protection + Free Break (Shift+Click)
            var trimWs = new JunctionWorkspace { Key = "J_TRIM", Center = Vec3.Zero };
            var mainLine = new MarkingCurve { Id = "c_main", Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 30)) };
            mainLine.Rules.Add(new CurveRule { Id = "r_m0", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.DoubleSolid, Color = MarkingColor.Yellow } });
            var cross1 = new MarkingCurve { Id = "c_x1", Geometry = CubicBezier.Straight(new Vec3(-10, 0, 10), new Vec3(10, 0, 10)) };
            cross1.Rules.Add(new CurveRule { Id = "r_x1", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid, Color = MarkingColor.White } });
            var cross2 = new MarkingCurve { Id = "c_x2", Geometry = CubicBezier.Straight(new Vec3(-10, 0, 20), new Vec3(10, 0, 20)) };
            cross2.Rules.Add(new CurveRule { Id = "r_x2", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid, Color = MarkingColor.White } });
            trimWs.Curves.Add(mainLine);
            trimWs.Curves.Add(cross1);
            trimWs.Curves.Add(cross2);

            var trimHits = PlanarTopology.FindAllIntersections(trimWs.Curves);
            var trimSplits = PlanarTopology.GetTrimSplits(trimWs, mainLine, trimHits);
            int seq = 1;
            // Trim the middle segment [10..20m] between cross1 and cross2 -> leaves [0..10m] and [20..30m]!
            bool okMid = PlanarTopology.TrimCurveSegment(
                trimWs, trimHits, mainLine,
                trimSplits[1].T, trimSplits[1].OtherCurveId, trimSplits[1].HitIndex,
                trimSplits[2].T, trimSplits[2].OtherCurveId, trimSplits[2].HitIndex,
                () => $"rt_{seq++}", out bool remMid, out _);
            // Also trim head tail [0..10m] -> leaves ONLY [20..30m]!
            bool okHead = PlanarTopology.TrimCurveSegment(
                trimWs, trimHits, mainLine,
                trimSplits[0].T, trimSplits[0].OtherCurveId, trimSplits[0].HitIndex,
                trimSplits[1].T, trimSplits[1].OtherCurveId, trimSplits[1].HitIndex,
                () => $"rt_{seq++}", out bool remHead, out _);
            var trimOut = JunctionMesher.Build(trimWs, null);
            float minYellowZ = float.MaxValue;
            foreach (var p in trimOut.Meshes.ByColor[MarkingColor.Yellow].Positions)
                if (p.Z < minYellowZ) minYellowZ = p.Z;
            Check(okMid && okHead && !remMid && !remHead && mainLine.Rules.Count == 1 && Math.Abs(minYellowZ - 20f) < 0.25f,
                $"CAD Trim removes middle + head tail cleanly at exact intersections (surviving yellow starts at z={minYellowZ:0.00}m)");

            // Trimming a curve referenced by an AreaFiller keeps curve invisible instead of breaking the gore; standalone curve is removed
            trimWs.Fillers.Add(new AreaFiller { Id = "f_keep", BoundaryArcs = { new BoundaryArcRef { CurveId = "c_main", T0 = 0f, T1 = 1f } } });
            PlanarTopology.TrimCurveSegment(
                trimWs, trimHits, mainLine,
                trimSplits[2].T, trimSplits[2].OtherCurveId, trimSplits[2].HitIndex,
                trimSplits[3].T, trimSplits[3].OtherCurveId, trimSplits[3].HitIndex,
                () => $"rt_{seq++}", out bool remFillerCurve, out bool keptForFiller);
            var solo = new MarkingCurve { Id = "c_solo", Geometry = CubicBezier.Straight(new Vec3(15, 0, 0), new Vec3(15, 0, 10)) };
            solo.Rules.Add(new CurveRule { Id = "r_solo", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid } });
            trimWs.Curves.Add(solo);
            PlanarTopology.TrimCurveSegment(trimWs, trimHits, solo, 0f, null, 0, 1f, null, 0, () => $"rt_{seq++}", out bool remSolo, out _);
            Check(!remFillerCurve && keptForFiller && mainLine.Rules.Count == 0 && remSolo && trimWs.FindCurve("c_solo") == null,
                $"CAD Trim protects AreaFiller boundary curves (kept invisible) while removing empty standalone curves");

            // Free Break (Shift+Click) splits an un-intersected curve at t=0.6 so trimming [0.6..1.0] leaves [0..0.6]
            var brkCurve = new MarkingCurve { Id = "c_brk", Geometry = CubicBezier.Straight(new Vec3(25, 0, 0), new Vec3(25, 0, 20)) };
            brkCurve.Rules.Add(new CurveRule { Id = "r_b0", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid } });
            trimWs.Curves.Add(brkCurve);
            bool broke = PlanarTopology.BreakCurveRuleAt(brkCurve, trimHits, 0.6f, () => $"rt_{seq++}");
            var brkSplits = PlanarTopology.GetTrimSplits(trimWs, brkCurve, trimHits);
            PlanarTopology.TrimCurveSegment(trimWs, trimHits, brkCurve, brkSplits[1].T, null, 0, brkSplits[2].T, null, 0, () => $"rt_{seq++}", out _, out _);
            Check(broke && brkSplits.Count == 3 && brkCurve.Rules.Count == 1 && Math.Abs(brkCurve.Rules[0].ToT - 0.6f) < 0.01f,
                $"CAD Free Break splits un-intersected curve at 0.60 and trims tail cleanly (remaining ToT={brkCurve.Rules[0].ToT:0.00})");

            // 11. 65-degree skewed Y-fork highway seam exact rail fraction + ray-seam intersection (0.0mm lateral shift!)
            var skewLA = CubicBezier.Straight(new Vec3(-4, 10, 0), new Vec3(-4, 10, 15));
            var skewRA = CubicBezier.Straight(new Vec3(4, 10, -15), new Vec3(4, 10, 8));
            var skewLB = CubicBezier.Straight(new Vec3(-4, 10, 15), new Vec3(-4, 10, 30));
            var skewRB = CubicBezier.Straight(new Vec3(4, 10, 8), new Vec3(4, 10, 30));
            Vec2 skewAnchor = CubicBezier.Lerp(skewLA, skewRA, 0.8125f).EvaluateXZ(0f); // (+2.5, -12.1875) on skewed seam!
            float solvedStartFrac = CubicBezier.SolveExactEdgeRailFraction(skewLA, skewRA, skewLB, skewRB, skewAnchor);
            float solvedRayFrac = CubicBezier.SolveSkewedSeamFraction(
                new Vec2(2.5f, 0f), new Vec2(0f, -1f),
                new Vec2(-4f, 0f), new Vec2(4f, -15f), 0.5f);
            Check(Math.Abs(solvedStartFrac - 0.8125f) < 0.005f && Math.Abs(solvedRayFrac - 0.8125f) < 0.002f,
                $"65-deg skewed Y-fork seam recovers exact rail frac (start={solvedStartFrac:0.0000}, ray={solvedRayFrac:0.0000} vs 0.8125)");

            // 12. PropagateTravelRailFraction across curved same-width viaduct node (Img 1) & 1-lane -> 2-lane flush-right merge (Img 2)
            float sameWidthNext = CubicBezier.PropagateTravelRailFraction(
                0.76f, 10f, 10f,
                new Vec2(-5, 0), new Vec2(5, 0), new Vec2(0.34f, 0.94f),
                new Vec2(-2, 15), new Vec2(8, 15), new Vec2(0f, 1f));
            float mergeRightNext = CubicBezier.PropagateTravelRailFraction(
                0.80f, 10f, 16f, // 2.0m from right edge on 10m ramp -> must stay 2.0m from right edge on 16m highway (= 0.875)!
                new Vec2(-5, 0), new Vec2(5, 0), new Vec2(0, 1),
                new Vec2(-11, 12), new Vec2(5, 12), new Vec2(0, 1));
            Check(Math.Abs(sameWidthNext - 0.76f) < 0.001f && Math.Abs(mergeRightNext - 0.875f) < 0.001f,
                $"Multi-edge rail propagation preserves curved viaduct & flush-right Y-merge offset (same={sameWidthNext:0.000}, merge={mergeRightNext:0.000})");

            // 13. Seamless ShutoShoulderHatch across multi-segment StrokeGroupId seam (zero black parallelogram gap!)
            var hatchWs = new JunctionWorkspace { Key = "E_HATCH", Center = Vec3.Zero, IsRoadSegment = true };
            var hatchStyle = new LineStyle { Kind = LineStyleKind.ShutoShoulderHatch, Color = MarkingColor.White, Width = 0.16f, CrosswalkLength = 2.0f, DashLength = 0.28f, GapLength = 1.25f };
            var hs1 = new MarkingCurve { Id = "h1", UseFixedGeometry = true, StrokeGroupId = "sg_h", Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 10.4f)) };
            hs1.Rules.Add(new CurveRule { Id = "hr1", FromT = 0f, ToT = 1f, Style = hatchStyle.Clone() });
            var hs2 = new MarkingCurve { Id = "h2", UseFixedGeometry = true, StrokeGroupId = "sg_h", Geometry = CubicBezier.Straight(new Vec3(0, 0, 10.4f), new Vec3(0, 0, 20.8f)) };
            hs2.Rules.Add(new CurveRule { Id = "hr2", FromT = 0f, ToT = 1f, Style = hatchStyle.Clone() });
            hatchWs.Curves.Add(hs1);
            hatchWs.Curves.Add(hs2);
            var hatchBuilt = JunctionMesher.Build(hatchWs, null);
            int seamHatchVerts = 0;
            foreach (var p in hatchBuilt.Meshes.ByColor[MarkingColor.White].Positions)
            {
                // Interior of the 2.0m shoulder (x in [0.4..1.6]) right at the z=10.4m half-edge seam!
                if (p.X > 0.4f && p.X < 1.6f && Math.Abs(p.Z - 10.4f) < 0.05f)
                    seamHatchVerts++;
            }
            Check(seamHatchVerts >= 2, $"ShutoShoulderHatch clips diagonal bars cleanly right across z=10.4m seam with zero black gap (seamVerts={seamHatchVerts})");

            // 14. CustomName export/import round-trip persistence
            hatchWs.CustomName = "通学路 × 沙江大道";
            SavedJunctionDto namedDto = JunctionStoreCodec.Export(hatchWs);
            var namedLive = new JunctionWorkspace { Key = "E_HATCH", Center = Vec3.Zero, IsRoadSegment = true };
            JunctionStoreCodec.ApplyToWorkspace(namedDto, namedLive);
            Check(namedLive.CustomName == "通学路 × 沙江大道", $"SavedJunctionDto round-trips CustomName cleanly ({namedLive.CustomName})");

            // 15. Concave 3-arc boomerang gore Chevron fill at 45-deg covers top, middle, AND bottom with zero black holes!
            var boomPoly = new List<Vec2>
            {
                new Vec2(0f, 32f),   // top sharp tip
                new Vec2(-1.5f, 22f),
                new Vec2(-5f, 16f),
                new Vec2(-14f, 18f), // far-left concave ramp wing
                new Vec2(-7f, 8f),
                new Vec2(-3.5f, 0f),
                new Vec2(-1.5f, -12f),
                new Vec2(0f, -26f)   // bottom sharp tip
            };
            var boomSet = new JunctionMeshSet();
            FillerMeshGenerator.EmitFiller(
                new AreaFiller { Kind = FillerKind.Chevron, Color = MarkingColor.White, StripeWidth = 0.40f, StripeSpacing = 0.95f, AngleDeg = 45f, DrawBorder = false },
                boomPoly, 0f, null, boomSet);
            int topV = 0, midV = 0, botV = 0;
            foreach (var p in boomSet.ByColor[MarkingColor.White].Positions)
            {
                if (p.Z > 12f) topV++;
                else if (p.Z >= -4f && p.Z <= 12f) midV++;
                else botV++;
            }
            Check(topV > 20 && midV > 40 && botV > 12,
                $"Concave boomerang gore Chevron@45deg fills top({topV}), middle({midV}), and bottom({botV}) with zero holes");

            // 16. Free-polygon AreaFiller (BoundaryArcs empty) preserves exact custom triangle even when overlapping another face & round-trips JSON!
            var fpWs = new JunctionWorkspace { Key = "J_FP", Center = Vec3.Zero };
            var fpFiller = new AreaFiller
            {
                Id = "f_tri",
                Kind = FillerKind.Hatch,
                Color = MarkingColor.White,
                StripeWidth = 0.30f,
                StripeSpacing = 0.95f,
                AngleDeg = 45f,
                SeedPoint = new Vec2(1f, 1f)
            };
            fpFiller.FallbackPolygon.Add(new Vec2(0f, 0f));
            fpFiller.FallbackPolygon.Add(new Vec2(4f, 0f));
            fpFiller.FallbackPolygon.Add(new Vec2(0f, 6f));
            fpWs.Fillers.Add(fpFiller);
            SavedJunctionDto fpDto = JunctionStoreCodec.Export(fpWs);
            var fpLive = new JunctionWorkspace { Key = "J_FP", Center = Vec3.Zero };
            JunctionStoreCodec.ApplyToWorkspace(fpDto, fpLive);
            // Provide a bigger live face containing SeedPoint — free polygon MUST still keep its exact 3 vertices!
            var biggerFace = new EnclosedFace { Area = 200f };
            biggerFace.Polygon.AddRange(new[] { new Vec2(-10, -10), new Vec2(10, -10), new Vec2(10, 10), new Vec2(-10, 10) });
            biggerFace.Bounds = Bounds2D.FromPoints(biggerFace.Polygon);
            var resolvedTri = PlanarTopology.ResolveFillerPolygon(fpLive.Fillers[0], fpLive, new List<EnclosedFace> { biggerFace });
            Check(resolvedTri.Count == 3 && Math.Abs(PlanarTopology.SignedArea(resolvedTri) - 12f) < 0.05f,
                $"Free-polygon AreaFiller keeps exact 3-vertex triangle ({PlanarTopology.SignedArea(resolvedTri):0.0}m^2) through JSON round-trip");

            // 17. Real-world sampled 3-arc highway exit-ramp gore (100+ collinear points on straight right edge + two concave Bezier arcs):
            //     TriangulateSimpleCCW MUST recover 100% of the polygon area with ZERO dropped middle triangles!
            var rampRight = CubicBezier.Straight(new Vec3(0f, 0f, -26f), new Vec3(0f, 0f, 32f));
            var rampTop = new CubicBezier(new Vec3(0f, 0f, 32f), new Vec3(-2f, 0f, 18f), new Vec3(-8f, 0f, 14f), new Vec3(-18f, 0f, 18f));
            var rampLeft = new CubicBezier(new Vec3(-18f, 0f, 18f), new Vec3(-6f, 0f, 8f), new Vec3(-1.5f, 0f, -6f), new Vec3(0f, 0f, -26f));
            var sampledRampPoly = new List<Vec2>();
            foreach (var b in new[] { rampRight, rampTop, rampLeft })
            {
                var pts = b.SampleAdaptive(0.6f, 0.01f);
                for (int k = 0; k < pts.Count - 1; k++)
                    sampledRampPoly.Add(pts[k].XZ);
            }
            float trueRampArea = Math.Abs(PlanarTopology.SignedArea(sampledRampPoly));
            var rampTris = FillerMeshGenerator.TriangulateSimpleCCW(FillerMeshGenerator.CleanCCW(sampledRampPoly));
            float triRampArea = 0f;
            for (int i = 0; i + 2 < rampTris.Count; i += 3)
                triRampArea += 0.5f * Vec2.Cross(rampTris[i + 1] - rampTris[i], rampTris[i + 2] - rampTris[i]);
            Check(Math.Abs(triRampArea - trueRampArea) < 0.5f,
                $"Sampled highway ramp gore triangulation recovers 100% area (tri={triRampArea:0.0}m^2 vs true={trueRampArea:0.0}m^2, verts={sampledRampPoly.Count})");

            // 18. SurfaceField Y-fork gore: higher isFiller gore strip MUST NOT be ignored when a lower ramp strip overlaps same XZ
            var ySurf = new SurfaceField(10f);
            // Lower sloping exit ramp (isFiller = false) at y = 19.90
            ySurf.AddQuad(new Vec3(-10, 19.90f, -10), new Vec3(10, 19.90f, -10), new Vec3(10, 19.90f, 10), new Vec3(-10, 19.90f, 10), isFiller: false);
            // Higher main-highway middle gore (isFiller = true) at y = 20.05
            ySurf.AddQuad(new Vec3(-5, 20.05f, -5), new Vec3(5, 20.05f, -5), new Vec3(5, 20.05f, 5), new Vec3(-5, 20.05f, 5), isFiller: true);
            ySurf.BuildIndex();
            float goreY = ySurf.SampleY(0f, 0f, 20.0f);
            Check(Math.Abs(goreY - 20.05f) < 0.005f,
                $"SurfaceField Y-fork takes higher same-deck gore filler height (got {goreY:0.000}, expected 20.050)");

            // 19. SubLane 3D height-pin residual correction lifts domed elevated viaduct gore while ignoring +10m overpass,
            //     and AreaFiller.HeightOffset lifts fill + border vertices cleanly and round-trips JSON!
            var pinSurf = new SurfaceField(20f);
            pinSurf.AddQuad(new Vec3(-12, 20.00f, -12), new Vec3(12, 20.00f, -12), new Vec3(12, 20.00f, 12), new Vec3(-12, 20.00f, 12));
            // Flanking real CS2 CarLanes riding +0.05m higher on the domed bridge crest
            pinSurf.AddHeightPin(new Vec3(-2.5f, 20.05f, 0f));
            pinSurf.AddHeightPin(new Vec3(2.5f, 20.05f, 0f));
            // Upper overpass CarLane +10m higher MUST be ignored!
            pinSurf.AddHeightPin(new Vec3(0f, 30.00f, 0f));
            pinSurf.BuildIndex();
            float pinGoreY = pinSurf.SampleY(0f, 0f, 20.0f);
            Check(pinGoreY >= 20.040f && pinGoreY <= 20.060f,
                $"SurfaceField SubLane height pins lift domed viaduct gore cleanly (got {pinGoreY:0.000}, expected ~20.050)");

            var liftFiller = new AreaFiller { Id = "f_lift", Kind = FillerKind.Solid, Color = MarkingColor.White, DrawBorder = true, HeightOffset = 0.04f, SeedPoint = new Vec2(0, 0) };
            liftFiller.FallbackPolygon.AddRange(new[] { new Vec2(-2, -2), new Vec2(2, -2), new Vec2(2, 2), new Vec2(-2, 2) });
            var liftSet = new JunctionMeshSet();
            FillerMeshGenerator.EmitFiller(liftFiller, liftFiller.FallbackPolygon, 20f, pinSurf, liftSet);
            float minLiftY = float.MaxValue;
            foreach (var vp in liftSet.ByColor[MarkingColor.White].Positions)
                if (vp.Y < minLiftY) minLiftY = vp.Y;
            Check(minLiftY >= 20.04f + 0.04f,
                $"AreaFiller.HeightOffset=+4cm lifts emitted fill & border vertices cleanly (minY={minLiftY:0.000})");

            // 20. Tight R=2.0m 180-deg U-bend ShutoShoulderHatch keeps constant hatch bar width & zero outer radial overshoot
            var uBend = new CubicBezier(
                new Vec3(-2f, 0f, 6f),
                new Vec3(-2f, 0f, -2.67f),
                new Vec3(2f, 0f, -2.67f),
                new Vec3(2f, 0f, 6f));
            var uSet = new JunctionMeshSet();
            var uStyle = new LineStyle
            {
                Kind = LineStyleKind.ShutoShoulderHatch,
                Color = MarkingColor.White,
                Width = 0.16f,
                CrosswalkLength = 2.0f,
                DashLength = 0.28f,
                GapLength = 1.10f,
                FlipSide = false // outer side of U-bend!
            };
            LineMeshGenerator.EmitRule(uBend, 0f, 1f, uStyle, null, uSet, 0f);
            var uMesh = uSet.ByColor[MarkingColor.White];
            float maxUOutDist = 0f;
            foreach (var vp in uMesh.Positions)
            {
                float ct = uBend.ClosestT(vp.XZ, 32);
                float d = Vec2.Distance(vp.XZ, uBend.EvaluateXZ(ct));
                if (d > maxUOutDist) maxUOutDist = d;
            }
            Check(uMesh.VertexCount > 200 && maxUOutDist <= 2.25f,
                $"Tight U-bend ShutoShoulderHatch stays tightly clipped within outer rail with zero stretch (verts={uMesh.VertexCount}, maxOut={maxUOutDist:0.00}m)");

            // 21. LineStyle.LateralOffset shifts ColoredLaneBand unilaterally (+0.55m right) without moving left edge, and round-trips JSON!
            var latCurve = CubicBezier.Straight(new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 20f));
            var latSet = new JunctionMeshSet();
            var latStyle = new LineStyle
            {
                Kind = LineStyleKind.ColoredLaneBand,
                Color = MarkingColor.ShutoTerracotta,
                CrosswalkLength = 4.2f,
                LateralOffset = 0.55f
            };
            LineMeshGenerator.EmitRule(latCurve, 0f, 1f, latStyle, null, latSet, 0f);
            float latMinX = float.MaxValue, latMaxX = float.MinValue;
            foreach (var vp in latSet.ByColor[MarkingColor.ShutoTerracotta].Positions)
            {
                if (vp.X < latMinX) latMinX = vp.X;
                if (vp.X > latMaxX) latMaxX = vp.X;
            }
            // Centered at +0.55 with half-width 2.10 => spans [-1.55 .. +2.65]
            Check(Math.Abs(latMinX - (-1.55f)) < 0.02f && Math.Abs(latMaxX - 2.65f) < 0.02f,
                $"ColoredLaneBand LateralOffset=+0.55m shifts band cleanly to [{latMinX:0.00}..{latMaxX:0.00}] (expected -1.55..+2.65)");

            // 22. CAD Trim WYSIWYG: leftover intersection dots from a partially trimmed crossing curve STILL cut other curves!
            var cutWs = new JunctionWorkspace { Key = "J_CUTDOT", Center = Vec3.Zero };
            var vert = new MarkingCurve { Id = "c_v", Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 20)) };
            vert.Rules.Add(new CurveRule { Id = "rv", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid } });
            var horiz = new MarkingCurve { Id = "c_h", Geometry = CubicBezier.Straight(new Vec3(-10, 0, 10), new Vec3(10, 0, 10)) };
            // Simulate horiz already trimmed away across x=0 (only left stub [-10..-4] survives)
            horiz.Rules.Add(new CurveRule { Id = "rh", FromT = 0f, ToT = 0.30f, Style = new LineStyle { Kind = LineStyleKind.Solid } });
            cutWs.Curves.Add(vert);
            cutWs.Curves.Add(horiz);
            var cutHits = PlanarTopology.FindAllIntersections(cutWs.Curves);
            var vertSplits = PlanarTopology.GetTrimSplits(cutWs, vert, cutHits);
            Check(vertSplits.Count == 3 && Math.Abs(vertSplits[1].T - 0.5f) < 0.01f,
                $"Leftover intersection dot from partially trimmed curve still splits vertical line cleanly (splits={vertSplits.Count}, midT={(vertSplits.Count > 1 ? vertSplits[1].T : -1f):0.00})");

            // 23. All 11 CS2-style curved road guide arrows generate valid smooth meshes within bounds
            var allArrowKinds = new[]
            {
                SymbolKind.ArrowStraight, SymbolKind.ArrowLeft, SymbolKind.ArrowRight,
                SymbolKind.ArrowStraightLeft, SymbolKind.ArrowStraightRight, SymbolKind.ArrowLeftRight,
                SymbolKind.ArrowUTurn, SymbolKind.ArrowMergeLeft, SymbolKind.ArrowMergeRight,
                SymbolKind.ArrowRoundaboutStraight, SymbolKind.ArrowRoundaboutLeft
            };
            int validArrows = 0;
            foreach (var ak in allArrowKinds)
            {
                var aset = new JunctionMeshSet();
                SymbolMeshGenerator.EmitSymbol(new MarkingSymbol { Kind = ak, Width = 1.6f, Length = 3.5f, Position = Vec3.Zero }, null, null, aset);
                if (aset.ByColor.TryGetValue(MarkingColor.White, out var am) && am.Indices.Count >= 12)
                    validArrows++;
            }
            Check(validArrows == allArrowKinds.Length,
                $"All {allArrowKinds.Length} CS2-authentic curved road arrows emit valid barbed meshes ({validArrows}/{allArrowKinds.Length})");

            // 24. Twisted 3D elevated bridge Y-fork quad uses cross-diagonal upper envelope + 12m CarLane pin radius,
            //     while flat city streets stay 0.0mm flush at exact BasePaintLift (8mm).
            var bridgeSf = new SurfaceField(20f);
            // Saddle/twisted bridge quad: diagonal (a-c) at Y=20.00, opposite diagonal (b-d) at Y=20.08 (4cm higher at center!)
            bridgeSf.AddQuad(new Vec3(0, 20.00f, 0), new Vec3(12, 20.08f, 0), new Vec3(12, 20.00f, 12), new Vec3(0, 20.08f, 12), isFiller: true);
            float twistedMidY = bridgeSf.SampleY(6f, 6f, 20f);
            Check(twistedMidY >= 20.075f,
                $"Twisted elevated bridge quad tracks higher diagonal upper envelope at center (got {twistedMidY:0.000}, expected >=20.075)");

            var wideGoreSf = new SurfaceField(20f);
            wideGoreSf.AddQuad(new Vec3(0, 20.0f, 0), new Vec3(16, 20.0f, 0), new Vec3(16, 20.0f, 16), new Vec3(0, 20.0f, 16), isFiller: true);
            // CarLane pins along left & right edges (8m away from center x=8, z=8!) with +12cm elevated bridge dome residual
            wideGoreSf.AddHeightPin(new Vec3(0.5f, 20.12f, 8f));
            wideGoreSf.AddHeightPin(new Vec3(15.5f, 20.12f, 8f));
            float wideCenterY = wideGoreSf.SampleY(8f, 8f, 20f);
            Check(wideCenterY > 20.05f,
                $"Wide 16m elevated bridge gore carries CarLane dome correction across center (got {wideCenterY:0.000}, expected >20.050)");

            var flatCitySf = new SurfaceField(0f);
            flatCitySf.AddQuad(new Vec3(-10, 0f, -10), new Vec3(10, 0f, -10), new Vec3(10, 0f, 10), new Vec3(-10, 0f, 10), isFiller: false);
            Vec3 flatProj = flatCitySf.ProjectXZ(new Vec2(0f, 0f), 0f, 0);
            Check(Math.Abs(flatProj.Y - SurfaceField.BasePaintLift) < 1e-4f,
                $"Flat city street stays razor-flush at exact BasePaintLift=8mm (got {flatProj.Y * 1000f:0.0}mm)");
        }

        private static void TestJunctionListOrdering()
        {
            var items = new List<(string Key, long Touch)>
            {
                ("J1_old", 1),
                ("J2_mid", 2),
                ("J3_new", 3),
                ("J4_latest", 4)
            };

            // 1. No active selection -> reverse recency order (newest first)
            var unselected = new List<(string Key, long Touch)>(items);
            unselected.Sort((a, b) => JunctionListOrder.CompareForDisplay(a.Key, a.Touch, b.Key, b.Touch, ""));
            Check(unselected[0].Key == "J4_latest" && unselected[1].Key == "J3_new" && unselected[2].Key == "J2_mid" && unselected[3].Key == "J1_old",
                $"Unselected list sorts newest-first ({unselected[0].Key}, {unselected[1].Key}, {unselected[2].Key}, {unselected[3].Key})");

            // 2. Active selection pinned at #1, rest remain newest-first
            var pinned = new List<(string Key, long Touch)>(items);
            pinned.Sort((a, b) => JunctionListOrder.CompareForDisplay(a.Key, a.Touch, b.Key, b.Touch, "J2_mid"));
            Check(pinned[0].Key == "J2_mid" && pinned[1].Key == "J4_latest" && pinned[2].Key == "J3_new" && pinned[3].Key == "J1_old",
                $"Active junction pinned at #1 with rest newest-first ({pinned[0].Key}, {pinned[1].Key}, {pinned[2].Key}, {pinned[3].Key})");

            // 3. Save order is ascending by TouchOrder so reloading restores exact recency
            var edited = new List<(string Key, long Touch)>
            {
                ("J1_old", 1),
                ("J2_mid", 10), // edited most recently
                ("J3_new", 3),
                ("J4_latest", 4)
            };
            edited.Sort((a, b) => JunctionListOrder.CompareForSave(a.Key, a.Touch, b.Key, b.Touch));
            Check(edited[0].Key == "J1_old" && edited[1].Key == "J3_new" && edited[2].Key == "J4_latest" && edited[3].Key == "J2_mid",
                $"Save order persists ascending recency ({edited[0].Key} .. {edited[3].Key})");

            // 4. Deterministic key tie-break when TouchOrder is equal
            int tie = JunctionListOrder.CompareForDisplay("A_key", 5, "B_key", 5, "");
            Check(tie < 0, $"Equal TouchOrder breaks ties deterministically by Key (cmp={tie})");
        }

        private static void TestDoubleLineSubAnchorsAndAlignment()
        {
            // Simulate a 4-lane road mouth at Z=+10 with center double yellow divider at X=0 and mouth chord [-6..+6, Z=10]
            var ws = new JunctionWorkspace { Key = "test_dl", Center = Vec3.Zero, Radius = 20f };
            var edgeL = new JunctionAnchor { Id = "a0_1_0", Kind = AnchorKind.RoadEdge, ArmIndex = 0, LaneSlot = 0, Position = new Vec3(-6, 0, 10), DefaultPosition = new Vec3(-6, 0, 10), InwardDir = new Vec2(0, -1) };
            var center = new JunctionAnchor { Id = "a0_0_2", Kind = AnchorKind.LaneDivider, ArmIndex = 0, LaneSlot = 2, Position = new Vec3(0, 0, 10), DefaultPosition = new Vec3(0, 0, 10), InwardDir = new Vec2(0, -1) };
            var edgeR = new JunctionAnchor { Id = "a0_1_4", Kind = AnchorKind.RoadEdge, ArmIndex = 0, LaneSlot = 4, Position = new Vec3(6, 0, 10), DefaultPosition = new Vec3(6, 0, 10), InwardDir = new Vec2(0, -1) };
            var subL = new JunctionAnchor { Id = "a0_dl_2_L", Kind = AnchorKind.DoubleLineSub, ArmIndex = 0, LaneSlot = 3004, Position = new Vec3(-0.17f, 0, 10), DefaultPosition = new Vec3(-0.17f, 0, 10), InwardDir = new Vec2(0, -1), ParentAnchorId = "a0_0_2", DoubleLineSide = -1 };
            var subR = new JunctionAnchor { Id = "a0_dl_2_R", Kind = AnchorKind.DoubleLineSub, ArmIndex = 0, LaneSlot = 3005, Position = new Vec3(0.17f, 0, 10), DefaultPosition = new Vec3(0.17f, 0, 10), InwardDir = new Vec2(0, -1), ParentAnchorId = "a0_0_2", DoubleLineSide = 1 };
            var botL = new JunctionAnchor { Id = "a1_1_0", Kind = AnchorKind.RoadEdge, ArmIndex = 1, LaneSlot = 0, Position = new Vec3(-3.2f, 0, -10), DefaultPosition = new Vec3(-3.2f, 0, -10), InwardDir = new Vec2(0, 1) };
            var botR = new JunctionAnchor { Id = "a1_1_1", Kind = AnchorKind.RoadEdge, ArmIndex = 1, LaneSlot = 1, Position = new Vec3(3.2f, 0, -10), DefaultPosition = new Vec3(3.2f, 0, -10), InwardDir = new Vec2(0, 1) };
            ws.Anchors.AddRange(new[] { edgeL, center, edgeR, subL, subR, botL, botR });

            // Implicit mouth boundary chord + tunnel bottom chord
            ws.Curves.Add(new MarkingCurve { Id = "mouth_0", IsBoundary = true, IsStraight = true, Geometry = CubicBezier.Straight(edgeL.Position, edgeR.Position) });
            ws.Curves.Add(new MarkingCurve { Id = "mouth_1", IsBoundary = true, IsStraight = true, Geometry = CubicBezier.Straight(botL.Position, botR.Position) });

            // Two gore lines initially converging on center anchor a0_0_2
            var leftLine = new MarkingCurve { Id = "c_left", StartAnchorId = "a1_1_0", EndAnchorId = "a0_0_2" };
            var rightLine = new MarkingCurve { Id = "c_right", StartAnchorId = "a1_1_1", EndAnchorId = "a0_0_2" };
            leftLine.Rules.Add(new CurveRule { Id = "r1", Style = new LineStyle { Kind = LineStyleKind.Solid, Color = MarkingColor.White } });
            rightLine.Rules.Add(new CurveRule { Id = "r2", Style = new LineStyle { Kind = LineStyleKind.Solid, Color = MarkingColor.White } });
            ws.Curves.Add(leftLine);
            ws.Curves.Add(rightLine);
            ws.RebuildCurveGeometries();

            // Verify mouth_0 stayed full [-6..+6] despite DoubleLineSub appended after edgeR
            MarkingCurve mouth0 = ws.FindCurve("mouth_0");
            Check(Math.Abs(mouth0.Geometry.A.X + 6f) < 1e-3f && Math.Abs(mouth0.Geometry.D.X - 6f) < 1e-3f,
                $"RebuildCurveGeometries preserves full mouth_0 span ignoring DoubleLineSub ({mouth0.Geometry.A.X:0.0}..{mouth0.Geometry.D.X:0.0})");

            int seq = 1;
            // Camera facing +Z (screenRight = +X): align leftLine end to screen-left (-1) -> a0_dl_2_L, rightLine end to screen-right (+1) -> a0_dl_2_R
            bool okL = ws.AlignCurveEndpointToDoubleLine("c_left", isStart: false, side: -1, screenRightXZ: new Vec2(1, 0), nextId: p => $"{p}_{seq++}");
            bool okR = ws.AlignCurveEndpointToDoubleLine("c_right", isStart: false, side: 1, screenRightXZ: new Vec2(1, 0), nextId: p => $"{p}_{seq++}");
            Check(okL && okR && leftLine.EndAnchorId == "a0_dl_2_L" && rightLine.EndAnchorId == "a0_dl_2_R",
                $"Screen-relative alignment snaps left->subL & right->subR ({leftLine.EndAnchorId}, {rightLine.EndAnchorId})");

            // Verify rotated 180-deg camera (screenRight = -X) maps screen-left (-1) to +X stripe (subR)!
            ws.AlignCurveEndpointToDoubleLine("c_left", isStart: false, side: -1, screenRightXZ: new Vec2(-1, 0), nextId: p => $"{p}_{seq++}");
            Check(leftLine.EndAnchorId == "a0_dl_2_R",
                $"Rotated 180-deg camera maps screen-left to screen's left stripe ({leftLine.EndAnchorId})");
            // Restore back to subL for gore DCEL face check
            ws.AlignCurveEndpointToDoubleLine("c_left", isStart: false, side: -1, screenRightXZ: new Vec2(1, 0), nextId: p => $"{p}_{seq++}");

            // Verify DCEL automatically detects the 4-sided closed gore face along mouth_0 between subL (-0.17) and subR (+0.17)!
            var hits = PlanarTopology.FindAllIntersections(ws.Curves);
            var faces = PlanarTopology.ExtractEnclosedFaces(ws.Curves, hits);
            EnclosedFace gore = PlanarTopology.PickFaceAt(faces, new Vec2(0f, 0f));
            Check(gore != null && gore.Area > 40f && gore.Area < 100f,
                $"Split double-line gore auto-closes along mouth boundary for DCEL fill (found={gore != null}, area={gore?.Area ?? 0f:0.0} m^2)");

            // Generic fallback on an anchor without DoubleLineSub (botL): creates shifted FreePoint and cleans it up on center (0)
            int beforeCount = ws.Anchors.Count;
            bool okGen = ws.AlignCurveEndpointToDoubleLine("c_left", isStart: true, side: 1, screenRightXZ: new Vec2(1, 0), nextId: p => $"{p}_{seq++}");
            JunctionAnchor genFp = ws.FindAnchor(leftLine.StartAnchorId);
            Check(okGen && genFp != null && genFp.Kind == AnchorKind.FreePoint && Math.Abs(genFp.Position.X - (-3.2f + 0.17f)) < 1e-3f,
                $"Generic endpoint offset shifts cleanly by +0.17m (x={genFp?.Position.X ?? 0f:0.00})");
            ws.AlignCurveEndpointToDoubleLine("c_left", isStart: true, side: 0, screenRightXZ: new Vec2(1, 0), nextId: p => $"{p}_{seq++}");
            Check(leftLine.StartAnchorId == "a1_1_0" && ws.Anchors.Count == beforeCount,
                $"Returning generic endpoint to center restores original anchor and cleans orphan FreePoint (anchors={ws.Anchors.Count})");
        }

        private static void TestSaveGuardProtectionAndUnmatchedPreservation()
        {
            // 1. Load failed with 0 new junctions -> MUST skip overwrite (never clobber primary or latest.json!)
            var d1 = JunctionSaveGuard.DecideSaveTarget(
                loadPending: false, loadFailed: true, mergedJunctionCount: 0,
                primaryHasExistingData: true, latestHasExistingData: true, userModifiedSinceLoad: false);
            Check(d1 == SaveOverwriteDecision.SkipPreserveExisting,
                $"Failed load with 0 junctions skips overwrite to protect existing files (got {d1})");

            // 2. Load failed with newly drawn markings -> MUST write recovery file only (never overwrite original or latest.json!)
            var d2 = JunctionSaveGuard.DecideSaveTarget(
                loadPending: false, loadFailed: true, mergedJunctionCount: 2,
                primaryHasExistingData: true, latestHasExistingData: true, userModifiedSinceLoad: true);
            Check(d2 == SaveOverwriteDecision.WriteRecoveryOnly,
                $"Failed load with new drawings writes recovery file only (got {d2})");

            // 3. Load still pending -> MUST skip overwrite
            var d3 = JunctionSaveGuard.DecideSaveTarget(
                loadPending: true, loadFailed: false, mergedJunctionCount: 0,
                primaryHasExistingData: true, latestHasExistingData: true, userModifiedSinceLoad: false);
            Check(d3 == SaveOverwriteDecision.SkipPreserveExisting,
                $"Pending load skips overwrite (got {d3})");

            // 4. User explicitly cleared all junctions in current save -> writes primary only, preserves non-empty latest.json
            var d4 = JunctionSaveGuard.DecideSaveTarget(
                loadPending: false, loadFailed: false, mergedJunctionCount: 0,
                primaryHasExistingData: true, latestHasExistingData: true, userModifiedSinceLoad: true);
            Check(d4 == SaveOverwriteDecision.WritePrimaryOnly,
                $"Explicit clear-all preserves non-empty latest.json fallback (got {d4})");

            // 5. MergeLiveAndUnmatched preserves unmatched non-empty junctions, drops empty unmatched stubs & deduplicates live keys
            var live = new List<SavedJunctionDto>
            {
                new SavedJunctionDto { Key = "N_10_20_4", Curves = { new SavedCurveDto { Id = "c1" } } }
            };
            var unmatched = new List<SavedJunctionDto>
            {
                new SavedJunctionDto { Key = "N_10_20_4", Curves = { new SavedCurveDto { Id = "old_dup" } } }, // dup of live -> skipped
                new SavedJunctionDto { Key = "N_99_88_3", Curves = { new SavedCurveDto { Id = "c_kept" } } }, // unmatched non-empty -> preserved!
                new SavedJunctionDto { Key = "N_empty_1" } // empty stub -> dropped
            };
            var merged = JunctionSaveGuard.MergeLiveAndUnmatched(live, unmatched);
            Check(merged.Count == 2 && merged[0].Key == "N_99_88_3" && merged[1].Key == "N_10_20_4",
                $"MergeLiveAndUnmatched preserves unmatched markings without duplicating live entries (count={merged.Count}, order={merged[0].Key},{merged[1].Key})");
        }

        private static void TestLiveStylePreviewSpecAndTaper()
        {
            // 1. Custom 4.00m ColoredLaneBand width MUST override autoLaneWidth=3.20m in live preview!
            var wideBand = new LineStyle { Kind = LineStyleKind.ColoredLaneBand, CrosswalkLength = 4.0f, EndLaneWidth = 0f, LateralOffset = 0.25f };
            var specWide = LineMeshGenerator.ComputePreviewSpec(wideBand, autoLaneWidth: 3.2f);
            Check(specWide.HasSideRails && specWide.HasSecondRail &&
                  Math.Abs(specWide.Rail1StartOff - (-1.75f)) < 1e-3f && Math.Abs(specWide.Rail2StartOff - 2.25f) < 1e-3f &&
                  Math.Abs(specWide.CenterStartOff - 0.25f) < 1e-3f,
                $"4.00m ColoredLaneBand + 0.25m lateral offset previews at exact [-1.75..+2.25m] (got [{specWide.Rail1StartOff:0.00}..{specWide.Rail2StartOff:0.00}])");

            // 2. Tapered start 2.40m -> end 4.40m interpolates smoothly across multi-segment [u0=0.5..u1=1.0] -> [3.40m..4.40m]
            var tapered = new LineStyle { Kind = LineStyleKind.ShutoChevronLane, CrosswalkLength = 2.4f, EndLaneWidth = 4.4f };
            var specSecondHalf = LineMeshGenerator.ComputePreviewSpec(tapered, autoLaneWidth: 3.2f, u0: 0.5f, u1: 1.0f);
            Check(Math.Abs(specSecondHalf.Rail2StartOff - 1.70f) < 1e-3f && Math.Abs(specSecondHalf.Rail2EndOff - 2.20f) < 1e-3f,
                $"Tapered preview interpolates second half [1.70m -> 2.20m] (got [{specSecondHalf.Rail2StartOff:0.00} -> {specSecondHalf.Rail2EndOff:0.00}])");

            // 3. ShutoShoulderHatch honors FlipSide + EndLaneWidth taper
            var shoulder = new LineStyle { Kind = LineStyleKind.ShutoShoulderHatch, CrosswalkLength = 1.0f, EndLaneWidth = 2.5f, FlipSide = true };
            var specShoulder = LineMeshGenerator.ComputePreviewSpec(shoulder);
            Check(specShoulder.HasSideRails && !specShoulder.HasSecondRail &&
                  Math.Abs(specShoulder.Rail1StartOff - (-1.0f)) < 1e-3f && Math.Abs(specShoulder.Rail1EndOff - (-2.5f)) < 1e-3f,
                $"Flipped ShutoShoulderHatch previews single tapered rail [-1.00 -> -2.50m] (got [{specShoulder.Rail1StartOff:0.00} -> {specShoulder.Rail1EndOff:0.00}])");

            // 4. SampleTaperedOffsetCurve linearly shifts straight +Z curve from X=+1.0 at start to X=+2.5 at end
            var straight = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 20));
            var tPts = LineMeshGenerator.SampleTaperedOffsetCurve(straight, 1.0f, 2.5f, 2.0f, 0.05f);
            Check(tPts.Count >= 3 && Math.Abs(tPts[0].X - 1.0f) < 1e-3f && Math.Abs(tPts[tPts.Count - 1].X - 2.5f) < 1e-3f,
                $"SampleTaperedOffsetCurve smoothly tapers endpoints ({tPts[0].X:0.00}m -> {tPts[tPts.Count - 1].X:0.00}m)");
        }

        private static void TestHybridJunctionEdgeSerializationAndKey()
        {
            // Verify Hybrid (Node + attached Edge(s)) generates deterministic H_ key, exports NodeCentersXYZ + EdgeCentersXYZ,
            // and allows a cross-seam gore polygon to close seamlessly when interior mouth boundary is omitted!
            var ws = new JunctionWorkspace
            {
                Center = new Vec3(10, 12, 20),
                Radius = 35f,
                IsHybridCluster = true,
                IsRoadSegment = false
            };
            ws.NodeCenters.Add(new Vec3(10, 12, 20));
            ws.SegmentCenters.Add(new Vec3(6, 12, 34));
            ws.SegmentCenters.Add(new Vec3(14, 12, 34));
            ws.Key = JunctionStoreCodec.BuildKey(ws.Center, 5, isCluster: false, isRoadSegment: false, isHybrid: true);
            Check(ws.Key.StartsWith("H_", StringComparison.Ordinal),
                $"Hybrid workspace uses distinct H_ key prefix ({ws.Key})");

            SavedJunctionDto dto = JunctionStoreCodec.Export(ws);
            Check(dto.IsHybridCluster && dto.NodeCentersXYZ.Count == 3 && dto.EdgeCentersXYZ.Count == 6,
                $"Hybrid export preserves NodeCentersXYZ(3) & EdgeCentersXYZ(6) (hybrid={dto.IsHybridCluster}, nodes={dto.NodeCentersXYZ.Count}, edges={dto.EdgeCentersXYZ.Count})");

            // Cross-seam gore test: bottom chord at Z=0 (node), top left/right lines meet at apex (0, 22) inside attached edge with NO blocking seam chord at Z=15!
            var crossWs = new JunctionWorkspace { Key = "H_test", Center = Vec3.Zero, Radius = 30f, IsHybridCluster = true };
            crossWs.Curves.Add(new MarkingCurve { Id = "mouth_bot", IsBoundary = true, IsStraight = true, Geometry = CubicBezier.Straight(new Vec3(-4, 12, 0), new Vec3(4, 12, 0)) });
            var cL = new MarkingCurve { Id = "c_l", Geometry = CubicBezier.Straight(new Vec3(-4, 12, 0), new Vec3(0, 12, 22)) };
            var cR = new MarkingCurve { Id = "c_r", Geometry = CubicBezier.Straight(new Vec3(4, 12, 0), new Vec3(0, 12, 22)) };
            cL.Rules.Add(new CurveRule { Id = "r1", Style = new LineStyle { Kind = LineStyleKind.Solid } });
            cR.Rules.Add(new CurveRule { Id = "r2", Style = new LineStyle { Kind = LineStyleKind.Solid } });
            crossWs.Curves.Add(cL);
            crossWs.Curves.Add(cR);

            var hits = PlanarTopology.FindAllIntersections(crossWs.Curves);
            var faces = PlanarTopology.ExtractEnclosedFaces(crossWs.Curves, hits);
            EnclosedFace unifiedGore = PlanarTopology.PickFaceAt(faces, new Vec2(0f, 10f));
            Check(faces.Count == 1 && unifiedGore != null && Math.Abs(unifiedGore.Area - 88f) < 1.5f,
                $"Cross-seam hybrid gore forms 1 unified enclosed face spanning node + edge (faces={faces.Count}, area={unifiedGore?.Area ?? 0f:0.0} m^2)");
        }

        private static void TestApplyStyleToMultiRuleAndEmptyRuleId()
        {
            var ws = new JunctionWorkspace { Key = "test_style_apply", Center = Vec3.Zero, Radius = 40f };
            // 1. CAD-trimmed multi-rule curve (stub Rules[0] + 2 visible segments Rules[1], Rules[2]) with EMPTY SelectedRuleId
            var multi = new MarkingCurve { Id = "c_multi", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 30)) };
            multi.Rules.Add(new CurveRule { Id = "r_stub", FromT = 0.00f, ToT = 0.02f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            multi.Rules.Add(new CurveRule { Id = "r_mid", FromT = 0.25f, ToT = 0.55f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            multi.Rules.Add(new CurveRule { Id = "r_tail", FromT = 0.70f, ToT = 1.00f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            ws.Curves.Add(multi);

            string ruleId = ""; // Simulate desynced empty SelectedRuleId (e.g. after entering BendHandle)
            var updated = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.60f, LateralOffset = 2.90f };
            bool ok = ws.ApplyStyleToSelection("c_multi", ref ruleId, null, singleRuleOnly: false, updated);
            Check(ok && ruleId == "r_stub" &&
                  Math.Abs(multi.Rules[0].Style.Width - 0.60f) < 1e-4f &&
                  Math.Abs(multi.Rules[1].Style.Width - 0.60f) < 1e-4f &&
                  Math.Abs(multi.Rules[2].Style.LateralOffset - 2.90f) < 1e-4f,
                $"ApplyStyleToSelection repairs empty RuleId and updates all 3 CAD-trimmed rules (ruleId={ruleId}, r2.W={multi.Rules[1].Style.Width:0.00}, r3.Off={multi.Rules[2].Style.LateralOffset:0.00})");

            // 2. Explicit RuleSegment mode (singleRuleOnly=true) only modifies the targeted rule
            string midId = "r_mid";
            var dashed = new LineStyle { Kind = LineStyleKind.Dashed, Width = 0.30f, LateralOffset = 0f };
            bool okSingle = ws.ApplyStyleToSelection("c_multi", ref midId, null, singleRuleOnly: true, dashed);
            Check(okSingle &&
                  multi.Rules[1].Style.Kind == LineStyleKind.Dashed &&
                  multi.Rules[0].Style.Kind == LineStyleKind.Solid &&
                  multi.Rules[2].Style.Kind == LineStyleKind.Solid,
                "RuleSegment singleRuleOnly updates only the targeted sub-rule without clobbering siblings");

            // 3. Multi-segment StrokeGroup with multi-rule segments updates all rules across all segments
            var sgA = new MarkingCurve { Id = "c_sgA", StrokeGroupId = "sg_1", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 15)) };
            sgA.Rules.Add(new CurveRule { Id = "r_a1", FromT = 0f, ToT = 0.4f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.16f } });
            sgA.Rules.Add(new CurveRule { Id = "r_a2", FromT = 0.6f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.16f } });
            var sgB = new MarkingCurve { Id = "c_sgB", StrokeGroupId = "sg_1", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 15), new Vec3(0, 0, 30)) };
            sgB.Rules.Add(new CurveRule { Id = "r_b1", FromT = 0f, ToT = 1f, Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.16f } });
            ws.Curves.Add(sgA);
            ws.Curves.Add(sgB);

            string sgRuleId = "stale_id";
            var wideSg = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.45f, LateralOffset = 1.25f };
            bool okSg = ws.ApplyStyleToSelection("c_sgA", ref sgRuleId, new[] { "c_sgA", "c_sgB" }, singleRuleOnly: false, wideSg);
            Check(okSg && sgRuleId == "r_a1" &&
                  Math.Abs(sgA.Rules[1].Style.Width - 0.45f) < 1e-4f &&
                  Math.Abs(sgB.Rules[0].Style.LateralOffset - 1.25f) < 1e-4f,
                $"StrokeGroup ApplyStyleToSelection updates all multi-rule segments despite stale RuleId (a2.W={sgA.Rules[1].Style.Width:0.00}, b1.Off={sgB.Rules[0].Style.LateralOffset:0.00})");
        }

        private static void TestUniqueIdAllocationAndDuplicateSaveHealing()
        {
            // 1. After reloading a saved junction containing c_1..c_5 & r_2..r_6, AllocateId with seq=1 must NEVER collide!
            var ws = new JunctionWorkspace { Key = "test_id_alloc", Center = Vec3.Zero, Radius = 30f };
            for (int i = 1; i <= 5; i += 2)
            {
                var c = new MarkingCurve { Id = $"c_{i}", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(i, 0, 0), new Vec3(i, 0, 10)) };
                c.Rules.Add(new CurveRule { Id = $"r_{i + 1}", Style = new LineStyle { Kind = LineStyleKind.Solid } });
                ws.Curves.Add(c);
            }
            int restartedSeq = 1;
            string newCurveId = ws.AllocateId("c", ref restartedSeq);
            string newRuleId = ws.AllocateId("r", ref restartedSeq);
            Check(!ws.IsIdUsed(newCurveId) && !ws.IsIdUsed(newRuleId) && newCurveId != "c_1" && newCurveId != "c_3" && newCurveId != "c_5",
                $"AllocateId with restarted seq=1 skips all loaded IDs ({newCurveId}, {newRuleId})");

            // 2. Simulate an already-corrupted legacy save with duplicate c_5 + r_6 IDs alongside an existing gore filler!
            var legacy = new JunctionWorkspace { Key = "test_dup_heal", Center = Vec3.Zero, Radius = 30f };
            legacy.Curves.Add(new MarkingCurve { Id = "mouth_top", IsBoundary = true, IsStraight = true, Geometry = CubicBezier.Straight(new Vec3(-6, 0, 20), new Vec3(6, 0, 20)) });
            var goreLeft = new MarkingCurve { Id = "c_5", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(-3, 0, 20)) };
            goreLeft.Rules.Add(new CurveRule { Id = "r_6", Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            var goreRight = new MarkingCurve { Id = "c_7", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(3, 0, 20)) };
            goreRight.Rules.Add(new CurveRule { Id = "r_8", Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            // Duplicate c_5 / r_6 drawn in a later session on the left lane!
            var outerLeft = new MarkingCurve { Id = "c_5", UseFixedGeometry = true, Geometry = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(-6, 0, 20)) };
            outerLeft.Rules.Add(new CurveRule { Id = "r_6", Style = new LineStyle { Kind = LineStyleKind.Solid, Width = 0.20f } });
            legacy.Curves.Add(goreLeft);
            legacy.Curves.Add(goreRight);
            legacy.Curves.Add(outerLeft);

            // Round-trip through SavedJunctionDto -> ApplyToWorkspace must automatically heal duplicate IDs!
            SavedJunctionDto snap = JunctionStoreCodec.Export(legacy);
            var live = new JunctionWorkspace { Key = "test_dup_heal", Center = Vec3.Zero, Radius = 30f };
            live.Curves.Add(new MarkingCurve { Id = "mouth_top", IsBoundary = true, IsStraight = true, Geometry = CubicBezier.Straight(new Vec3(-6, 0, 20), new Vec3(6, 0, 20)) });
            JunctionStoreCodec.ApplyToWorkspace(snap, live);

            var userCurves = live.Curves.FindAll(c => !c.IsBoundary);
            Check(userCurves.Count == 3 &&
                  userCurves[0].Id == "c_5" &&
                  userCurves[2].Id != "c_5" &&
                  userCurves[0].Rules[0].Id != userCurves[2].Rules[0].Id,
                $"ApplyToWorkspace auto-heals duplicate Curve/Rule IDs while preserving first c_5 (healed={userCurves[2].Id}/{userCurves[2].Rules[0].Id})");

            // After healing, DCEL keeps the narrow original gore (area=60 m^2) intact and does NOT explode into the left lane!
            var hits = PlanarTopology.FindAllIntersections(live.Curves);
            var faces = PlanarTopology.ExtractEnclosedFaces(live.Curves, hits);
            EnclosedFace goreFace = PlanarTopology.PickFaceAt(faces, new Vec2(0f, 14f));
            Check(goreFace != null && Math.Abs(goreFace.Area - 60f) < 1.5f,
                $"Healed duplicate-ID workspace preserves exact narrow gore face without expanding (area={goreFace?.Area ?? 0f:0.0} m^2)");
        }

        private static void TestStyleTemplateStore()
        {
            var list = new List<SavedStyleTemplate>();
            // 1. Save with custom name + blank-name fallback
            var t1 = StyleTemplateStore.SaveOrUpdate(list, "高速出口粗虚线", new LineStyle { Kind = LineStyleKind.ThickDashed, Width = 0.36f, DashLength = 3.0f }, out bool upd1);
            var t2 = StyleTemplateStore.SaveOrUpdate(list, "   ", new LineStyle { Kind = LineStyleKind.DoubleSolid, Color = MarkingColor.Yellow, Width = 0.16f }, out bool upd2);
            Check(t1 != null && !upd1 && t1.Name == "高速出口粗虚线" && t2 != null && !upd2 && t2.Name == "模板 2" && list.Count == 2,
                $"StyleTemplateStore saves custom & default-named templates (count={list.Count}, names={t1?.Name},{t2?.Name})");

            // 2. Saving with an existing name updates in place and promotes to top without duplicating
            var t1Upd = StyleTemplateStore.SaveOrUpdate(list, "高速出口粗虚线", new LineStyle { Kind = LineStyleKind.ThickDashed, Width = 0.45f, DashLength = 4.0f }, out bool upd3);
            Check(upd3 && list.Count == 2 && list[0].Id == t1.Id && Math.Abs(list[0].Style.Width - 0.45f) < 1e-4f,
                $"Saving same name overwrites in place without duplicates (count={list.Count}, topW={list[0].Style.Width:0.00})");

            // 3. Rename & delete work cleanly
            bool renamed = StyleTemplateStore.Rename(list, t2.Id, "主干道双黄线");
            bool deleted = StyleTemplateStore.Delete(list, t1.Id, out string delName);
            Check(renamed && deleted && delName == "高速出口粗虚线" && list.Count == 1 && list[0].Name == "主干道双黄线",
                $"Rename and delete work cleanly (remaining={list.Count}, name={list[0].Name})");
        }

        private static void TestVanillaRoundaboutRingAnchorsAndRouting()
        {
            // Simulate a real CS2 4-arm vanilla roundabout where Game.Net.Roundabout.m_Radius == OUTER radius (21m),
            // arms meet at r=21m, CarLanes circle at r=10.3m & 13.5m (w=3.2m), bike lane at 16.5m (w=2.0m),
            // and SecondaryLane divider sits at r=12.0m — true central island curb radius is ~8.7m!
            var ws = new JunctionWorkspace
            {
                Key = "test_rb",
                Center = Vec3.Zero,
                Radius = 25f,
                IsVanillaRoundabout = true,
                RoundaboutOuterRadius = 21.0f,
                RoundaboutInnerRadius = 0f
            };
            float[] armAngs = { -(float)Math.PI * 0.5f, 0f, (float)Math.PI * 0.5f, (float)Math.PI };
            for (int i = 0; i < 4; i++)
            {
                float a = armAngs[i];
                var seam = new Vec3((float)Math.Cos(a) * 21f, 0f, (float)Math.Sin(a) * 21f);
                var inward = new Vec2(-(float)Math.Cos(a), -(float)Math.Sin(a));
                ws.Arms.Add(new ArmInfo { ArmIndex = i, SeamCenter = seam, InwardDir = inward, TotalWidth = 10f });
                ws.Anchors.Add(new JunctionAnchor
                {
                    Id = $"a{i}_0_0",
                    Kind = AnchorKind.LaneDivider,
                    ArmIndex = i,
                    LaneSlot = 0,
                    Position = seam,
                    DefaultPosition = seam,
                    InwardDir = inward
                });
            }
            float k90 = (4f / 3f) * (float)Math.Tan(Math.PI / 8.0);
            CubicBezier MakeQ1Arc(float r) => new CubicBezier(
                new Vec3(r, 0, 0), new Vec3(r, 0, r * k90),
                new Vec3(r * k90, 0, r), new Vec3(0, 0, r));

            ws.ReferenceCurves.Add(new ReferenceCurve { Priority = 0, Curve = MakeQ1Arc(12.0f) });
            ws.ReferenceCurves.Add(new ReferenceCurve { Priority = 0, Curve = MakeQ1Arc(15.3f) });
            ws.LanePaths.Add(new LanePathHint { Width = 3.2f, IsRoundaboutRing = true, Curve = MakeQ1Arc(10.3f) });
            ws.LanePaths.Add(new LanePathHint { Width = 3.2f, IsRoundaboutRing = true, Curve = MakeQ1Arc(13.5f) });
            ws.LanePaths.Add(new LanePathHint { Width = 2.0f, IsRoundaboutRing = true, Curve = MakeQ1Arc(16.5f) });

            ws.PopulateVanillaRoundaboutRingAnchors(null);
            Check(Math.Abs(ws.RoundaboutInnerRadius - 8.7f) < 0.25f,
                $"ResolveVanillaRoundaboutRadii derives true inner island radius ~8.7m from live CarLanes (got {ws.RoundaboutInnerRadius:0.00}m, outer={ws.RoundaboutOuterRadius:0.0}m)");

            var ringAnchors = ws.Anchors.FindAll(a => a.Id != null && a.Id.StartsWith("rb_r", StringComparison.Ordinal));
            float minRingR = float.MaxValue, maxRingR = 0f;
            for (int i = 0; i < ringAnchors.Count; i++)
            {
                float r = ringAnchors[i].Position.XZ.Length;
                if (r < minRingR) minRingR = r;
                if (r > maxRingR) maxRingR = r;
            }
            Check(ringAnchors.Count >= 16 && minRingR >= 8.5f && maxRingR <= 18.0f,
                $"All roundabout ring anchors sit strictly on asphalt carriageway, NEVER on sidewalk/grass (count={ringAnchors.Count}, r=[{minRingR:0.0}..{maxRingR:0.0}m])");

            // Find two anchors 90° apart on the r=12.0m divider ring (East & North)
            JunctionAnchor eastRing = null, northRing = null;
            for (int i = 0; i < ringAnchors.Count; i++)
            {
                JunctionAnchor a = ringAnchors[i];
                float r = a.Position.XZ.Length;
                if (Math.Abs(r - 12.0f) > 0.35f) continue;
                if (a.Position.X > 10f && Math.Abs(a.Position.Z) < 1f) eastRing = a;
                if (a.Position.Z > 10f && Math.Abs(a.Position.X) < 1f) northRing = a;
            }
            Check(eastRing != null && northRing != null, "Extracted ring anchors align to exact 12.0m SecondaryLane divider at East & North");

            if (eastRing != null && northRing != null)
            {
                CubicBezier ringArc = ws.ConnectAnchors(eastRing.Position, eastRing.InwardDir, northRing.Position, northRing.InwardDir, 1f, 1f, out string src);
                float maxRadErr = 0f;
                for (int s = 0; s <= 16; s++)
                {
                    float r = ringArc.EvaluateXZ(s / 16f).Length;
                    maxRadErr = Math.Max(maxRadErr, Math.Abs(r - 12.0f));
                }
                Check(src == "环岛同心圆弧" && maxRadErr < 0.05f,
                    $"Same-ring 90° connection emits exact circular arc (src={src}, maxErr={maxRadErr:0.000}m)");
            }

            // South arm (0, -21) -> North arm (0, +21): skirts central island on RHT East carriageway (never cuts island, never leaves road!)
            JunctionAnchor southArm = ws.FindAnchor("a0_0_0");
            JunctionAnchor eastArm = ws.FindAnchor("a1_0_0");
            JunctionAnchor northArm = ws.FindAnchor("a2_0_0");
            CubicBezier snCurve = ws.ConnectAnchors(southArm.Position, southArm.InwardDir, northArm.Position, northArm.InwardDir, 1f, 1f, out string snSrc);
            float minSnR = float.MaxValue, maxSnR = 0f;
            for (int s = 0; s <= 20; s++)
            {
                float r = snCurve.EvaluateXZ(s / 20f).Length;
                minSnR = Math.Min(minSnR, r);
                maxSnR = Math.Max(maxSnR, r);
            }
            Vec2 midPt = snCurve.EvaluateXZ(0.5f);
            Check(minSnR >= ws.RoundaboutInnerRadius + 0.50f && maxSnR <= 21.05f && midPt.X > ws.RoundaboutInnerRadius && midPt.X < 18.0f,
                $"Opposite arm S->N skirts central island on carriageway (src={snSrc}, r=[{minSnR:0.0}..{maxSnR:0.0}m], midX={midPt.X:0.0}m)");

            // Adjacent arm East (+21, 0) -> South (0, -21): stays strictly INSIDE carriageway (never bulges onto grass!)
            CubicBezier esCurve = ws.ConnectAnchors(eastArm.Position, eastArm.InwardDir, southArm.Position, southArm.InwardDir, 1f, 1f, out string esSrc);
            float minEsR = float.MaxValue, maxEsR = 0f;
            for (int s = 0; s <= 20; s++)
            {
                float r = esCurve.EvaluateXZ(s / 20f).Length;
                minEsR = Math.Min(minEsR, r);
                maxEsR = Math.Max(maxEsR, r);
            }
            Check(minEsR >= ws.RoundaboutInnerRadius + 0.50f && maxEsR <= 21.05f,
                $"Adjacent arm E->S curves inside carriageway without grass bulge (src={esSrc}, r=[{minEsR:0.0}..{maxEsR:0.0}m])");

            // Arm-to-ring connection clears central island cleanly
            if (eastRing != null)
            {
                CubicBezier entryArc = ws.ConnectAnchors(southArm.Position, southArm.InwardDir, eastRing.Position, eastRing.InwardDir, 1f, 1f, out string entrySrc);
                float minEntryR = float.MaxValue;
                for (int s = 0; s <= 16; s++)
                    minEntryR = Math.Min(minEntryR, entryArc.EvaluateXZ(s / 16f).Length);
                Check(minEntryR >= ws.RoundaboutInnerRadius + 0.20f,
                    $"South arm -> East ring entry arc clears central island (src={entrySrc}, minR={minEntryR:0.00}m)");
            }

            // Exact CS2 EdgeNodeGeometry.m_MiddleRadius - 1.0f curb radius is preserved & SecondaryLane splice points are extracted
            var wsExact = new JunctionWorkspace
            {
                Key = "test_rb_exact",
                Center = Vec3.Zero,
                Radius = 25f,
                IsVanillaRoundabout = true,
                RoundaboutOuterRadius = 21.0f,
                RoundaboutInnerRadius = 8.2f // exact m_MiddleRadius (9.2) - 1.0f
            };
            for (int i = 0; i < 4; i++)
            {
                float a = armAngs[i];
                wsExact.Arms.Add(new ArmInfo { ArmIndex = i, SeamCenter = new Vec3((float)Math.Cos(a) * 21f, 0f, (float)Math.Sin(a) * 21f), InwardDir = new Vec2(-(float)Math.Cos(a), -(float)Math.Sin(a)), TotalWidth = 10f });
            }
            wsExact.LanePaths.Add(new LanePathHint { Width = 3.2f, IsRoundaboutRing = true, Curve = MakeQ1Arc(11.5f) });
            // Add a SecondaryLane splice curve ending at 22.5° on r=14.2m (distinct from 0°/45° ring angles!)
            double ang22 = Math.PI / 8.0;
            Vec3 splicePt = new Vec3((float)Math.Cos(ang22) * 14.2f, 0f, (float)Math.Sin(ang22) * 14.2f);
            wsExact.ReferenceCurves.Add(new ReferenceCurve { Priority = 0, Curve = CubicBezier.Straight(new Vec3(20f, 0f, 3f), splicePt) });
            wsExact.PopulateVanillaRoundaboutRingAnchors(null);
            bool hasCurb = wsExact.Anchors.Exists(a => a.Id.StartsWith("rb_r0_", StringComparison.Ordinal) && Math.Abs(a.Position.XZ.Length - 8.34f) < 0.2f);
            bool hasSplice = wsExact.Anchors.Exists(a => a.Id.StartsWith("rb_s", StringComparison.Ordinal) && Vec2.Distance(a.Position.XZ, splicePt.XZ) < 0.25f);
            Check(Math.Abs(wsExact.RoundaboutInnerRadius - 8.2f) < 0.01f && hasCurb && hasSplice,
                $"Preserves exact m_MiddleRadius-1.0 curb ring (r=8.34m) and extracts SecondaryLane splice anchor (curb={hasCurb}, splice={hasSplice})");

            // Wide 6m unmarked dark-asphalt carriageway (inner curb 8.5m -> bike border 14.5m) auto-subdivides into mid-lane divider ring + gore anchors + 1-click AutoSkeleton gores!
            var wsWide = new JunctionWorkspace
            {
                Key = "test_rb_subdiv",
                Center = Vec3.Zero,
                Radius = 25f,
                IsVanillaRoundabout = true,
                RoundaboutOuterRadius = 21.0f,
                RoundaboutInnerRadius = 8.5f
            };
            for (int i = 0; i < 4; i++)
            {
                float a = armAngs[i];
                var seam = new Vec3((float)Math.Cos(a) * 21f, 0f, (float)Math.Sin(a) * 21f);
                var inward = new Vec2(-(float)Math.Cos(a), -(float)Math.Sin(a));
                wsWide.Arms.Add(new ArmInfo { ArmIndex = i, SeamCenter = seam, InwardDir = inward, TotalWidth = 10f, IncomingLaneSlots = { 0 }, OutgoingLaneSlots = { 1 } });
                wsWide.Anchors.Add(new JunctionAnchor { Id = $"a{i}_0_1", Kind = AnchorKind.LaneDivider, ArmIndex = i, LaneSlot = 1, Position = seam, DefaultPosition = seam, InwardDir = inward, IsIncoming = true, IsOutgoing = true });
            }
            wsWide.ReferenceCurves.Add(new ReferenceCurve { Priority = 0, Curve = MakeQ1Arc(14.5f) });
            wsWide.ReferenceCurves.Add(new ReferenceCurve { Priority = 0, Curve = MakeQ1Arc(16.5f) });
            wsWide.PopulateVanillaRoundaboutRingAnchors(null);
            bool hasMidAsphaltRing = wsWide.Anchors.Exists(a => a.Id.StartsWith("rb_r", StringComparison.Ordinal) && Math.Abs(a.Position.XZ.Length - 11.57f) < 0.35f);
            bool hasGoreFlanks = wsWide.Anchors.Exists(a => a.Id == "rb_g0_L") && wsWide.Anchors.Exists(a => a.Id == "rb_g0_R");
            Check(hasMidAsphaltRing && hasGoreFlanks,
                $"Auto-subdivides 6m unmarked asphalt into mid-lane ring (~11.57m) & arm gore flank anchors (mid={hasMidAsphaltRing}, gores={hasGoreFlanks})");

            AutoSkeleton.Generate(wsWide, clearExisting: true);
            Check(wsWide.Fillers.Count >= 4 && wsWide.Curves.Count >= 20,
                $"1-click roundabout AutoSkeleton emits concentric rings + 4 hatched entry gore triangles (curves={wsWide.Curves.Count}, fillers={wsWide.Fillers.Count})");
        }

        private static void TestDiagonalExitArrows()
        {
            var surface = new SurfaceField(0f);
            SymbolKind[] kinds =
            {
                SymbolKind.ArrowDiagonalRight,
                SymbolKind.ArrowDiagonalLeft,
                SymbolKind.ArrowStraightDiagonalRight,
                SymbolKind.ArrowStraightDiagonalLeft
            };

            foreach (SymbolKind kind in kinds)
            {
                var set = new JunctionMeshSet();
                var sym = new MarkingSymbol
                {
                    Id = "diag_" + (int)kind,
                    Kind = kind,
                    Color = MarkingColor.White,
                    Position = Vec3.Zero,
                    YawRad = 0f,
                    Width = 1.6f,
                    Length = 3.5f
                };
                SymbolMeshGenerator.EmitSymbol(sym, null, surface, set);
                MeshData mesh = set.GetOrCreate(MarkingColor.White);
                float minX = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
                for (int i = 0; i < mesh.Positions.Count; i++)
                {
                    Vec3 v = mesh.Positions[i];
                    if (v.X < minX) minX = v.X;
                    if (v.X > maxX) maxX = v.X;
                    if (v.Z > maxZ) maxZ = v.Z;
                }
                bool isRight = kind == SymbolKind.ArrowDiagonalRight || kind == SymbolKind.ArrowStraightDiagonalRight;
                bool dirOk = isRight ? (maxX > 0.55f && maxZ > 1.4f) : (minX < -0.55f && maxZ > 1.4f);
                Check(mesh.Indices.Count >= 60 && dirOk,
                    $"{kind} emits crisp 45° diagonal mesh (tris={mesh.Indices.Count / 3}, x=[{minX:0.00}..{maxX:0.00}], maxZ={maxZ:0.00})");
            }

            // Evenly spaced lane arrow placement: straight 60m segment split x4 -> 7.5, 22.5, 37.5, 52.5m
            var straight60 = CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 60));
            var straightPlaced = SymbolMeshGenerator.ComputeEvenlySpacedAlongCurve(straight60, 4, 0f);
            bool straightOk = straightPlaced.Count == 4 &&
                              Math.Abs(straightPlaced[0].Position.Z - 7.5f) < 0.05f &&
                              Math.Abs(straightPlaced[1].Position.Z - 22.5f) < 0.05f &&
                              Math.Abs(straightPlaced[2].Position.Z - 37.5f) < 0.05f &&
                              Math.Abs(straightPlaced[3].Position.Z - 52.5f) < 0.05f;
            Check(straightOk, $"Straight 60m lane split x4 lands at exact 7.5/22.5/37.5/52.5m ({straightPlaced[0].Position.Z:0.0}/{straightPlaced[3].Position.Z:0.0})");

            // Curved 90° quarter-circle ramp (r=30m) split x3 -> equal arc spacing & tangent rotates smoothly along curve
            float k90 = (4f / 3f) * (float)Math.Tan(Math.PI / 8.0);
            var rampArc = new CubicBezier(
                new Vec3(0, 0, 0), new Vec3(0, 0, 30f * k90),
                new Vec3(30f - 30f * k90, 0, 30f), new Vec3(30f, 0, 30f));
            var arcPlaced = SymbolMeshGenerator.ComputeEvenlySpacedAlongCurve(rampArc, 3, 0f);
            float d01 = Vec2.Distance(arcPlaced[0].Position.XZ, arcPlaced[1].Position.XZ);
            float d12 = Vec2.Distance(arcPlaced[1].Position.XZ, arcPlaced[2].Position.XZ);
            float yawDeg0 = arcPlaced[0].YawRad * (float)(180.0 / Math.PI);
            float yawDeg1 = arcPlaced[1].YawRad * (float)(180.0 / Math.PI);
            float yawDeg2 = arcPlaced[2].YawRad * (float)(180.0 / Math.PI);
            Check(arcPlaced.Count == 3 && Math.Abs(d01 - d12) < 0.15f &&
                  Math.Abs(yawDeg0 - 15f) < 2f && Math.Abs(yawDeg1 - 45f) < 2f && Math.Abs(yawDeg2 - 75f) < 2f,
                $"Curved 90° ramp split x3 has equal spacing (d01={d01:0.0}m, d12={d12:0.0}m) & follows tangent ({yawDeg0:0}°/{yawDeg1:0}°/{yawDeg2:0}°)");
        }

        private static void TestDeletedCurvesLeaveNoPoints()
        {
            var ws = new JunctionWorkspace();
            void Point(string id, AnchorKind kind) => ws.Anchors.Add(new JunctionAnchor { Id = id, Kind = kind, ArmIndex = -1 });
            Point("a0_1_0", AnchorKind.RoadEdge);
            Point("fp_1", AnchorKind.FreePoint);
            Point("fp_2", AnchorKind.FreePoint);
            Point("fp_old", AnchorKind.FreePoint);
            ws.Curves.Add(new MarkingCurve { Id = "c_1", StartAnchorId = "a0_1_0", EndAnchorId = "fp_1" });
            ws.Curves.Add(new MarkingCurve { Id = "c_2", StartAnchorId = "fp_1", EndAnchorId = "fp_2" });
            ws.Curves.Add(new MarkingCurve { Id = "bnd_1", IsBoundary = true });

            int first = ws.RemoveCurves(c => c.Id == "c_2");
            Check(first == 1 && ws.FindAnchor("fp_2") == null && ws.FindAnchor("fp_1") != null && ws.FindAnchor("fp_old") != null,
                "Deleting a line removes only the points no other line uses");
            ws.RemoveCurves(c => true);
            Check(ws.FindAnchor("fp_1") == null && ws.FindAnchor("a0_1_0") != null && ws.FindCurve("bnd_1") != null,
                "Deleting lines keeps road anchors and boundaries");
            Check(ws.CountUnusedPoints() == 1 && ws.RemoveUnusedPoints() == 1 && ws.Anchors.Count == 1,
                "Reset clears points left behind by older versions");
        }

        private static void TestEndCutsKeepOthers()
        {
            string Show(System.Collections.Generic.List<Vec2> l) => string.Join(" ", l.ConvertAll(v => $"{v.X:0.00}-{v.Z:0.00}"));
            var spans = new System.Collections.Generic.List<Vec2>();
            Check(SeamCut.AddEndCuts(spans, 0f, 0.9f) && Show(spans) == "0.90-1.00", "End cut goes back on a line that lost it");
            Check(!SeamCut.AddEndCuts(spans, 0f, 0.9f) && spans.Count == 1, "A cut that is still there is left alone");
            spans = new System.Collections.Generic.List<Vec2> { new Vec2(0.3f, 0.5f) };
            Check(SeamCut.AddEndCuts(spans, 0.1f, 0.9f) && Show(spans) == "0.00-0.10 0.30-0.50 0.90-1.00", "Another mod's cut in the middle is kept");
            spans = new System.Collections.Generic.List<Vec2> { new Vec2(0.8f, 0.95f) };
            Check(SeamCut.AddEndCuts(spans, 0f, 0.9f) && Show(spans) == "0.80-1.00", "Overlapping cuts are joined");
            spans.Clear();
            Check(SeamCut.AddEndCuts(spans, 1f, 1f) && Show(spans) == "0.00-1.00", "A piece entirely past the seam is cut whole");
        }

        private static void TestYieldBars()
        {
            // Stop-yield / slow-yield must paint exactly what the double solid / double dashed rules paint at the same sizes
            var seam = CubicBezier.Straight(new Vec3(0f, 0f, 0f), new Vec3(7f, 0f, 0f));
            float Area(LineStyleKind k, out float halfSpan)
            {
                var set = new JunctionMeshSet();
                LineMeshGenerator.EmitRule(seam, 0f, 1f, new LineStyle { Kind = k, Width = 0.20f, DoubleGap = 0.20f, DashLength = 0.60f, GapLength = 0.30f }, null, set);
                halfSpan = 0f;
                MeshData mesh = set.GetOrCreate(MarkingColor.White);
                foreach (Vec3 v in mesh.Positions) halfSpan = Math.Max(halfSpan, Math.Abs(v.Z));
                float area = 0f;
                for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
                {
                    Vec3 a = mesh.Positions[mesh.Indices[i]], b = mesh.Positions[mesh.Indices[i + 1]], c = mesh.Positions[mesh.Indices[i + 2]];
                    area += Math.Abs((b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X)) * 0.5f;
                }
                return area;
            }
            float solid = Area(LineStyleKind.StopYield, out float s0);
            float dashed = Area(LineStyleKind.SlowYield, out float s1);
            Check(Math.Abs(solid - 2.8f) < 0.05f && Math.Abs(solid - Area(LineStyleKind.DoubleSolid, out _)) < 0.001f && Math.Abs(s0 - 0.30f) < 0.01f, "Stop-yield paints two solid bars");
            Check(Math.Abs(dashed - 1.92f) < 0.05f && Math.Abs(dashed - Area(LineStyleKind.DoubleDashed, out _)) < 0.001f && Math.Abs(s1 - 0.30f) < 0.01f, "Slow-yield paints two dashed bars");
            Check((int)LineStyleKind.ShutoShoulderHatch == 19 && (int)LineStyleKind.StopYield == 20 && (int)LineStyleKind.SlowYield == 21, "New line kinds are appended, saved numbers unchanged");
        }

        private static void TestSeamCut()
        {
            // Road runs along +Z into a junction, seam slants from (-6, 0) to (6, 8): z = 4 + x * 2/3
            Vec2 a = new Vec2(-6, 0), b = new Vec2(6, 8), into = new Vec2(0, 1);
            CubicBezier Line(float x, float z0, float z1) => CubicBezier.Straight(new Vec3(x, 0, z0), new Vec3(x, 0, z1));

            bool cut = SeamCut.TryCompute(Line(-3, -50, 5), a, b, into, out bool atStart, out float t);
            float z = Line(-3, -50, 5).EvaluateXZ(t).Z;
            Check(cut && !atStart && Math.Abs(z - 2f) < 0.01f, $"Lane line past a slanted seam is cut on the seam (z={z:0.000}, expected 2)");
            cut = SeamCut.TryCompute(Line(-3, 5, -50), a, b, into, out atStart, out t);
            z = Line(-3, 5, -50).EvaluateXZ(t).Z;
            Check(cut && atStart && Math.Abs(z - 2f) < 0.01f, "Same cut when the line runs the other way");
            Check(!SeamCut.TryCompute(Line(3, -50, 5), a, b, into, out _, out _), "A line that stops short of the seam is left alone");
            Check(SeamCut.TryCompute(Line(-3, 2.5f, 5), a, b, into, out atStart, out t) && t == (atStart ? 1f : 0f), "A piece entirely past the seam is hidden");
            var stopLine = CubicBezier.Straight(new Vec3(-6, 0, 4), new Vec3(6, 0, 4));
            Check(!SeamCut.TryCompute(stopLine, a, b, into, out _, out _), "Stop lines across the road are not cut");
            var loop = new CubicBezier(new Vec3(-3, 0, 1), new Vec3(-3, 0, -80), new Vec3(60, 0, -80), new Vec3(60, 0, 90));
            Check(!SeamCut.TryCompute(loop, a, b, into, out _, out _), "A road that bends back across the seam line far away is not cut");
        }

        private static void TestRaisedCurbIsSolid()
        {
            // Back faces are culled, so a wall facing inward shows as a hollow curb. Check straight, left-hand and right-hand curves.
            var curves = new[]
            {
                CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(3, 0, 20)),
                new CubicBezier(new Vec3(0, 0, 0), new Vec3(0, 0, 8), new Vec3(6, 0, 12), new Vec3(12, 0, 12)),
                new CubicBezier(new Vec3(0, 0, 0), new Vec3(0, 0, 8), new Vec3(-6, 0, 12), new Vec3(-12, 0, 12))
            };
            int walls = 0, inwardFaces = 0, inwardNormals = 0;
            foreach (CubicBezier curve in curves)
            {
                var set = new JunctionMeshSet();
                LineMeshGenerator.EmitRule(curve, 0f, 1f, new LineStyle { Kind = LineStyleKind.RaisedCurb3D, Color = MarkingColor.White }, null, set);
                MeshData mesh = set.ByColor[MarkingColor.Concrete];
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    int ia = mesh.Indices[i];
                    Vec3 a = mesh.Positions[ia], b = mesh.Positions[mesh.Indices[i + 1]], c = mesh.Positions[mesh.Indices[i + 2]];
                    Vec3 face = Vec3.Cross(b - a, c - a).Normalized();
                    if (Math.Abs(face.Y) > 0.5f) continue;
                    Vec2 mid = (a.XZ + b.XZ + c.XZ) * (1f / 3f);
                    float t = curve.ClosestT(mid, 64);
                    Vec2 outward = mid - curve.EvaluateXZ(t);
                    if (outward.Length < 0.05f) continue; // end caps
                    walls++;
                    if (Vec2.Dot(face.XZ, outward) <= 0f) inwardFaces++;
                    if (Vec2.Dot(mesh.Normals[ia].XZ, outward) <= 0f) inwardNormals++;
                }
            }
            foreach (float height in new[] { 0.12f, 0.25f, 0.60f })
            {
                var set = new JunctionMeshSet();
                LineMeshGenerator.EmitRule(curves[1], 0f, 1f, new LineStyle { Kind = LineStyleKind.RaisedCurb3D, Color = MarkingColor.White, Width = 0.65f, CurbHeight = height }, null, set);
                set.ByColor[MarkingColor.Concrete].ComputeBounds(out Vec3 min, out Vec3 max);
                Check(Math.Abs(max.Y - height) < 0.001f && min.Y < 0f, $"3D curb height follows the slider ({height:0.00} m, got {max.Y:0.000})");
            }
            Check(walls > 40 && inwardFaces == 0 && inwardNormals == 0,
                $"3D curb side walls face outward (walls={walls}, inward faces={inwardFaces}, inward normals={inwardNormals})");
        }

        private static void TestChevronArrowWidth()
        {
            // Widest white point near the lane centre, i.e. the wing span; the borders sit outside the arrows
            float Span(LineStyle st)
            {
                var o = new JunctionMeshSet();
                LineMeshGenerator.EmitRule(CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 12)), 0f, 1f, st, null, o, 0f);
                float inner = st.CrosswalkLength * 0.5f - st.Width;
                float w = 0f;
                foreach (Vec3 p in o.ByColor[MarkingColor.White].Positions)
                    if (Math.Abs(p.X) < inner - 0.001f) w = Math.Max(w, Math.Abs(p.X) * 2f);
                return w;
            }
            LineStyle Lane(float arrow) => new LineStyle { Kind = LineStyleKind.ShutoChevronLane, Color = MarkingColor.ShutoTerracotta, CrosswalkLength = 3.2f, Width = 0.22f, GapLength = 4.2f, ArrowWidth = arrow };

            Check(Math.Abs(Span(Lane(0f)) - 2.76f * 0.72f) < 0.01f, $"Auto chevron width is unchanged ({Span(Lane(0f)):0.00} m)");
            Check(Math.Abs(Span(Lane(1.2f)) - 1.2f) < 0.01f, $"Chevron follows the chosen width ({Span(Lane(1.2f)):0.00} m)");
            var wide = new JunctionMeshSet();
            LineMeshGenerator.EmitRule(CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 12)), 0f, 1f, Lane(9f), null, wide, 0f);
            Check(wide.ByColor[MarkingColor.White].Positions.TrueForAll(p => Math.Abs(p.X) < 1.61f), "Oversized chevrons stay inside the lane");

            // Old saves have no ArrowWidth; undo, copy and templates all go through Clone
            var old = System.Text.Json.JsonSerializer.Deserialize<LineStyle>("{\"Kind\":14,\"Width\":0.22}", new System.Text.Json.JsonSerializerOptions { IncludeFields = true });
            Check(old.ArrowWidth == 0f && Lane(1.2f).Clone().ArrowWidth == 1.2f, "Old saves load with auto width; copies keep a chosen width");
        }

        private static void TestMeshBudgetAndDashPhase()
        {
            // Tapered dashed blocks use the same phase direction as constant-width ones (a stroke mixing both must not jump at the seam)
            List<float> DashEdges(float endWidth, float phase)
            {
                var o = new JunctionMeshSet();
                var st = new LineStyle { Kind = LineStyleKind.ShutoBlockLane, Width = 0.42f, DashLength = 0.9f, GapLength = 1.05f, CrosswalkLength = 3.2f, EndLaneWidth = endWidth };
                LineMeshGenerator.EmitRule(CubicBezier.Straight(new Vec3(0, 0, 0), new Vec3(0, 0, 8)), 0f, 1f, st, null, o, phase);
                var zs = new List<float>();
                foreach (Vec3 p in o.ByColor[MarkingColor.White].Positions)
                    if (p.X > 0f && !zs.Exists(z => Math.Abs(z - p.Z) < 0.02f)) zs.Add(p.Z);
                zs.Sort();
                return zs;
            }
            foreach (float phase in new[] { 0f, 0.5f, 1.2f })
            {
                List<float> flat = DashEdges(0f, phase), taper = DashEdges(3.6f, phase);
                // Constant-width dashes may carry extra points inside a dash; every tapered dash end must exist there too
                bool same = taper.Count > 4 && taper.TrueForAll(z => flat.Exists(f => Math.Abs(f - z) < 0.04f));
                Check(same, $"Tapered dashes line up with constant-width dashes at phase {phase:0.0}");
            }

            // Sharp gore with a long straight side, sampled every 0.5 m like a real enclosed face
            var gore = new List<Vec2>();
            for (int i = 0; i < 120; i++) gore.Add(new Vec2(0f, 60f - i * 0.5f));
            var arc = new CubicBezier(new Vec3(0f, 0f, 0f), new Vec3(1f, 0f, 20f), new Vec3(14f, 0f, 30f), new Vec3(0f, 0f, 60f));
            for (int i = 0; i < 120; i++) gore.Add(arc.EvaluateXZ(i / 120f));
            if (PlanarTopology.SignedArea(gore) < 0f) gore.Reverse();

            List<Vec2> thin = FillerMeshGenerator.SimplifyClosed(FillerMeshGenerator.CleanCCW(gore), FillerMeshGenerator.BoundaryTolerance);
            float a0 = PlanarTopology.SignedArea(gore), a1 = PlanarTopology.SignedArea(thin);
            Check(thin.Count < 60 && Math.Abs(a1 - a0) < a0 * 0.005f, $"SimplifyClosed thins {gore.Count} -> {thin.Count} points, area {a0:0.0} -> {a1:0.0} m^2");

            var goreSet = new JunctionMeshSet();
            FillerMeshGenerator.EmitFiller(
                new AreaFiller { Kind = FillerKind.Hatch, Color = MarkingColor.Yellow, StripeWidth = 0.45f, StripeSpacing = 1.2f, AngleDeg = 45f, DrawBorder = true, BorderColor = MarkingColor.White, BorderWidth = 0.2f },
                gore, 0f, null, goreSet);
            MeshData border = goreSet.ByColor[MarkingColor.White];
            bool Covered(Vec2 p)
            {
                for (int i = 0; i + 2 < border.Indices.Count; i += 3)
                {
                    Vec2 a = border.Positions[border.Indices[i]].XZ, b = border.Positions[border.Indices[i + 1]].XZ, c = border.Positions[border.Indices[i + 2]].XZ;
                    float s0 = Vec2.Cross(b - a, p - a), s1 = Vec2.Cross(c - b, p - b), s2 = Vec2.Cross(a - c, p - c);
                    if ((s0 >= 0f && s1 >= 0f && s2 >= 0f) || (s0 <= 0f && s1 <= 0f && s2 <= 0f)) return true;
                }
                return false;
            }
            bool full = true;
            for (float z = 5f; z <= 55f; z += 0.5f)
                full &= Covered(new Vec2(0.02f, z)) && Covered(new Vec2(0.18f, z));
            Check(full, "Border keeps its full width along the long straight side of a sharp gore");
            Check(goreSet.TotalVertices < a0 * 40f, $"Hatched gore stays within the vertex budget ({goreSet.TotalVertices} verts for {a0:0} m^2)");

            // A diagonal 2 km corridor exceeds the old 64x64 grid; heights must still follow its slope
            var road = new SurfaceField(0f);
            road.AddBezierStrip(CubicBezier.Straight(new Vec3(0f, 0f, 0f), new Vec3(1400f, 70f, 1400f)), CubicBezier.Straight(new Vec3(7f, 0f, -7f), new Vec3(1407f, 70f, 1393f)), 400);
            float worst = 0f;
            for (int i = 1; i < 200; i++)
            {
                float u = i / 200f;
                worst = Math.Max(worst, Math.Abs(road.SampleY(1400f * u + 3.5f, 1400f * u - 3.5f, 70f * u) - 70f * u));
            }
            Check(worst < 0.01f, $"SurfaceField follows a 2 km sloped corridor (worst error {worst * 1000f:0.0} mm)");
        }
    }
}
