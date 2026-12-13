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
    /// Hides vanilla road markings (SecondaryNetLane via Overridden) and removes vanilla pavement arrow decals
    /// (Secondary objects with LaneDirectionData/TrafficSignData + MeshFlags.Decal) inside configured junctions &amp; roundabouts.
    /// Temporarily strips Overridden and triggers road rebuild before CS2 save serialization so saves stay 100% clean if uninstalled!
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
        private readonly Dictionary<Entity, bool> m_IsSecondaryMarkingPrefab = new Dictionary<Entity, bool>();
        private readonly Dictionary<Entity, bool> m_IsArrowDecalPrefab = new Dictionary<Entity, bool>();
        private int m_SeenRevision = -1;
        private bool m_SavePaused;

        public int HiddenLaneCount => m_OurHiddenLanes.Count;
        public int RemovedDecalCount { get; private set; }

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
            m_IsSecondaryMarkingPrefab.Clear();
            m_IsArrowDecalPrefab.Clear();
            m_SeenRevision = -1;
            m_SavePaused = false;
            RemovedDecalCount = 0;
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
        }

        /// <summary>Called at end of ModificationEnd to re-apply Overridden if Anarchy/Move It stripped it on updated lanes.</summary>
        internal void ReHideLate()
        {
            if (m_SavePaused || m_OurHiddenLanes.Count == 0) return;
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

        internal void RestoreAll()
        {
            var lanes = new List<Entity>();
            foreach (Entity lane in m_OurHiddenLanes)
            {
                if (EntityManager.Exists(lane) && EntityManager.HasComponent<Overridden>(lane))
                    lanes.Add(lane);
            }
            if (lanes.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(lanes.ToArray(), Allocator.Temp))
                {
                    EntityManager.RemoveComponent<Overridden>(arr);
                    EntityManager.AddComponent<Updated>(arr);
                }
            }
            m_OurHiddenLanes.Clear();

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
            Mod.Log.Info($"VanillaClear: restored {lanes.Count} vanilla marking lane(s).");
        }

        internal List<Entity> StripForSave()
        {
            m_SavePaused = true;
            var taken = new List<Entity>();
            foreach (Entity lane in m_OurHiddenLanes)
            {
                if (EntityManager.Exists(lane) && EntityManager.HasComponent<Overridden>(lane))
                    taken.Add(lane);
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
            var decalBoxes = new List<Bounds2>();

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

            if (decalBoxes.Count > 0)
                RemoveDecalsInBoxes(decalBoxes, render);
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
            var doomed = new List<Entity>();
            using (NativeArray<Entity> changed = m_ChangedDecals.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < changed.Length; i++)
                {
                    Entity e = changed[i];
                    if (!IsArrowDecal(e)) continue;
                    float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;
                    if (IsInsideAnyClearingZone(render, pos, wantLines: false))
                        doomed.Add(e);
                }
            }
            if (doomed.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(doomed.ToArray(), Allocator.Temp))
                    EntityManager.AddComponent<Deleted>(arr);
                RemovedDecalCount += doomed.Count;
            }
        }

        private void RemoveDecalsInBoxes(List<Bounds2> boxes, JunctionRenderSystem render)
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
            var doomed = new List<Entity>();
            for (int i = 0; i < found.Count; i++)
            {
                Entity e = found[i];
                if (!seen.Add(e) || !EntityManager.Exists(e) || EntityManager.HasComponent<Deleted>(e)) continue;
                if (!EntityManager.HasComponent<Game.Objects.Secondary>(e) || !IsArrowDecal(e)) continue;
                if (!EntityManager.TryGetComponent(e, out Game.Objects.Transform tr)) continue;
                if (IsInsideAnyClearingZone(render, tr.m_Position, wantLines: false))
                    doomed.Add(e);
            }
            if (doomed.Count > 0)
            {
                using (var arr = new NativeArray<Entity>(doomed.ToArray(), Allocator.Temp))
                    EntityManager.AddComponent<Deleted>(arr);
                RemovedDecalCount += doomed.Count;
            }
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
