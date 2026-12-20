using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    public enum AnchorKind
    {
        LaneDivider = 0,   // Seam between two lanes (aligned to vanilla SecondaryNetLane endpoint)
        RoadEdge = 1,      // Outer edge of carriageway / kerb seam
        LaneCenter = 2,    // Center of a lane (great for arrows / guide lines)
        FreePoint = 3,     // User-placed point inside the junction/roundabout
        CurvePoint = 4,    // Point sitting at parameter t along an existing curve
        Setback = 5,       // Anchor set 8m back along approach road (for solid approach stretches / deformed seams)
        Corner = 6,        // True kerb-to-kerb corner between two neighbouring arms (for islands & yellow boxes)
        DoubleLineSub = 7  // Left/right sub-anchor aligned to each stripe of a double yellow/white center divider
    }

    /// <summary>
    /// One anchor point on a junction or roundabout boundary (or inside it).
    /// Boundary anchors carry deterministic keys (ArmIndex + Kind + LateralOrder) so external saves survive entity renumbering.
    /// </summary>
    public sealed class JunctionAnchor
    {
        public string Id;
        public AnchorKind Kind;
        public int ArmIndex;        // -1 for free/internal anchors
        public int LaneSlot;        // Index across the arm from left to right
        public Vec3 Position;
        public Vec3 DefaultPosition;// Auto-extracted default position before manual drag calibration
        public Vec2 InwardDir;      // Unit XZ vector pointing INTO the junction/roundabout
        public bool IsIncoming;     // True if traffic enters junction at this anchor
        public bool IsOutgoing;     // True if traffic leaves junction at this anchor
        public string HostCurveId;  // Only for AnchorKind.CurvePoint
        public float HostT;         // Parameter t along HostCurveId
        public string ParentAnchorId; // For DoubleLineSub (or shifted endpoint): parent center divider anchor ID
        public sbyte DoubleLineSide;  // -1 = left stripe, +1 = right stripe, 0 = none/center
    }

    public enum LineStyleKind
    {
        None = 0,
        Solid = 1,
        Dashed = 2,
        DoubleSolid = 3,
        DoubleDashed = 4,
        SolidDashed = 5,     // Solid on left (-X), dashed on right (+X)
        DashedSolid = 6,     // Dashed on left (-X), solid on right (+X)
        ThickDashed = 7,     // 0.45m wide 3m-on / 3m-off (gore / exit-entry)
        SharkTeeth = 8,      // Yield triangles along curve (Image 2 Dutch roundabout!)
        Crosswalk = 9,       // Zebra crossing stripes perpendicular to curve
        BikeCrossing = 10,   // Dual dashed lines + optional red strip
        StopLine = 11,          // Thick solid stop bar (0.30m - 0.40m)
        RaisedCurb3D = 12,      // 3D low physical concrete/white island curb (Image 2 bus bypass!)
        ShutoBlockLane = 13,    // Tokyo Shuto Expressway dual-edge chunky colored square blocks along both sides of a lane!
        ShutoChevronLane = 14,  // Full colored lane band + crisp white side borders + auto-spaced directional white '>' chevrons!
        ColoredLaneBand = 15,   // Full-width colored route/priority lane pavement band (optional crisp white borders)
        ShutoEdgeBlocks = 16,   // Single-edge chunky Shuto colored square dashed blocks (for custom mixed-color edges)
        SpeedReductionTeeth = 17,// Longitudinal optical speed-reduction sawtooth blocks along both sides of a lane!
        RumbleStripBars = 18,   // Transverse deceleration / caution warning stripe bars across a lane!
        ShutoShoulderHatch = 19,// Tokyo Shuto curved emergency shoulder: 2 parallel solid rails + angled diagonal hatch stripes!
        StopYield = 20,         // Two solid bars across the approach (stop and give way)
        SlowYield = 21          // Two short-dashed bars across the approach (slow down and give way)
    }

    public sealed class LineStyle
    {
        public LineStyleKind Kind = LineStyleKind.Solid;
        public MarkingColor Color = MarkingColor.White;
        public MarkingColor SecondaryColor = MarkingColor.Red; // Used by BikeCrossing infill or dual-tone
        public float Width = 0.16f;
        public float DashLength = 2.0f;
        public float GapLength = 2.0f;
        public float DoubleGap = 0.20f;
        public float Phase = 0f;
        public bool FlipSide = false;         // Flips shark-teeth pointing side or solid/dashed side
        public float CrosswalkLength = 3.0f;  // Width of zebra stripes / start lane width for Shuto & shoulder styles
        public float EndLaneWidth = 0f;       // <= 0 means uniform width == CrosswalkLength; > 0 smoothly tapers start -> end!
        public float LateralOffset = 0f;      // Lateral shift (m) perpendicular to curve: < 0 shifts left, > 0 shifts right
        public float SharkBase = 0.50f;
        public float SharkHeight = 0.65f;
        public float SharkGap = 0.25f;
        public float CurbHeight = 0.12f;
        public float ArrowWidth = 0f;         // '>' chevron wing span (m) for ShutoChevronLane; <= 0 = auto from lane width
        public int Layer = 1;                 // 0 = pavement base, 1 = standard paint, 2 = top overlay

        public LineStyle Clone() => (LineStyle)MemberwiseClone();
    }

    /// <summary>
    /// One styled interval along a MarkingCurve, bounded either by explicit t values or by intersections with other curves.
    /// </summary>
    public sealed class CurveRule
    {
        public string Id;
        public string FromCurveId; // Optional: clip start at intersection with this curve
        public int FromHitIndex;   // Which intersection if curves cross multiple times
        public float FromT = 0f;   // Fallback / resolved start t in [0, 1]

        public string ToCurveId;   // Optional: clip end at intersection with this curve
        public int ToHitIndex;
        public float ToT = 1f;     // Fallback / resolved end t in [0, 1]

        public LineStyle Style = new LineStyle();

        public CurveRule Clone() => new CurveRule
        {
            Id = Id,
            FromCurveId = FromCurveId,
            FromHitIndex = FromHitIndex,
            FromT = FromT,
            ToCurveId = ToCurveId,
            ToHitIndex = ToHitIndex,
            ToT = ToT,
            Style = Style != null ? Style.Clone() : new LineStyle()
        };
    }

    /// <summary>
    /// A parametric cubic Bezier curve in the junction/roundabout graph.
    /// Can be an implicit road kerb boundary (IsBoundary = true) or a user/auto marking connection.
    /// </summary>
    public sealed class MarkingCurve
    {
        public string Id;
        public string StartAnchorId;
        public string EndAnchorId;
        public bool IsBoundary;           // Implicit road kerb/arm boundary (participates in intersections & face filling, not drawn unless given a rule)
        public bool IsStraight;           // True for crosswalk/stop straight chords
        public bool UseFixedGeometry;     // True for exact CS2 EdgeGeometry corridor halves & bridges (0.0mm curve fidelity)
        public string StrokeGroupId;      // Non-empty when part of a continuous multi-segment corridor stroke
        public float StartHandleScale = 1f;
        public float EndHandleScale = 1f;
        public Vec2 StartHandleOffset;    // Optional manual XZ offset for handle B
        public Vec2 EndHandleOffset;      // Optional manual XZ offset for handle C
        public CubicBezier Geometry;      // Computed live geometry (or stored directly for boundary curves)
        public readonly List<CurveRule> Rules = new List<CurveRule>();
    }

    public enum FillerKind
    {
        Solid = 0,       // Solid pavement / island / red bike lane / green bus lane
        Hatch = 1,       // Parallel diagonal stripes (Image 1!)
        Chevron = 2,     // V-shaped gore chevrons along axis
        BoxGrid = 3      // Crisscross yellow/white no-stopping box grid
    }

    /// <summary>
    /// One segment of a curved-boundary loop defining an AreaFiller.
    /// </summary>
    public struct BoundaryArcRef
    {
        public string CurveId;
        public float T0;
        public float T1;
    }

    public sealed class AreaFiller
    {
        public string Id;
        public FillerKind Kind = FillerKind.Hatch;
        public MarkingColor Color = MarkingColor.White;
        public MarkingColor BorderColor = MarkingColor.White;
        public bool DrawBorder = true;
        public float BorderWidth = 0.18f;
        public float StripeWidth = 0.40f;
        public float StripeSpacing = 1.00f;
        public float AngleDeg = 45f;      // Hatch angle in world XZ (degrees from +Z toward +X)
        public float Phase = 0f;
        public float Inset = 0.0f;        // Optional inset inside border
        public float HeightOffset = 0.0f; // Optional extra vertical lift (m, 0..0.15) to clear extreme warped viaduct domes
        public int Layer = 0;             // 0 = under lines (e.g. red bike track), 1 = same level as paint

        /// <summary>Seed point inside the face (used to re-identify the face after curves move/update!).</summary>
        public Vec2 SeedPoint;

        /// <summary>One more point inside every further region that was merged into this filler.</summary>
        public readonly List<Vec2> ExtraSeeds = new List<Vec2>();

        /// <summary>Explicit curved boundary arcs (populated by PlanarTopology when face is picked).</summary>
        public readonly List<BoundaryArcRef> BoundaryArcs = new List<BoundaryArcRef>();

        /// <summary>Fallback / cached high-res boundary polygon in world XZ.</summary>
        public readonly List<Vec2> FallbackPolygon = new List<Vec2>();
    }

    public enum SymbolKind
    {
        ArrowStraight = 0,
        ArrowLeft = 1,
        ArrowRight = 2,
        ArrowStraightLeft = 3,
        ArrowStraightRight = 4,
        ArrowLeftRight = 5,
        ArrowUTurn = 6,
        ArrowMergeLeft = 7,
        ArrowMergeRight = 8,
        ArrowRoundaboutStraight = 9,
        ArrowRoundaboutLeft = 10,
        YieldTriangle = 11,
        Text = 12,
        DiamondAhead = 13,              // Japanese/Chinese crosswalk/hazard ahead hollow elongated diamond (◇)
        ChevronArrowSingle = 14,        // Standalone bold '>' directional ramp chevron arrow
        SlowTriangle = 15,              // Japanese double-outline slow/yield triangle (徐行/减速)
        ArrowDiagonalRight = 16,        // 45° diagonal up-right highway off-ramp exit arrow
        ArrowDiagonalLeft = 17,         // 45° diagonal up-left highway off-ramp exit arrow
        ArrowStraightDiagonalRight = 18,// Straight + 45° diagonal up-right split highway exit arrow
        ArrowStraightDiagonalLeft = 19  // Straight + 45° diagonal up-left split highway exit arrow
    }

    public sealed class MarkingSymbol
    {
        public string Id;
        public SymbolKind Kind = SymbolKind.ArrowStraight;
        public MarkingColor Color = MarkingColor.White;
        public string Text = "BUS";       // Used when Kind == SymbolKind.Text
        public string HostCurveId;        // Optional: attach to a curve at HostT so it follows & bends with curve
        public float HostT = 0.5f;
        public float LateralOffset = 0f;  // Offset to right of HostCurveId
        public Vec3 Position;             // World position when free-placed (or resolved position)
        public float YawRad;              // Facing angle in radians (0 = +Z, +PI/2 = +X)
        public float Width = 1.6f;
        public float Length = 3.5f;
        public bool BendAlongCurve = true;
        public int Layer = 1;
    }

    /// <summary>One incoming/outgoing road arm meeting the junction/roundabout (for AutoSkeleton & signature matching).</summary>
    public sealed class ArmInfo
    {
        public int ArmIndex;
        public Vec3 SeamCenter;
        public Vec2 InwardDir;
        public float TotalWidth;
        public float SpeedLimitKmh;
        public readonly List<int> IncomingLaneSlots = new List<int>();
        public readonly List<int> OutgoingLaneSlots = new List<int>();
    }

    /// <summary>A real vehicle SubLane path through the junction/roundabout (read from CS2 Node/Edge SubLanes).</summary>
    public sealed class LanePathHint
    {
        public CubicBezier Curve;
        public float Width;
        public bool IsRoundaboutRing;
        public bool IsBusLane;
        public bool IsBikeLane;
        public int StartArmIndex;
        public int EndArmIndex;
        public string StartAnchorId;
        public string EndAnchorId;
    }

    public struct ReferenceCurve
    {
        public CubicBezier Curve;
        public int Priority; // 0 = SecondaryNetLane (highest), 1 = EdgeNodeGeometry curb/edge, 2 = CarLane
    }

    /// <summary>
    /// Complete pure-C# workspace representing ONE junction, ONE vanilla roundabout, or ONE multi-node roundabout cluster.
    /// </summary>
    public sealed class JunctionWorkspace
    {
        public string Key;                // Deterministic geometric signature key
        public string CustomName = "";    // Optional user-defined name (empty = auto-resolved CS2 street names)
        public Vec3 Center;               // World centroid of the junction/roundabout
        public float Radius;              // Bounding radius (m)
        public bool IsVanillaRoundabout;
        public bool IsMultiNodeCluster;
        public bool IsRoadSegment;        // True when editing regular road / elevated highway Edge(s) instead of a junction Node
        public bool IsHybridCluster;      // True when combining junction Node(s) + adjacent road Edge(s) into one seamless workspace
        public float RoundaboutInnerRadius; // True central island curb radius (> 0 for vanilla roundabouts; derived from live SubLanes)
        public float RoundaboutOuterRadius; // Outer roundabout radius from CS2 Game.Net.Roundabout.m_Radius
        public bool HideVanillaLines = false;
        public bool HideVanillaArrows = false;

        public readonly List<ArmInfo> Arms = new List<ArmInfo>();
        public readonly List<JunctionAnchor> Anchors = new List<JunctionAnchor>();
        public readonly List<MarkingCurve> Curves = new List<MarkingCurve>();
        public readonly List<AreaFiller> Fillers = new List<AreaFiller>();
        public readonly List<MarkingSymbol> Symbols = new List<MarkingSymbol>();
        public readonly List<LanePathHint> LanePaths = new List<LanePathHint>();
        public readonly List<ReferenceCurve> ReferenceCurves = new List<ReferenceCurve>();
        public readonly List<Vec3> NodeCenters = new List<Vec3>();
        public readonly List<Vec3> SegmentCenters = new List<Vec3>();
        public readonly Dictionary<string, Vec2> AnchorOffsets = new Dictionary<string, Vec2>();

        public void ResetAnchorOffsets()
        {
            AnchorOffsets.Clear();
            for (int i = 0; i < Anchors.Count; i++)
            {
                JunctionAnchor a = Anchors[i];
                if (a.Kind != AnchorKind.FreePoint && a.Kind != AnchorKind.CurvePoint &&
                    (a.DefaultPosition.XZ.LengthSq > 1e-6f || Math.Abs(a.DefaultPosition.Y) > 1e-6f))
                    a.Position = a.DefaultPosition;
            }
        }

        public JunctionAnchor FindAnchor(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Anchors.Count; i++)
                if (Anchors[i].Id == id) return Anchors[i];
            return null;
        }

        public MarkingCurve FindCurve(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Curves.Count; i++)
                if (Curves[i].Id == id) return Curves[i];
            return null;
        }

        /// <summary>
        /// <summary>
        /// Builds the most accurate C1 Bezier between two anchors:
        /// 1. Snaps directly to a matching native CS2 SecondaryNetLane (vanilla white/yellow junction marking).
        /// 2. Fits the exact parallel offset of adjacent native CS2 CarLane trajectories ("faint tire tracks"),
        ///    averaging left &amp; right flanking CarLanes when a lane divider sits between two parallel turning lanes!
        /// 3. Snaps directly to matching EdgeNodeGeometry curb curves or 2-segment U-island curb chains.
        /// 4. Falls back to well-conditioned CubicBezier.Connect.
        /// </summary>
        public CubicBezier ConnectAnchors(Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD, float startScale = 1f, float endScale = 1f)
            => ConnectAnchors(posA, dirA, posD, dirD, startScale, endScale, out _);

        public CubicBezier ConnectAnchors(Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD, float startScale, float endScale, out string matchSource)
        {
            float clampedStart = CubicBezier.Clamp(startScale, 0.05f, 3.5f);
            float clampedEnd = CubicBezier.Clamp(endScale, 0.05f, 3.5f);

            // Handle longitudinal setback->mouth pairs on the same arm (inspired by TRL ResolveTravelTangents):
            // If both tangents point in the same direction AND one already points away from the partner (dot < -0.5),
            // flip that partner's tangent so the curve runs smoothly along the approach instead of looping back through the junction!
            Vec2 abDir = (posD.XZ - posA.XZ).Normalized();
            if (dirA.LengthSq > 1e-4f && dirD.LengthSq > 1e-4f)
            {
                Vec2 na = dirA.Normalized(), nd = dirD.Normalized();
                if (Vec2.Dot(na, nd) > 0.70f)
                {
                    if (Vec2.Dot(na, abDir) > 0.55f && Vec2.Dot(nd, abDir) > 0.55f)
                        dirD = -nd;
                    else if (Vec2.Dot(na, -abDir) > 0.55f && Vec2.Dot(nd, -abDir) > 0.55f)
                        dirA = -na;
                }
            }

            // 0. Vanilla Roundabout same-ring exact circular arc (ring-to-ring only; arm-to-ring tries native CS2 curves first!)
            if (IsVanillaRoundabout && RoundaboutInnerRadius > 1.0f &&
                TryConnectVanillaRoundaboutSameRing(posA, dirA, posD, dirD, clampedStart, clampedEnd, out CubicBezier rbRingCurve, out string rbSource))
            {
                matchSource = rbSource;
                return rbRingCurve;
            }

            // 1. Direct match to native CS2 SecondaryNetLane (Priority 0: exact vanilla junction dashed/solid marking!)
            if (TryMatchReferenceCurve(posA, posD, maxPriority: 0, endpointTol: 1.05f, out CubicBezier exactMarking))
            {
                matchSource = "原版路口标线";
                Vec3 hA = (exactMarking.B - exactMarking.A) * clampedStart;
                Vec3 hD = (exactMarking.C - exactMarking.D) * clampedEnd;
                return new CubicBezier(posA, posA + hA, posD + hD, posD);
            }

            // 2. Native CS2 CarLane & SecondaryNetLane parallel trajectory match (hugs faint tire tracks & adjacent dashed lines!)
            if ((LanePaths.Count > 0 || ReferenceCurves.Count > 0) &&
                TryFitParallelCarLane(posA, dirA, posD, dirD, clampedStart, clampedEnd, out CubicBezier carParallel))
            {
                matchSource = "原版车辙/标线平行拟合";
                return carParallel;
            }

            // 3. Direct match to EdgeNodeGeometry kerb / remaining reference curves (Priority 1..2)
            if (TryMatchReferenceCurve(posA, posD, maxPriority: 2, endpointTol: 1.25f, out CubicBezier bestRef))
            {
                matchSource = "原版路缘边界";
                Vec3 hA = (bestRef.B - bestRef.A) * clampedStart;
                Vec3 hD = (bestRef.C - bestRef.D) * clampedEnd;
                return new CubicBezier(posA, posA + hA, posD + hD, posD);
            }

            if (ReferenceCurves.Count > 0)
            {
                // 4. Two-segment curb chain match (e.g., wrapping around an asymmetric highway U-island nose M)
                // Fits a C1 cubic Bezier via 5-point least-squares along the ACTUAL two-segment curve chain (segA -> M -> segD),
                // preserving asymmetric handle lengths (e.g. short ramp leg + long highway leg) without void-cutting or lasso loops!
                Vec2 tA = dirA.Normalized();
                Vec2 tD = dirD.Normalized();
                float chord = Vec2.Distance(posA.XZ, posD.XZ);
                if (chord > 0.5f && tA.LengthSq > 1e-4f && tD.LengthSq > 1e-4f && Vec2.Dot(tA, tD) > 0.35f)
                {
                    const float chainTol = 2.10f;
                    var fromA = new List<(CubicBezier Curve, int Priority, float EndDist)>();
                    var fromD = new List<(CubicBezier Curve, int Priority, float EndDist)>();
                    for (int i = 0; i < ReferenceCurves.Count; i++)
                    {
                        ReferenceCurve rc = ReferenceCurves[i];
                        if (rc.Priority > 1) continue; // Only SecondaryNetLane (0) & EdgeNodeGeometry curbs (1)
                        CubicBezier b = rc.Curve;
                        float dA0 = Vec2.Distance(posA.XZ, b.A.XZ);
                        float dA1 = Vec2.Distance(posA.XZ, b.D.XZ);
                        if (dA0 <= chainTol && dA0 <= dA1) fromA.Add((b, rc.Priority, dA0));
                        else if (dA1 <= chainTol) fromA.Add((b.Reversed(), rc.Priority, dA1));

                        float dD0 = Vec2.Distance(posD.XZ, b.A.XZ);
                        float dD1 = Vec2.Distance(posD.XZ, b.D.XZ);
                        if (dD1 <= chainTol && dD1 <= dD0) fromD.Add((b, rc.Priority, dD1));
                        else if (dD0 <= chainTol) fromD.Add((b.Reversed(), rc.Priority, dD0));
                    }

                    Vec2 avgT = (tA + tD).Normalized();
                    Vec2 midChord = (posA.XZ + posD.XZ) * 0.5f;
                    float maxAllowedDepth = Math.Max(chord * 1.10f, 6f);
                    float bestScore = float.MaxValue;
                    CubicBezier bestSegA = default, bestSegD = default;
                    bool foundChain = false;

                    for (int i = 0; i < fromA.Count; i++)
                    {
                        for (int j = 0; j < fromD.Count; j++)
                        {
                            // Orient chain as: segA (posA -> M), segD (M -> posD)
                            CubicBezier segA = fromA[i].Curve;
                            CubicBezier segD = fromD[j].Curve;
                            float gap = Vec2.Distance(segA.D.XZ, segD.A.XZ);
                            if (gap >= 2.2f) continue;

                            Vec3 cand = Vec3.Lerp(segA.D, segD.A, 0.5f);
                            float depth = Vec2.Dot(cand.XZ - midChord, avgT);
                            // Reject far-downstream merge points and prefer Priority 0 (SecondaryNetLane) + shallow true U-nose!
                            if (depth > 0.4f && depth <= maxAllowedDepth)
                            {
                                float score = depth + (fromA[i].Priority + fromD[j].Priority) * 1.2f + (fromA[i].EndDist + fromD[j].EndDist) * 0.5f;
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestSegA = segA;
                                    bestSegD = segD;
                                    foundChain = true;
                                }
                            }
                        }
                    }

                    if (foundChain)
                    {
                        float lenSegA = Math.Max(0.5f, bestSegA.EstimateLengthXZ(10));
                        float lenSegD = Math.Max(0.5f, bestSegD.EstimateLengthXZ(10));
                        float totalLen = lenSegA + lenSegD;
                        float splitFrac = CubicBezier.Clamp(lenSegA / totalLen, 0.12f, 0.88f);

                        // Transfer tiny parapet-to-paint endpoint shift smoothly along the chain
                        Vec2 shiftA = posA.XZ - bestSegA.A.XZ;
                        Vec2 shiftD = posD.XZ - bestSegD.D.XZ;

                        Vec3 midApex = Vec3.Lerp(bestSegA.D, bestSegD.A, 0.5f);
                        float bendA = Vec2.Distance(bestSegA.EvaluateXZ(0.5f), (bestSegA.A.XZ + bestSegA.D.XZ) * 0.5f);
                        float bendD = Vec2.Distance(bestSegD.EvaluateXZ(0.5f), (bestSegD.A.XZ + bestSegD.D.XZ) * 0.5f);
                        bool hasCurvedLegs = bendA > 0.12f || bendD > 0.12f;

                        float lenA, lenD;
                        bool solved;
                        if (hasCurvedLegs)
                        {
                            float[] ts = { 0.18f, 0.34f, splitFrac, 0.66f, 0.82f };
                            var targets = new Vec2[ts.Length];
                            for (int k = 0; k < ts.Length; k++)
                            {
                                float s = ts[k];
                                Vec2 chainPt = s <= splitFrac
                                    ? bestSegA.EvaluateXZ(s / splitFrac)
                                    : bestSegD.EvaluateXZ((s - splitFrac) / (1f - splitFrac));
                                targets[k] = chainPt + shiftA * (1f - s) + shiftD * s;
                            }
                            solved = SolveTangentConstrainedHandles(posA.XZ, tA, posD.XZ, tD, ts, targets, out lenA, out lenD);
                        }
                        else
                        {
                            // Straight-chord U-nose: fit handles directly through exact U-nose apex M at splitFrac!
                            Vec2 apexTarget = midApex.XZ + shiftA * (1f - splitFrac) + shiftD * splitFrac;
                            float u = 1f - splitFrac;
                            float wA = 3f * u * u * splitFrac;
                            float wD = 3f * u * splitFrac * splitFrac;
                            float depthM = Vec2.Dot(apexTarget - (posA.XZ * (u * u * u + wA) + posD.XZ * (wD + splitFrac * splitFrac * splitFrac)), avgT);
                            float denomW = Math.Max(0.05f, wA * Math.Max(0.2f, Vec2.Dot(tA, avgT)) + wD * Math.Max(0.2f, Vec2.Dot(tD, avgT)));
                            float hLen = depthM / denomW;
                            lenA = hLen * (splitFrac / 0.5f);
                            lenD = hLen * ((1f - splitFrac) / 0.5f);
                            solved = lenA > 0.1f && lenD > 0.1f;
                        }

                        if (solved)
                        {
                            lenA = CubicBezier.Clamp(lenA, 0.25f, chord * 1.35f) * clampedStart;
                            lenD = CubicBezier.Clamp(lenD, 0.25f, chord * 1.35f) * clampedEnd;

                            // Anti-crossing guard: keep strictly < 0.92 of ray intersection so handles never cross into a lasso loop!
                            float denom = Vec2.Cross(tA, tD);
                            if (Math.Abs(denom) > 0.05f)
                            {
                                Vec2 delta = posD.XZ - posA.XZ;
                                float u = Vec2.Cross(delta, tD) / denom;
                                float v = Vec2.Cross(delta, tA) / denom;
                                if (u > 0.1f && v > 0.1f)
                                {
                                    lenA = Math.Min(lenA, u * 0.92f);
                                    lenD = Math.Min(lenD, v * 0.92f);
                                }
                            }

                            matchSource = "原版U型路缘拟合";
                            Vec3 b = new Vec3(posA.X + tA.X * lenA, (posA.Y + midApex.Y) * 0.5f, posA.Z + tA.Z * lenA);
                            Vec3 c = new Vec3(posD.X + tD.X * lenD, (posD.Y + midApex.Y) * 0.5f, posD.Z + tD.Z * lenD);
                            return new CubicBezier(posA, b, c, posD);
                        }
                    }
                }
            }

            // 5. Vanilla Roundabout arm-to-ring / cross-ring smooth tangential flare (when no native SubLane matched directly)
            if (IsVanillaRoundabout && RoundaboutInnerRadius > 1.0f &&
                TryConnectVanillaRoundaboutArmOrCrossRing(posA, dirA, posD, dirD, clampedStart, clampedEnd, out CubicBezier rbArmCurve, out string rbArmSource))
            {
                matchSource = rbArmSource;
                return rbArmCurve;
            }

            Vec2 fallbackDirA = dirA.LengthSq > 1e-6f ? dirA : (posD.XZ - posA.XZ).Normalized();
            Vec2 fallbackDirD = dirD.LengthSq > 1e-6f ? dirD : (posA.XZ - posD.XZ).Normalized();
            CubicBezier fallbackCurve = CubicBezier.Connect(posA, fallbackDirA, posD, fallbackDirD, startScale, endScale);

            // Guard vanilla roundabouts against cutting straight through the central tree island!
            if (IsVanillaRoundabout && RoundaboutInnerRadius > 1.0f &&
                MinDistanceToCenterXZ(fallbackCurve, Center.XZ) < RoundaboutInnerRadius + 0.55f &&
                TryBuildRoundaboutSkirtCurve(posA, posD, clampedStart, clampedEnd, out CubicBezier skirted))
            {
                matchSource = "环岛绕岛平滑拟合";
                return skirted;
            }

            matchSource = "CS2原版FitCurve";
            return fallbackCurve;
        }

        /// <summary>
        /// Determines the roundabout circulatory traffic spin sign (+1 = CCW / right-hand traffic, -1 = CW / left-hand traffic)
        /// from live CS2 CarLane paths inside this roundabout, defaulting to +1 (CCW / RHT).
        /// </summary>
        public float GetRoundaboutSpinSign()
        {
            double vote = 0.0;
            Vec2 c = Center.XZ;
            for (int i = 0; i < LanePaths.Count; i++)
            {
                CubicBezier b = LanePaths[i].Curve;
                Vec2 mid = b.EvaluateXZ(0.5f);
                Vec2 rad = mid - c;
                if (rad.Length < Math.Max(1.0f, RoundaboutInnerRadius * 0.85f)) continue;
                Vec2 tan = b.TangentXZ(0.5f);
                if (tan.LengthSq < 1e-4f) continue;
                vote += Vec2.Cross(rad.Normalized(), tan.Normalized());
            }
            return vote < -0.25 ? -1f : 1f;
        }

        private static float WrapAngleRad(double rad)
        {
            while (rad <= -Math.PI) rad += Math.PI * 2.0;
            while (rad > Math.PI) rad -= Math.PI * 2.0;
            return (float)rad;
        }

        private static float MinDistanceToCenterXZ(in CubicBezier b, Vec2 center)
        {
            float minD = float.MaxValue;
            const int samples = 16;
            for (int i = 0; i <= samples; i++)
            {
                float d = Vec2.Distance(b.EvaluateXZ(i / (float)samples), center);
                if (d < minD) minD = d;
            }
            return minD;
        }

        private bool TryConnectVanillaRoundaboutSameRing(
            Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD,
            float clampedStart, float clampedEnd,
            out CubicBezier curve, out string source)
        {
            curve = default;
            source = null;

            Vec2 c = Center.XZ;
            Vec2 vA = posA.XZ - c;
            Vec2 vD = posD.XZ - c;
            float rA = vA.Length;
            float rD = vD.Length;
            float innerR = RoundaboutInnerRadius;
            if (rA < innerR - 0.5f || rD < innerR - 0.5f || Math.Abs(rA - rD) > 0.90f)
                return false;

            Vec2 radA = vA * (1f / Math.Max(1e-4f, rA));
            Vec2 radD = vD * (1f / Math.Max(1e-4f, rD));
            bool hasDirA = dirA.LengthSq > 1e-4f;
            bool hasDirD = dirD.LengthSq > 1e-4f;
            bool ringLikeA = !hasDirA || Math.Abs(Vec2.Dot(dirA.Normalized(), radA)) < 0.45f;
            bool ringLikeD = !hasDirD || Math.Abs(Vec2.Dot(dirD.Normalized(), radD)) < 0.45f;
            if (!ringLikeA || !ringLikeD)
                return false;

            double angA = Math.Atan2(vA.Z, vA.X);
            double angD = Math.Atan2(vD.Z, vD.X);
            float delta = WrapAngleRad(angD - angA);
            if (Math.Abs(delta) < 0.04f)
                return false;

            if (Math.Abs(delta) > 2.95f)
                delta = GetRoundaboutSpinSign() * (float)Math.PI;

            float sideSign = delta >= 0f ? 1f : -1f;
            Vec2 tanA = new Vec2(-radA.Z, radA.X) * sideSign;
            Vec2 tanD = new Vec2(-radD.Z, radD.X) * (-sideSign);

            float k = (4f / 3f) * (float)Math.Tan(Math.Abs(delta) * 0.25);
            float lenA = rA * k * clampedStart;
            float lenD = rD * k * clampedEnd;
            Vec3 b = new Vec3(posA.X + tanA.X * lenA, posA.Y + (posD.Y - posA.Y) * (1f / 3f), posA.Z + tanA.Z * lenA);
            Vec3 cc = new Vec3(posD.X + tanD.X * lenD, posA.Y + (posD.Y - posA.Y) * (2f / 3f), posD.Z + tanD.Z * lenD);
            curve = new CubicBezier(posA, b, cc, posD);
            source = "环岛同心圆弧";
            return true;
        }

        private bool TryConnectVanillaRoundaboutArmOrCrossRing(
            Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD,
            float clampedStart, float clampedEnd,
            out CubicBezier curve, out string source)
        {
            curve = default;
            source = null;

            Vec2 c = Center.XZ;
            Vec2 vA = posA.XZ - c;
            Vec2 vD = posD.XZ - c;
            float rA = vA.Length;
            float rD = vD.Length;
            float innerR = RoundaboutInnerRadius;
            if (rA < innerR - 0.5f || rD < innerR - 0.5f) return false;

            Vec2 radA = vA * (1f / Math.Max(1e-4f, rA));
            Vec2 radD = vD * (1f / Math.Max(1e-4f, rD));
            bool hasDirA = dirA.LengthSq > 1e-4f;
            bool hasDirD = dirD.LengthSq > 1e-4f;
            bool ringLikeA = !hasDirA || Math.Abs(Vec2.Dot(dirA.Normalized(), radA)) < 0.45f;
            bool ringLikeD = !hasDirD || Math.Abs(Vec2.Dot(dirD.Normalized(), radD)) < 0.45f;
            if (!ringLikeA && !ringLikeD)
                return false;

            double angA = Math.Atan2(vA.Z, vA.X);
            double angD = Math.Atan2(vD.Z, vD.X);
            float delta = WrapAngleRad(angD - angA);
            if (Math.Abs(delta) < 0.04f)
                return false;

            if (Math.Abs(delta) > 2.95f)
                delta = GetRoundaboutSpinSign() * (float)Math.PI;

            float sideSign = delta >= 0f ? 1f : -1f;
            Vec2 tanA = new Vec2(-radA.Z, radA.X) * sideSign;
            Vec2 tanD = new Vec2(-radD.Z, radD.X) * (-sideSign);

            Vec2 useDirA = ringLikeA ? tanA : dirA.Normalized();
            Vec2 useDirD = ringLikeD ? tanD : dirD.Normalized();
            // Gently trim arm entry handle so arm-to-ring curves flare smoothly into the ring instead of shooting across outer lanes
            float armScaleA = ringLikeA ? clampedStart : clampedStart * 0.78f;
            float armScaleD = ringLikeD ? clampedEnd : clampedEnd * 0.78f;
            CubicBezier cand = CubicBezier.Connect(posA, useDirA, posD, useDirD, armScaleA, armScaleD);
            if (MinDistanceToCenterXZ(cand, c) >= innerR + 0.25f)
            {
                curve = cand;
                source = ringLikeA && ringLikeD ? "环岛跨环平滑拟合" : "环岛入环平滑拟合";
                return true;
            }

            if (TryBuildRoundaboutSkirtCurve(posA, posD, clampedStart, clampedEnd, out curve))
            {
                source = "环岛绕岛平滑拟合";
                return true;
            }
            return false;
        }

        private bool TryBuildRoundaboutSkirtCurve(
            Vec3 posA, Vec3 posD,
            float clampedStart, float clampedEnd,
            out CubicBezier curve)
        {
            curve = default;
            Vec2 c = Center.XZ;
            Vec2 vA = posA.XZ - c;
            Vec2 vD = posD.XZ - c;
            float rA = vA.Length;
            float rD = vD.Length;
            float innerR = RoundaboutInnerRadius;
            if (rA < 0.5f || rD < 0.5f) return false;

            Vec2 radA = vA * (1f / rA);
            Vec2 radD = vD * (1f / rD);
            double angA = Math.Atan2(vA.Z, vA.X);
            double angD = Math.Atan2(vD.Z, vD.X);
            float delta = WrapAngleRad(angD - angA);
            // Opposite arms (~180°): skirt around the circulatory traffic side (RHT -> CCW / East for S->N)
            if (Math.Abs(delta) > 2.65f)
                delta = GetRoundaboutSpinSign() * Math.Max(Math.Abs(delta), (float)Math.PI * 0.92f);
            if (Math.Abs(delta) < 0.08f) return false;

            float sideSign = delta >= 0f ? 1f : -1f;
            Vec2 tanA = new Vec2(-radA.Z, radA.X) * sideSign;
            Vec2 tanD = new Vec2(-radD.Z, radD.X) * (-sideSign);

            float minArmR = Math.Min(rA, rD);
            float maxSafeR = RoundaboutOuterRadius > innerR + 2.5f
                ? Math.Min(minArmR - 0.5f, RoundaboutOuterRadius - 1.2f)
                : minArmR - 0.5f;
            if (maxSafeR < innerR + 0.8f) maxSafeR = innerR + 0.8f;

            float rArc = CubicBezier.Clamp(Math.Min(minArmR * 0.72f, innerR + 4.5f), innerR + 1.60f, maxSafeR);
            float k = (4f / 3f) * (float)Math.Tan(Math.Abs(delta) * 0.25);

            for (int iter = 0; iter < 4; iter++)
            {
                Vec2 arcP0 = c + radA * rArc;
                Vec2 arcP3 = c + radD * rArc;
                Vec2 arcB = arcP0 + tanA * (rArc * k);
                Vec2 arcC = arcP3 + tanD * (rArc * k);

                Vec2 hA = (arcB - posA.XZ) * clampedStart;
                Vec2 hD = (arcC - posD.XZ) * clampedEnd;
                Vec3 b = new Vec3(posA.X + hA.X, posA.Y + (posD.Y - posA.Y) * (1f / 3f), posA.Z + hA.Z);
                Vec3 cc = new Vec3(posD.X + hD.X, posA.Y + (posD.Y - posA.Y) * (2f / 3f), posD.Z + hD.Z);
                CubicBezier cand = new CubicBezier(posA, b, cc, posD);
                if (MinDistanceToCenterXZ(cand, c) >= innerR + 0.55f || iter == 3)
                {
                    curve = cand;
                    return true;
                }
                rArc = Math.Min(maxSafeR, rArc + 1.0f);
            }
            return false;
        }

        /// <summary>
        /// Derives the true central island curb radius (RoundaboutInnerRadius) for a vanilla CS2 roundabout.
        /// Note: CS2's Game.Net.Roundabout.m_Radius is the OUTER roundabout radius (arm mouths / sidewalk),
        /// NOT the inner tree island radius! We measure the real innermost circulatory CarLane inside
        /// RoundaboutOuterRadius to obtain the exact physical inner island radius on every roundabout size.
        /// </summary>
        public void ResolveVanillaRoundaboutRadii()
        {
            if (!IsVanillaRoundabout) return;

            Vec2 c = Center.XZ;
            float armDistSum = 0f;
            int armDistCnt = 0;
            for (int i = 0; i < Arms.Count; i++)
            {
                float d = Vec2.Distance(Arms[i].SeamCenter.XZ, c);
                if (d > 3.0f) { armDistSum += d; armDistCnt++; }
            }
            float avgArmDist = armDistCnt > 0 ? armDistSum / armDistCnt : 0f;
            float outerR = RoundaboutOuterRadius > 3.0f ? RoundaboutOuterRadius : avgArmDist;
            if (outerR <= 3.0f)
            {
                if (RoundaboutInnerRadius > 1.2f)
                    RoundaboutOuterRadius = RoundaboutInnerRadius + 10.0f;
                return;
            }
            RoundaboutOuterRadius = outerR;

            // If exact central island curb radius was already extracted from CS2 EdgeNodeGeometry.m_MiddleRadius - 1.0f, keep it!
            if (RoundaboutInnerRadius > 1.0f && RoundaboutInnerRadius < outerR - 2.0f)
                return;

            float searchMaxR = (avgArmDist > 3.0f ? Math.Min(outerR, avgArmDist) : outerR) - 0.80f;
            if (searchMaxR < 3.0f) searchMaxR = outerR - 0.80f;

            // Pass 1: Innermost constant-radius circulatory CarLane ring strictly inside outerR
            float bestRingInnerEdge = float.MaxValue;
            for (int i = 0; i < LanePaths.Count; i++)
            {
                CubicBezier b = LanePaths[i].Curve;
                if (b.EstimateLengthXZ(8) < 1.8f) continue;
                float minR = float.MaxValue, maxR = 0f, sumR = 0f;
                for (int k = 0; k <= 4; k++)
                {
                    float r = Vec2.Distance(b.EvaluateXZ(k * 0.25f), c);
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    sumR += r;
                }
                float meanR = sumR * 0.2f;
                if (minR >= 1.5f && maxR <= searchMaxR && (maxR - minR) <= 0.85f)
                {
                    float halfW = Math.Max(1.1f, Math.Min(2.2f, LanePaths[i].Width * 0.5f));
                    float edge = Math.Max(1.2f, meanR - halfW);
                    if (edge < bestRingInnerEdge) bestRingInnerEdge = edge;
                }
            }

            if (bestRingInnerEdge < searchMaxR - 1.5f)
            {
                RoundaboutInnerRadius = bestRingInnerEdge;
                return;
            }

            // Pass 2: Closest point of ANY CarLane inside the roundabout minus half lane width
            // (handles mini-roundabouts whose CarLanes are entry-to-exit arcs rather than closed ring segments)
            float closestLaneEdge = float.MaxValue;
            for (int i = 0; i < LanePaths.Count; i++)
            {
                CubicBezier b = LanePaths[i].Curve;
                float halfW = Math.Max(1.1f, Math.Min(2.0f, LanePaths[i].Width * 0.5f));
                for (int k = 1; k <= 7; k++)
                {
                    float r = Vec2.Distance(b.EvaluateXZ(k / 8f), c);
                    if (r >= 1.5f && r <= searchMaxR)
                    {
                        float edge = Math.Max(1.2f, r - halfW);
                        if (edge < closestLaneEdge) closestLaneEdge = edge;
                    }
                }
            }

            if (closestLaneEdge < searchMaxR - 1.5f)
            {
                RoundaboutInnerRadius = closestLaneEdge;
                return;
            }

            // Pass 3: Safe geometric ratio fallback (never exceeds outerR - 3.8m)
            if (RoundaboutInnerRadius <= 1.2f || RoundaboutInnerRadius >= outerR - 2.5f)
                RoundaboutInnerRadius = Math.Max(1.5f, Math.Min(outerR * 0.42f, outerR - 3.8f));
        }

        /// <summary>
        /// Emits deterministic concentric ring anchors (rb_r{ring}_{ang}) around a vanilla CS2 roundabout
        /// aligned to real live SecondaryLane / CarLane circulatory ring radii strictly inside the asphalt carriageway.
        /// </summary>
        public void PopulateVanillaRoundaboutRingAnchors(SurfaceField surface = null)
        {
            if (!IsVanillaRoundabout) return;
            ResolveVanillaRoundaboutRadii();
            if (RoundaboutInnerRadius <= 1.0f) return;

            Vec2 c = Center.XZ;
            float innerR = RoundaboutInnerRadius;

            float armDistSum = 0f;
            int armDistCnt = 0;
            for (int i = 0; i < Arms.Count; i++)
            {
                float d = Vec2.Distance(Arms[i].SeamCenter.XZ, c);
                if (d > innerR + 1.5f) { armDistSum += d; armDistCnt++; }
            }
            float avgArmDist = armDistCnt > 0 ? armDistSum / armDistCnt : 0f;
            float outerLimit = RoundaboutOuterRadius > innerR + 2.5f ? RoundaboutOuterRadius : (avgArmDist > innerR + 2.5f ? avgArmDist : innerR + 11.5f);
            if (avgArmDist > innerR + 2.5f) outerLimit = Math.Min(outerLimit, avgArmDist);
            float maxAllowedR = outerLimit - 0.85f;
            if (maxAllowedR < innerR + 1.0f) return;

            // 1. Collect constant-radius CarLane circulatory rings first to tightly bound the asphalt carriageway!
            var carRingCenters = new List<(float Radius, float Width)>();
            for (int i = 0; i < LanePaths.Count; i++)
            {
                CubicBezier b = LanePaths[i].Curve;
                if (b.EstimateLengthXZ(8) < 1.8f) continue;
                float minR = float.MaxValue, maxR = 0f, sumR = 0f;
                for (int k = 0; k <= 4; k++)
                {
                    float r = Vec2.Distance(b.EvaluateXZ(k * 0.25f), c);
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    sumR += r;
                }
                if (minR >= innerR - 0.15f && maxR <= maxAllowedR && (maxR - minR) <= 0.75f)
                    carRingCenters.Add((sumR * 0.2f, Math.Max(1.8f, LanePaths[i].Width)));
            }

            carRingCenters.Sort((a, b) => a.Radius.CompareTo(b.Radius));
            var mergedCarRings = new List<(float Radius, float Width)>();
            for (int i = 0; i < carRingCenters.Count; i++)
            {
                var cr = carRingCenters[i];
                if (mergedCarRings.Count > 0 && Math.Abs(cr.Radius - mergedCarRings[mergedCarRings.Count - 1].Radius) < 0.75f)
                {
                    var prev = mergedCarRings[mergedCarRings.Count - 1];
                    mergedCarRings[mergedCarRings.Count - 1] = ((prev.Radius + cr.Radius) * 0.5f, Math.Max(prev.Width, cr.Width));
                }
                else
                {
                    mergedCarRings.Add(cr);
                }
            }

            // Tighten outer cap to the outermost actual carriageway lane edge so dots NEVER spill onto sidewalks or grass!
            if (mergedCarRings.Count > 0)
            {
                var outerCar = mergedCarRings[mergedCarRings.Count - 1];
                float carOuterCap = outerCar.Radius + outerCar.Width * 0.5f + 0.45f;
                if (carOuterCap > innerR + 1.5f)
                    maxAllowedR = Math.Min(maxAllowedR, carOuterCap);
            }

            // 2. Collect native SecondaryLane marking rings (priority 0) strictly inside [innerR - 0.25, maxAllowedR]
            var rawRings = new List<(float Radius, AnchorKind Kind, int Priority)>();
            for (int i = 0; i < ReferenceCurves.Count; i++)
            {
                if (ReferenceCurves[i].Priority != 0) continue;
                CubicBezier b = ReferenceCurves[i].Curve;
                if (b.EstimateLengthXZ(8) < 1.5f) continue;
                float minR = float.MaxValue, maxR = 0f, sumR = 0f;
                for (int k = 0; k <= 4; k++)
                {
                    float r = Vec2.Distance(b.EvaluateXZ(k * 0.25f), c);
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    sumR += r;
                }
                if (minR >= innerR - 0.25f && maxR <= maxAllowedR && (maxR - minR) <= 0.65f)
                    rawRings.Add((sumR * 0.2f, AnchorKind.LaneDivider, 0));
            }

            if (mergedCarRings.Count > 0)
            {
                rawRings.Add((innerR + 0.14f, AnchorKind.RoadEdge, 1));
                for (int i = 0; i + 1 < mergedCarRings.Count; i++)
                {
                    float gap = mergedCarRings[i + 1].Radius - mergedCarRings[i].Radius;
                    if (gap >= 1.6f && gap <= 4.8f)
                        rawRings.Add(((mergedCarRings[i].Radius + mergedCarRings[i + 1].Radius) * 0.5f, AnchorKind.LaneDivider, 1));
                }
                var lastCar = mergedCarRings[mergedCarRings.Count - 1];
                float outerEdge = lastCar.Radius + lastCar.Width * 0.5f;
                if (outerEdge <= maxAllowedR)
                    rawRings.Add((outerEdge, AnchorKind.RoadEdge, 1));
            }
            else
            {
                rawRings.Add((innerR + 0.14f, AnchorKind.RoadEdge, 2));
                if (rawRings.Count == 1 && innerR + 3.2f < maxAllowedR - 0.6f)
                    rawRings.Add((innerR + 3.2f, AnchorKind.LaneDivider, 2));
            }

            // Always ensure an inner curb ring anchor exists flush on the central concrete island curb (innerR + 0.14m)
            bool hasInner = false;
            for (int i = 0; i < rawRings.Count; i++)
                if (Math.Abs(rawRings[i].Radius - (innerR + 0.14f)) < 0.70f) { hasInner = true; break; }
            if (!hasInner)
                rawRings.Add((innerR + 0.14f, AnchorKind.RoadEdge, 1));

            // Cluster nearby ring radii within 0.72m (prefer lower priority number = exact native SecondaryLane)
            rawRings.Sort((a, b) => a.Radius.CompareTo(b.Radius));
            var rings = new List<(float Radius, AnchorKind Kind, int Priority, int Count)>();
            for (int i = 0; i < rawRings.Count; i++)
            {
                var cand = rawRings[i];
                if (cand.Radius < innerR - 0.25f || cand.Radius > maxAllowedR) continue;
                if (rings.Count > 0 && Math.Abs(cand.Radius - rings[rings.Count - 1].Radius) < 0.72f)
                {
                    var prev = rings[rings.Count - 1];
                    if (cand.Priority < prev.Priority)
                        rings[rings.Count - 1] = (cand.Radius, cand.Kind, cand.Priority, 1);
                    else if (cand.Priority == prev.Priority)
                    {
                        int n = prev.Count + 1;
                        float avg = (prev.Radius * prev.Count + cand.Radius) / n;
                        AnchorKind k = (prev.Kind == AnchorKind.RoadEdge || cand.Kind == AnchorKind.RoadEdge) && avg < innerR + 0.9f
                            ? AnchorKind.RoadEdge
                            : prev.Kind;
                        rings[rings.Count - 1] = (avg, k, prev.Priority, n);
                    }
                }
                else
                {
                    rings.Add((cand.Radius, cand.Kind, cand.Priority, 1));
                }
            }
            // Subdivide any wide unmarked dark-asphalt carriageway gap (>= 4.6m) into equal ~3.2m concentric lane-divider rings
            // so 2-lane, 3-lane, and 4-lane roundabouts ALWAYS have crisp concentric lane divider anchors inside the asphalt!
            var subdividedRings = new List<(float Radius, AnchorKind Kind, int Priority, int Count)>(rings.Count + 3);
            for (int i = 0; i < rings.Count; i++)
            {
                subdividedRings.Add(rings[i]);
                if (i + 1 < rings.Count)
                {
                    float r0 = rings[i].Radius;
                    float r1 = rings[i + 1].Radius;
                    float gap = r1 - r0;
                    if (gap >= 4.6f)
                    {
                        int lanes = Math.Max(2, Math.Min(4, (int)Math.Round(gap / 3.2f)));
                        for (int d = 1; d < lanes; d++)
                            subdividedRings.Add((r0 + gap * d / lanes, AnchorKind.LaneDivider, 2, 1));
                    }
                }
            }
            rings = subdividedRings;
            if (rings.Count > 6) rings.RemoveRange(6, rings.Count - 6);

            // 2. Build deterministic polar angles (at every arm azimuth + midpoints, subdividing any > 100° span)
            var armAngles = new List<double>();
            for (int i = 0; i < Arms.Count; i++)
            {
                Vec2 d = Arms[i].SeamCenter.XZ - c;
                if (d.LengthSq > 1e-3f)
                    armAngles.Add(Math.Atan2(d.Z, d.X));
            }
            armAngles.Sort();

            var angles = new List<double>();
            if (armAngles.Count >= 2)
            {
                for (int i = 0; i < armAngles.Count; i++)
                {
                    double a0 = armAngles[i];
                    double a1 = i + 1 < armAngles.Count ? armAngles[i + 1] : armAngles[0] + Math.PI * 2.0;
                    double span = a1 - a0;
                    angles.Add(a0);
                    if (span > 0.35)
                    {
                        int divs = span > 2.6 ? 4 : (span > 1.75 ? 3 : 2);
                        for (int d = 1; d < divs; d++)
                            angles.Add(a0 + span * d / divs);
                    }
                }
            }
            else
            {
                for (int i = 0; i < 8; i++)
                    angles.Add(-Math.PI + i * (Math.PI * 0.25));
            }

            // 3. Emit deterministic ring anchors (rb_r{ringIdx}_{angIdx})
            int existingCount = Anchors.Count;
            for (int ri = 0; ri < rings.Count; ri++)
            {
                float r = rings[ri].Radius;
                AnchorKind kind = (ri == 0 && r < innerR + 0.95f) ? AnchorKind.RoadEdge : rings[ri].Kind;
                for (int ai = 0; ai < angles.Count; ai++)
                {
                    double ang = angles[ai];
                    Vec2 xz = new Vec2(c.X + (float)Math.Cos(ang) * r, c.Z + (float)Math.Sin(ang) * r);
                    bool collides = false;
                    for (int k = 0; k < existingCount; k++)
                    {
                        if (Vec2.DistanceSq(Anchors[k].Position.XZ, xz) < 0.65f * 0.65f)
                        {
                            collides = true;
                            break;
                        }
                    }
                    if (collides) continue;

                    float y = surface != null ? surface.SampleY(xz.X, xz.Z, Center.Y) : Center.Y;
                    Vec3 pos = new Vec3(xz.X, y, xz.Z);
                    Anchors.Add(new JunctionAnchor
                    {
                        Id = $"rb_r{ri}_{ai}",
                        Kind = kind,
                        ArmIndex = -1,
                        LaneSlot = 4000 + ri * 100 + ai,
                        Position = pos,
                        DefaultPosition = pos,
                        InwardDir = Vec2.Zero
                    });
                }
            }

            // 4. Extract real CS2 SecondaryLane marking splice endpoints inside the roundabout carriageway
            // (exact points where arm entry/exit lane markings meet the circulatory rings!)
            float spliceMaxR = outerLimit - 0.85f;
            var splicePts = new List<(Vec2 Pt, int Count)>();
            for (int i = 0; i < ReferenceCurves.Count; i++)
            {
                if (ReferenceCurves[i].Priority != 0) continue;
                CubicBezier b = ReferenceCurves[i].Curve;
                if (b.EstimateLengthXZ(8) < 1.0f) continue;
                for (int ep = 0; ep < 2; ep++)
                {
                    Vec2 p = ep == 0 ? b.A.XZ : b.D.XZ;
                    float r = Vec2.Distance(p, c);
                    if (r < innerR - 0.15f || r > spliceMaxR) continue;

                    bool nearExisting = false;
                    for (int k = 0; k < Anchors.Count; k++)
                    {
                        if (Vec2.DistanceSq(Anchors[k].Position.XZ, p) < 0.90f * 0.90f)
                        {
                            nearExisting = true;
                            break;
                        }
                    }
                    if (nearExisting) continue;

                    int mergedIdx = -1;
                    for (int s = 0; s < splicePts.Count; s++)
                    {
                        if (Vec2.DistanceSq(splicePts[s].Pt, p) < 0.65f * 0.65f)
                        {
                            mergedIdx = s;
                            break;
                        }
                    }
                    if (mergedIdx >= 0)
                    {
                        var ex = splicePts[mergedIdx];
                        int n = ex.Count + 1;
                        splicePts[mergedIdx] = ((ex.Pt * ex.Count + p) * (1f / n), n);
                    }
                    else
                    {
                        splicePts.Add((p, 1));
                    }
                }
            }

            splicePts.Sort((a, b) =>
            {
                int rCmp = ((int)Math.Round(Vec2.Distance(a.Pt, c) * 2f)).CompareTo((int)Math.Round(Vec2.Distance(b.Pt, c) * 2f));
                if (rCmp != 0) return rCmp;
                return Math.Atan2(a.Pt.Z - c.Z, a.Pt.X - c.X).CompareTo(Math.Atan2(b.Pt.Z - c.Z, b.Pt.X - c.X));
            });

            for (int si = 0; si < splicePts.Count; si++)
            {
                Vec2 xz = splicePts[si].Pt;
                float y = surface != null ? surface.SampleY(xz.X, xz.Z, Center.Y) : Center.Y;
                Vec3 pos = new Vec3(xz.X, y, xz.Z);
                Anchors.Add(new JunctionAnchor
                {
                    Id = $"rb_s{si}",
                    Kind = AnchorKind.LaneDivider,
                    ArmIndex = -1,
                    LaneSlot = 4900 + si,
                    Position = pos,
                    DefaultPosition = pos,
                    InwardDir = Vec2.Zero
                });
            }

            // 5. Emit symmetric arm-mouth gore flanking anchors on the outermost circulatory ring
            //    for any 2-way arm that doesn't already have flanking SecondaryLane splice points!
            if (rings.Count >= 2)
            {
                float outerRingR = rings[rings.Count - 1].Radius;
                for (int i = 0; i < Arms.Count; i++)
                {
                    ArmInfo arm = Arms[i];
                    if (arm.IncomingLaneSlots.Count == 0 || arm.OutgoingLaneSlots.Count == 0) continue;
                    Vec2 dArm = arm.SeamCenter.XZ - c;
                    if (dArm.Length < outerRingR + 1.0f) continue;
                    double armAng = Math.Atan2(dArm.Z, dArm.X);
                    double dAng = Math.Min(0.28, Math.Max(0.11, (Math.Min(Math.Max(arm.TotalWidth, 6f), 14f) * 0.24) / Math.Max(4.0, outerRingR)));
                    for (int side = -1; side <= 1; side += 2)
                    {
                        double ang = armAng + side * dAng;
                        Vec2 xz = new Vec2(c.X + (float)Math.Cos(ang) * outerRingR, c.Z + (float)Math.Sin(ang) * outerRingR);
                        bool nearAny = false;
                        for (int k = 0; k < Anchors.Count; k++)
                        {
                            if (Vec2.DistanceSq(Anchors[k].Position.XZ, xz) < 0.85f * 0.85f)
                            {
                                nearAny = true;
                                break;
                            }
                        }
                        if (nearAny) continue;
                        float y = surface != null ? surface.SampleY(xz.X, xz.Z, Center.Y) : Center.Y;
                        Vec3 pos = new Vec3(xz.X, y, xz.Z);
                        Anchors.Add(new JunctionAnchor
                        {
                            Id = $"rb_g{arm.ArmIndex}_{(side < 0 ? "L" : "R")}",
                            Kind = AnchorKind.LaneDivider,
                            ArmIndex = -1,
                            LaneSlot = 5000 + arm.ArmIndex * 2 + (side < 0 ? 0 : 1),
                            Position = pos,
                            DefaultPosition = pos,
                            InwardDir = Vec2.Zero
                        });
                    }
                }
            }
        }

        private static bool SolveTangentConstrainedHandles(
            Vec2 posA, Vec2 tStart, Vec2 posD, Vec2 tEndIn,
            float[] ts, Vec2[] targets,
            out float lenA, out float lenD)
        {
            lenA = lenD = 0f;
            float a11 = 0f, a12 = 0f, a22 = 0f, rhs1 = 0f, rhs2 = 0f;
            for (int k = 0; k < ts.Length; k++)
            {
                float t = ts[k];
                float u = 1f - t;
                float w0 = u * u * u + 3f * u * u * t;
                float w3 = 3f * u * t * t + t * t * t;
                Vec2 baseP = posA * w0 + posD * w3;
                Vec2 res = targets[k] - baseP;
                Vec2 v1 = tStart * (3f * u * u * t);
                Vec2 v2 = tEndIn * (3f * u * t * t);
                a11 += Vec2.Dot(v1, v1);
                a12 += Vec2.Dot(v1, v2);
                a22 += Vec2.Dot(v2, v2);
                rhs1 += Vec2.Dot(v1, res);
                rhs2 += Vec2.Dot(v2, res);
            }
            float det = a11 * a22 - a12 * a12;
            if (det < 1e-6f) return false;
            lenA = (a22 * rhs1 - a12 * rhs2) / det;
            lenD = (a11 * rhs2 - a12 * rhs1) / det;
            return lenA > 0.1f && lenD > 0.1f;
        }

        private bool TryMatchReferenceCurve(Vec3 posA, Vec3 posD, int maxPriority, float endpointTol, out CubicBezier bestCurve)
        {
            bestCurve = default;
            float bestScore = float.MaxValue;
            bool found = false;

            for (int i = 0; i < ReferenceCurves.Count; i++)
            {
                ReferenceCurve rc = ReferenceCurves[i];
                if (rc.Priority > maxPriority) continue;
                CubicBezier b = rc.Curve;
                float fwdA = Vec2.Distance(posA.XZ, b.A.XZ);
                float fwdD = Vec2.Distance(posD.XZ, b.D.XZ);
                float revA = Vec2.Distance(posA.XZ, b.D.XZ);
                float revD = Vec2.Distance(posD.XZ, b.A.XZ);

                if (fwdA <= endpointTol && fwdD <= endpointTol)
                {
                    float score = fwdA + fwdD + rc.Priority * 0.35f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestCurve = b;
                        found = true;
                    }
                }
                if (revA <= endpointTol && revD <= endpointTol)
                {
                    float score = revA + revD + rc.Priority * 0.35f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestCurve = new CubicBezier(b.D, b.C, b.B, b.A);
                        found = true;
                    }
                }
            }
            return found;
        }

        /// <summary>
        /// Fits a C1-smooth cubic Bezier parallel to CS2's real node CarLane trajectories (the faint tire tracks inside junctions).
        /// Matches both exact lane centers and lane dividers/edges sitting ±halfLaneWidth from flanking CarLanes,
        /// using 5-point tangent-constrained least-squares so endpoints have 0.0° kink and the belly hugs the tire track!
        /// </summary>
        private bool TryFitParallelCarLane(Vec3 posA, Vec2 dirA, Vec3 posD, Vec2 dirD, float startScale, float endScale, out CubicBezier result)
        {
            result = default;
            Vec2 nDirA = dirA.LengthSq > 1e-4f ? dirA.Normalized() : Vec2.Zero;
            Vec2 nDirD = dirD.LengthSq > 1e-4f ? dirD.Normalized() : Vec2.Zero;

            bool hasCenter = false, hasPosSide = false, hasNegSide = false;
            float bestCenterScore = float.MaxValue, bestPosScore = float.MaxValue, bestNegScore = float.MaxValue;
            Vec2[] centerPts = null, posPts = null, negPts = null;
            Vec2 centerT0 = Vec2.Zero, centerT1 = Vec2.Zero;
            Vec2 posT0 = Vec2.Zero, posT1 = Vec2.Zero;
            Vec2 negT0 = Vec2.Zero, negT1 = Vec2.Zero;

            float[] ts = { 0.20f, 0.35f, 0.50f, 0.65f, 0.80f };

            // Candidate parallel guides: all native CarLane trajectories + Priority-0 SecondaryNetLane markings (e.g. adjacent white dashed line!)
            var candidates = new List<(CubicBezier Curve, float MaxLat, float Bonus)>(LanePaths.Count + 8);
            for (int i = 0; i < LanePaths.Count; i++)
                candidates.Add((LanePaths[i].Curve, Math.Max(3.2f, LanePaths[i].Width * 0.95f), 0f));
            for (int i = 0; i < ReferenceCurves.Count; i++)
            {
                if (ReferenceCurves[i].Priority == 0)
                    candidates.Add((ReferenceCurves[i].Curve, 4.2f, -0.35f)); // Prefer parallel to an actual adjacent vanilla lane marking!
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                CubicBezier srcCurve = candidates[i].Curve;
                float maxLat = candidates[i].MaxLat;
                float bonus = candidates[i].Bonus;

                for (int rev = 0; rev < 2; rev++)
                {
                    CubicBezier b = rev == 0
                        ? srcCurve
                        : new CubicBezier(srcCurve.D, srcCurve.C, srcCurve.B, srcCurve.A);

                    if (Vec2.Distance(b.A.XZ, b.D.XZ) < 1.5f) continue;

                    Vec2 t0 = b.TangentXZ(0f);
                    Vec2 t1 = b.TangentXZ(1f);
                    if (t0.LengthSq < 1e-4f || t1.LengthSq < 1e-4f) continue;

                    // Must enter & leave along the same two arm directions as the anchors
                    if (nDirA.LengthSq > 0.5f && Vec2.Dot(t0, nDirA) < 0.70f) continue;
                    if (nDirD.LengthSq > 0.5f && Vec2.Dot(-t1, nDirD) < 0.70f) continue;

                    Vec2 dA = posA.XZ - b.A.XZ;
                    Vec2 dD = posD.XZ - b.D.XZ;
                    float long0 = Vec2.Dot(dA, t0);
                    float long1 = Vec2.Dot(dD, t1);
                    if (Math.Abs(long0) > 4.2f || Math.Abs(long1) > 4.2f) continue;

                    float lat0 = Vec2.Dot(dA, t0.Right());
                    float lat1 = Vec2.Dot(dD, t1.Right());
                    if (Math.Abs(lat0) > maxLat || Math.Abs(lat1) > maxLat) continue;
                    // Reject cross-lane mismatches (must stay on the same side of this CarLane/marking at both mouths)
                    if (Math.Abs(lat0 - lat1) > 1.65f || (lat0 * lat1 < -0.25f)) continue;

                    var pts = new Vec2[ts.Length];
                    for (int k = 0; k < ts.Length; k++)
                    {
                        float tk = ts[k];
                        Vec2 tan = b.TangentXZ(tk);
                        pts[k] = b.EvaluateXZ(tk)
                            + tan.Right() * (lat0 + (lat1 - lat0) * tk)
                            + tan * (long0 + (long1 - long0) * tk);
                    }

                    float score = Math.Abs(long0) * 0.5f + Math.Abs(long1) * 0.5f + Math.Abs(lat0 - lat1) * 1.25f + (Math.Abs(lat0) + Math.Abs(lat1)) * 0.20f + bonus;
                    float meanLat = (lat0 + lat1) * 0.5f;

                    if (Math.Abs(meanLat) <= 0.65f)
                    {
                        if (score < bestCenterScore)
                        {
                            bestCenterScore = score;
                            centerPts = pts;
                            centerT0 = t0;
                            centerT1 = t1;
                            hasCenter = true;
                        }
                    }
                    else if (meanLat > 0f)
                    {
                        if (score < bestPosScore)
                        {
                            bestPosScore = score;
                            posPts = pts;
                            posT0 = t0;
                            posT1 = t1;
                            hasPosSide = true;
                        }
                    }
                    else
                    {
                        if (score < bestNegScore)
                        {
                            bestNegScore = score;
                            negPts = pts;
                            negT0 = t0;
                            negT1 = t1;
                            hasNegSide = true;
                        }
                    }
                }
            }

            Vec2[] targets;
            Vec2 tStart, tEndIn;
            if (hasCenter)
            {
                targets = centerPts;
                tStart = nDirA.LengthSq > 0.5f ? nDirA : centerT0;
                tEndIn = nDirD.LengthSq > 0.5f ? nDirD : -centerT1;
            }
            else if (hasPosSide && hasNegSide)
            {
                // Lane divider sandwiched between two parallel turning CarLanes -> average both for exact median divider!
                targets = new Vec2[ts.Length];
                for (int k = 0; k < ts.Length; k++)
                    targets[k] = (posPts[k] + negPts[k]) * 0.5f;
                tStart = nDirA.LengthSq > 0.5f ? nDirA : (posT0 + negT0).Normalized();
                tEndIn = nDirD.LengthSq > 0.5f ? nDirD : -(posT1 + negT1).Normalized();
            }
            else if (hasPosSide)
            {
                targets = posPts;
                tStart = nDirA.LengthSq > 0.5f ? nDirA : posT0;
                tEndIn = nDirD.LengthSq > 0.5f ? nDirD : -posT1;
            }
            else if (hasNegSide)
            {
                targets = negPts;
                tStart = nDirA.LengthSq > 0.5f ? nDirA : negT0;
                tEndIn = nDirD.LengthSq > 0.5f ? nDirD : -negT1;
            }
            else
            {
                return false;
            }

            // Solve 2x2 least-squares for handle lengths (lenA, lenD) along exact mouth tangents (tStart, tEndIn)
            // P(t) = Base(t) + lenA * (3*(1-t)^2*t * tStart) + lenD * (3*(1-t)*t^2 * tEndIn)
            float a11 = 0f, a12 = 0f, a22 = 0f, rhs1 = 0f, rhs2 = 0f;
            for (int k = 0; k < ts.Length; k++)
            {
                float t = ts[k];
                float u = 1f - t;
                float w0 = u * u * u + 3f * u * u * t;
                float w3 = 3f * u * t * t + t * t * t;
                Vec2 baseP = posA.XZ * w0 + posD.XZ * w3;
                Vec2 res = targets[k] - baseP;
                Vec2 v1 = tStart * (3f * u * u * t);
                Vec2 v2 = tEndIn * (3f * u * t * t);
                a11 += Vec2.Dot(v1, v1);
                a12 += Vec2.Dot(v1, v2);
                a22 += Vec2.Dot(v2, v2);
                rhs1 += Vec2.Dot(v1, res);
                rhs2 += Vec2.Dot(v2, res);
            }

            float det = a11 * a22 - a12 * a12;
            if (det < 1e-6f) return false;

            float lenA = (a22 * rhs1 - a12 * rhs2) / det;
            float lenD = (a11 * rhs2 - a12 * rhs1) / det;
            float chord = Vec2.Distance(posA.XZ, posD.XZ);
            if (lenA <= 0.15f || lenD <= 0.15f || lenA > chord * 1.35f || lenD > chord * 1.35f)
                return false;

            lenA *= startScale;
            lenD *= endScale;
            float yB = posA.Y + (posD.Y - posA.Y) * (1f / 3f);
            float yC = posA.Y + (posD.Y - posA.Y) * (2f / 3f);
            result = new CubicBezier(
                posA,
                new Vec3(posA.X + tStart.X * lenA, yB, posA.Z + tStart.Z * lenA),
                new Vec3(posD.X + tEndIn.X * lenD, yC, posD.Z + tEndIn.Z * lenD),
                posD);
            return true;
        }

        /// <summary>
        /// Minimum-norm least-squares handle shift so pulling a cubic Bezier at parameter t by delta
        /// moves P(t) onto the exact target point without drifting.
        /// </summary>
        public static void ComputeBellyPullOffsets(
            float t,
            Vec2 delta,
            Vec2 initStartOffset,
            Vec2 initEndOffset,
            out Vec2 newStartOffset,
            out Vec2 newEndOffset)
        {
            float ct = CubicBezier.Clamp(t, 0.15f, 0.85f);
            float u = 1f - ct;
            float w1 = 3f * u * u * ct;
            float w2 = 3f * u * ct * ct;
            float denom = Math.Max(w1 * w1 + w2 * w2, 1e-5f);
            newStartOffset = initStartOffset + delta * (w1 / denom);
            newEndOffset = initEndOffset + delta * (w2 / denom);
        }

        /// <summary>
        /// Splits a user curve at parameter t (de Casteljau subdivision) into two C1-continuous curves sharing
        /// a new draggable FreePoint anchor at P(t), preserving exact shape (0.0mm jump) and all CurveRules.
        /// </summary>
        public bool SplitCurve(
            string curveId,
            float t,
            Func<string, string> nextId,
            out string leftCurveId,
            out string rightCurveId,
            out string midAnchorId)
        {
            leftCurveId = rightCurveId = midAnchorId = "";
            int idx = Curves.FindIndex(x => x.Id == curveId);
            if (idx < 0) return false;
            MarkingCurve src = Curves[idx];
            if (src.IsBoundary) return false;

            RebuildCurveGeometries();
            JunctionAnchor a0 = FindAnchor(src.StartAnchorId);
            JunctionAnchor a1 = FindAnchor(src.EndAnchorId);
            if (a0 == null || a1 == null) return false;

            float st = CubicBezier.Clamp(t, 0.12f, 0.88f);
            src.Geometry.Split(st, out CubicBezier leftGeo, out CubicBezier rightGeo);

            midAnchorId = nextId("fp");
            var midAnchor = new JunctionAnchor
            {
                Id = midAnchorId,
                Kind = AnchorKind.FreePoint,
                ArmIndex = -1,
                Position = leftGeo.D,
                InwardDir = Vec2.Zero
            };
            Anchors.Add(midAnchor);

            leftCurveId = nextId("c");
            rightCurveId = nextId("c");
            var leftCurve = new MarkingCurve
            {
                Id = leftCurveId,
                StartAnchorId = src.StartAnchorId,
                EndAnchorId = midAnchorId,
                IsStraight = src.IsStraight
            };
            var rightCurve = new MarkingCurve
            {
                Id = rightCurveId,
                StartAnchorId = midAnchorId,
                EndAnchorId = src.EndAnchorId,
                IsStraight = src.IsStraight
            };

            if (!src.IsStraight)
            {
                Vec2 dA = a0.InwardDir.LengthSq > 1e-6f ? a0.InwardDir : (midAnchor.Position.XZ - a0.Position.XZ).Normalized();
                Vec2 dMToA = (a0.Position.XZ - midAnchor.Position.XZ).Normalized();
                CubicBezier baseLeft = ConnectAnchors(a0.Position, dA, midAnchor.Position, dMToA);
                leftCurve.StartHandleOffset = leftGeo.B.XZ - baseLeft.B.XZ;
                leftCurve.EndHandleOffset = leftGeo.C.XZ - baseLeft.C.XZ;

                Vec2 dMToD = (a1.Position.XZ - midAnchor.Position.XZ).Normalized();
                Vec2 dD = a1.InwardDir.LengthSq > 1e-6f ? a1.InwardDir : (midAnchor.Position.XZ - a1.Position.XZ).Normalized();
                CubicBezier baseRight = ConnectAnchors(midAnchor.Position, dMToD, a1.Position, dD);
                rightCurve.StartHandleOffset = rightGeo.B.XZ - baseRight.B.XZ;
                rightCurve.EndHandleOffset = rightGeo.C.XZ - baseRight.C.XZ;
            }

            // Remap existing rules onto left [0..st] and right [st..1]
            for (int r = 0; r < src.Rules.Count; r++)
            {
                CurveRule rule = src.Rules[r];
                float r0 = CubicBezier.Clamp(rule.FromT, 0f, 1f);
                float r1 = CubicBezier.Clamp(rule.ToT, 0f, 1f);
                if (r1 < r0) { float tmp = r0; r0 = r1; r1 = tmp; }

                if (r0 < st - 1e-4f)
                {
                    leftCurve.Rules.Add(new CurveRule
                    {
                        Id = nextId("r"),
                        FromT = CubicBezier.Clamp(r0 / st, 0f, 1f),
                        ToT = CubicBezier.Clamp(Math.Min(r1, st) / st, 0f, 1f),
                        Style = rule.Style.Clone()
                    });
                }
                if (r1 > st + 1e-4f)
                {
                    float inv = 1f / (1f - st);
                    rightCurve.Rules.Add(new CurveRule
                    {
                        Id = nextId("r"),
                        FromT = CubicBezier.Clamp((Math.Max(r0, st) - st) * inv, 0f, 1f),
                        ToT = CubicBezier.Clamp((r1 - st) * inv, 0f, 1f),
                        Style = rule.Style.Clone()
                    });
                }
            }

            if (leftCurve.Rules.Count == 0 && src.Rules.Count > 0)
                leftCurve.Rules.Add(new CurveRule { Id = nextId("r"), FromT = 0f, ToT = 1f, Style = src.Rules[0].Style.Clone() });
            if (rightCurve.Rules.Count == 0 && src.Rules.Count > 0)
                rightCurve.Rules.Add(new CurveRule { Id = nextId("r"), FromT = 0f, ToT = 1f, Style = src.Rules[0].Style.Clone() });

            Curves.RemoveAt(idx);
            Curves.Insert(idx, rightCurve);
            Curves.Insert(idx, leftCurve);
            RebuildCurveGeometries();
            return true;
        }

        public const float DefaultDoubleLineHalfOffset = 0.17f;

        /// <summary>Finds the left (-1) and right (+1) DoubleLineSub children of a center divider anchor, if any.</summary>
        public bool FindDoubleLineSiblings(string centerAnchorId, out JunctionAnchor subLeft, out JunctionAnchor subRight)
        {
            subLeft = null;
            subRight = null;
            if (string.IsNullOrEmpty(centerAnchorId)) return false;
            for (int i = 0; i < Anchors.Count; i++)
            {
                JunctionAnchor a = Anchors[i];
                if (a.Kind != AnchorKind.DoubleLineSub || a.ParentAnchorId != centerAnchorId) continue;
                if (a.DoubleLineSide < 0) subLeft = a;
                else if (a.DoubleLineSide > 0) subRight = a;
            }
            return subLeft != null && subRight != null;
        }

        /// <summary>
        /// Resolves whether an anchor belongs to a double-line divider family (either the center LaneDivider
        /// or one of its DoubleLineSub left/right children) and reports its current side (-1, 0, +1).
        /// </summary>
        public bool ResolveDoubleLineFamily(
            string anchorId,
            out JunctionAnchor centerAnchor,
            out JunctionAnchor subLeft,
            out JunctionAnchor subRight,
            out int currentSide)
        {
            centerAnchor = null;
            subLeft = null;
            subRight = null;
            currentSide = 0;
            JunctionAnchor cur = FindAnchor(anchorId);
            if (cur == null) return false;

            if (cur.Kind == AnchorKind.DoubleLineSub && !string.IsNullOrEmpty(cur.ParentAnchorId))
            {
                centerAnchor = FindAnchor(cur.ParentAnchorId);
                currentSide = cur.DoubleLineSide;
                return centerAnchor != null && FindDoubleLineSiblings(centerAnchor.Id, out subLeft, out subRight);
            }
            if (FindDoubleLineSiblings(cur.Id, out subLeft, out subRight))
            {
                centerAnchor = cur;
                currentSide = 0;
                return true;
            }
            if (cur.Kind == AnchorKind.FreePoint && !string.IsNullOrEmpty(cur.ParentAnchorId))
            {
                centerAnchor = FindAnchor(cur.ParentAnchorId);
                currentSide = cur.DoubleLineSide;
                if (centerAnchor != null)
                    FindDoubleLineSiblings(centerAnchor.Id, out subLeft, out subRight);
                return subLeft != null && subRight != null;
            }
            return false;
        }

        /// <summary>
        /// Rebinds one endpoint (Start or End) of a MarkingCurve onto the screen-left (-1), center (0),
        /// or screen-right (+1) stripe of a double line. Uses native DoubleLineSub anchors when present,
        /// or creates/cleans a seam-aligned FreePoint offset when used on a generic anchor.
        /// </summary>
        public bool AlignCurveEndpointToDoubleLine(
            string curveId,
            bool isStart,
            int side,
            Vec2 screenRightXZ,
            Func<string, string> nextId,
            float fallbackHalfOffset = DefaultDoubleLineHalfOffset)
        {
            MarkingCurve curve = FindCurve(curveId);
            if (curve == null || curve.IsBoundary) return false;

            string curId = isStart ? curve.StartAnchorId : curve.EndAnchorId;
            JunctionAnchor cur = FindAnchor(curId);
            if (cur == null) return false;

            JunctionAnchor centerAnchor = cur;
            if (!string.IsNullOrEmpty(cur.ParentAnchorId))
            {
                JunctionAnchor parent = FindAnchor(cur.ParentAnchorId);
                if (parent != null) centerAnchor = parent;
            }

            string targetId;
            if (FindDoubleLineSiblings(centerAnchor.Id, out JunctionAnchor subL, out JunctionAnchor subR))
            {
                if (side == 0)
                {
                    targetId = centerAnchor.Id;
                }
                else
                {
                    JunctionAnchor leftChoice = subL;
                    JunctionAnchor rightChoice = subR;
                    if (screenRightXZ.LengthSq > 1e-4f)
                    {
                        Vec2 sr = screenRightXZ.Normalized();
                        float dL = Vec2.Dot(subL.Position.XZ - centerAnchor.Position.XZ, sr);
                        float dR = Vec2.Dot(subR.Position.XZ - centerAnchor.Position.XZ, sr);
                        if (dL > dR)
                        {
                            leftChoice = subR;
                            rightChoice = subL;
                        }
                    }
                    targetId = side < 0 ? leftChoice.Id : rightChoice.Id;
                }
            }
            else
            {
                // Generic fallback for dividers/anchors without pre-extracted DoubleLineSub children
                if (side == 0)
                {
                    targetId = centerAnchor.Id;
                }
                else
                {
                    Vec2 fwd = centerAnchor.InwardDir.LengthSq > 1e-6f
                        ? centerAnchor.InwardDir.Normalized()
                        : (isStart ? curve.Geometry.TangentXZ(0f) : -curve.Geometry.TangentXZ(1f));
                    Vec2 rightAxis = fwd.LengthSq > 1e-6f ? fwd.Right() : new Vec2(1f, 0f);
                    if (screenRightXZ.LengthSq > 1e-4f && Vec2.Dot(rightAxis, screenRightXZ) < 0f)
                        rightAxis = -rightAxis;

                    float shift = (side < 0 ? -1f : 1f) * Math.Max(0.05f, fallbackHalfOffset);
                    Vec3 pos = new Vec3(
                        centerAnchor.Position.X + rightAxis.X * shift,
                        centerAnchor.Position.Y,
                        centerAnchor.Position.Z + rightAxis.Z * shift);

                    bool curReusable = cur.Kind == AnchorKind.FreePoint && cur.ParentAnchorId == centerAnchor.Id && !IsAnchorShared(cur.Id, curve.Id);
                    if (curReusable)
                    {
                        cur.Position = pos;
                        cur.DefaultPosition = pos;
                        cur.InwardDir = centerAnchor.InwardDir;
                        cur.DoubleLineSide = (sbyte)(side < 0 ? -1 : 1);
                        targetId = cur.Id;
                    }
                    else
                    {
                        var fp = new JunctionAnchor
                        {
                            Id = nextId("fp"),
                            Kind = AnchorKind.FreePoint,
                            ArmIndex = centerAnchor.ArmIndex,
                            LaneSlot = -1,
                            Position = pos,
                            DefaultPosition = pos,
                            InwardDir = centerAnchor.InwardDir,
                            IsIncoming = centerAnchor.IsIncoming,
                            IsOutgoing = centerAnchor.IsOutgoing,
                            ParentAnchorId = centerAnchor.Id,
                            DoubleLineSide = (sbyte)(side < 0 ? -1 : 1)
                        };
                        Anchors.Add(fp);
                        targetId = fp.Id;
                    }
                }
            }

            if (isStart) curve.StartAnchorId = targetId;
            else curve.EndAnchorId = targetId;
            curve.UseFixedGeometry = false;

            // Clean up orphaned shifted FreePoint if we switched away from it
            if (cur.Id != targetId && cur.Kind == AnchorKind.FreePoint && !string.IsNullOrEmpty(cur.ParentAnchorId) && !IsAnchorShared(cur.Id, null))
                Anchors.Remove(cur);

            RebuildCurveGeometries();
            return true;
        }

        /// <summary>Removes painted curves together with the private points that only they used.</summary>
        public int RemoveCurves(Predicate<MarkingCurve> match)
        {
            var ends = new HashSet<string>();
            int removed = Curves.RemoveAll(c =>
            {
                if (c.IsBoundary || !match(c)) return false;
                if (c.StartAnchorId != null) ends.Add(c.StartAnchorId);
                if (c.EndAnchorId != null) ends.Add(c.EndAnchorId);
                return true;
            });
            if (removed > 0) Anchors.RemoveAll(a => ends.Contains(a.Id) && IsUnusedPoint(a));
            return removed;
        }

        /// <summary>Removes every added point that no curve uses, including those left behind by older versions.</summary>
        public int RemoveUnusedPoints() => Anchors.RemoveAll(IsUnusedPoint);

        public int CountUnusedPoints()
        {
            int count = 0;
            for (int i = 0; i < Anchors.Count; i++)
                if (IsUnusedPoint(Anchors[i])) count++;
            return count;
        }

        private bool IsUnusedPoint(JunctionAnchor a) =>
            (a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint) && !IsAnchorShared(a.Id, null);

        private bool IsAnchorShared(string anchorId, string ignoreCurveId)
        {
            for (int i = 0; i < Curves.Count; i++)
            {
                MarkingCurve c = Curves[i];
                if (c.IsBoundary || (!string.IsNullOrEmpty(ignoreCurveId) && c.Id == ignoreCurveId)) continue;
                if (c.StartAnchorId == anchorId || c.EndAnchorId == anchorId) return true;
            }
            return false;
        }

        /// <summary>Recomputes all non-boundary MarkingCurve geometries from their anchors and handle parameters.</summary>
        public void RebuildCurveGeometries()
        {
            // Keep implicit mouth_{armIndex} chords synced if user dragged any outer arm anchor to calibrate it
            for (int i = 0; i < Curves.Count; i++)
            {
                MarkingCurve c = Curves[i];
                if (!c.IsBoundary || c.Id == null || !c.Id.StartsWith("mouth_", StringComparison.Ordinal)) continue;
                if (!int.TryParse(c.Id.Substring(6), out int armIdx)) continue;
                JunctionAnchor first = null, last = null;
                for (int k = 0; k < Anchors.Count; k++)
                {
                    JunctionAnchor a = Anchors[k];
                    if (a.ArmIndex != armIdx || a.Kind == AnchorKind.Setback || a.Kind == AnchorKind.Corner || a.Kind == AnchorKind.DoubleLineSub) continue;
                    if (first == null) first = a;
                    last = a;
                }
                if (first != null && last != null && first != last)
                    c.Geometry = CubicBezier.Straight(first.Position, last.Position);
            }

            // First update CurvePoint anchors hosted on boundary/primary curves
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < Anchors.Count; i++)
                {
                    JunctionAnchor a = Anchors[i];
                    if (a.Kind == AnchorKind.CurvePoint && !string.IsNullOrEmpty(a.HostCurveId))
                    {
                        MarkingCurve host = FindCurve(a.HostCurveId);
                        if (host != null)
                        {
                            a.Position = host.Geometry.Evaluate(a.HostT);
                            a.InwardDir = host.Geometry.TangentXZ(a.HostT);
                        }
                    }
                }

                for (int i = 0; i < Curves.Count; i++)
                {
                    MarkingCurve c = Curves[i];
                    if (c.IsBoundary || c.UseFixedGeometry) continue;
                    JunctionAnchor a0 = FindAnchor(c.StartAnchorId);
                    JunctionAnchor a1 = FindAnchor(c.EndAnchorId);
                    if (a0 == null || a1 == null) continue;

                    CubicBezier baseCurve;
                    if (c.IsStraight)
                    {
                        baseCurve = CubicBezier.Straight(a0.Position, a1.Position);
                    }
                    else
                    {
                        baseCurve = ConnectAnchors(a0.Position, a0.InwardDir, a1.Position, a1.InwardDir, c.StartHandleScale, c.EndHandleScale);
                    }

                    Vec3 b = new Vec3(baseCurve.B.X + c.StartHandleOffset.X, baseCurve.B.Y, baseCurve.B.Z + c.StartHandleOffset.Z);
                    Vec3 cc = new Vec3(baseCurve.C.X + c.EndHandleOffset.X, baseCurve.C.Y, baseCurve.C.Z + c.EndHandleOffset.Z);
                    c.Geometry = new CubicBezier(baseCurve.A, b, cc, baseCurve.D);
                }
            }

            // Update attached symbols
            for (int i = 0; i < Symbols.Count; i++)
            {
                MarkingSymbol sym = Symbols[i];
                if (!string.IsNullOrEmpty(sym.HostCurveId))
                {
                    MarkingCurve host = FindCurve(sym.HostCurveId);
                    if (host != null)
                    {
                        Vec3 p = host.Geometry.Evaluate(sym.HostT);
                        Vec2 tan = host.Geometry.TangentXZ(sym.HostT);
                        Vec2 right = tan.Right();
                        sym.Position = new Vec3(p.X + right.X * sym.LateralOffset, p.Y, p.Z + right.Z * sym.LateralOffset);
                        sym.YawRad = (float)Math.Atan2(tan.X, tan.Z);
                    }
                }
            }
        }

        /// <summary>
        /// Checks whether an ID is already used by any curve, rule, anchor, filler, symbol, or stroke group in this workspace.
        /// </summary>
        public bool IsIdUsed(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < Curves.Count; i++)
            {
                MarkingCurve c = Curves[i];
                if (c.Id == id || c.StrokeGroupId == id) return true;
                for (int r = 0; r < c.Rules.Count; r++)
                    if (c.Rules[r].Id == id) return true;
            }
            for (int i = 0; i < Anchors.Count; i++)
                if (Anchors[i].Id == id) return true;
            for (int i = 0; i < Fillers.Count; i++)
                if (Fillers[i].Id == id) return true;
            for (int i = 0; i < Symbols.Count; i++)
                if (Symbols[i].Id == id) return true;
            return false;
        }

        /// <summary>
        /// Allocates a collision-free "{prefix}_{seq}" ID within this workspace, advancing seq past any existing IDs
        /// (critical after reloading a saved city where a session-local counter restarts from 1!).
        /// </summary>
        public string AllocateId(string prefix, ref int seq)
        {
            if (seq < 1) seq = 1;
            while (true)
            {
                string candidate = $"{prefix}_{seq++}";
                if (!IsIdUsed(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// Auto-heals any duplicate Curve/Rule/Anchor/Filler/Symbol IDs loaded from older saves:
        /// keeps the first occurrence intact (preserving BoundaryArcs &amp; intersection references)
        /// and reassigns unique IDs to subsequent duplicates so selection &amp; DCEL topology never collide.
        /// </summary>
        public int RepairDuplicateIds()
        {
            int repaired = 0;
            int fixSeq = 1;
            var used = new HashSet<string>(StringComparer.Ordinal);

            string TakeUnique(string prefix, string cur)
            {
                if (!string.IsNullOrEmpty(cur) && used.Add(cur))
                    return cur;
                repaired++;
                while (true)
                {
                    string cand = $"{prefix}_u{fixSeq++}";
                    if (!IsIdUsed(cand) && used.Add(cand))
                        return cand;
                }
            }

            // Register all boundary & anchor IDs first so non-boundary items never steal them
            for (int i = 0; i < Anchors.Count; i++)
            {
                JunctionAnchor a = Anchors[i];
                if (a.Kind != AnchorKind.FreePoint && a.Kind != AnchorKind.CurvePoint)
                {
                    if (!string.IsNullOrEmpty(a.Id)) used.Add(a.Id);
                }
                else
                {
                    a.Id = TakeUnique("fp", a.Id);
                }
            }

            for (int i = 0; i < Curves.Count; i++)
            {
                MarkingCurve c = Curves[i];
                if (c.IsBoundary)
                {
                    if (!string.IsNullOrEmpty(c.Id)) used.Add(c.Id);
                }
                else
                {
                    c.Id = TakeUnique("c", c.Id);
                }
                for (int r = 0; r < c.Rules.Count; r++)
                    c.Rules[r].Id = TakeUnique("r", c.Rules[r].Id);
            }

            for (int i = 0; i < Fillers.Count; i++)
                Fillers[i].Id = TakeUnique("fill", Fillers[i].Id);

            for (int i = 0; i < Symbols.Count; i++)
                Symbols[i].Id = TakeUnique("sym", Symbols[i].Id);

            return repaired;
        }

        /// <summary>
        /// Resolves the primary editable CurveRule for a curve (matching preferredRuleId when valid,
        /// otherwise falling back to the first visible rule or Rules[0]). Never returns null when Rules.Count > 0.
        /// </summary>
        public static CurveRule ResolvePrimaryRule(MarkingCurve curve, string preferredRuleId)
        {
            if (curve == null || curve.Rules.Count == 0) return null;
            if (!string.IsNullOrEmpty(preferredRuleId))
            {
                CurveRule exact = curve.Rules.Find(x => x.Id == preferredRuleId);
                if (exact != null) return exact;
            }
            for (int i = 0; i < curve.Rules.Count; i++)
            {
                if (curve.Rules[i].Style != null && curve.Rules[i].Style.Kind != LineStyleKind.None)
                    return curve.Rules[i];
            }
            return curve.Rules[0];
        }

        /// <summary>
        /// Applies a LineStyle cleanly to the selected curve (or entire multi-segment StrokeGroup),
        /// resilient to empty/stale SelectedRuleId and CAD-trimmed multi-rule curves.
        /// When singleRuleOnly is true (RuleSegment mode), only the resolved rule is modified;
        /// otherwise every visible rule on the curve (or stroke group) updates together in unison.
        /// </summary>
        public bool ApplyStyleToSelection(
            string curveId,
            ref string selectedRuleId,
            IReadOnlyList<string> strokeCurveIds,
            bool singleRuleOnly,
            LineStyle baseStyle)
        {
            if (string.IsNullOrEmpty(curveId) || baseStyle == null) return false;
            MarkingCurve c = FindCurve(curveId);
            CurveRule primary = ResolvePrimaryRule(c, selectedRuleId);
            if (c == null || primary == null) return false;

            selectedRuleId = primary.Id ?? "";

            if (singleRuleOnly)
            {
                primary.Style = baseStyle.Clone();
                return true;
            }

            if (strokeCurveIds != null && strokeCurveIds.Count > 1)
                return ApplyStyleToStrokeGroup(strokeCurveIds, baseStyle);

            bool anyVisible = false;
            for (int i = 0; i < c.Rules.Count; i++)
            {
                if (c.Rules[i].Style != null && c.Rules[i].Style.Kind != LineStyleKind.None)
                {
                    c.Rules[i].Style = baseStyle.Clone();
                    anyVisible = true;
                }
            }
            if (!anyVisible)
                primary.Style = baseStyle.Clone();
            return true;
        }

        /// <summary>
        /// Applies a base LineStyle across a multi-segment StrokeGroup, smoothly interpolating start->end
        /// tapered lane/shoulder widths and matching lateral offset signs across all visible rules of every segment.
        /// </summary>
        public bool ApplyStyleToStrokeGroup(IReadOnlyList<string> curveIds, LineStyle baseStyle)
        {
            if (curveIds == null || curveIds.Count == 0 || baseStyle == null) return false;
            var group = new List<(MarkingCurve Curve, float Len)>(curveIds.Count);
            float totalLen = 0f;
            for (int i = 0; i < curveIds.Count; i++)
            {
                MarkingCurve sc = FindCurve(curveIds[i]);
                if (sc == null || sc.Rules.Count == 0) continue;
                CurveRule r = ResolvePrimaryRule(sc, null);
                float segLen = sc.Geometry.SubCurve(r.FromT, r.ToT).EstimateLengthXZ(24);
                group.Add((sc, Math.Max(0.05f, segLen)));
                totalLen += Math.Max(0.05f, segLen);
            }
            if (group.Count == 0) return false;

            bool hasTaper = baseStyle.EndLaneWidth > 0.05f && Math.Abs(baseStyle.EndLaneWidth - baseStyle.CrosswalkLength) > 0.02f;
            bool hasLatOff = Math.Abs(baseStyle.LateralOffset) > 1e-4f;
            float acc = 0f;
            for (int i = 0; i < group.Count; i++)
            {
                MarkingCurve sc = group[i].Curve;
                CurveRule r0 = ResolvePrimaryRule(sc, null);
                LineStyle segStyle = baseStyle.Clone();
                bool flipped = false;
                if ((hasTaper || hasLatOff) && group.Count > 1)
                {
                    CubicBezier curSub = sc.Geometry.SubCurve(r0.FromT, r0.ToT);
                    if (i + 1 < group.Count)
                    {
                        Vec2 nextMid = group[i + 1].Curve.Geometry.EvaluateXZ(0.5f);
                        flipped = Vec2.DistanceSq(curSub.A.XZ, nextMid) < Vec2.DistanceSq(curSub.D.XZ, nextMid);
                    }
                    else if (i > 0)
                    {
                        Vec2 prevMid = group[i - 1].Curve.Geometry.EvaluateXZ(0.5f);
                        flipped = Vec2.DistanceSq(curSub.D.XZ, prevMid) < Vec2.DistanceSq(curSub.A.XZ, prevMid);
                    }
                }
                if (hasTaper && totalLen > 0.1f)
                {
                    float u0 = acc / totalLen;
                    float u1 = (acc + group[i].Len) / totalLen;
                    float w0 = baseStyle.CrosswalkLength + (baseStyle.EndLaneWidth - baseStyle.CrosswalkLength) * u0;
                    float w1 = baseStyle.CrosswalkLength + (baseStyle.EndLaneWidth - baseStyle.CrosswalkLength) * u1;
                    segStyle.CrosswalkLength = flipped ? w1 : w0;
                    segStyle.EndLaneWidth = flipped ? w0 : w1;
                }
                if (hasLatOff && flipped)
                    segStyle.LateralOffset = -baseStyle.LateralOffset;

                bool anyVisible = false;
                for (int ri = 0; ri < sc.Rules.Count; ri++)
                {
                    if (sc.Rules[ri].Style != null && sc.Rules[ri].Style.Kind != LineStyleKind.None)
                    {
                        sc.Rules[ri].Style = segStyle.Clone();
                        anyVisible = true;
                    }
                }
                if (!anyVisible && sc.Rules.Count > 0)
                    sc.Rules[0].Style = segStyle.Clone();

                acc += group[i].Len;
            }
            return true;
        }
    }

    /// <summary>
    /// A user-saved named LineStyle template persisted across cities and game sessions.
    /// </summary>
    public sealed class SavedStyleTemplate
    {
        public string Id = "";
        public string Name = "";
        public LineStyle Style = new LineStyle();

        public SavedStyleTemplate Clone() => new SavedStyleTemplate
        {
            Id = Id ?? "",
            Name = Name ?? "",
            Style = Style != null ? Style.Clone() : new LineStyle()
        };
    }

    /// <summary>
    /// Pure manager for user-saved named LineStyle templates (save/overwrite by name, rename, delete, max 24).
    /// </summary>
    public static class StyleTemplateStore
    {
        public const int DefaultMaxItems = 24;

        public static SavedStyleTemplate SaveOrUpdate(
            List<SavedStyleTemplate> templates,
            string rawName,
            LineStyle style,
            out bool updatedExisting,
            int maxItems = DefaultMaxItems)
        {
            updatedExisting = false;
            if (templates == null || style == null || style.Kind == LineStyleKind.None) return null;
            if (maxItems < 1) maxItems = 1;

            string cleanName = (rawName ?? "").Trim();
            if (string.IsNullOrEmpty(cleanName))
            {
                int num = templates.Count + 1;
                while (templates.Exists(t => t != null && string.Equals(t.Name, $"模板 {num}", StringComparison.OrdinalIgnoreCase)))
                    num++;
                cleanName = $"模板 {num}";
            }
            if (cleanName.Length > 32)
                cleanName = cleanName.Substring(0, 32).Trim();

            for (int i = 0; i < templates.Count; i++)
            {
                SavedStyleTemplate existing = templates[i];
                if (existing != null && string.Equals(existing.Name, cleanName, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Name = cleanName;
                    existing.Style = style.Clone();
                    if (i > 0)
                    {
                        templates.RemoveAt(i);
                        templates.Insert(0, existing);
                    }
                    updatedExisting = true;
                    return existing;
                }
            }

            int seq = 1;
            string id;
            while (true)
            {
                id = $"tpl_{seq++}";
                if (!templates.Exists(t => t != null && string.Equals(t.Id, id, StringComparison.Ordinal)))
                    break;
            }

            var created = new SavedStyleTemplate
            {
                Id = id,
                Name = cleanName,
                Style = style.Clone()
            };
            templates.Insert(0, created);
            while (templates.Count > maxItems)
                templates.RemoveAt(templates.Count - 1);
            return created;
        }

        public static bool Rename(List<SavedStyleTemplate> templates, string id, string rawName)
        {
            if (templates == null || string.IsNullOrEmpty(id)) return false;
            string cleanName = (rawName ?? "").Trim();
            if (string.IsNullOrEmpty(cleanName)) return false;
            if (cleanName.Length > 32)
                cleanName = cleanName.Substring(0, 32).Trim();

            SavedStyleTemplate target = templates.Find(t => t != null && string.Equals(t.Id, id, StringComparison.Ordinal));
            if (target == null) return false;
            target.Name = cleanName;
            return true;
        }

        public static bool Delete(List<SavedStyleTemplate> templates, string id, out string removedName)
        {
            removedName = "";
            if (templates == null || string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < templates.Count; i++)
            {
                if (templates[i] != null && string.Equals(templates[i].Id, id, StringComparison.Ordinal))
                {
                    removedName = templates[i].Name ?? "";
                    templates.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }
}
