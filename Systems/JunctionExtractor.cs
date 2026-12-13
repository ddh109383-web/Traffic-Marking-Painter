using System;
using System.Collections.Generic;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using JunctionMarkings.Geo;
using Unity.Entities;
using Unity.Mathematics;
using LaneFlags = Game.Prefabs.LaneFlags;
using SubLane = Game.Net.SubLane;
using CarLane = Game.Net.CarLane;
using SecondaryLane = Game.Net.SecondaryLane;
using UtilityLane = Game.Net.UtilityLane;
using TrackLane = Game.Net.TrackLane;

namespace JunctionMarkings
{
    /// <summary>
    /// Reads live CS2 ECS data for:
    /// - Standard intersections (Node with ConnectedEdge >= 3, or junction transition)
    /// - Vanilla CS2 Roundabouts (Node with Game.Net.Roundabout)
    /// - Multi-node custom Roundabout / Junction Clusters (auto-detected ring of short one-way edges, or user Shift+Clicked nodes)
    /// Produces an accurate JunctionWorkspace (exact boundary anchors aligned to SecondaryNetLane endpoints,
    /// implicit kerb boundary curves, real SubLane paths) and a high-precision 3D SurfaceField.
    /// </summary>
    internal static class JunctionExtractor
    {
        private static Vec3 ToV3(float3 v) => new Vec3(v.x, v.y, v.z);

        private static CubicBezier ToBezier(Bezier4x3 b) =>
            new CubicBezier(ToV3(b.a), ToV3(b.b), ToV3(b.c), ToV3(b.d));

        public static bool IsRoadNode(EntityManager em, Entity node)
        {
            return CountLiveRoadEdges(em, node) >= 2;
        }

        /// <summary>
        /// Returns true only for real intersections (3+ road arms) or vanilla roundabouts.
        /// </summary>
        public static bool IsTrueIntersectionNode(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node) || em.HasComponent<Deleted>(node) || em.HasComponent<Game.Tools.Temp>(node))
                return false;
            if (em.HasComponent<Roundabout>(node)) return true;
            return CountLiveRoadEdges(em, node) >= 3;
        }

        /// <summary>
        /// Returns true for a 2-edge road transition node that has a real editable area —
        /// e.g. lane-drop / width transitions (6-lane -> 4-lane) or nodes stretched wider/longer with Node Controller.
        /// Excludes ordinary unmodified 2-edge middle road seams so normal highways stay seamlessly selectable as road segments.
        /// </summary>
        public static bool IsEditableTransitionNode(EntityManager em, Entity node, out float nodeSpan, out Vec3 visualCenter)
        {
            nodeSpan = 0f;
            visualCenter = Vec3.Zero;
            if (node == Entity.Null || !em.Exists(node) || em.HasComponent<Deleted>(node) || em.HasComponent<Game.Tools.Temp>(node))
                return false;
            if (!em.TryGetComponent(node, out Node nodeData) || !em.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> edges))
                return false;

            visualCenter = ToV3(nodeData.m_Position);
            Entity e0 = Entity.Null, e1 = Entity.Null;
            int liveCount = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                Entity e = edges[i].m_Edge;
                if (!IsLiveRoadEdge(em, e)) continue;
                liveCount++;
                if (liveCount == 1) e0 = e;
                else if (liveCount == 2) e1 = e;
            }
            if (liveCount != 2) return false;

            float GetNodeGeomSpan(Entity e)
            {
                if (!em.TryGetComponent(e, out Edge ends)) return 0f;
                EdgeNodeGeometry g;
                if (ends.m_Start == node && em.TryGetComponent(e, out StartNodeGeometry sg)) g = sg.m_Geometry;
                else if (ends.m_End == node && em.TryGetComponent(e, out EndNodeGeometry eg)) g = eg.m_Geometry;
                else return 0f;
                return math.max(math.max(g.m_Left.m_Length.x, g.m_Left.m_Length.y),
                                math.max(g.m_Right.m_Length.x, g.m_Right.m_Length.y));
            }

            bool TryGetSeamMid(Entity e, out float3 mid)
            {
                mid = float3.zero;
                if (!em.TryGetComponent(e, out Edge ends) || !em.TryGetComponent(e, out EdgeGeometry eg)) return false;
                bool isStart = ends.m_Start == node;
                if (!isStart && ends.m_End != node) return false;
                Segment seg = isStart ? eg.m_Start : eg.m_End;
                float t = isStart ? 0f : 1f;
                mid = (MathUtils.Position(seg.m_Left, t) + MathUtils.Position(seg.m_Right, t)) * 0.5f;
                return true;
            }

            float geomSpan = GetNodeGeomSpan(e0) + GetNodeGeomSpan(e1);
            float seamDist = 0f;
            if (TryGetSeamMid(e0, out float3 mid0) && TryGetSeamMid(e1, out float3 mid1))
            {
                seamDist = math.distance(mid0.xz, mid1.xz);
                visualCenter = ToV3((mid0 + mid1) * 0.5f);
            }
            nodeSpan = Math.Max(geomSpan, seamDist);

            float GetWidth(Entity e)
            {
                if (em.TryGetComponent(e, out Composition comp) &&
                    em.TryGetComponent(comp.m_Edge, out NetCompositionData cd))
                    return cd.m_Width;
                return 0f;
            }

            float wDiff = Math.Abs(GetWidth(e0) - GetWidth(e1));
            // Node Controller stretched seam (span >= 3.0m) OR road width / lane-count transition (>= 1.5m width delta)
            return nodeSpan >= 3.0f || (wDiff >= 1.5f && nodeSpan >= 0.8f);
        }

        private static int CountLiveRoadEdges(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node) || em.HasComponent<Deleted>(node) || em.HasComponent<Game.Tools.Temp>(node))
                return 0;
            if (!em.HasComponent<Node>(node) || !em.HasBuffer<ConnectedEdge>(node))
                return 0;
            DynamicBuffer<ConnectedEdge> edges = em.GetBuffer<ConnectedEdge>(node, true);
            int roadCount = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                Entity e = edges[i].m_Edge;
                if (IsLiveRoadEdge(em, e)) roadCount++;
            }
            return roadCount;
        }

        public static bool IsLiveRoadEdge(EntityManager em, Entity edge) =>
            edge != Entity.Null && em.Exists(edge) && !em.HasComponent<Deleted>(edge) && !em.HasComponent<Game.Tools.Temp>(edge) &&
            em.HasComponent<Edge>(edge) && em.HasComponent<Road>(edge) && em.HasComponent<EdgeGeometry>(edge);

        public static bool AreAdjacentRoadEdges(EntityManager em, Entity edgeA, Entity edgeB)
        {
            if (edgeA == edgeB || !IsLiveRoadEdge(em, edgeA) || !IsLiveRoadEdge(em, edgeB))
                return false;
            if (!em.TryGetComponent(edgeA, out Edge a) || !em.TryGetComponent(edgeB, out Edge b))
                return false;
            return a.m_Start == b.m_Start || a.m_Start == b.m_End || a.m_End == b.m_Start || a.m_End == b.m_End;
        }

        /// <summary>
        /// Attempts to auto-detect a multi-node custom roundabout ring starting from a clicked Node:
        /// follows short curved/one-way road segments (length &lt;= 75m) that form a closed loop of 3..12 nodes
        /// within radius &lt;= 95m. Returns just { seedNode } if not part of a custom ring.
        /// </summary>
        public static List<Entity> DetectRoundaboutCluster(EntityManager em, Entity seedNode)
        {
            var single = new List<Entity> { seedNode };
            if (!IsRoadNode(em, seedNode) || em.HasComponent<Roundabout>(seedNode))
                return single;

            float3 seedPos = em.GetComponentData<Node>(seedNode).m_Position;
            // BFS along one-way short edges to find a small closed cycle returning to seedNode
            var parentNode = new Dictionary<Entity, Entity>();
            var parentEdge = new Dictionary<Entity, Entity>();
            var depth = new Dictionary<Entity, int> { [seedNode] = 0 };
            var queue = new Queue<Entity>();
            queue.Enqueue(seedNode);

            Entity cycleCloseA = Entity.Null;
            Entity cycleCloseB = Entity.Null;

            while (queue.Count > 0 && cycleCloseA == Entity.Null)
            {
                Entity cur = queue.Dequeue();
                int d = depth[cur];
                if (d >= 8) continue;

                DynamicBuffer<ConnectedEdge> edges = em.GetBuffer<ConnectedEdge>(cur, true);
                for (int i = 0; i < edges.Length; i++)
                {
                    Entity edge = edges[i].m_Edge;
                    if (!IsLiveRoadEdge(em, edge) || !em.TryGetComponent(edge, out Edge ends) || !em.TryGetComponent(edge, out Curve curve))
                        continue;
                    if (curve.m_Length > 68f || curve.m_Length < 2f)
                        continue;
                    if (!IsOneWayRoad(em, edge))
                        continue;

                    Entity next = ends.m_Start == cur ? ends.m_End : (ends.m_End == cur ? ends.m_Start : Entity.Null);
                    if (next == Entity.Null || !IsRoadNode(em, next)) continue;
                    if (parentNode.TryGetValue(cur, out Entity p) && p == next) continue;

                    float3 nextPos = em.GetComponentData<Node>(next).m_Position;
                    if (math.distance(seedPos.xz, nextPos.xz) > 110f) continue;

                    if (next == seedNode && d >= 2)
                    {
                        cycleCloseA = cur;
                        cycleCloseB = seedNode;
                        break;
                    }

                    if (!depth.ContainsKey(next))
                    {
                        depth[next] = d + 1;
                        parentNode[next] = cur;
                        parentEdge[next] = edge;
                        queue.Enqueue(next);
                    }
                }
            }

            if (cycleCloseA == Entity.Null)
                return single;

            var ring = new List<Entity> { seedNode };
            Entity walk = cycleCloseA;
            int guard = 0;
            while (walk != Entity.Null && walk != seedNode && guard++ < 16)
            {
                ring.Add(walk);
                parentNode.TryGetValue(walk, out walk);
            }
            return ring.Count >= 3 ? ring : single;
        }

        private static bool IsOneWayRoad(EntityManager em, Entity edge)
        {
            if (!em.TryGetComponent(edge, out Composition comp) || !em.TryGetBuffer(comp.m_Edge, true, out DynamicBuffer<NetCompositionLane> lanes))
                return false;
            bool hasFwd = false, hasBack = false;
            for (int i = 0; i < lanes.Length; i++)
            {
                LaneFlags f = lanes[i].m_Flags;
                if ((f & LaneFlags.Road) == 0 || (f & (LaneFlags.Master | LaneFlags.Parking | LaneFlags.BicyclesOnly)) != 0)
                    continue;
                if ((f & LaneFlags.Invert) != 0) hasBack = true;
                else hasFwd = true;
            }
            return hasFwd ^ hasBack;
        }

        /// <summary>
        /// Extracts a complete JunctionWorkspace and 3D SurfaceField for one Node or a multi-Node cluster (e.g. custom roundabout).
        /// </summary>
        public static bool Extract(
            EntityManager em,
            IReadOnlyList<Entity> nodes,
            out JunctionWorkspace workspace,
            out SurfaceField surface)
        {
            return Extract(em, nodes, null, out workspace, out surface);
        }

        /// <summary>
        /// Extracts a complete JunctionWorkspace and 3D SurfaceField for one or more junction Nodes,
        /// optionally combined with adjacent road Edge(s) into one seamless Hybrid workspace!
        /// </summary>
        public static bool Extract(
            EntityManager em,
            IReadOnlyList<Entity> nodes,
            IReadOnlyList<Entity> extraEdges,
            out JunctionWorkspace workspace,
            out SurfaceField surface)
        {
            workspace = null;
            surface = null;
            if (nodes == null || nodes.Count == 0) return false;

            var nodeSet = new HashSet<Entity>();
            var orderedNodes = new List<Entity>();
            float3 centerSum = float3.zero;
            bool vanillaRoundabout = false;
            float roundaboutOuterRadius = 0f;

            for (int i = 0; i < nodes.Count; i++)
            {
                Entity n = nodes[i];
                if (!IsRoadNode(em, n) || !nodeSet.Add(n)) continue;
                orderedNodes.Add(n);
                centerSum += em.GetComponentData<Node>(n).m_Position;
                if (em.TryGetComponent(n, out Roundabout rb))
                {
                    vanillaRoundabout = true;
                    // CS2 Game.Net.Roundabout.m_Radius is the OUTER roundabout radius (to arm mouths / sidewalk),
                    // NOT the central island radius; true inner island radius is resolved below from live CarLane rings!
                    roundaboutOuterRadius = math.max(roundaboutOuterRadius, rb.m_Radius);
                }
            }
            if (nodeSet.Count == 0) return false;

            var extraEdgeSet = new HashSet<Entity>();
            var extraEdgeList = new List<(Entity Edge, float3 Mid)>();
            if (extraEdges != null)
            {
                for (int i = 0; i < extraEdges.Count; i++)
                {
                    Entity e = extraEdges[i];
                    if (!IsLiveRoadEdge(em, e) || !em.TryGetComponent(e, out Curve ec) || !extraEdgeSet.Add(e))
                        continue;
                    extraEdgeList.Add((e, MathUtils.Position(ec.m_Bezier, 0.5f)));
                }
            }

            float3 center = centerSum / nodeSet.Count;
            surface = new SurfaceField(center.y);
            workspace = new JunctionWorkspace
            {
                Center = ToV3(center),
                IsVanillaRoundabout = vanillaRoundabout,
                IsMultiNodeCluster = nodeSet.Count > 1,
                IsHybridCluster = extraEdgeList.Count > 0,
                RoundaboutOuterRadius = roundaboutOuterRadius
            };
            for (int i = 0; i < orderedNodes.Count; i++)
                workspace.NodeCenters.Add(ToV3(em.GetComponentData<Node>(orderedNodes[i]).m_Position));
            for (int i = 0; i < extraEdgeList.Count; i++)
                workspace.SegmentCenters.Add(ToV3(extraEdgeList[i].Mid));

            // Partition connected edges into:
            // - Internal cluster edges (both m_Start and m_End inside nodeSet -> e.g. roundabout ring segments!)
            // - External arm edges (exactly one endpoint in nodeSet -> entry/exit roads of the junction/roundabout!)
            var internalEdges = new HashSet<Entity>();
            var armEntries = new List<(Entity Edge, Entity Node, bool NodeIsStart, float Angle)>();
            var seenArmEdges = new HashSet<(Entity, Entity)>();

            foreach (Entity n in nodeSet)
            {
                DynamicBuffer<ConnectedEdge> connected = em.GetBuffer<ConnectedEdge>(n, true);
                for (int i = 0; i < connected.Length; i++)
                {
                    Entity edge = connected[i].m_Edge;
                    if (!IsLiveRoadEdge(em, edge) || !em.TryGetComponent(edge, out Edge ends))
                        continue;

                    bool startIn = nodeSet.Contains(ends.m_Start);
                    bool endIn = nodeSet.Contains(ends.m_End);
                    if (startIn && endIn)
                    {
                        internalEdges.Add(edge);
                    }
                    else if (startIn || endIn)
                    {
                        if (!seenArmEdges.Add((edge, n))) continue;
                        float3 nodePos = em.GetComponentData<Node>(n).m_Position;
                        Bezier4x3 c = em.GetComponentData<Curve>(edge).m_Bezier;
                        float3 farPt = startIn ? MathUtils.Position(c, 0.25f) : MathUtils.Position(c, 0.75f);
                        float angle = math.atan2(farPt.z - center.z, farPt.x - center.x);
                        armEntries.Add((edge, n, startIn, angle));
                    }
                }
            }

            // Sort arms deterministically by world polar angle around junction centroid (stable across reloads!)
            armEntries.Sort((a, b) => a.Angle.CompareTo(b.Angle));

            float maxRadius = Math.Max(12f, roundaboutOuterRadius + 4f);
            int boundarySeq = 1;

            // 1. Add node surface patches & kerb boundary curves for every node in the cluster
            foreach (Entity n in nodeSet)
            {
                DynamicBuffer<ConnectedEdge> connected = em.GetBuffer<ConnectedEdge>(n, true);
                for (int i = 0; i < connected.Length; i++)
                {
                    Entity edge = connected[i].m_Edge;
                    if (!IsLiveRoadEdge(em, edge) || !em.TryGetComponent(edge, out Edge ends))
                        continue;
                    bool isStart = ends.m_Start == n;
                    if (!isStart && ends.m_End != n) continue;

                    AddNodeGeometryToSurfaceAndBoundaries(em, edge, isStart, workspace, surface, ref boundarySeq, ref maxRadius);
                }

                // Read real vehicle & SecondaryLane SubLane curves inside this node for AutoSkeleton AND 3D viaduct height calibration!
                ReadNodeSubLanes(em, n, workspace, isRing: false, surface: surface);
            }

            // 2. Add internal cluster road segments (e.g. ring road of a multi-node roundabout!) AND Shift-attached Hybrid road edges!
            var includedEdges = new HashSet<Entity>(internalEdges);
            for (int i = 0; i < extraEdgeList.Count; i++)
                includedEdges.Add(extraEdgeList[i].Edge);

            foreach (Entity edge in includedEdges)
            {
                AddEdgeGeometryToSurfaceAndBoundaries(em, edge, workspace, surface, ref boundarySeq, ref maxRadius);
                ReadEdgeSubLanes(em, edge, workspace, isRing: internalEdges.Contains(edge), includeReferences: extraEdgeSet.Contains(edge), surface: surface);
            }

            // Stitch intermediate nodes shared by >= 2 attached hybrid edges (e.g. junction + 2 consecutive ramp segments)
            if (extraEdgeList.Count > 1)
            {
                var edgeNodeTouch = new Dictionary<Entity, int>();
                for (int i = 0; i < extraEdgeList.Count; i++)
                {
                    if (!em.TryGetComponent(extraEdgeList[i].Edge, out Edge ends)) continue;
                    if (ends.m_Start != Entity.Null && !nodeSet.Contains(ends.m_Start))
                        edgeNodeTouch[ends.m_Start] = edgeNodeTouch.TryGetValue(ends.m_Start, out int c0) ? c0 + 1 : 1;
                    if (ends.m_End != Entity.Null && !nodeSet.Contains(ends.m_End))
                        edgeNodeTouch[ends.m_End] = edgeNodeTouch.TryGetValue(ends.m_End, out int c1) ? c1 + 1 : 1;
                }
                foreach (var kv in edgeNodeTouch)
                {
                    if (kv.Value < 2) continue;
                    Entity midN = kv.Key;
                    if (em.TryGetBuffer(midN, true, out DynamicBuffer<ConnectedEdge> conn))
                    {
                        for (int k = 0; k < conn.Length; k++)
                        {
                            Entity ce = conn[k].m_Edge;
                            if (!extraEdgeSet.Contains(ce) || !em.TryGetComponent(ce, out Edge ends)) continue;
                            bool isStart = ends.m_Start == midN;
                            if (isStart || ends.m_End == midN)
                                AddNodeGeometryToSurfaceAndBoundaries(em, ce, isStart, workspace, surface, ref boundarySeq, ref maxRadius);
                        }
                    }
                    ReadNodeSubLanes(em, midN, workspace, isRing: false, surface: surface);
                }
            }

            // 3. Extract exact seam anchors for each external Arm (keeping original armIdx 0..N-1 stable so existing markings survive!)
            //    For arms absorbed into a Hybrid road edge, omit the interior mouth boundary chord so DCEL gore fills flow seamlessly across the seam!
            for (int armIdx = 0; armIdx < armEntries.Count; armIdx++)
            {
                var entry = armEntries[armIdx];
                bool absorbedByHybrid = extraEdgeSet.Contains(entry.Edge);
                if (!absorbedByHybrid)
                    AddApproachHalfEdgeToSurfaceOnly(em, entry.Edge, entry.NodeIsStart, surface);
                ExtractArmAnchors(em, entry.Edge, entry.NodeIsStart, armIdx, workspace, ref maxRadius, flipInwardForEdge: false, addMouthBoundary: !absorbedByHybrid);
            }

            // 3b. Extract outer far-end anchors (and LanePaths) for any Shift-attached Hybrid road edges!
            int nextArmIdx = armEntries.Count;
            if (extraEdgeList.Count > 0)
            {
                var edgeNodeCount = new Dictionary<Entity, int>();
                for (int i = 0; i < extraEdgeList.Count; i++)
                {
                    if (!em.TryGetComponent(extraEdgeList[i].Edge, out Edge ends)) continue;
                    if (ends.m_Start != Entity.Null)
                        edgeNodeCount[ends.m_Start] = edgeNodeCount.TryGetValue(ends.m_Start, out int c0) ? c0 + 1 : 1;
                    if (ends.m_End != Entity.Null)
                        edgeNodeCount[ends.m_End] = edgeNodeCount.TryGetValue(ends.m_End, out int c1) ? c1 + 1 : 1;
                }
                for (int i = 0; i < extraEdgeList.Count; i++)
                {
                    Entity e = extraEdgeList[i].Edge;
                    if (!em.TryGetComponent(e, out Edge ends)) continue;
                    bool startIsInner = nodeSet.Contains(ends.m_Start);
                    bool endIsInner = nodeSet.Contains(ends.m_End);
                    bool startSharedBetweenEdges = !startIsInner && edgeNodeCount.TryGetValue(ends.m_Start, out int sc) && sc >= 2;
                    bool endSharedBetweenEdges = !endIsInner && edgeNodeCount.TryGetValue(ends.m_End, out int ec) && ec >= 2;

                    if (!startIsInner)
                        ExtractArmAnchors(em, e, nodeIsStart: true, nextArmIdx++, workspace, ref maxRadius, flipInwardForEdge: true, addMouthBoundary: !startSharedBetweenEdges);
                    if (!endIsInner)
                        ExtractArmAnchors(em, e, nodeIsStart: false, nextArmIdx++, workspace, ref maxRadius, flipInwardForEdge: true, addMouthBoundary: !endSharedBetweenEdges);
                }
            }

            workspace.Radius = maxRadius;
            workspace.Key = JunctionStoreCodec.BuildKey(workspace.Center, workspace.Arms.Count, workspace.IsMultiNodeCluster, isRoadSegment: false, isHybrid: workspace.IsHybridCluster);
            surface.BuildIndex();
            float groundCenterY = surface.SampleY(workspace.Center.X, workspace.Center.Z, workspace.Center.Y);
            workspace.Center = new Vec3(workspace.Center.X, groundCenterY, workspace.Center.Z);
            surface.SetFallbackY(groundCenterY);

            // 4. Extract merged kerb-to-kerb Corner anchors between neighbouring arms (great for safety islands & yellow boxes!)
            ExtractCornerAnchors(em, armEntries, workspace, surface);

            // 5. Resolve true central island radius from live SubLanes & emit concentric circulatory ring anchors
            if (workspace.IsVanillaRoundabout)
                workspace.PopulateVanillaRoundaboutRingAnchors(surface);

            return true;
        }

        /// <summary>
        /// Extracts a complete JunctionWorkspace and 3D SurfaceField for one or more regular road / elevated highway Edge segments.
        /// Each edge produces exact cap anchors at both ends and exact CarLane paths bound to LaneCenter anchors for 1-click painting.
        /// </summary>
        public static bool ExtractEdges(
            EntityManager em,
            IReadOnlyList<Entity> edges,
            out JunctionWorkspace workspace,
            out SurfaceField surface)
        {
            workspace = null;
            surface = null;
            if (edges == null || edges.Count == 0) return false;

            var edgeSet = new HashSet<Entity>();
            var edgeList = new List<(Entity Edge, float3 Mid)>();
            float3 centerSum = float3.zero;

            for (int i = 0; i < edges.Count; i++)
            {
                Entity e = edges[i];
                if (!IsLiveRoadEdge(em, e) || !em.TryGetComponent(e, out Curve c) || !edgeSet.Add(e))
                    continue;
                float3 mid = MathUtils.Position(c.m_Bezier, 0.5f);
                edgeList.Add((e, mid));
                centerSum += mid;
            }
            if (edgeList.Count == 0) return false;

            // Preserve caller edge order (deduplicated) so appending downstream edges never renumbers existing anchor IDs!
            float3 center = centerSum / edgeList.Count;
            surface = new SurfaceField(center.y);
            workspace = new JunctionWorkspace
            {
                Center = ToV3(center),
                IsRoadSegment = true,
                IsMultiNodeCluster = edgeList.Count > 1
            };

            float maxRadius = 12f;
            int boundarySeq = 1;
            int armIdx = 0;

            // Track nodes shared by >= 2 selected edges so chained viaduct segments stitch seamlessly in 3D SurfaceField
            var nodeTouchCount = new Dictionary<Entity, int>();
            for (int i = 0; i < edgeList.Count; i++)
            {
                Entity e = edgeList[i].Edge;
                workspace.SegmentCenters.Add(ToV3(edgeList[i].Mid));
                if (em.TryGetComponent(e, out Edge ends))
                {
                    if (ends.m_Start != Entity.Null)
                        nodeTouchCount[ends.m_Start] = nodeTouchCount.TryGetValue(ends.m_Start, out int c0) ? c0 + 1 : 1;
                    if (ends.m_End != Entity.Null)
                        nodeTouchCount[ends.m_End] = nodeTouchCount.TryGetValue(ends.m_End, out int c1) ? c1 + 1 : 1;
                }
            }

            // Read native node SubLanes at shared internal nodes so corridor bridge curves across ramp merges snap cleanly!
            foreach (var kv in nodeTouchCount)
            {
                if (kv.Value >= 2 && IsRoadNode(em, kv.Key))
                    ReadNodeSubLanes(em, kv.Key, workspace, isRing: false, surface: surface);
            }

            for (int i = 0; i < edgeList.Count; i++)
            {
                Entity edge = edgeList[i].Edge;
                AddEdgeGeometryToSurfaceAndBoundaries(em, edge, workspace, surface, ref boundarySeq, ref maxRadius);

                // Stitch shared internal node geometry between consecutive selected edges
                if (em.TryGetComponent(edge, out Edge ends))
                {
                    if (ends.m_Start != Entity.Null && nodeTouchCount.TryGetValue(ends.m_Start, out int cs) && cs >= 2)
                        AddNodeGeometryToSurfaceAndBoundaries(em, edge, isStart: true, workspace, surface, ref boundarySeq, ref maxRadius);
                    if (ends.m_End != Entity.Null && nodeTouchCount.TryGetValue(ends.m_End, out int ce) && ce >= 2)
                        AddNodeGeometryToSurfaceAndBoundaries(em, edge, isStart: false, workspace, surface, ref boundarySeq, ref maxRadius);
                }

                int startArm = armIdx++;
                int endArm = armIdx++;
                ExtractArmAnchors(em, edge, nodeIsStart: true, startArm, workspace, ref maxRadius, flipInwardForEdge: true);
                ExtractArmAnchors(em, edge, nodeIsStart: false, endArm, workspace, ref maxRadius, flipInwardForEdge: true);

                int laneStartIndex = workspace.LanePaths.Count;
                // Do NOT feed Edge SubLane height pins on regular road segments: EdgeGeometry is already 0.0mm exact
                // and city-street SecondaryLanes/curbs sit +15cm above asphalt!
                ReadEdgeSubLanes(em, edge, workspace, isRing: false, includeReferences: true, surface: null);
                BindEdgeLaneAnchors(workspace, laneStartIndex, startArm, endArm);
            }

            workspace.Radius = maxRadius;
            workspace.Key = JunctionStoreCodec.BuildKey(workspace.Center, edgeList.Count, false, isRoadSegment: true);
            surface.BuildIndex();
            float groundCenterY = surface.SampleY(workspace.Center.X, workspace.Center.Z, workspace.Center.Y);
            workspace.Center = new Vec3(workspace.Center.X, groundCenterY, workspace.Center.Z);
            surface.SetFallbackY(groundCenterY);
            return true;
        }

        private static void BindEdgeLaneAnchors(JunctionWorkspace ws, int startIdx, int armA, int armB)
        {
            for (int i = startIdx; i < ws.LanePaths.Count; i++)
            {
                LanePathHint lp = ws.LanePaths[i];
                string startId = FindClosestLaneCenterAnchor(ws, lp.Curve.A, armA, armB, 1.5f);
                string endId = FindClosestLaneCenterAnchor(ws, lp.Curve.D, armA, armB, 1.5f);
                if (!string.IsNullOrEmpty(startId) && !string.IsNullOrEmpty(endId) && startId != endId)
                {
                    lp.StartAnchorId = startId;
                    lp.EndAnchorId = endId;
                }
            }
        }

        private static string FindClosestLaneCenterAnchor(JunctionWorkspace ws, Vec3 pt, int armA, int armB, float maxDist)
        {
            string bestId = null;
            float bestD = maxDist;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind != AnchorKind.LaneCenter || (a.ArmIndex != armA && a.ArmIndex != armB))
                    continue;
                float d = Vec3.DistanceXZ(a.Position, pt);
                if (d < bestD)
                {
                    bestD = d;
                    bestId = a.Id;
                }
            }
            return bestId;
        }

        private static void AddNodeGeometryToSurfaceAndBoundaries(
            EntityManager em,
            Entity edge,
            bool isStart,
            JunctionWorkspace ws,
            SurfaceField surface,
            ref int boundarySeq,
            ref float maxRadius)
        {
            EdgeNodeGeometry g;
            if (isStart)
            {
                if (!em.TryGetComponent(edge, out StartNodeGeometry sg)) return;
                g = sg.m_Geometry;
            }
            else
            {
                if (!em.TryGetComponent(edge, out EndNodeGeometry eg)) return;
                g = eg.m_Geometry;
            }

            if (g.m_Left.m_Length.x < 0.05f && g.m_Right.m_Length.x < 0.05f &&
                g.m_Left.m_Length.y < 0.05f && g.m_Right.m_Length.y < 0.05f)
                return;

            // Compute carriageway surface Y offset from composition if available
            float surfY = GetCarriagewayOffsetY(em, edge, isStart ? 1 : 2);

            CubicBezier lL = ToBezier(g.m_Left.m_Left);
            CubicBezier lR = ToBezier(g.m_Left.m_Right);
            CubicBezier rL = ToBezier(g.m_Right.m_Left);
            CubicBezier rR = ToBezier(g.m_Right.m_Right);

            surface.AddBezierStrip(lL, lR, 24, surfY, isFiller: false);
            surface.AddBezierStrip(rL, rR, 24, surfY, isFiller: false);

            if (g.m_MiddleRadius > 1.2f && ws.IsVanillaRoundabout)
            {
                // Verified from CS2 GeometrySystem.CalculateMiddleRadius: m_MiddleRadius == centralIslandCurbRadius + 1.0f!
                float exactIslandCurbR = Math.Max(1.0f, g.m_MiddleRadius - 1.0f);
                if (exactIslandCurbR > ws.RoundaboutInnerRadius)
                    ws.RoundaboutInnerRadius = exactIslandCurbR;
            }

            if (g.m_MiddleRadius <= 0f)
            {
                // Add triangular gore filler between left/right node halves (critical for Y-forks & skewed highway ramps!)
                float gap = math.max(math.distance(g.m_Left.m_Right.a.xz, g.m_Right.m_Left.a.xz),
                    math.distance(g.m_Left.m_Right.d.xz, g.m_Right.m_Left.d.xz));
                if (gap > 0.05f)
                {
                    // Always add the guaranteed untwisted lR..rL span first so the core Y-fork gore is never missing
                    surface.AddBezierStrip(lR, rL, 20, surfY, isFiller: true);

                    if (MathUtils.Length(g.m_Middle.xz) > 0.05f)
                    {
                        CubicBezier mid = ToBezier(g.m_Middle);
                        Vec2 mouthMid = (lR.A.XZ + rL.A.XZ) * 0.5f;
                        Vec2 farMid = (lR.D.XZ + rL.D.XZ) * 0.5f;
                        float dSame = Vec2.Distance(mid.A.XZ, mouthMid) + Vec2.Distance(mid.D.XZ, farMid);
                        float dRev = Vec2.Distance(mid.D.XZ, mouthMid) + Vec2.Distance(mid.A.XZ, farMid);
                        float dCrossFar = Math.Min(
                            Vec2.Distance(mid.A.XZ, lR.D.XZ) + Vec2.Distance(mid.D.XZ, rL.D.XZ),
                            Vec2.Distance(mid.A.XZ, rL.D.XZ) + Vec2.Distance(mid.D.XZ, lR.D.XZ));

                        if (dCrossFar < Math.Min(dSame, dRev) * 0.75f)
                        {
                            // Transverse curved gore nose spanning between lR.D and rL.D: fan cleanly from mouth origin
                            Vec3 apex = (lR.A + rL.A) * 0.5f + new Vec3(0f, surfY, 0f);
                            Vec3 prev = mid.Evaluate(0f) + new Vec3(0f, surfY, 0f);
                            for (int s = 1; s <= 16; s++)
                            {
                                Vec3 cur = mid.Evaluate(s / 16f) + new Vec3(0f, surfY, 0f);
                                surface.AddTriangle(apex, prev, cur, isFiller: true);
                                prev = cur;
                            }
                        }
                        else
                        {
                            if (dRev < dSame) mid = mid.Reversed();
                            surface.AddBezierStrip(lR, mid, 20, surfY, isFiller: true);
                            surface.AddBezierStrip(mid, rL, 20, surfY, isFiller: true);
                        }
                    }
                }
            }

            // Add outer kerb edges of this node piece as implicit boundary curves (shifted to carriageway Y) so curved faces close cleanly,
            // and register all four node edge curves as high-precision snap references!
            CubicBezier lLSurf = OffsetBezierY(lL, surfY);
            CubicBezier rRSurf = OffsetBezierY(rR, surfY);
            TryAddBoundaryCurve(ws, lLSurf, ref boundarySeq, ref maxRadius);
            TryAddBoundaryCurve(ws, rRSurf, ref boundarySeq, ref maxRadius);
            AddReferenceCurve(ws, lLSurf, 1);
            AddReferenceCurve(ws, OffsetBezierY(lR, surfY), 1);
            AddReferenceCurve(ws, OffsetBezierY(rL, surfY), 1);
            AddReferenceCurve(ws, rRSurf, 1);
            if (g.m_MiddleRadius <= 0f && MathUtils.Length(g.m_Middle.xz) > 0.35f)
                AddReferenceCurve(ws, OffsetBezierY(ToBezier(g.m_Middle), surfY), 1);
        }

        private static void AddReferenceCurve(JunctionWorkspace ws, CubicBezier b, int priority)
        {
            if (b.EstimateLengthXZ(8) < 0.35f) return;
            ws.ReferenceCurves.Add(new ReferenceCurve { Curve = b, Priority = priority });
        }

        private static void AddApproachHalfEdgeToSurfaceOnly(
            EntityManager em,
            Entity edge,
            bool nodeIsStart,
            SurfaceField surface)
        {
            if (!em.TryGetComponent(edge, out EdgeGeometry eg)) return;
            Segment seg = nodeIsStart ? eg.m_Start : eg.m_End;
            if (seg.m_Length.x < 0.05f && seg.m_Length.y < 0.05f) return;
            float surfY = GetCarriagewayOffsetY(em, edge, 0);
            surface.AddBezierStrip(ToBezier(seg.m_Left), ToBezier(seg.m_Right), 14, surfY, isFiller: false);
        }

        private static void AddEdgeGeometryToSurfaceAndBoundaries(
            EntityManager em,
            Entity edge,
            JunctionWorkspace ws,
            SurfaceField surface,
            ref int boundarySeq,
            ref float maxRadius)
        {
            EdgeGeometry eg = em.GetComponentData<EdgeGeometry>(edge);
            float surfY = GetCarriagewayOffsetY(em, edge, 0);

            foreach (Segment seg in new[] { eg.m_Start, eg.m_End })
            {
                if (seg.m_Length.x < 0.05f && seg.m_Length.y < 0.05f) continue;
                CubicBezier l = ToBezier(seg.m_Left);
                CubicBezier r = ToBezier(seg.m_Right);
                surface.AddBezierStrip(l, r, 14, surfY, isFiller: false);
                TryAddBoundaryCurve(ws, OffsetBezierY(l, surfY), ref boundarySeq, ref maxRadius);
                TryAddBoundaryCurve(ws, OffsetBezierY(r, surfY), ref boundarySeq, ref maxRadius);
            }
        }

        private static void TryAddBoundaryCurve(JunctionWorkspace ws, CubicBezier b, ref int seq, ref float maxRadius)
        {
            if (b.EstimateLengthXZ(8) < 0.35f) return;
            UpdateMaxRadius(ws.Center, b.A, ref maxRadius);
            UpdateMaxRadius(ws.Center, b.D, ref maxRadius);
            ws.Curves.Add(new MarkingCurve
            {
                Id = $"bnd_{seq++}",
                IsBoundary = true,
                Geometry = b
            });
        }

        private static void ExtractArmAnchors(
            EntityManager em,
            Entity edge,
            bool nodeIsStart,
            int armIndex,
            JunctionWorkspace ws,
            ref float maxRadius,
            bool flipInwardForEdge = false,
            bool addMouthBoundary = true)
        {
            if (!em.TryGetComponent(edge, out Composition comp) ||
                !em.TryGetComponent(comp.m_Edge, out NetCompositionData compData) ||
                !em.TryGetBuffer(comp.m_Edge, true, out DynamicBuffer<NetCompositionLane> compLanes))
                return;

            float totalWidth = compData.m_Width;
            if (totalWidth <= 0.1f) return;

            EdgeGeometry eg = em.GetComponentData<EdgeGeometry>(edge);
            // Seam segment touching this node: m_Start at t=0 when nodeIsStart; m_End at t=1 when !nodeIsStart
            Segment seg = nodeIsStart ? eg.m_Start : eg.m_End;
            float seamT = nodeIsStart ? 0f : 1f;

            // Pointing INTO the workspace:
            // - Junction mode: at m_Start (t=0), edge goes away from node so inward = -tangent; at m_End (t=1), inward = +tangent.
            // - Road-segment mode (flipInwardForEdge): workspace interior IS the edge itself, so inward is reversed!
            float3 seamLeft = MathUtils.Position(seg.m_Left, seamT);
            float3 seamRight = MathUtils.Position(seg.m_Right, seamT);
            float3 seamMid = (seamLeft + seamRight) * 0.5f;
            float3 rawTan = MathUtils.Tangent(seg.m_Left, seamT) + MathUtils.Tangent(seg.m_Right, seamT);
            bool invertInward = flipInwardForEdge ? !nodeIsStart : nodeIsStart;
            Vec2 fallbackInward = ToV3(invertInward ? -rawTan : rawTan).XZ.Normalized();

            // Prefer true road centerline Curve tangent at seamMid so skewed sidewalk/curb flares never twist the arm tangent!
            Vec2 inward = fallbackInward;
            if (em.TryGetComponent(edge, out Curve edgeCurve))
            {
                CubicBezier centerBez = ToBezier(edgeCurve.m_Bezier);
                float midT = centerBez.ClosestT(ToV3(seamMid).XZ, 24);
                Vec2 centerTan = centerBez.TangentXZ(midT);
                if (centerTan.LengthSq > 1e-6f)
                    inward = Vec2.Dot(centerTan, fallbackInward) >= 0f ? centerTan : -centerTan;
            }

            // Collect vanilla SecondaryNetLane seam endpoints, inward tangents, and prefab widths so every line leaves with 0.0° kink
            // and double-yellow / double-white dividers get exact left & right sub-anchors!
            var vanillaSeamPts = new List<(float3 Pos, Vec2 Tan, float Width)>();
            if (em.TryGetBuffer(edge, true, out DynamicBuffer<SubLane> subLanes))
            {
                for (int i = 0; i < subLanes.Length; i++)
                {
                    Entity lane = subLanes[i].m_SubLane;
                    if (!em.Exists(lane) || em.HasComponent<Deleted>(lane) || !em.HasComponent<LaneGeometry>(lane) ||
                        !em.TryGetComponent(lane, out Curve lc) || !em.TryGetComponent(lane, out PrefabRef pr))
                        continue;
                    if (em.HasComponent<CarLane>(lane) || em.HasComponent<UtilityLane>(lane) || em.HasComponent<TrackLane>(lane))
                        continue;
                    bool hasLaneData = em.TryGetComponent(pr.m_Prefab, out NetLaneData ld);
                    bool isSecondaryMarking = em.HasComponent<SecondaryLane>(lane) ||
                        (hasLaneData && (ld.m_Flags & LaneFlags.Secondary) != 0);
                    if (isSecondaryMarking)
                    {
                        float3 pa = lc.m_Bezier.a, pd = lc.m_Bezier.d;
                        bool atStart = math.distance(pa.xz, seamMid.xz) < math.distance(pd.xz, seamMid.xz);
                        float3 chosen = atStart ? pa : pd;
                        if (math.distance(chosen.xz, seamMid.xz) <= totalWidth * 0.75f + 2f)
                        {
                            float3 ltan = MathUtils.Tangent(lc.m_Bezier, atStart ? 0f : 1f);
                            Vec2 t2 = ToV3(atStart ? -ltan : ltan).XZ.Normalized();
                            if (t2.LengthSq < 1e-6f) t2 = inward;
                            else if (Vec2.Dot(t2, inward) < 0f) t2 = -t2;
                            float lw = hasLaneData ? ld.m_Width : 0f;
                            vanillaSeamPts.Add((chosen, t2, lw));
                        }
                    }
                }
            }

            // Collect vehicle lanes from NetCompositionLane, excluding Secondary/Utility/Master/Parking/Pedestrian
            // and merging duplicate forward/backward copies at the same lateral X so outer dots stay on the carriageway!
            var roadLanes = new List<(float X, float Width, bool Incoming, float Y)>();
            for (int i = 0; i < compLanes.Length; i++)
            {
                NetCompositionLane l = compLanes[i];
                if ((l.m_Flags & LaneFlags.Road) == 0 ||
                    (l.m_Flags & (LaneFlags.Master | LaneFlags.Parking | LaneFlags.Secondary | LaneFlags.Utility | LaneFlags.Pedestrian)) != 0)
                    continue;
                float lw = 3.0f;
                if (em.TryGetComponent(l.m_Lane, out NetLaneData ld) && ld.m_Width > 0.3f)
                    lw = ld.m_Width;

                bool inverted = (l.m_Flags & LaneFlags.Invert) != 0;
                // Junction mode: nodeIsStart => entering traffic is inverted; !nodeIsStart => entering traffic is non-inverted.
                // Road-segment mode: entering edge at m_Start => non-inverted; entering edge at m_End => inverted.
                bool incoming = flipInwardForEdge ? (nodeIsStart ? !inverted : inverted) : (nodeIsStart ? inverted : !inverted);

                int dupIdx = -1;
                for (int k = 0; k < roadLanes.Count; k++)
                {
                    if (Math.Abs(roadLanes[k].X - l.m_Position.x) < 0.08f) { dupIdx = k; break; }
                }
                if (dupIdx >= 0)
                {
                    var ex = roadLanes[dupIdx];
                    roadLanes[dupIdx] = (ex.X, Math.Max(ex.Width, lw), ex.Incoming || incoming, Math.Min(ex.Y, l.m_Position.y));
                }
                else
                {
                    roadLanes.Add((l.m_Position.x, lw, incoming, l.m_Position.y));
                }
            }
            roadLanes.Sort((a, b) => a.X.CompareTo(b.X));
            if (roadLanes.Count == 0) return;

            var arm = new ArmInfo
            {
                ArmIndex = armIndex,
                SeamCenter = ToV3(seamMid),
                InwardDir = inward,
                TotalWidth = totalWidth,
                SpeedLimitKmh = 50f
            };
            ws.Arms.Add(arm);

            float localMaxRadius = maxRadius;
            Vec2 seamA2 = new Vec2(seamLeft.x, seamLeft.z);
            Vec2 seamB2 = new Vec2(seamRight.x, seamRight.z);
            Vec2 seamDir2 = seamB2 - seamA2;
            (Vec3 Pos, Vec2 Tan, float VanillaWidth) SeamPos(float compX, float compY, bool snapVanilla)
            {
                float frac = CubicBezier.Clamp(0.5f + compX / totalWidth, 0f, 1f);
                float3 p = math.lerp(seamLeft, seamRight, frac);
                p.y += compY;
                Vec2 tan = inward;
                float vanillaWidth = 0f;
                if (snapVanilla)
                {
                    float bestD = 0.45f;
                    float bestFrac = frac;
                    Vec2 bestTan = inward;
                    for (int k = 0; k < vanillaSeamPts.Count; k++)
                    {
                        float d = math.distance(vanillaSeamPts[k].Pos.xz, p.xz);
                        if (d < bestD)
                        {
                            // Intersect vanilla marking tangent ray with the exact straight seam chord seamLeft->seamRight:
                            // keeps the anchor 0.0mm centered on the vanilla white line laterally AND 0.0mm collinear on the seam!
                            Vec2 vp = new Vec2(vanillaSeamPts[k].Pos.x, vanillaSeamPts[k].Pos.z);
                            Vec2 vt = vanillaSeamPts[k].Tan;
                            float denom = Vec2.Cross(seamDir2, vt);
                            float u = frac;
                            if (Math.Abs(denom) > 1e-4f)
                            {
                                u = Vec2.Cross(vp - seamA2, vt) / denom;
                            }
                            else if (seamDir2.LengthSq > 1e-6f)
                            {
                                u = Vec2.Dot(vp - seamA2, seamDir2) / seamDir2.LengthSq;
                            }
                            if (Math.Abs(u - frac) <= 0.12f)
                            {
                                bestD = d;
                                bestFrac = CubicBezier.Clamp(u, 0f, 1f);
                                bestTan = vt;
                                vanillaWidth = vanillaSeamPts[k].Width;
                            }
                        }
                    }
                    p = math.lerp(seamLeft, seamRight, bestFrac);
                    p.y += compY;
                    tan = bestTan;
                }
                Vec3 v = ToV3(p);
                UpdateMaxRadius(ws.Center, v, ref localMaxRadius);
                return (v, tan, vanillaWidth);
            }

            // Build anchors across the arm: outer left edge, lane centers, lane dividers, outer right edge
            var boundaryPts = new List<(float X, float Y, AnchorKind Kind, bool In, bool Out, bool IsOpposite)>();
            boundaryPts.Add((roadLanes[0].X - roadLanes[0].Width * 0.5f, roadLanes[0].Y, AnchorKind.RoadEdge, roadLanes[0].Incoming, !roadLanes[0].Incoming, false));

            for (int i = 0; i < roadLanes.Count; i++)
            {
                var cur = roadLanes[i];
                if (cur.Incoming) arm.IncomingLaneSlots.Add(i);
                else arm.OutgoingLaneSlots.Add(i);

                boundaryPts.Add((cur.X, cur.Y, AnchorKind.LaneCenter, cur.Incoming, !cur.Incoming, false));

                if (i + 1 < roadLanes.Count)
                {
                    var nxt = roadLanes[i + 1];
                    float gap = (nxt.X - nxt.Width * 0.5f) - (cur.X + cur.Width * 0.5f);
                    if (gap <= 0.6f)
                    {
                        float midX = (cur.X + cur.Width * 0.5f + nxt.X - nxt.Width * 0.5f) * 0.5f;
                        bool isOpposite = cur.Incoming != nxt.Incoming;
                        boundaryPts.Add((midX, (cur.Y + nxt.Y) * 0.5f, AnchorKind.LaneDivider, cur.Incoming || nxt.Incoming, !cur.Incoming || !nxt.Incoming, isOpposite));
                    }
                    else
                    {
                        // Median separates two carriageways: emit both kerb edges!
                        boundaryPts.Add((cur.X + cur.Width * 0.5f, cur.Y, AnchorKind.RoadEdge, cur.Incoming, !cur.Incoming, false));
                        boundaryPts.Add((nxt.X - nxt.Width * 0.5f, nxt.Y, AnchorKind.RoadEdge, nxt.Incoming, !nxt.Incoming, false));
                    }
                }
            }

            var lastLane = roadLanes[roadLanes.Count - 1];
            boundaryPts.Add((lastLane.X + lastLane.Width * 0.5f, lastLane.Y, AnchorKind.RoadEdge, lastLane.Incoming, !lastLane.Incoming, false));

            // Order slots consistently from driver's left to right when looking INTO the junction
            if (nodeIsStart) boundaryPts.Reverse();

            float3 seamRightVec3 = nodeIsStart ? (seamLeft - seamRight) : (seamRight - seamLeft);
            float seamLenXZ = math.length(seamRightVec3.xz);
            float3 seamRightUnit3 = seamLenXZ > 1e-4f ? seamRightVec3 / seamLenXZ : float3.zero;
            Vec2 seamRightUnitXZ = new Vec2(seamRightUnit3.x, seamRightUnit3.z);

            var emittedX = new List<float>(boundaryPts.Count + 4);
            var pendingDoubleSubs = new List<JunctionAnchor>(4);
            for (int s = 0; s < boundaryPts.Count; s++)
            {
                var bp = boundaryPts[s];
                emittedX.Add(bp.X);
                bool snap = bp.Kind == AnchorKind.LaneDivider || bp.Kind == AnchorKind.RoadEdge;
                var sp = SeamPos(bp.X, bp.Y, snap);
                string anchorId = $"a{armIndex}_{(int)bp.Kind}_{s}";
                ws.Anchors.Add(new JunctionAnchor
                {
                    Id = anchorId,
                    Kind = bp.Kind,
                    ArmIndex = armIndex,
                    LaneSlot = s,
                    Position = sp.Pos,
                    DefaultPosition = sp.Pos,
                    InwardDir = sp.Tan,
                    IsIncoming = bp.In,
                    IsOutgoing = bp.Out
                });

                // Emit left/right double-line sub-anchors ONLY for actual wide double-line markings (m_Width >= 0.30m)
                // or 4+ lane opposite-direction centerlines (never on 2-lane single-yellow streets where shrinking the center dot hurts usability!).
                bool hasRealDoubleMarking = sp.VanillaWidth >= 0.30f && sp.VanillaWidth <= 0.85f;
                bool isMultiLaneOpposite = bp.IsOpposite && roadLanes.Count >= 4 && (sp.VanillaWidth <= 0.01f || sp.VanillaWidth >= 0.28f);
                if (bp.Kind == AnchorKind.LaneDivider && seamLenXZ > 0.5f &&
                    (hasRealDoubleMarking || isMultiLaneOpposite))
                {
                    float halfSpan = (sp.VanillaWidth >= 0.34f && sp.VanillaWidth <= 0.75f)
                        ? CubicBezier.Clamp((sp.VanillaWidth - 0.15f) * 0.5f, 0.13f, 0.26f)
                        : JunctionWorkspace.DefaultDoubleLineHalfOffset;
                    // Skew-compensated distance along seam chord so sub-anchor sits BOTH 0.0mm on mouth boundary AND at exact perpendicular halfSpan!
                    Vec2 perp = sp.Tan.Right();
                    float cosSkew = Math.Max(0.45f, Math.Abs(Vec2.Dot(seamRightUnitXZ, perp)));
                    float seamStep = halfSpan / cosSkew;
                    Vec3 delta = new Vec3(seamRightUnit3.x * seamStep, seamRightUnit3.y * seamStep, seamRightUnit3.z * seamStep);
                    Vec3 posL = sp.Pos - delta;
                    Vec3 posR = sp.Pos + delta;

                    pendingDoubleSubs.Add(new JunctionAnchor
                    {
                        Id = $"a{armIndex}_dl_{s}_L",
                        Kind = AnchorKind.DoubleLineSub,
                        ArmIndex = armIndex,
                        LaneSlot = 3000 + s * 2,
                        Position = posL,
                        DefaultPosition = posL,
                        InwardDir = sp.Tan,
                        IsIncoming = bp.In,
                        IsOutgoing = bp.Out,
                        ParentAnchorId = anchorId,
                        DoubleLineSide = -1
                    });
                    pendingDoubleSubs.Add(new JunctionAnchor
                    {
                        Id = $"a{armIndex}_dl_{s}_R",
                        Kind = AnchorKind.DoubleLineSub,
                        ArmIndex = armIndex,
                        LaneSlot = 3000 + s * 2 + 1,
                        Position = posR,
                        DefaultPosition = posR,
                        InwardDir = sp.Tan,
                        IsIncoming = bp.In,
                        IsOutgoing = bp.Out,
                        ParentAnchorId = anchorId,
                        DoubleLineSide = 1
                    });
                }
            }
            if (pendingDoubleSubs.Count > 0)
                ws.Anchors.AddRange(pendingDoubleSubs);

            // Helper: reject any parking/shoulder edge that falls strictly INSIDE a vehicle driving lane!
            // (CS2 highways have hidden shoulder/parking lanes whose width slightly overlaps the adjacent driving lane.)
            bool IsInsideAnyDrivingLane(float x)
            {
                for (int r = 0; r < roadLanes.Count; r++)
                {
                    float halfW = roadLanes[r].Width * 0.45f;
                    if (x > roadLanes[r].X - halfW && x < roadLanes[r].X + halfW)
                        return true;
                }
                return false;
            }

            float minRoadX = roadLanes[0].X - roadLanes[0].Width * 0.5f;
            float maxRoadX = lastLane.X + lastLane.Width * 0.5f;
            bool addedLeftShoulder = false, addedRightShoulder = false;
            bool isHighway = em.TryGetComponent(comp.m_Edge, out RoadComposition roadComp) &&
                             (roadComp.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;

            // Parking-bay outer kerb edges (city streets only — skip highways where hidden shoulder/parking lanes produce redundant mid-shoulder yellow dots!)
            var parkingEdges = new List<(float X, float Y)>();
            if (!isHighway)
            {
                for (int i = 0; i < compLanes.Length; i++)
                {
                    NetCompositionLane l = compLanes[i];
                    if ((l.m_Flags & LaneFlags.Parking) == 0 || (l.m_Flags & (LaneFlags.Master | LaneFlags.Secondary | LaneFlags.Utility)) != 0)
                        continue;
                    float hw = 1.0f;
                    if (em.TryGetComponent(l.m_Lane, out NetLaneData pld) && pld.m_Width > 0.3f)
                        hw = pld.m_Width * 0.5f;
                    parkingEdges.Add((l.m_Position.x - hw, l.m_Position.y));
                    parkingEdges.Add((l.m_Position.x + hw, l.m_Position.y));
                }
            }
            parkingEdges.Sort((a, b) => a.X.CompareTo(b.X));
            if (nodeIsStart) parkingEdges.Reverse();
            int pkIdx = 0;
            for (int i = 0; i < parkingEdges.Count; i++)
            {
                float px = parkingEdges[i].X;
                if (IsInsideAnyDrivingLane(px)) continue;
                bool dup = false;
                for (int k = 0; k < emittedX.Count; k++)
                {
                    if (Math.Abs(emittedX[k] - px) < 0.32f) { dup = true; break; }
                }
                if (dup) continue;
                emittedX.Add(px);
                if (px < minRoadX - 0.25f) addedLeftShoulder = true;
                if (px > maxRoadX + 0.25f) addedRightShoulder = true;
                var sp = SeamPos(px, parkingEdges[i].Y, true);
                ws.Anchors.Add(new JunctionAnchor
                {
                    Id = $"a{armIndex}_pk_{pkIdx++}",
                    Kind = AnchorKind.RoadEdge,
                    ArmIndex = armIndex,
                    LaneSlot = 1000 + pkIdx,
                    Position = sp.Pos,
                    DefaultPosition = sp.Pos,
                    InwardDir = sp.Tan
                });
            }

            // Outer hard-shoulder asphalt edge anchors (critical for highways & viaducts with wide emergency shoulders!)
            // Strictly exclude elevated concrete bridge parapets/guardrail walls whose surface Y sits > 12cm above carriageway!
            if (em.TryGetBuffer(comp.m_Edge, true, out DynamicBuffer<NetCompositionPiece> surfPieces))
            {
                const NetPieceFlags skipPieceMask = NetPieceFlags.Side | NetPieceFlags.Top | NetPieceFlags.Bottom | NetPieceFlags.BlockTraffic;
                const NetSectionFlags skipSecMask = NetSectionFlags.Underground | NetSectionFlags.Overhead | NetSectionFlags.Hidden | NetSectionFlags.HiddenSurface;
                float carriagewayY = roadLanes[0].Y;
                for (int r = 1; r < roadLanes.Count; r++)
                    if (roadLanes[r].Y < carriagewayY) carriagewayY = roadLanes[r].Y;

                float minAsphaltX = float.MaxValue, maxAsphaltX = float.MinValue;
                for (int i = 0; i < surfPieces.Length; i++)
                {
                    NetCompositionPiece p = surfPieces[i];
                    if ((p.m_PieceFlags & NetPieceFlags.Surface) == 0 || (p.m_PieceFlags & skipPieceMask) != 0 || (p.m_SectionFlags & skipSecMask) != 0)
                        continue;
                    float pieceSurfY = p.m_Offset.y;
                    if (em.TryGetComponent(p.m_Piece, out NetPieceData pd))
                        pieceSurfY += math.cmin(pd.m_SurfaceHeights);
                    // Reject bridge guardrails / concrete parapet walls / raised sidewalks that sit above asphalt level!
                    if (pieceSurfY > carriagewayY + 0.12f || pieceSurfY < carriagewayY - 0.25f)
                        continue;
                    float leftX = p.m_Offset.x - p.m_Size.x * 0.5f;
                    float rightX = p.m_Offset.x + p.m_Size.x * 0.5f;
                    if (leftX < minAsphaltX) minAsphaltX = leftX;
                    if (rightX > maxAsphaltX) maxAsphaltX = rightX;
                }
                if (minAsphaltX < maxAsphaltX)
                {
                    var shoulderPts = new List<float> { minAsphaltX, maxAsphaltX };
                    if (nodeIsStart) shoulderPts.Reverse();
                    int shIdx = 0;
                    for (int i = 0; i < shoulderPts.Count; i++)
                    {
                        float sx = shoulderPts[i];
                        if (IsInsideAnyDrivingLane(sx)) continue;
                        bool dup = false;
                        for (int k = 0; k < emittedX.Count; k++)
                        {
                            if (Math.Abs(emittedX[k] - sx) < 0.32f) { dup = true; break; }
                        }
                        if (dup) continue;
                        emittedX.Add(sx);
                        if (sx < minRoadX - 0.25f) addedLeftShoulder = true;
                        if (sx > maxRoadX + 0.25f) addedRightShoulder = true;
                        var sp = SeamPos(sx, carriagewayY, snapVanilla: false);
                        ws.Anchors.Add(new JunctionAnchor
                        {
                            Id = $"a{armIndex}_sh_{shIdx++}",
                            Kind = AnchorKind.RoadEdge,
                            ArmIndex = armIndex,
                            LaneSlot = 1500 + shIdx,
                            Position = sp.Pos,
                            DefaultPosition = sp.Pos,
                            InwardDir = sp.Tan
                        });
                    }
                }
            }

            // When an outer hard shoulder/parking bay exists beyond the driving lane white edge line,
            // color the inner white-line anchor as LaneDivider (cyan) so outer guardrail = yellow, white lines = cyan, lane center = green!
            if (addedLeftShoulder || addedRightShoulder)
            {
                for (int i = 0; i < ws.Anchors.Count; i++)
                {
                    JunctionAnchor a = ws.Anchors[i];
                    if (a.ArmIndex != armIndex || a.Kind != AnchorKind.RoadEdge || a.LaneSlot >= 1000)
                        continue;
                    bool isFirstSlot = a.LaneSlot == 0;
                    bool isLastSlot = a.LaneSlot == boundaryPts.Count - 1;
                    bool matchesLeft = nodeIsStart ? isLastSlot : isFirstSlot;
                    bool matchesRight = nodeIsStart ? isFirstSlot : isLastSlot;
                    if ((matchesLeft && addedLeftShoulder) || (matchesRight && addedRightShoulder))
                        a.Kind = AnchorKind.LaneDivider;
                }
            }

            // Setback anchors 8m back along the approach road (junction mode only — road segments already span the full edge)
            if (!flipInwardForEdge && TryFindParamAtDistance(seg.m_Left, seg.m_Right, nodeIsStart, 8.0f, out float tSet))
            {
                float3 setLeft = MathUtils.Position(seg.m_Left, tSet);
                float3 setRight = MathUtils.Position(seg.m_Right, tSet);
                float3 tanL = MathUtils.Tangent(seg.m_Left, tSet);
                float3 tanR = MathUtils.Tangent(seg.m_Right, tSet);
                int sbIdx = 0;
                for (int s = 0; s < boundaryPts.Count; s++)
                {
                    var bp = boundaryPts[s];
                    if (bp.Kind == AnchorKind.LaneCenter) continue;
                    float frac = CubicBezier.Clamp(0.5f + bp.X / totalWidth, 0f, 1f);
                    float3 p = math.lerp(setLeft, setRight, frac);
                    p.y += bp.Y;
                    float3 tan3 = math.lerp(tanL, tanR, frac);
                    // Pointing INTO the junction: at m_Start, edge runs away from node so inward = -tan3; at m_End, inward = +tan3
                    Vec2 sbInward = ToV3(nodeIsStart ? -tan3 : tan3).XZ.Normalized();
                    if (sbInward.LengthSq < 1e-4f) sbInward = inward;
                    Vec3 sbPos = ToV3(p);
                    UpdateMaxRadius(ws.Center, sbPos, ref localMaxRadius);
                    ws.Anchors.Add(new JunctionAnchor
                    {
                        Id = $"sb{armIndex}_{sbIdx++}",
                        Kind = AnchorKind.Setback,
                        ArmIndex = armIndex,
                        LaneSlot = 2000 + s,
                        Position = sbPos,
                        DefaultPosition = sbPos,
                        InwardDir = sbInward,
                        IsIncoming = bp.In,
                        IsOutgoing = bp.Out
                    });
                }
            }

            if (localMaxRadius > maxRadius) maxRadius = localMaxRadius;

            // Also add an implicit straight seam boundary chord across the arm mouth spanning the true outermost anchors!
            if (addMouthBoundary && boundaryPts.Count >= 2)
            {
                JunctionAnchor firstMain = null, lastMain = null;
                float minProj = float.MaxValue, maxProj = float.MinValue;
                Vec2 axis = seamDir2.LengthSq > 1e-6f ? seamDir2.Normalized() : new Vec2(1f, 0f);
                for (int k = 0; k < ws.Anchors.Count; k++)
                {
                    JunctionAnchor a = ws.Anchors[k];
                    if (a.ArmIndex != armIndex || a.Kind == AnchorKind.Setback || a.Kind == AnchorKind.Corner || a.Kind == AnchorKind.DoubleLineSub) continue;
                    float proj = Vec2.Dot(a.Position.XZ - seamA2, axis);
                    if (proj < minProj) { minProj = proj; firstMain = a; }
                    if (proj > maxProj) { maxProj = proj; lastMain = a; }
                }
                if (firstMain != null && lastMain != null && firstMain != lastMain)
                {
                    ws.Curves.Add(new MarkingCurve
                    {
                        Id = $"mouth_{armIndex}",
                        IsBoundary = true,
                        IsStraight = true,
                        Geometry = CubicBezier.Straight(firstMain.Position, lastMain.Position)
                    });
                }
            }
        }

        private static bool TryFindParamAtDistance(in Bezier4x3 left, in Bezier4x3 right, bool fromStart, float distance, out float t)
        {
            const int kSamples = 24;
            t = 0f;
            float acc = 0f;
            float prevT = fromStart ? 0f : 1f;
            float3 prev = (MathUtils.Position(left, prevT) + MathUtils.Position(right, prevT)) * 0.5f;
            for (int i = 1; i <= kSamples; i++)
            {
                float raw = i / (float)kSamples;
                float tt = fromStart ? raw : 1f - raw;
                float3 cur = (MathUtils.Position(left, tt) + MathUtils.Position(right, tt)) * 0.5f;
                float step = math.distance(prev.xz, cur.xz);
                if (acc + step >= distance)
                {
                    float frac = step > 1e-6f ? (distance - acc) / step : 0f;
                    t = math.lerp(prevT, tt, frac);
                    return true;
                }
                acc += step;
                prev = cur;
                prevT = tt;
            }
            return false;
        }

        /// <summary>
        /// Extracts merged kerb-to-kerb corner anchors between neighbouring arms (inspired by TRL),
        /// pulled slightly inward onto the asphalt fillet so safety islands and yellow-box markings snap cleanly to corners.
        /// </summary>
        private static void ExtractCornerAnchors(
            EntityManager em,
            List<(Entity Edge, Entity Node, bool NodeIsStart, float Angle)> armEntries,
            JunctionWorkspace ws,
            SurfaceField surface)
        {
            var rawKerbs = new List<(Entity Edge, float3 Pos)>(armEntries.Count * 2);
            for (int i = 0; i < armEntries.Count; i++)
            {
                var entry = armEntries[i];
                if (!em.TryGetComponent(entry.Edge, out EdgeGeometry eg)) continue;
                float3 leftPt = entry.NodeIsStart ? eg.m_Start.m_Left.a : eg.m_End.m_Left.d;
                float3 rightPt = entry.NodeIsStart ? eg.m_Start.m_Right.a : eg.m_End.m_Right.d;
                rawKerbs.Add((entry.Edge, leftPt));
                rawKerbs.Add((entry.Edge, rightPt));
            }

            var consumed = new bool[rawKerbs.Count];
            int cornerIdx = 0;
            for (int i = 0; i < rawKerbs.Count; i++)
            {
                if (consumed[i]) continue;
                int best = -1;
                float bestDistSq = 3.0f * 3.0f;
                for (int j = i + 1; j < rawKerbs.Count; j++)
                {
                    if (consumed[j] || rawKerbs[j].Edge == rawKerbs[i].Edge) continue;
                    float d2 = math.distancesq(rawKerbs[i].Pos.xz, rawKerbs[j].Pos.xz);
                    if (d2 < bestDistSq) { bestDistSq = d2; best = j; }
                }
                if (best < 0) continue; // Only emit true corners where two neighbouring roads meet
                consumed[best] = true;
                float3 mid = (rawKerbs[i].Pos + rawKerbs[best].Pos) * 0.5f;
                // Pull 25% inward toward junction centroid so the dot sits right on the asphalt kerb fillet
                float2 inward2 = new float2(ws.Center.X - mid.x, ws.Center.Z - mid.z);
                float cx = mid.x + inward2.x * 0.25f;
                float cz = mid.z + inward2.y * 0.25f;
                float cy = surface.SampleY(cx, cz, ws.Center.Y);
                var pos = new Vec3(cx, cy, cz);
                ws.Anchors.Add(new JunctionAnchor
                {
                    Id = $"cor_{cornerIdx++}",
                    Kind = AnchorKind.Corner,
                    ArmIndex = -1,
                    LaneSlot = cornerIdx,
                    Position = pos,
                    DefaultPosition = pos,
                    InwardDir = Vec2.Zero
                });
            }
        }

        private static void SampleSubLaneHeightPins(SurfaceField surface, in CubicBezier bez)
        {
            if (surface == null) return;
            float len = bez.EstimateLengthXZ(8);
            int steps = Math.Max(4, Math.Min(16, (int)Math.Ceiling(len / 3.0f)));
            for (int s = 0; s <= steps; s++)
                surface.AddHeightPin(bez.Evaluate(s / (float)steps));
        }

        private static void ReadNodeSubLanes(EntityManager em, Entity node, JunctionWorkspace ws, bool isRing, SurfaceField surface = null)
        {
            if (!em.TryGetBuffer(node, true, out DynamicBuffer<SubLane> subs)) return;
            for (int i = 0; i < subs.Length; i++)
            {
                Entity lane = subs[i].m_SubLane;
                if (!em.Exists(lane) || em.HasComponent<Deleted>(lane) || em.HasComponent<MasterLane>(lane))
                    continue;
                if (!em.TryGetComponent(lane, out Curve c) || c.m_Length < 0.5f)
                    continue;

                CubicBezier bez = ToBezier(c.m_Bezier);

                // Collect vanilla node SecondaryLane curves (exact white/yellow junction markings!) as top-priority snap references & 3D surface pins
                if (em.TryGetComponent(lane, out PrefabRef pr))
                {
                    bool hasLd = em.TryGetComponent(pr.m_Prefab, out NetLaneData ld);
                    bool isSecondaryMarking = !em.HasComponent<CarLane>(lane) && !em.HasComponent<UtilityLane>(lane) && !em.HasComponent<TrackLane>(lane) &&
                        !em.HasComponent<Game.Net.PedestrianLane>(lane) &&
                        (em.HasComponent<SecondaryLane>(lane) || (hasLd && (ld.m_Flags & LaneFlags.Secondary) != 0));
                    if (isSecondaryMarking)
                    {
                        AddReferenceCurve(ws, bez, 0);
                        continue;
                    }
                    if (!em.HasComponent<CarLane>(lane) || c.m_Length < 1.5f)
                        continue;

                    float width = hasLd && ld.m_Width > 0.5f ? ld.m_Width : 3.0f;
                    ws.LanePaths.Add(new LanePathHint
                    {
                        Curve = bez,
                        Width = width,
                        IsRoundaboutRing = isRing || ws.IsVanillaRoundabout
                    });
                    AddReferenceCurve(ws, bez, 2);
                    // Only real vehicle CarLanes (never sidewalk/curb SecondaryLanes!) provide tire-level 3D height pins
                    if (!em.HasComponent<Game.Net.ParkingLane>(lane) && (ld.m_Flags & (LaneFlags.Parking | LaneFlags.BicyclesOnly)) == 0)
                        SampleSubLaneHeightPins(surface, bez);
                }
            }
        }

        private static void ReadEdgeSubLanes(EntityManager em, Entity edge, JunctionWorkspace ws, bool isRing, bool includeReferences = false, SurfaceField surface = null)
        {
            if (!em.TryGetBuffer(edge, true, out DynamicBuffer<SubLane> subs)) return;
            for (int i = 0; i < subs.Length; i++)
            {
                Entity lane = subs[i].m_SubLane;
                if (!em.Exists(lane) || em.HasComponent<Deleted>(lane) || em.HasComponent<MasterLane>(lane))
                    continue;
                if (!em.TryGetComponent(lane, out Curve c) || c.m_Length < 0.5f)
                    continue;

                CubicBezier bez = ToBezier(c.m_Bezier);
                bool hasPr = em.TryGetComponent(lane, out PrefabRef pr);
                NetLaneData ld = default;
                bool hasLd = hasPr && em.TryGetComponent(pr.m_Prefab, out ld);

                if (includeReferences && hasPr)
                {
                    bool isSecondaryMarking = !em.HasComponent<CarLane>(lane) && !em.HasComponent<UtilityLane>(lane) && !em.HasComponent<TrackLane>(lane) &&
                        !em.HasComponent<Game.Net.PedestrianLane>(lane) &&
                        (em.HasComponent<SecondaryLane>(lane) || (hasLd && (ld.m_Flags & LaneFlags.Secondary) != 0));
                    if (isSecondaryMarking)
                    {
                        AddReferenceCurve(ws, bez, 0);
                        continue;
                    }
                }

                if (!em.HasComponent<CarLane>(lane) || c.m_Length < 1.5f)
                    continue;
                float width = hasLd && ld.m_Width > 0.5f ? ld.m_Width : 3.0f;
                ws.LanePaths.Add(new LanePathHint
                {
                    Curve = bez,
                    Width = width,
                    IsRoundaboutRing = isRing
                });
                if (!em.HasComponent<Game.Net.ParkingLane>(lane) && (ld.m_Flags & (LaneFlags.Parking | LaneFlags.BicyclesOnly)) == 0)
                    SampleSubLaneHeightPins(surface, bez);
                if (includeReferences)
                    AddReferenceCurve(ws, bez, 2);
            }
        }

        private static CubicBezier OffsetBezierY(CubicBezier b, float dy)
        {
            if (Math.Abs(dy) < 1e-5f) return b;
            Vec3 off = new Vec3(0f, dy, 0f);
            return new CubicBezier(b.A + off, b.B + off, b.C + off, b.D + off);
        }

        private static float GetCarriagewayOffsetY(EntityManager em, Entity edge, int part)
        {
            if (!em.TryGetComponent(edge, out Composition comp)) return 0f;
            Entity used = part == 0 ? comp.m_Edge : (part == 1 ? comp.m_StartNode : comp.m_EndNode);
            if (used == Entity.Null)
                return part != 0 ? GetCarriagewayOffsetY(em, edge, 0) : 0f;

            bool hasPieceY = false;
            float pieceY = float.MaxValue;

            if (em.TryGetBuffer(used, true, out DynamicBuffer<NetCompositionPiece> pieces))
            {
                const NetPieceFlags layerMask = NetPieceFlags.Side | NetPieceFlags.Top | NetPieceFlags.Bottom;
                const NetSectionFlags otherLevelMask = NetSectionFlags.Underground | NetSectionFlags.Overhead | NetSectionFlags.Hidden | NetSectionFlags.HiddenSurface;

                // Pass 1: lowest carriageway surface piece that carries road lanes (cmin so kerb lips never lift asphalt!)
                for (int i = 0; i < pieces.Length; i++)
                {
                    NetCompositionPiece p = pieces[i];
                    if ((p.m_PieceFlags & NetPieceFlags.Surface) == 0 || (p.m_PieceFlags & NetPieceFlags.HasRoadLanes) == 0)
                        continue;
                    if ((p.m_PieceFlags & layerMask) != 0 || (p.m_SectionFlags & otherLevelMask) != 0)
                        continue;
                    float yMin = p.m_Offset.y;
                    if (em.TryGetComponent(p.m_Piece, out NetPieceData pd))
                        yMin += math.cmin(pd.m_SurfaceHeights);
                    if (yMin < pieceY) { pieceY = yMin; hasPieceY = true; }
                }

                // Pass 2: node compositions often lack HasRoadLanes — take lowest non-blocking carriageway surface
                if (!hasPieceY)
                {
                    for (int i = 0; i < pieces.Length; i++)
                    {
                        NetCompositionPiece p = pieces[i];
                        if ((p.m_PieceFlags & NetPieceFlags.Surface) == 0 || (p.m_PieceFlags & NetPieceFlags.BlockTraffic) != 0)
                            continue;
                        if ((p.m_PieceFlags & layerMask) != 0 || (p.m_SectionFlags & otherLevelMask) != 0)
                            continue;
                        float y = p.m_Offset.y;
                        if (em.TryGetComponent(p.m_Piece, out NetPieceData pd))
                            y += math.cmin(pd.m_SurfaceHeights);
                        if (y < pieceY) { pieceY = y; hasPieceY = true; }
                    }
                }
            }

            // Cross-check with actual vehicle NetCompositionLane heights (exact asphalt level where car tires ride)
            bool hasLaneY = TryGetMinRoadLaneOffsetY(em, used, out float laneY);
            if (!hasLaneY && comp.m_Edge != Entity.Null && comp.m_Edge != used)
                hasLaneY = TryGetMinRoadLaneOffsetY(em, comp.m_Edge, out laneY);

            // Always prefer exact vehicle NetCompositionLane tire-contact height (0.0mm flush under car/bus tires!)
            if (hasLaneY)
                return laneY;
            if (hasPieceY)
                return pieceY;
            return part != 0 ? GetCarriagewayOffsetY(em, edge, 0) : 0f;
        }

        private static bool TryGetMinRoadLaneOffsetY(EntityManager em, Entity composition, out float minY)
        {
            minY = float.MaxValue;
            bool found = false;
            if (composition == Entity.Null || !em.TryGetBuffer(composition, true, out DynamicBuffer<NetCompositionLane> lanes))
                return false;
            for (int i = 0; i < lanes.Length; i++)
            {
                NetCompositionLane l = lanes[i];
                if ((l.m_Flags & LaneFlags.Road) == 0 || (l.m_Flags & (LaneFlags.Master | LaneFlags.Parking)) != 0)
                    continue;
                if (l.m_Position.y < minY)
                {
                    minY = l.m_Position.y;
                    found = true;
                }
            }
            return found;
        }

        private static void UpdateMaxRadius(Vec3 center, Vec3 pt, ref float maxRadius)
        {
            float d = Vec3.DistanceXZ(center, pt) + 4f;
            if (d > maxRadius) maxRadius = d;
        }

        // -------------------- Continuous Multi-Edge Road Corridor Brush --------------------

        internal struct EdgeChainStep
        {
            public Entity Edge;
            public Entity EntryNode;
            public Entity ExitNode;
        }

        internal struct CorridorStep
        {
            public Entity Edge;
            public CubicBezier FullCurve;
            public CubicBezier PreviewSubCurve;
            public float FromT;
            public float ToT;
            public float LaneWidth;
            public Vec3 StartAnchorHint;
            public Vec3 EndAnchorHint;
            public bool IsLaneCenter;
        }

        /// <summary>
        /// Dijkstra pathfinder along connected live road Edges from startEdge to endEdge (up to maxHops),
        /// strongly preferring smooth continuous highway/viaduct alignment over sharp side turns.
        /// </summary>
        public static List<EdgeChainStep> FindRoadEdgeChain(EntityManager em, Entity startEdge, Entity endEdge, int maxHops = 24)
        {
            var result = new List<EdgeChainStep>();
            if (!IsLiveRoadEdge(em, startEdge) || !IsLiveRoadEdge(em, endEdge))
                return result;

            if (startEdge == endEdge)
            {
                result.Add(new EdgeChainStep { Edge = startEdge, EntryNode = Entity.Null, ExitNode = Entity.Null });
                return result;
            }

            var bestCost = new Dictionary<Entity, float> { [startEdge] = 0f };
            var parentEdge = new Dictionary<Entity, Entity>();
            var entryNodeOf = new Dictionary<Entity, Entity> { [startEdge] = Entity.Null };
            var hopsOf = new Dictionary<Entity, int> { [startEdge] = 0 };
            var open = new List<(Entity Edge, float Cost)> { (startEdge, 0f) };
            var closed = new HashSet<Entity>();

            while (open.Count > 0)
            {
                int bestIdx = 0;
                for (int i = 1; i < open.Count; i++)
                    if (open[i].Cost < open[bestIdx].Cost) bestIdx = i;
                var cur = open[bestIdx];
                open.RemoveAt(bestIdx);

                if (!closed.Add(cur.Edge)) continue;
                if (cur.Edge == endEdge) break;

                int curHops = hopsOf[cur.Edge];
                if (curHops >= maxHops) continue;
                if (!em.TryGetComponent(cur.Edge, out Edge curEnds) || !em.TryGetComponent(cur.Edge, out Curve curCurve))
                    continue;
                Entity cameFromNode = entryNodeOf[cur.Edge];

                for (int side = 0; side < 2; side++)
                {
                    Entity n = side == 0 ? curEnds.m_Start : curEnds.m_End;
                    if (n == Entity.Null || n == cameFromNode || !em.TryGetBuffer(n, true, out DynamicBuffer<ConnectedEdge> conn))
                        continue;

                    // Tangent of curEdge pointing INTO node n
                    bool curAtStart = curEnds.m_Start == n;
                    float3 curRawTan = MathUtils.Tangent(curCurve.m_Bezier, curAtStart ? 0f : 1f);
                    Vec2 curInDir = ToV3(curAtStart ? -curRawTan : curRawTan).XZ.Normalized();

                    for (int i = 0; i < conn.Length; i++)
                    {
                        Entity nextEdge = conn[i].m_Edge;
                        if (nextEdge == cur.Edge || closed.Contains(nextEdge) || !IsLiveRoadEdge(em, nextEdge))
                            continue;
                        if (!em.TryGetComponent(nextEdge, out Edge nextEnds) || !em.TryGetComponent(nextEdge, out Curve nextCurve))
                            continue;

                        bool nextStartsAtN = nextEnds.m_Start == n;
                        if (!nextStartsAtN && nextEnds.m_End != n) continue;

                        // Tangent of nextEdge pointing AWAY from node n
                        float3 nextRawTan = MathUtils.Tangent(nextCurve.m_Bezier, nextStartsAtN ? 0f : 1f);
                        Vec2 nextLeaveDir = ToV3(nextStartsAtN ? nextRawTan : -nextRawTan).XZ.Normalized();
                        float dot = Vec2.Dot(curInDir, nextLeaveDir);
                        if (dot < 0.10f) continue; // Reject U-turns & opposing ramps

                        float stepCost = math.max(1f, nextCurve.m_Length) + (1f - dot) * 45f;
                        float candCost = cur.Cost + stepCost;
                        if (!bestCost.TryGetValue(nextEdge, out float oldCost) || candCost < oldCost)
                        {
                            bestCost[nextEdge] = candCost;
                            parentEdge[nextEdge] = cur.Edge;
                            entryNodeOf[nextEdge] = n;
                            hopsOf[nextEdge] = curHops + 1;
                            open.Add((nextEdge, candCost));
                        }
                    }
                }
            }

            if (!parentEdge.ContainsKey(endEdge))
                return result;

            var rev = new List<Entity>();
            Entity walk = endEdge;
            int guard = 0;
            while (walk != Entity.Null && guard++ <= maxHops + 2)
            {
                rev.Add(walk);
                if (walk == startEdge) break;
                if (!parentEdge.TryGetValue(walk, out walk)) return result;
            }
            rev.Reverse();

            for (int i = 0; i < rev.Count; i++)
            {
                Entity e = rev[i];
                Entity entryN = i > 0 && entryNodeOf.TryGetValue(e, out Entity en) ? en : Entity.Null;
                Entity exitN = i + 1 < rev.Count && entryNodeOf.TryGetValue(rev[i + 1], out Entity ex) ? ex : Entity.Null;
                result.Add(new EdgeChainStep { Edge = e, EntryNode = entryN, ExitNode = exitN });
            }
            return result;
        }

        /// <summary>
        /// Traces a continuous lane-center or lateral road-edge/divider track from (startEdge, startPos) to (endEdge, endPos)
        /// across 1..24 consecutive road segments, ready for both live 60fps overlay preview and multi-edge commit!
        /// </summary>
        public static bool BuildCorridorTrace(
            EntityManager em,
            Entity startEdge,
            Vec3 startPos,
            Entity endEdge,
            Vec3 endPos,
            bool trackLaneCenter,
            out List<CorridorStep> steps)
        {
            steps = new List<CorridorStep>();
            List<EdgeChainStep> chain = FindRoadEdgeChain(em, startEdge, endEdge);
            if (chain.Count == 0) return false;

            if (trackLaneCenter)
                return TraceCarLaneCorridor(em, chain, startPos, endPos, steps);
            return TraceLateralRailCorridor(em, chain, startPos, endPos, steps);
        }

        private static CubicBezier LerpBezier(in Bezier4x3 left, in Bezier4x3 right, float frac, float yAdd)
        {
            float3 a = math.lerp(left.a, right.a, frac); a.y += yAdd;
            float3 b = math.lerp(left.b, right.b, frac); b.y += yAdd;
            float3 c = math.lerp(left.c, right.c, frac); c.y += yAdd;
            float3 d = math.lerp(left.d, right.d, frac); d.y += yAdd;
            return new CubicBezier(ToV3(a), ToV3(b), ToV3(c), ToV3(d));
        }

        private struct EdgeLaneTrack
        {
            public CubicBezier Half1; // m_Start (Start -> Mid)
            public CubicBezier Half2; // m_End (Mid -> End)
            public float Width;
            public bool Inverted;     // True if traffic travels End -> Start
            public float Frac;        // [0..1] across EdgeGeometry Left..Right
        }

        private static List<EdgeLaneTrack> ReadEdgeLaneTracks(EntityManager em, Entity edge)
        {
            var list = new List<EdgeLaneTrack>();
            if (!em.TryGetComponent(edge, out EdgeGeometry eg) ||
                !em.TryGetComponent(edge, out Composition comp) ||
                !em.TryGetComponent(comp.m_Edge, out NetCompositionData compData) ||
                !em.TryGetBuffer(comp.m_Edge, true, out DynamicBuffer<NetCompositionLane> compLanes))
                return list;

            float totalW = compData.m_Width;
            if (totalW <= 0.1f) return list;

            var seenX = new List<float>();
            for (int i = 0; i < compLanes.Length; i++)
            {
                NetCompositionLane l = compLanes[i];
                if ((l.m_Flags & LaneFlags.Road) == 0 ||
                    (l.m_Flags & (LaneFlags.Master | LaneFlags.Parking | LaneFlags.Secondary | LaneFlags.Utility | LaneFlags.Pedestrian)) != 0)
                    continue;
                bool dup = false;
                for (int k = 0; k < seenX.Count; k++)
                    if (Math.Abs(seenX[k] - l.m_Position.x) < 0.08f) { dup = true; break; }
                if (dup) continue;
                seenX.Add(l.m_Position.x);

                float lw = 3.0f;
                if (em.TryGetComponent(l.m_Lane, out NetLaneData ld) && ld.m_Width > 0.3f)
                    lw = ld.m_Width;
                float frac = CubicBezier.Clamp(0.5f + l.m_Position.x / totalW, 0f, 1f);
                list.Add(new EdgeLaneTrack
                {
                    Half1 = LerpBezier(eg.m_Start.m_Left, eg.m_Start.m_Right, frac, l.m_Position.y),
                    Half2 = LerpBezier(eg.m_End.m_Left, eg.m_End.m_Right, frac, l.m_Position.y),
                    Width = lw,
                    Inverted = (l.m_Flags & LaneFlags.Invert) != 0,
                    Frac = frac
                });
            }
            return list;
        }

        private static void EmitDualHalfSegment(
            Entity edge,
            CubicBezier firstHalf,
            CubicBezier secondHalf,
            bool reverseForTraffic,
            float laneWidth,
            bool isLaneCenter,
            bool clipStart,
            Vec3 startPos,
            bool clipEnd,
            Vec3 endPos,
            List<CorridorStep> steps)
        {
            // Project startPos / endPos onto the 2-piece spline [firstHalf (u in 0..1), secondHalf (u in 1..2)]
            float uStart = 0f;
            float uEnd = 2f;

            if (clipStart)
            {
                float t1 = firstHalf.ClosestT(startPos.XZ, 28);
                float t2 = secondHalf.ClosestT(startPos.XZ, 28);
                float d1 = Vec2.Distance(firstHalf.EvaluateXZ(t1), startPos.XZ);
                float d2 = Vec2.Distance(secondHalf.EvaluateXZ(t2), startPos.XZ);
                uStart = d1 <= d2 ? t1 : (1f + t2);
            }
            if (clipEnd)
            {
                float t1 = firstHalf.ClosestT(endPos.XZ, 28);
                float t2 = secondHalf.ClosestT(endPos.XZ, 28);
                float d1 = Vec2.Distance(firstHalf.EvaluateXZ(t1), endPos.XZ);
                float d2 = Vec2.Distance(secondHalf.EvaluateXZ(t2), endPos.XZ);
                uEnd = d1 <= d2 ? t1 : (1f + t2);
            }

            if (clipStart && clipEnd)
            {
                if (uEnd < uStart) { float tmp = uStart; uStart = uEnd; uEnd = tmp; }
                if (uEnd - uStart < 0.015f) { uStart = 0f; uEnd = 2f; }
            }
            else if (clipStart)
            {
                // Start anchor is already right at the exit seam — skip emitting a tiny tail stub and go straight to the bridge/next edge!
                if (uStart > 1.985f || Vec2.Distance(secondHalf.D.XZ, startPos.XZ) < 0.35f)
                    return;
                uStart = CubicBezier.Clamp(uStart, 0f, 1.985f);
                uEnd = 2f;
            }
            else if (clipEnd)
            {
                // End anchor is already right at the entry seam (reached by previous edge/bridge) — never overshoot past the selected anchor!
                if (uEnd < 0.015f || Vec2.Distance(firstHalf.A.XZ, endPos.XZ) < 0.35f)
                    return;
                uStart = 0f;
                uEnd = CubicBezier.Clamp(uEnd, 0.015f, 2f);
            }

            void AddHalf(CubicBezier bez, float a, float b)
            {
                if (b - a < 0.01f || bez.EstimateLengthXZ(8) < 0.08f) return;
                CubicBezier full = reverseForTraffic ? bez.Reversed() : bez;
                float f = reverseForTraffic ? (1f - b) : a;
                float t = reverseForTraffic ? (1f - a) : b;
                steps.Add(new CorridorStep
                {
                    Edge = edge,
                    FullCurve = full,
                    PreviewSubCurve = full.SubCurve(f, t),
                    FromT = f,
                    ToT = t,
                    LaneWidth = laneWidth,
                    StartAnchorHint = full.A,
                    EndAnchorHint = full.D,
                    IsLaneCenter = isLaneCenter
                });
            }

            if (uStart < 1f && uEnd > 0f)
                AddHalf(firstHalf, CubicBezier.Clamp(uStart, 0f, 1f), CubicBezier.Clamp(uEnd, 0f, 1f));
            if (uEnd > 1f && uStart < 2f)
                AddHalf(secondHalf, CubicBezier.Clamp(uStart - 1f, 0f, 1f), CubicBezier.Clamp(uEnd - 1f, 0f, 1f));
        }

        private static bool TraceCarLaneCorridor(
            EntityManager em,
            List<EdgeChainStep> chain,
            Vec3 startPos,
            Vec3 endPos,
            List<CorridorStep> steps)
        {
            var firstLanes = ReadEdgeLaneTracks(em, chain[0].Edge);
            if (firstLanes.Count == 0) return false;

            // Pick closest driving lane to startPos on chain[0]
            int best0 = 0;
            float bestD0 = float.MaxValue;
            for (int i = 0; i < firstLanes.Count; i++)
            {
                float d1 = Vec2.Distance(firstLanes[i].Half1.EvaluateXZ(firstLanes[i].Half1.ClosestT(startPos.XZ, 20)), startPos.XZ);
                float d2 = Vec2.Distance(firstLanes[i].Half2.EvaluateXZ(firstLanes[i].Half2.ClosestT(startPos.XZ, 20)), startPos.XZ);
                float d = Math.Min(d1, d2);
                if (d < bestD0) { bestD0 = d; best0 = i; }
            }

            EdgeLaneTrack lane0 = firstLanes[best0];
            if (chain.Count == 1)
            {
                EmitDualHalfSegment(
                    chain[0].Edge, lane0.Half1, lane0.Half2, lane0.Inverted,
                    lane0.Width, isLaneCenter: true,
                    clipStart: true, startPos: startPos, clipEnd: true, endPos: endPos, steps: steps);
                return steps.Count > 0;
            }

            // Multi-edge chain: determine corridor travel direction along chain[0]
            Edge ends0 = em.GetComponentData<Edge>(chain[0].Edge);
            bool fwd0 = ends0.m_End == chain[0].ExitNode;
            // Remember whether user is dragging WITH traffic or AGAINST traffic so we NEVER jump into oncoming lanes!
            bool withTraffic = fwd0 ? !lane0.Inverted : lane0.Inverted;

            CubicBezier firstA = fwd0 ? lane0.Half1 : lane0.Half2.Reversed();
            CubicBezier firstB = fwd0 ? lane0.Half2 : lane0.Half1.Reversed();
            EmitDualHalfSegment(
                chain[0].Edge, firstA, firstB, reverseForTraffic: !withTraffic,
                lane0.Width, isLaneCenter: true,
                clipStart: true, startPos: startPos, clipEnd: false, endPos: default, steps: steps);

            Vec3 carryExitPt = firstB.D;
            Vec2 carryExitTan = firstB.TangentXZ(1f);

            for (int i = 1; i < chain.Count; i++)
            {
                Entity edge = chain[i].Edge;
                Entity sharedNode = chain[i].EntryNode;
                var lanes = ReadEdgeLaneTracks(em, edge);
                if (lanes.Count == 0 || !em.TryGetComponent(edge, out Edge ends)) break;

                bool fwd = ends.m_Start == sharedNode;
                int bestIdx = 0;
                float bestScore = float.MaxValue;
                for (int k = 0; k < lanes.Count; k++)
                {
                    EdgeLaneTrack cand = lanes[k];
                    Vec3 candEntry = fwd ? cand.Half1.A : cand.Half2.D;
                    bool candWithTraffic = fwd ? !cand.Inverted : cand.Inverted;
                    float score = Vec2.Distance(candEntry.XZ, carryExitPt.XZ);
                    if (Math.Abs(candEntry.Y - carryExitPt.Y) > 3.5f) score += 20f;
                    // Heavy penalty for oncoming opposite-direction lane so we NEVER jump across double yellow lines!
                    if (candWithTraffic != withTraffic) score += 60f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestIdx = k;
                    }
                }

                EdgeLaneTrack chosen = lanes[bestIdx];
                CubicBezier segA = fwd ? chosen.Half1 : chosen.Half2.Reversed();
                CubicBezier segB = fwd ? chosen.Half2 : chosen.Half1.Reversed();
                Vec3 nextEntryPt = segA.A;
                Vec2 nextEntryTan = segA.TangentXZ(0f);

                // Seamless C1 bridge across any Node Controller middle offset or highway ramp junction gap!
                if (Vec3.DistanceXZ(carryExitPt, nextEntryPt) > 0.12f)
                {
                    CubicBezier bridge = CubicBezier.Connect(carryExitPt, carryExitTan, nextEntryPt, -nextEntryTan);
                    if (!withTraffic) bridge = bridge.Reversed();
                    steps.Add(new CorridorStep
                    {
                        Edge = edge,
                        FullCurve = bridge,
                        PreviewSubCurve = bridge,
                        FromT = 0f,
                        ToT = 1f,
                        LaneWidth = (lane0.Width + chosen.Width) * 0.5f,
                        StartAnchorHint = bridge.A,
                        EndAnchorHint = bridge.D,
                        IsLaneCenter = true
                    });
                }

                bool isLast = i == chain.Count - 1;
                EmitDualHalfSegment(
                    edge, segA, segB, reverseForTraffic: !withTraffic,
                    chosen.Width, isLaneCenter: true,
                    clipStart: false, startPos: default, clipEnd: isLast, endPos: endPos, steps: steps);

                carryExitPt = segB.D;
                carryExitTan = segB.TangentXZ(1f);
                lane0 = chosen;
            }

            return steps.Count > 0;
        }

        private static bool TraceLateralRailCorridor(
            EntityManager em,
            List<EdgeChainStep> chain,
            Vec3 startPos,
            Vec3 endPos,
            List<CorridorStep> steps)
        {
            if (!em.TryGetComponent(chain[0].Edge, out EdgeGeometry eg0) ||
                !em.TryGetComponent(chain[0].Edge, out Edge ends0))
                return false;

            float surfY0 = GetCarriagewayOffsetY(em, chain[0].Edge, 0);
            // Solve exact lateral fraction across eg0 at startPos — accurate even on 65-deg skewed Y-fork seams!
            CubicBezier left0A = ToBezier(eg0.m_Start.m_Left), right0A = ToBezier(eg0.m_Start.m_Right);
            CubicBezier left0B = ToBezier(eg0.m_End.m_Left), right0B = ToBezier(eg0.m_End.m_Right);
            float frac0 = CubicBezier.SolveExactEdgeRailFraction(left0A, right0A, left0B, right0B, startPos.XZ);
            CubicBezier rail0A = LerpBezier(eg0.m_Start.m_Left, eg0.m_Start.m_Right, frac0, surfY0);
            CubicBezier rail0B = LerpBezier(eg0.m_End.m_Left, eg0.m_End.m_Right, frac0, surfY0);

            Vec3 carryExitPt = startPos;
            Vec2 carryExitTan = Vec2.Zero;
            float travelFrac = frac0;
            float prevWidth = 0f;
            Vec2 prevLeftExit = Vec2.Zero, prevRightExit = Vec2.Zero;

            float GetEdgeNominalWidth(Entity e, in EdgeGeometry g)
            {
                if (em.TryGetComponent(e, out Composition c) &&
                    em.TryGetComponent(c.m_Edge, out NetCompositionData cd) &&
                    cd.m_Width > 0.5f)
                    return cd.m_Width;
                return math.distance(g.m_Start.m_Left.d.xz, g.m_Start.m_Right.d.xz);
            }

            for (int i = 0; i < chain.Count; i++)
            {
                Entity edge = chain[i].Edge;
                if (!em.TryGetComponent(edge, out EdgeGeometry eg) || !em.TryGetComponent(edge, out Edge ends))
                    break;
                float surfY = GetCarriagewayOffsetY(em, edge, 0);
                float curWidth = GetEdgeNominalWidth(edge, in eg);

                bool fwd = true;
                if (chain.Count == 1)
                {
                    float s1 = rail0A.ClosestT(startPos.XZ, 20), s2 = rail0B.ClosestT(startPos.XZ, 20);
                    float e1 = rail0A.ClosestT(endPos.XZ, 20), e2 = rail0B.ClosestT(endPos.XZ, 20);
                    float uS = Vec2.Distance(rail0A.EvaluateXZ(s1), startPos.XZ) <= Vec2.Distance(rail0B.EvaluateXZ(s2), startPos.XZ) ? s1 : 1f + s2;
                    float uE = Vec2.Distance(rail0A.EvaluateXZ(e1), endPos.XZ) <= Vec2.Distance(rail0B.EvaluateXZ(e2), endPos.XZ) ? e1 : 1f + e2;
                    fwd = uE >= uS;
                }
                else if (i == 0)
                {
                    fwd = ends.m_End == chain[0].ExitNode;
                }
                else
                {
                    fwd = ends.m_Start == chain[i].EntryNode;
                }

                Vec2 curLeftEntry = ToV3(fwd ? eg.m_Start.m_Left.a : eg.m_End.m_Right.d).XZ;
                Vec2 curRightEntry = ToV3(fwd ? eg.m_Start.m_Right.a : eg.m_End.m_Left.d).XZ;
                Vec2 curLeftExit = ToV3(fwd ? eg.m_End.m_Left.d : eg.m_Start.m_Right.a).XZ;
                Vec2 curRightExit = ToV3(fwd ? eg.m_End.m_Right.d : eg.m_Start.m_Left.a).XZ;

                float frac;
                if (i == 0)
                {
                    frac = frac0;
                    travelFrac = fwd ? frac0 : (1f - frac0);
                }
                else
                {
                    CubicBezier midEntry = fwd
                        ? LerpBezier(eg.m_Start.m_Left, eg.m_Start.m_Right, 0.5f, surfY)
                        : LerpBezier(eg.m_End.m_Left, eg.m_End.m_Right, 0.5f, surfY).Reversed();
                    Vec2 curEntryTan = midEntry.TangentXZ(0f);
                    travelFrac = CubicBezier.PropagateTravelRailFraction(
                        travelFrac, prevWidth, curWidth,
                        prevLeftExit, prevRightExit, carryExitTan,
                        curLeftEntry, curRightEntry, curEntryTan);
                    frac = fwd ? travelFrac : (1f - travelFrac);
                }

                CubicBezier h1 = LerpBezier(eg.m_Start.m_Left, eg.m_Start.m_Right, frac, surfY);
                CubicBezier h2 = LerpBezier(eg.m_End.m_Left, eg.m_End.m_Right, frac, surfY);
                CubicBezier segA = fwd ? h1 : h2.Reversed();
                CubicBezier segB = fwd ? h2 : h1.Reversed();

                if (i > 0 && Vec3.DistanceXZ(carryExitPt, segA.A) > 0.12f)
                {
                    CubicBezier bridge = CubicBezier.Connect(carryExitPt, carryExitTan, segA.A, -segA.TangentXZ(0f));
                    steps.Add(new CorridorStep
                    {
                        Edge = edge,
                        FullCurve = bridge,
                        PreviewSubCurve = bridge,
                        FromT = 0f,
                        ToT = 1f,
                        LaneWidth = 3.0f,
                        StartAnchorHint = bridge.A,
                        EndAnchorHint = bridge.D,
                        IsLaneCenter = false
                    });
                }

                EmitDualHalfSegment(
                    edge, segA, segB, reverseForTraffic: false,
                    laneWidth: 3.0f, isLaneCenter: false,
                    clipStart: i == 0, startPos: startPos,
                    clipEnd: i == chain.Count - 1, endPos: endPos, steps: steps);

                carryExitPt = segB.D;
                carryExitTan = segB.TangentXZ(1f);
                prevWidth = curWidth;
                prevLeftExit = curLeftExit;
                prevRightExit = curRightExit;
            }
            return steps.Count > 0;
        }
    }
}
