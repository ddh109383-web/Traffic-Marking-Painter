using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.SceneFlow;
using JunctionMarkings.Geo;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Scripting;
using LaneFlags = Game.Prefabs.LaneFlags;
using SubLane = Game.Net.SubLane;
using CarLane = Game.Net.CarLane;
using SecondaryLane = Game.Net.SecondaryLane;
using UtilityLane = Game.Net.UtilityLane;
using TrackLane = Game.Net.TrackLane;
using PrefabMeshData = Game.Prefabs.MeshData;

namespace JunctionMarkings
{
    /// <summary>
    /// Hides vanilla road markings (SecondaryNetLane) and vanilla pavement arrow decals (Secondary objects with
    /// LaneDirectionData/TrafficSignData + MeshFlags.Decal) inside configured junctions &amp; roundabouts, both via Overridden.
    /// Nothing is deleted: the tag is stripped before CS2 save serialization and put back after, so saves stay clean if uninstalled.
    /// </summary>
    internal sealed partial class VanillaClearSystem : GameSystemBase
    {
        internal static VanillaClearSystem Instance { get; private set; }

        private Game.Net.SearchSystem m_NetSearch;
        private Game.Objects.SearchSystem m_ObjectSearch;
        private EntityQuery m_ChangedLanes;
        private EntityQuery m_HiddenLanes;
        private EntityQuery m_ChangedDecals;

        private readonly HashSet<Entity> m_OurHiddenLanes = new HashSet<Entity>();
        private readonly HashSet<Entity> m_OurHiddenArrows = new HashSet<Entity>();
        // Roads of every area that hides arrows. Up to v0.3.6 arrows were deleted, so saves made back then need these roads
        // rebuilt when the area shows its arrows again.
        private readonly Dictionary<string, List<Entity>> m_ArrowAreaRoads = new Dictionary<string, List<Entity>>();
        private readonly Dictionary<Entity, bool> m_IsSecondaryMarkingPrefab = new Dictionary<Entity, bool>();
        private readonly Dictionary<Entity, bool> m_IsArrowDecalPrefab = new Dictionary<Entity, bool>();
        // Ends of outside roads' lane lines that reach into a cleared junction: x = cut [0, x], y = cut [y, 1]
        private readonly Dictionary<Entity, float2> m_OurCuts = new Dictionary<Entity, float2>();
        private readonly HashSet<Entity> m_CutNodes = new HashSet<Entity>();
        private readonly List<Vec2> m_Spans = new List<Vec2>();
        private int m_LateCutLogs;
        private int m_SeenRevision = -1;
        private bool m_SavePaused;

        public int HiddenLaneCount => m_OurHiddenLanes.Count;
        public int HiddenArrowCount => m_OurHiddenArrows.Count;

        private struct BoxIter : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public Bounds2 Box;
            public List<Entity> Found;
            public bool Intersect(QuadTreeBoundsXZ b) => MathUtils.Intersect(b.m_Bounds.xz, Box);
            public void Iterate(QuadTreeBoundsXZ b, Entity item)
            {
                if (MathUtils.Intersect(b.m_Bounds.xz, Box))
                    Found.Add(item);
            }
        }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_NetSearch = World.GetOrCreateSystemManaged<Game.Net.SearchSystem>();
            m_ObjectSearch = World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>();

            m_ChangedLanes = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Lane>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<LaneGeometry>() },
                Any = new[] { ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Updated>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>(), ComponentType.ReadOnly<UtilityLane>(), ComponentType.ReadOnly<TrackLane>() }
            });
            m_HiddenLanes = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Overridden>(), ComponentType.ReadOnly<Lane>(), ComponentType.ReadOnly<LaneGeometry>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
            m_ChangedDecals = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Game.Objects.Secondary>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Game.Objects.Transform>() },
                Any = new[] { ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Updated>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_OurHiddenLanes.Clear();
            m_OurHiddenArrows.Clear();
            m_ArrowAreaRoads.Clear();
            m_OurCuts.Clear();
            m_CutNodes.Clear();
            m_LateCutLogs = 0;
            m_IsSecondaryMarkingPrefab.Clear();
            m_IsArrowDecalPrefab.Clear();
            m_SeenRevision = -1;
            m_SavePaused = false;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (GameManager.instance.gameMode != GameMode.Game || m_SavePaused)
                return;
            JunctionRenderSystem render = JunctionRenderSystem.Instance;
            if (render == null) return;

            if (render.Revision != m_SeenRevision)
            {
                m_SeenRevision = render.Revision;
                ReconcileAll(render);
            }
            else if (render.Entries.Count > 0)
            {
                if (!m_ChangedLanes.IsEmptyIgnoreFilter)
                    CheckNewLanes(render);
                if (!m_ChangedDecals.IsEmptyIgnoreFilter)
                    CheckNewDecals(render);
            }
            if (m_CutNodes.Count > 0 && !m_ChangedLanes.IsEmptyIgnoreFilter)
                RecutChangedLanes();
        }

        /// <summary>Cuts the ends that stick into cleared junctions and restores the rest. Does nothing while the set of junctions stays the same.</summary>
        private void ReconcileCuts(HashSet<Entity> nodes)
        {
            if (m_CutNodes.SetEquals(nodes)) return;
            m_CutNodes.Clear();
            m_CutNodes.UnionWith(nodes);

            var wanted = new Dictionary<Entity, float2>();
            var edges = new HashSet<Entity>();
            foreach (Entity node in nodes)
                if (EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> ce))
                    for (int i = 0; i < ce.Length; i++) edges.Add(ce[i].m_Edge);
            foreach (Entity edge in edges)
            {
                if (!EntityManager.TryGetBuffer(edge, true, out DynamicBuffer<SubLane> subs)) continue;
                for (int i = 0; i < subs.Length; i++)
                    if (IsSecondaryMarkingLane(subs[i].m_SubLane) && TryGetCut(edge, subs[i].m_SubLane, out float2 cut))
                        wanted[subs[i].m_SubLane] = cut;
            }
            foreach (Entity lane in new List<Entity>(m_OurCuts.Keys))
                if (!wanted.ContainsKey(lane)) SetCut(lane, null);
            foreach (var kv in wanted) SetCut(kv.Key, kv.Value);
            if (wanted.Count > 0)
                Mod.Log.Info($"VanillaClear: cutting {wanted.Count} line end(s) that reach into {nodes.Count} cleared junction(s).");
        }

        private void RecutChangedLanes()
        {
            using (NativeArray<Entity> changed = m_ChangedLanes.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < changed.Length; i++)
                {
                    Entity lane = changed[i];
                    if (!EntityManager.TryGetComponent(lane, out Owner owner) || !IsSecondaryMarkingLane(lane)) continue;
                    SetCut(lane, TryGetCut(owner.m_Owner, lane, out float2 cut) ? cut : (float2?)null);
                }
            }
        }

        private bool TryGetCut(Entity edge, Entity lane, out float2 cut)
        {
            cut = new float2(0f, 1f);
            if (!EntityManager.TryGetComponent(edge, out Edge ends) || !EntityManager.TryGetComponent(edge, out EdgeGeometry geo) ||
                !EntityManager.TryGetComponent(lane, out Curve curve))
                return false;
            Bezier4x3 b = curve.m_Bezier;
            var line = new CubicBezier(ToV3(b.a), ToV3(b.b), ToV3(b.c), ToV3(b.d));
            if (m_CutNodes.Contains(ends.m_Start))
                AddCut(line, geo.m_Start.m_Left.a, geo.m_Start.m_Right.a,
                    -(MathUtils.StartTangent(geo.m_Start.m_Left) + MathUtils.StartTangent(geo.m_Start.m_Right)), ref cut);
            if (m_CutNodes.Contains(ends.m_End))
                AddCut(line, geo.m_End.m_Left.d, geo.m_End.m_Right.d,
                    MathUtils.EndTangent(geo.m_End.m_Left) + MathUtils.EndTangent(geo.m_End.m_Right), ref cut);
            return cut.x > 0f || cut.y < 1f;
        }

        private static Vec3 ToV3(float3 p) => new Vec3(p.x, p.y, p.z);

        private static void AddCut(in CubicBezier line, float3 seamLeft, float3 seamRight, float3 towardNode, ref float2 cut)
        {
            if (!SeamCut.TryCompute(line, ToV3(seamLeft).XZ, ToV3(seamRight).XZ, ToV3(towardNode).XZ, out bool atStart, out float t)) return;
            if (atStart) cut.x = math.max(cut.x, t);
            else cut.y = math.min(cut.y, t);
        }

        private void SetCut(Entity lane, float2? cut)
        {
            bool ours = m_OurCuts.TryGetValue(lane, out float2 old);
            if (!EntityManager.Exists(lane) || EntityManager.HasComponent<Deleted>(lane))
            {
                m_OurCuts.Remove(lane);
                return;
            }
            bool present = EntityManager.HasBuffer<CutRange>(lane);
            if (cut.HasValue)
            {
                if (ours && present && math.all(math.abs(old - cut.Value) < 1e-4f)) return;
                m_OurCuts[lane] = cut.Value;
                if (ours && present) EntityManager.GetBuffer<CutRange>(lane).Clear(); // drop our outdated cut
                WriteCut(lane, cut.Value);
            }
            else
            {
                if (!ours) return; // someone else's cut
                m_OurCuts.Remove(lane);
                if (!present) return;
                EntityManager.RemoveComponent<CutRange>(lane);
            }
            EntityManager.AddComponent<Updated>(lane);
        }

        /// <summary>Makes sure our cut is on the lane, keeping any cut another mod put there. False when nothing had to change.</summary>
        private bool WriteCut(Entity lane, float2 cut)
        {
            m_Spans.Clear();
            if (EntityManager.TryGetBuffer(lane, true, out DynamicBuffer<CutRange> now))
                for (int i = 0; i < now.Length; i++)
                    m_Spans.Add(new Vec2(now[i].m_CurveDelta.min, now[i].m_CurveDelta.max));
            if (!SeamCut.AddEndCuts(m_Spans, cut.x, cut.y)) return false;

            DynamicBuffer<CutRange> ranges = EntityManager.AddBuffer<CutRange>(lane);
            ranges.Clear();
            for (int i = 0; i < m_Spans.Count; i++)
                ranges.Add(new CutRange { m_CurveDelta = new Bounds1(m_Spans[i].X, m_Spans[i].Z) });
            return true;
        }

        /// <summary>
        /// CDLC.TS looks at every updated lane line in Modification4B, after us, and removes cuts that are not its own. Put ours back at
        /// the end of ModificationEnd: rendering reads the cuts after that, and no system that removes them runs in between.
        /// </summary>
        private void ReCutLate()
        {
            if (m_OurCuts.Count == 0) return;
            List<Entity> lost = null, dead = null;
            foreach (var kv in m_OurCuts)
            {
                if (!EntityManager.Exists(kv.Key) || EntityManager.HasComponent<Deleted>(kv.Key))
                    (dead ?? (dead = new List<Entity>())).Add(kv.Key);
                else if (!HasCut(kv.Key, kv.Value))
                    (lost ?? (lost = new List<Entity>())).Add(kv.Key);
            }
            if (dead != null)
                foreach (Entity lane in dead) m_OurCuts.Remove(lane);
            if (lost == null) return;
            foreach (Entity lane in lost)
            {
                WriteCut(lane, m_OurCuts[lane]);
                if (!EntityManager.HasComponent<Updated>(lane)) EntityManager.AddComponent<Updated>(lane);
            }
            if (m_LateCutLogs++ < 5)
                Mod.Log.Info($"VanillaClear: another mod removed {lost.Count} of {m_OurCuts.Count} line-end cut(s) this frame; put back.");
        }

        private bool HasCut(Entity lane, float2 cut)
        {
            if (!EntityManager.TryGetBuffer(lane, true, out DynamicBuffer<CutRange> now)) return false;
            bool start = cut.x <= 0f, end = cut.y >= 1f;
            for (int i = 0; i < now.Length; i++)
            {
                Bounds1 b = now[i].m_CurveDelta;
                start |= b.min <= 1e-4f && b.max >= cut.x - 1e-4f;
                end |= b.max >= 1f - 1e-4f && b.min <= cut.y + 1e-4f;
            }
            return start && end;
        }

        /// <summary>Called at end of ModificationEnd to re-apply Overridden if Anarchy/Move It stripped it on updated lanes.</summary>
        internal void ReHideLate()
        {
            if (m_SavePaused) return;
            ReCutLate();
            ReHideArrowsLate();
            if (m_OurHiddenLanes.Count == 0) return;
            var toTag = new List<Entity>();
            var dead = new List<Entity>();
            foreach (Entity lane in m_OurHiddenLanes)
            {
                if (!EntityManager.Exists(lane) || EntityManager.HasComponent<Deleted>(lane))
                    dead.Add(lane);
                else if (!EntityManager.HasComponent<Overridden>(lane))
                    toTag.Add(lane);
            }
            foreach (Entity d in dead) m_OurHiddenLanes.Remove(d);
            if (toTag.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(toTag.ToArray(), Allocator.Temp))
                    EntityManager.AddComponent<Overridden>(arr);
            }
        }

        /// <summary>
        /// Game.Objects.OverrideSystem drops Overridden from updated objects that collide with nothing and makes them visible in
        /// the search tree again. It runs in Modification5, so undo both here, before culling sees the arrow this frame.
        /// </summary>
        private void ReHideArrowsLate()
        {
            if (m_OurHiddenArrows.Count == 0) return;
            List<Entity> toTag = null, dead = null;
            foreach (Entity arrow in m_OurHiddenArrows)
            {
                if (!EntityManager.Exists(arrow) || EntityManager.HasComponent<Deleted>(arrow))
                    (dead ?? (dead = new List<Entity>())).Add(arrow);
                else if (!EntityManager.HasComponent<Overridden>(arrow))
                    (toTag ?? (toTag = new List<Entity>())).Add(arrow);
            }
            if (dead != null)
                foreach (Entity d in dead) m_OurHiddenArrows.Remove(d);
            if (toTag == null) return;

            SetHidden(toTag, true);
            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = m_ObjectSearch.GetStaticSearchTree(false, out JobHandle deps);
            deps.Complete();
            foreach (Entity arrow in toTag)
            {
                if (!tree.TryGet(arrow, out QuadTreeBoundsXZ bounds)) continue;
                bounds.m_Mask &= ~(BoundsMask.AllLayers | BoundsMask.NotOverridden);
                tree.Update(arrow, bounds);
            }
        }

        /// <summary>Adds or removes Overridden where needed and marks the changed entities Updated so culling picks them up.</summary>
        private void SetHidden(IEnumerable<Entity> entities, bool hidden)
        {
            var changed = new List<Entity>();
            foreach (Entity e in entities)
            {
                if (EntityManager.Exists(e) && !EntityManager.HasComponent<Deleted>(e) && EntityManager.HasComponent<Overridden>(e) != hidden)
                    changed.Add(e);
            }
            if (changed.Count == 0) return;
            using (var arr = new NativeArray<Entity>(changed.ToArray(), Allocator.Temp))
            {
                if (hidden) EntityManager.AddComponent<Overridden>(arr);
                else EntityManager.RemoveComponent<Overridden>(arr);
                EntityManager.AddComponent<Updated>(arr);
            }
        }

        internal void RestoreAll()
        {
            // Called from the UI phase. An Updated tag added there can be cleaned up before the search trees see it, so only clear
            // the flags here and let the next OnUpdate (Modification4B) reconcile: with nothing wanted it shows every lane and arrow.
            m_SeenRevision = -1;
            Mod.Log.Info($"VanillaClear: restoring {m_OurHiddenLanes.Count} vanilla marking lane(s) and {m_OurHiddenArrows.Count} arrow(s).");

            // Ask every configured junction's nodes & internal edges to redraw their vanilla arrows
            JunctionRenderSystem render = JunctionRenderSystem.Instance;
            if (render != null)
            {
                var toRefresh = new List<Entity>();
                foreach (var entry in render.Entries.Values)
                {
                    entry.Workspace.HideVanillaLines = false;
                    entry.Workspace.HideVanillaArrows = false;
                    CollectRefreshTargets(entry, toRefresh);
                }
                VanillaRoadRefreshSystem.Instance?.Enqueue(toRefresh);
            }
        }

        internal List<Entity> StripForSave()
        {
            m_SavePaused = true;
            foreach (Entity lane in m_OurCuts.Keys)
                if (EntityManager.Exists(lane) && EntityManager.HasBuffer<CutRange>(lane))
                    EntityManager.RemoveComponent<CutRange>(lane);
            var taken = new List<Entity>();
            foreach (Entity lane in m_OurHiddenLanes)
            {
                if (EntityManager.Exists(lane) && EntityManager.HasComponent<Overridden>(lane))
                    taken.Add(lane);
            }
            foreach (Entity arrow in m_OurHiddenArrows)
            {
                if (EntityManager.Exists(arrow) && EntityManager.HasComponent<Overridden>(arrow))
                    taken.Add(arrow);
            }
            if (taken.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(taken.ToArray(), Allocator.Temp))
                    EntityManager.RemoveComponent<Overridden>(arr);
            }
            return taken;
        }

        internal void RestoreAfterSave(List<Entity> lanes)
        {
            m_SavePaused = false;
            foreach (var kv in m_OurCuts)
                if (EntityManager.Exists(kv.Key) && !EntityManager.HasComponent<Deleted>(kv.Key))
                    WriteCut(kv.Key, kv.Value);
            if (lanes != null && lanes.Count > 0)
            {
                var valid = new List<Entity>(lanes.Count);
                foreach (Entity lane in lanes)
                    if (EntityManager.Exists(lane) && !EntityManager.HasComponent<Overridden>(lane))
                        valid.Add(lane);
                if (valid.Count > 0)
                {
                    using (var arr = new NativeArray<Entity>(valid.ToArray(), Allocator.Temp))
                        EntityManager.AddComponent<Overridden>(arr);
                }
            }
        }

        private void ReconcileAll(JunctionRenderSystem render)
        {
            var wantedHidden = new HashSet<Entity>();
            var clearedNodes = new HashSet<Entity>();
            var decalBoxes = new List<Bounds2>();
            var arrowRoads = new Dictionary<string, List<Entity>>();

            foreach (var entry in render.Entries.Values)
            {
                JunctionWorkspace ws = entry.Workspace;
                if (ws == null) continue;

                if (ws.HideVanillaLines)
                {
                    foreach (Entity edge in entry.Edges)
                        CollectSubMarkingLanes(edge, wantedHidden);

                    foreach (Entity node in entry.Nodes)
                    {
                        CollectSubMarkingLanes(node, wantedHidden);
                        clearedNodes.Add(node);
                        if (EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> ce))
                        {
                            for (int i = 0; i < ce.Length; i++)
                            {
                                Entity edge = ce[i].m_Edge;
                                if (!EntityManager.TryGetComponent(edge, out Edge ends)) continue;
                                // Hide ONLY strictly internal cluster edges (e.g. multi-node roundabout ring segments).
                                // Never hide external approach road edges so normal road lane lines & stop lines stay intact!
                                bool bothIn = entry.Nodes.Contains(ends.m_Start) && entry.Nodes.Contains(ends.m_End);
                                if (bothIn)
                                    CollectSubMarkingLanes(edge, wantedHidden);
                            }
                        }
                    }
                }

                if (ws.HideVanillaArrows)
                {
                    float r = ws.Radius + 4f;
                    decalBoxes.Add(new Bounds2(new float2(ws.Center.X - r, ws.Center.Z - r), new float2(ws.Center.X + r, ws.Center.Z + r)));
                    var roads = new List<Entity>();
                    CollectRefreshTargets(entry, roads);
                    arrowRoads[entry.Key] = roads;
                }
            }

            // Unhide lanes no longer covered
            var toShow = new List<Entity>();
            foreach (Entity prev in m_OurHiddenLanes)
            {
                if (!wantedHidden.Contains(prev) && EntityManager.Exists(prev) && EntityManager.HasComponent<Overridden>(prev))
                    toShow.Add(prev);
            }
            if (toShow.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(toShow.ToArray(), Allocator.Temp))
                {
                    EntityManager.RemoveComponent<Overridden>(arr);
                    EntityManager.AddComponent<Updated>(arr);
                }
            }

            // Hide newly covered lanes
            var toHide = new List<Entity>();
            foreach (Entity lane in wantedHidden)
            {
                if (EntityManager.Exists(lane) && !EntityManager.HasComponent<Overridden>(lane))
                    toHide.Add(lane);
            }
            if (toHide.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(toHide.ToArray(), Allocator.Temp))
                {
                    EntityManager.AddComponent<Overridden>(arr);
                    EntityManager.AddComponent<Updated>(arr);
                }
            }

            m_OurHiddenLanes.Clear();
            m_OurHiddenLanes.UnionWith(wantedHidden);

            ReconcileCuts(clearedNodes);
            ReconcileArrows(decalBoxes, arrowRoads, render);
        }

        private void ReconcileArrows(List<Bounds2> boxes, Dictionary<string, List<Entity>> arrowRoads, JunctionRenderSystem render)
        {
            HashSet<Entity> wanted = boxes.Count > 0 ? CollectArrowsInBoxes(boxes, render) : new HashSet<Entity>();
            m_OurHiddenArrows.ExceptWith(wanted);
            SetHidden(m_OurHiddenArrows, false);
            SetHidden(wanted, true);
            m_OurHiddenArrows.Clear();
            m_OurHiddenArrows.UnionWith(wanted);

            foreach (var kv in m_ArrowAreaRoads)
                if (!arrowRoads.ContainsKey(kv.Key))
                    VanillaRoadRefreshSystem.Instance?.Enqueue(kv.Value);
            m_ArrowAreaRoads.Clear();
            foreach (var kv in arrowRoads) m_ArrowAreaRoads[kv.Key] = kv.Value;
        }

        private void CheckNewLanes(JunctionRenderSystem render)
        {
            var toHide = new List<Entity>();
            using (NativeArray<Entity> changed = m_ChangedLanes.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < changed.Length; i++)
                {
                    Entity lane = changed[i];
                    if (EntityManager.HasComponent<Overridden>(lane)) continue;
                    if (!IsSecondaryMarkingLane(lane)) continue;
                    if (!EntityManager.TryGetComponent(lane, out Owner owner)) continue;
                    if (IsLaneOwnerHidden(render, owner.m_Owner))
                        toHide.Add(lane);
                }
            }
            if (toHide.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(toHide.ToArray(), Allocator.Temp))
                {
                    EntityManager.AddComponent<Overridden>(arr);
                    EntityManager.AddComponent<Updated>(arr);
                }
                foreach (Entity e in toHide) m_OurHiddenLanes.Add(e);
            }
        }

        private void CheckNewDecals(JunctionRenderSystem render)
        {
            var toHide = new List<Entity>();
            var toShow = new List<Entity>();
            using (NativeArray<Entity> changed = m_ChangedDecals.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < changed.Length; i++)
                {
                    Entity e = changed[i];
                    if (!IsArrowDecal(e)) continue;
                    float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;
                    if (IsInsideAnyClearingZone(render, pos, wantLines: false))
                        toHide.Add(e);
                    else if (m_OurHiddenArrows.Contains(e)) // the game reused a hidden arrow somewhere else
                        toShow.Add(e);
                }
            }
            SetHidden(toHide, true);
            SetHidden(toShow, false);
            m_OurHiddenArrows.UnionWith(toHide);
            m_OurHiddenArrows.ExceptWith(toShow);
        }

        private HashSet<Entity> CollectArrowsInBoxes(List<Bounds2> boxes, JunctionRenderSystem render)
        {
            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = m_ObjectSearch.GetStaticSearchTree(true, out JobHandle deps);
            deps.Complete();
            var found = new List<Entity>();
            for (int i = 0; i < boxes.Count; i++)
            {
                var iter = new BoxIter { Box = boxes[i], Found = found };
                tree.Iterate(ref iter);
            }

            var seen = new HashSet<Entity>();
            var arrows = new HashSet<Entity>();
            for (int i = 0; i < found.Count; i++)
            {
                Entity e = found[i];
                if (!seen.Add(e) || !EntityManager.Exists(e) || EntityManager.HasComponent<Deleted>(e)) continue;
                if (!EntityManager.HasComponent<Game.Objects.Secondary>(e) || !IsArrowDecal(e)) continue;
                if (!EntityManager.TryGetComponent(e, out Game.Objects.Transform tr)) continue;
                if (IsInsideAnyClearingZone(render, tr.m_Position, wantLines: false))
                    arrows.Add(e);
            }
            return arrows;
        }

        private bool IsLaneOwnerHidden(JunctionRenderSystem render, Entity owner)
        {
            if (owner == Entity.Null) return false;
            foreach (var entry in render.Entries.Values)
            {
                JunctionWorkspace ws = entry.Workspace;
                if (ws == null || !ws.HideVanillaLines) continue;
                if (entry.Nodes.Contains(owner) || entry.Edges.Contains(owner))
                    return true;
                if (entry.Nodes.Count > 1 && EntityManager.TryGetComponent(owner, out Edge ends) &&
                    entry.Nodes.Contains(ends.m_Start) && entry.Nodes.Contains(ends.m_End))
                    return true;
            }
            return false;
        }

        private static bool IsInsideAnyClearingZone(JunctionRenderSystem render, float3 pos, bool wantLines)
        {
            foreach (var entry in render.Entries.Values)
            {
                JunctionWorkspace ws = entry.Workspace;
                if (ws == null) continue;
                if (wantLines && !ws.HideVanillaLines) continue;
                if (!wantLines && !ws.HideVanillaArrows) continue;
                if (Math.Abs(pos.y - ws.Center.Y) > 6f) continue;
                float dx = pos.x - ws.Center.X;
                float dz = pos.z - ws.Center.Z;
                float r = ws.Radius + (wantLines ? 1.5f : 3.0f);
                if (dx * dx + dz * dz <= r * r)
                    return true;
            }
            return false;
        }

        private void CollectSubMarkingLanes(Entity owner, HashSet<Entity> into)
        {
            if (!EntityManager.Exists(owner) || !EntityManager.TryGetBuffer(owner, true, out DynamicBuffer<SubLane> subs))
                return;
            for (int i = 0; i < subs.Length; i++)
            {
                Entity lane = subs[i].m_SubLane;
                if (IsSecondaryMarkingLane(lane))
                    into.Add(lane);
            }
        }

        private bool IsSecondaryMarkingLane(Entity lane)
        {
            if (lane == Entity.Null || !EntityManager.Exists(lane) || EntityManager.HasComponent<Deleted>(lane) ||
                !EntityManager.HasComponent<LaneGeometry>(lane) || !EntityManager.TryGetComponent(lane, out PrefabRef pr))
                return false;
            if (EntityManager.HasComponent<CarLane>(lane) || EntityManager.HasComponent<UtilityLane>(lane) || EntityManager.HasComponent<TrackLane>(lane))
                return false;
            if (EntityManager.HasComponent<SecondaryLane>(lane))
                return true;

            if (!m_IsSecondaryMarkingPrefab.TryGetValue(pr.m_Prefab, out bool ok))
            {
                ok = EntityManager.TryGetComponent(pr.m_Prefab, out NetLaneData ld) && (ld.m_Flags & LaneFlags.Secondary) != 0;
                m_IsSecondaryMarkingPrefab[pr.m_Prefab] = ok;
            }
            return ok;
        }

        private bool IsArrowDecal(Entity obj)
        {
            if (!EntityManager.TryGetComponent(obj, out PrefabRef pr)) return false;
            if (!m_IsArrowDecalPrefab.TryGetValue(pr.m_Prefab, out bool ok))
            {
                ok = false;
                if ((EntityManager.HasComponent<LaneDirectionData>(pr.m_Prefab) || EntityManager.HasComponent<TrafficSignData>(pr.m_Prefab)) &&
                    EntityManager.TryGetBuffer(pr.m_Prefab, true, out DynamicBuffer<SubMesh> meshes) && meshes.Length > 0)
                {
                    ok = true;
                    for (int i = 0; i < meshes.Length && ok; i++)
                        ok = EntityManager.TryGetComponent(meshes[i].m_SubMesh, out PrefabMeshData md) && (md.m_State & MeshFlags.Decal) != 0;
                }
                m_IsArrowDecalPrefab[pr.m_Prefab] = ok;
            }
            return ok;
        }

        private void CollectRefreshTargets(JunctionRenderSystem.JunctionEntry entry, List<Entity> into)
        {
            foreach (Entity edge in entry.Edges)
            {
                if (EntityManager.Exists(edge)) into.Add(edge);
            }
            foreach (Entity node in entry.Nodes)
            {
                if (!EntityManager.Exists(node)) continue;
                into.Add(node);
                if (EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> ce))
                    for (int i = 0; i < ce.Length; i++)
                        if (EntityManager.Exists(ce[i].m_Edge)) into.Add(ce[i].m_Edge);
            }
        }
    }

    internal sealed partial class VanillaClearLateSystem : GameSystemBase
    {
        [Preserve]
        protected override void OnUpdate()
        {
            if (GameManager.instance.gameMode != GameMode.Game) return;
            VanillaClearSystem.Instance?.ReHideLate();
        }
    }

    internal sealed partial class VanillaRoadRefreshSystem : GameSystemBase
    {
        internal static VanillaRoadRefreshSystem Instance { get; private set; }
        private readonly List<Entity> m_Queue = new List<Entity>();

        [Preserve]
        protected override void OnCreate() { base.OnCreate(); Instance = this; }

        [Preserve]
        protected override void OnDestroy() { if (Instance == this) Instance = null; base.OnDestroy(); }

        internal void Enqueue(List<Entity> entities)
        {
            if (entities != null) m_Queue.AddRange(entities);
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (m_Queue.Count == 0) return;
            var valid = new List<Entity>(m_Queue.Count);
            var seen = new HashSet<Entity>();
            for (int i = 0; i < m_Queue.Count; i++)
            {
                Entity e = m_Queue[i];
                if (seen.Add(e) && EntityManager.Exists(e) && !EntityManager.HasComponent<Deleted>(e))
                    valid.Add(e);
            }
            m_Queue.Clear();
            if (valid.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(valid.ToArray(), Allocator.Temp))
                    EntityManager.AddComponent<Updated>(arr);
            }
        }
    }
}
