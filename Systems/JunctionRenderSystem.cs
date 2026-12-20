using System;
using System.Collections.Generic;
using System.Diagnostics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.SceneFlow;
using JunctionMarkings.Geo;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Scripting;

namespace JunctionMarkings
{
    /// <summary>
    /// Central runtime store and batched Unity MeshRenderer manager for all configured junctions and roundabouts.
    /// Owns live JunctionEntry records (Nodes + JunctionWorkspace + SurfaceField + cached intersections/faces + GameObjects).
    /// </summary>
    internal sealed partial class JunctionRenderSystem : GameSystemBase
    {
        internal struct CachedBoundaryLine
        {
            public float3[] Points;
            public bool IsMouth;
            public Bounds Aabb;
        }

        internal sealed class JunctionEntry
        {
            public string Key;
            public readonly List<Entity> Nodes = new List<Entity>();
            public readonly List<Entity> Edges = new List<Entity>();
            public JunctionWorkspace Workspace;
            public SurfaceField Surface;
            public List<CurveIntersection> Intersections = new List<CurveIntersection>();
            public List<EnclosedFace> Faces = new List<EnclosedFace>();
            public readonly List<GameObject> Objects = new List<GameObject>();
            public readonly List<Mesh> Meshes = new List<Mesh>();
            public bool Dirty = true;
            public int VertexCount;

            // Cost and end time of the last rebuild, used to pace repeated rebuilds of slow entries (see ShouldDeferRebuild)
            public double LastBuildMs;
            public long LastBuildEndTick;

            // Pre-sampled overlay geometry cache (eliminates per-frame SampleAdaptive + SurfaceField.SampleY storms on long highway corridors!)
            public bool OverlayCacheDirty = true;
            public readonly List<CachedBoundaryLine> CachedBoundaryLines = new List<CachedBoundaryLine>();
            public float3[] CachedAnchorPoints;
            public string CachedAutoLabel;

            // Undo / Redo snapshots (JSON of SavedJunctionDto)
            public readonly List<string> UndoStack = new List<string>();
            public readonly List<string> RedoStack = new List<string>();

            // Monotonic recency counter (higher = more recently created/edited)
            public long TouchOrder;

            // Frames left until the road under this entry is read again; 0 = nothing to do
            public int RoadCheckDelay;
        }

        internal static JunctionRenderSystem Instance { get; private set; }

        private readonly Dictionary<string, JunctionEntry> m_Entries = new Dictionary<string, JunctionEntry>();
        private GameObject m_Root;
        private long m_TouchSeq;
        public int Revision { get; private set; }

        internal IReadOnlyDictionary<string, JunctionEntry> Entries => m_Entries;

        /// <summary>Lets dirt and other decals show on top of the paint, on everything already drawn and on new markings.</summary>
        internal void SetAcceptDecals(bool accept)
        {
            MarkingMaterials.SetAcceptDecals(accept);
            foreach (JunctionEntry entry in m_Entries.Values)
            {
                for (int i = 0; i < entry.Objects.Count; i++)
                {
                    MeshRenderer r = entry.Objects[i] != null ? entry.Objects[i].GetComponent<MeshRenderer>() : null;
                    if (r != null) r.renderingLayerMask = MarkingMaterials.RendererLayerMask;
                }
            }
        }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
        }

        [Preserve]
        protected override void OnDestroy()
        {
            ClearAll();
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            ClearAll();
        }

        internal void ClearAll()
        {
            foreach (JunctionEntry entry in m_Entries.Values)
                DestroyEntryVisuals(entry);
            m_Entries.Clear();
            m_TouchSeq = 0;
            if (m_Root != null)
            {
                UnityEngine.Object.Destroy(m_Root);
                m_Root = null;
            }
            Revision++;
        }

        internal JunctionEntry GetOrCreateForNodes(IReadOnlyList<Entity> nodes, bool buildImmediately = true)
        {
            return GetOrCreateForHybrid(nodes, null, buildImmediately);
        }

        internal JunctionEntry GetOrCreateForHybrid(IReadOnlyList<Entity> nodes, IReadOnlyList<Entity> edges, bool buildImmediately = true)
        {
            if (nodes == null || nodes.Count == 0) return null;
            int edgeCount = edges?.Count ?? 0;

            // Check if any existing entry already owns the exact same node+edge set
            foreach (JunctionEntry existing in m_Entries.Values)
            {
                if (existing.Nodes.Count == nodes.Count && existing.Edges.Count == edgeCount &&
                    existing.Workspace != null && !existing.Workspace.IsRoadSegment)
                {
                    bool same = true;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!existing.Nodes.Contains(nodes[i])) { same = false; break; }
                    }
                    if (same && edgeCount > 0)
                    {
                        for (int i = 0; i < edgeCount; i++)
                        {
                            if (!existing.Edges.Contains(edges[i])) { same = false; break; }
                        }
                    }
                    if (same) return existing;
                }
            }

            if (!JunctionExtractor.Extract(EntityManager, nodes, edges, out JunctionWorkspace ws, out SurfaceField surface))
                return null;

            if (m_Entries.TryGetValue(ws.Key, out JunctionEntry byKey))
                return byKey;

            var entry = new JunctionEntry
            {
                Key = ws.Key,
                Workspace = ws,
                Surface = surface,
                Dirty = true,
                TouchOrder = ++m_TouchSeq
            };
            entry.Nodes.AddRange(nodes);
            if (edgeCount > 0)
                entry.Edges.AddRange(edges);
            m_Entries[ws.Key] = entry;
            if (buildImmediately)
                RebuildEntryNow(entry);
            Revision++;
            return entry;
        }

        /// <summary>
        /// Converts or expands an existing junction/hybrid/road entry into a unified Hybrid (Node(s) + Edge(s)) workspace
        /// while preserving existing markings, fillers, symbols, custom name, and anchor calibrations.
        /// </summary>
        internal bool ExpandHybridForEntry(JunctionEntry entry, IReadOnlyList<Entity> nextNodes, IReadOnlyList<Entity> nextEdges)
        {
            if (entry == null || entry.Workspace == null || nextNodes == null || nextNodes.Count == 0)
                return false;

            // Snapshot inputs before mutating entry.Nodes / entry.Edges (callers may pass entry.Nodes or entry.Edges directly!)
            var nodeSnapshot = new List<Entity>(nextNodes.Count);
            for (int i = 0; i < nextNodes.Count; i++)
            {
                if (nextNodes[i] != Entity.Null && !nodeSnapshot.Contains(nextNodes[i]))
                    nodeSnapshot.Add(nextNodes[i]);
            }
            if (nodeSnapshot.Count == 0) return false;

            var edgeSnapshot = new List<Entity>(nextEdges != null ? nextEdges.Count : 0);
            if (nextEdges != null)
            {
                for (int i = 0; i < nextEdges.Count; i++)
                {
                    if (nextEdges[i] != Entity.Null && !edgeSnapshot.Contains(nextEdges[i]))
                        edgeSnapshot.Add(nextEdges[i]);
                }
            }

            string oldKey = entry.Key;
            SavedJunctionDto snap = JunctionStoreCodec.Export(entry.Workspace);
            if (!JunctionExtractor.Extract(EntityManager, nodeSnapshot, edgeSnapshot, out JunctionWorkspace freshWs, out SurfaceField freshSurf))
                return false;
            JunctionStoreCodec.ApplyToWorkspace(snap, freshWs);

            if (!string.IsNullOrEmpty(freshWs.Key) && freshWs.Key != oldKey && !m_Entries.ContainsKey(freshWs.Key))
            {
                m_Entries.Remove(oldKey);
                entry.Key = freshWs.Key;
                m_Entries[entry.Key] = entry;
            }
            else
            {
                freshWs.Key = oldKey;
            }

            entry.Nodes.Clear();
            entry.Nodes.AddRange(nodeSnapshot);
            entry.Edges.Clear();
            entry.Edges.AddRange(edgeSnapshot);
            entry.Workspace = freshWs;
            entry.Surface = freshSurf;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.CachedAutoLabel = null;
            entry.TouchOrder = ++m_TouchSeq;
            Revision++;
            return true;
        }

        internal JunctionEntry GetOrCreateForEdges(IReadOnlyList<Entity> edges, bool buildImmediately = true)
        {
            if (edges == null || edges.Count == 0) return null;

            foreach (JunctionEntry existing in m_Entries.Values)
            {
                if (existing.Edges.Count == edges.Count && existing.Workspace != null && existing.Workspace.IsRoadSegment)
                {
                    bool same = true;
                    for (int i = 0; i < edges.Count; i++)
                    {
                        if (!existing.Edges.Contains(edges[i])) { same = false; break; }
                    }
                    if (same) return existing;
                }
            }

            if (!JunctionExtractor.ExtractEdges(EntityManager, edges, out JunctionWorkspace ws, out SurfaceField surface))
                return null;

            if (m_Entries.TryGetValue(ws.Key, out JunctionEntry byKey))
                return byKey;

            var entry = new JunctionEntry
            {
                Key = ws.Key,
                Workspace = ws,
                Surface = surface,
                Dirty = true,
                TouchOrder = ++m_TouchSeq
            };
            entry.Edges.AddRange(edges);
            m_Entries[ws.Key] = entry;
            if (buildImmediately)
                RebuildEntryNow(entry);
            Revision++;
            return entry;
        }

        internal void RemoveEntry(string key)
        {
            if (string.IsNullOrEmpty(key) || !m_Entries.TryGetValue(key, out JunctionEntry entry))
                return;
            DestroyEntryVisuals(entry);
            m_Entries.Remove(key);
            Revision++;
        }

        internal void TouchEntry(JunctionEntry entry)
        {
            if (entry == null) return;
            entry.TouchOrder = ++m_TouchSeq;
        }

        internal void MarkDirty(string key)
        {
            if (string.IsNullOrEmpty(key) || !m_Entries.TryGetValue(key, out JunctionEntry entry))
                return;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.TouchOrder = ++m_TouchSeq;
            Revision++;
        }

        /// <summary>
        /// Reads the road again and moves the markings onto it. With keepLayout it does nothing when lanes or arms changed, because
        /// anchor IDs may then mean other spots. Returns true when the road had changed and was applied.
        /// </summary>
        internal bool RefreshGeometry(JunctionEntry entry, bool keepLayout)
        {
            if (entry?.Workspace == null) return false;
            JunctionWorkspace old = entry.Workspace;
            bool ok = old.IsRoadSegment
                ? JunctionExtractor.ExtractEdges(EntityManager, entry.Edges, out JunctionWorkspace freshWs, out SurfaceField freshSurf)
                : JunctionExtractor.Extract(EntityManager, entry.Nodes, entry.Edges, out freshWs, out freshSurf);
            if (!ok || RoadChange.IsSameRoad(old, entry.Surface, freshWs, freshSurf)) return false;
            if (keepLayout && !RoadChange.IsSameLayout(old, freshWs)) return false;

            SavedJunctionDto snap = JunctionStoreCodec.Export(old);
            RoadChange.CarryHeights(snap, entry.Surface, freshSurf, freshWs.Center.Y - old.Center.Y);
            JunctionStoreCodec.ApplyToWorkspace(snap, freshWs);
            freshWs.Key = entry.Key;
            entry.Workspace = freshWs;
            entry.Surface = freshSurf;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.CachedAutoLabel = null;
            Revision++;
            return true;
        }

        private const int kRoadSettleFrames = 12;
        private bool m_RoadChecksPending;

        /// <summary>Asks for the road under an entry to be read again once it has been left alone for a few frames.</summary>
        internal void RequestRoadCheck(JunctionEntry entry, int delayFrames = kRoadSettleFrames)
        {
            if (entry == null) return;
            entry.RoadCheckDelay = Math.Max(1, delayFrames);
            m_RoadChecksPending = true;
        }

        internal void RequestRoadChecks(HashSet<Entity> changed)
        {
            foreach (JunctionEntry entry in m_Entries.Values)
                if (entry.Nodes.Exists(changed.Contains) || entry.Edges.Exists(changed.Contains))
                    RequestRoadCheck(entry);
        }

        /// <summary>Counts down the requested checks and reads at most one area per frame.</summary>
        internal void StepRoadChecks()
        {
            if (!m_RoadChecksPending) return;
            JunctionMarkingTool tool = JunctionMarkingTool.Instance;
            bool done = false, pending = false;
            foreach (JunctionEntry entry in m_Entries.Values)
            {
                if (entry.RoadCheckDelay == 0) continue;
                if (entry.RoadCheckDelay > 1) entry.RoadCheckDelay--;
                else if (!done && !(tool != null && tool.IsDraggingHandle && tool.ActiveKey == entry.Key))
                {
                    done = true;
                    entry.RoadCheckDelay = 0;
                    try
                    {
                        if (RefreshGeometry(entry, keepLayout: true))
                            Mod.Log.Info($"JunctionRenderSystem: road under {entry.Key} changed, markings moved onto it.");
                    }
                    catch (Exception ex)
                    {
                        Mod.Log.Error($"JunctionRenderSystem: could not read the road under {entry.Key}: {ex}");
                    }
                }
                pending |= entry.RoadCheckDelay > 0;
            }
            m_RoadChecksPending = pending;
        }

        /// <summary>
        /// Appends newly dragged downstream road edges onto an existing road-segment entry while preserving
        /// the exact order of already-owned edges (so existing anchor IDs &amp; markings stay 100% intact).
        /// </summary>
        internal bool ExpandEdgesForEntry(JunctionEntry entry, IReadOnlyList<Entity> additionalEdges)
        {
            if (entry == null || entry.Workspace == null || !entry.Workspace.IsRoadSegment || additionalEdges == null)
                return false;

            bool addedAny = false;
            for (int i = 0; i < additionalEdges.Count; i++)
            {
                Entity e = additionalEdges[i];
                if (e != Entity.Null && !entry.Edges.Contains(e) && JunctionExtractor.IsLiveRoadEdge(EntityManager, e))
                {
                    entry.Edges.Add(e);
                    addedAny = true;
                }
            }
            if (!addedAny) return true;

            string oldKey = entry.Key;
            SavedJunctionDto snap = JunctionStoreCodec.Export(entry.Workspace);
            if (!JunctionExtractor.ExtractEdges(EntityManager, entry.Edges, out JunctionWorkspace freshWs, out SurfaceField freshSurf))
                return false;
            JunctionStoreCodec.ApplyToWorkspace(snap, freshWs);

            // Re-key dictionary if centroid/count key updated and no collision
            if (!string.IsNullOrEmpty(freshWs.Key) && freshWs.Key != oldKey && !m_Entries.ContainsKey(freshWs.Key))
            {
                m_Entries.Remove(oldKey);
                entry.Key = freshWs.Key;
                m_Entries[entry.Key] = entry;
            }
            else
            {
                freshWs.Key = oldKey;
            }

            entry.Workspace = freshWs;
            entry.Surface = freshSurf;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.CachedAutoLabel = null;
            entry.TouchOrder = ++m_TouchSeq;
            Revision++;
            return true;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (GameManager.instance.gameMode != GameMode.Game)
            {
                if (m_Root != null) m_Root.SetActive(false);
                return;
            }

            if (m_Root != null && !m_Root.activeSelf)
                m_Root.SetActive(true);

            // Rebuild any dirty junctions within a tight 6ms per-frame budget (min 1, max 4) so large 80+ junction cities stream in without hitching
            int built = 0;
            long startTick = Stopwatch.GetTimestamp();
            double maxTicks = Stopwatch.Frequency * 0.006;
            foreach (JunctionEntry entry in m_Entries.Values)
            {
                if (!entry.Dirty || ShouldDeferRebuild(entry)) continue;
                RebuildEntryNow(entry);
                built++;
                if (built >= 4 || (Stopwatch.GetTimestamp() - startTick) >= maxTicks)
                    break;
            }
        }

        /// <summary>
        /// Handle drags and sliders mark the entry dirty every frame, which on long corridors meant one 100+ ms rebuild per frame.
        /// Slow entries wait for the mouse release while a handle is dragged (the overlay previews the curve) and otherwise spend
        /// at most about a fifth of the time rebuilding. The entry stays dirty, so the final state is always built.
        /// </summary>
        private static bool ShouldDeferRebuild(JunctionEntry entry)
        {
            if (entry.LastBuildMs < 12.0) return false;
            JunctionMarkingTool tool = JunctionMarkingTool.Instance;
            if (entry.LastBuildMs >= 33.0 && tool != null && tool.IsDraggingHandle && tool.ActiveKey == entry.Key)
                return true;
            double sinceMs = (Stopwatch.GetTimestamp() - entry.LastBuildEndTick) * 1000.0 / Stopwatch.Frequency;
            return sinceMs < Math.Min(1000.0, entry.LastBuildMs * 4.0);
        }

        internal void RebuildEntryNow(JunctionEntry entry)
        {
            if (entry == null || entry.Workspace == null) return;
            long startTick = Stopwatch.GetTimestamp();
            try
            {
                BuildEntryVisuals(entry);
            }
            finally
            {
                entry.LastBuildEndTick = Stopwatch.GetTimestamp();
                entry.LastBuildMs = (entry.LastBuildEndTick - startTick) * 1000.0 / Stopwatch.Frequency;
            }
        }

        private void BuildEntryVisuals(JunctionEntry entry)
        {
            entry.Dirty = false;
            entry.OverlayCacheDirty = true;
            DestroyEntryVisuals(entry);

            try
            {
                JunctionMesher.BuildOutput built = JunctionMesher.Build(entry.Workspace, entry.Surface);
                entry.Intersections = built.Intersections;
                entry.Faces = built.Faces;

                if (built.Meshes.TotalVertices == 0)
                    return;

                EnsureRoot();
                Vec3 origin = entry.Workspace.Center;

                foreach (var kv in built.Meshes.ByColor)
                {
                    MeshData data = kv.Value;
                    if (data.VertexCount == 0 || data.Indices.Count == 0) continue;

                    Material mat = MarkingMaterials.Get(kv.Key);
                    if (mat == null) continue;

                    Mesh mesh = UploadMesh(data, origin, $"JM_{entry.Key}_{kv.Key}");
                    var go = new GameObject($"JM_{entry.Key}_{kv.Key}") { hideFlags = HideFlags.DontSave };
                    go.transform.SetParent(m_Root.transform, false);
                    go.transform.position = new Vector3(origin.X, origin.Y, origin.Z);

                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var renderer = go.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = mat;
                    renderer.renderingLayerMask = MarkingMaterials.RendererLayerMask;
                    renderer.shadowCastingMode = kv.Key == MarkingColor.Concrete ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    renderer.receiveShadows = true;
                    renderer.lightProbeUsage = LightProbeUsage.BlendProbes;
                    renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;

                    entry.Meshes.Add(mesh);
                    entry.Objects.Add(go);
                    entry.VertexCount += data.VertexCount;
                }
            }
            catch (Exception ex)
            {
                Mod.Log.Error($"JunctionRenderSystem: rebuild failed for {entry.Key}: {ex}");
            }
        }

        private void EnsureRoot()
        {
            if (m_Root != null) return;
            m_Root = new GameObject("JunctionMarkings_Root") { hideFlags = HideFlags.DontSave };
        }

        private static void DestroyEntryVisuals(JunctionEntry entry)
        {
            for (int i = 0; i < entry.Objects.Count; i++)
                if (entry.Objects[i] != null) UnityEngine.Object.Destroy(entry.Objects[i]);
            for (int i = 0; i < entry.Meshes.Count; i++)
                if (entry.Meshes[i] != null) UnityEngine.Object.Destroy(entry.Meshes[i]);
            entry.Objects.Clear();
            entry.Meshes.Clear();
            entry.VertexCount = 0;
        }

        private static Vector4 Tangent(Vector3 alongWall)
        {
            alongWall = alongWall.sqrMagnitude > 1e-6f ? alongWall.normalized : Vector3.right;
            return new Vector4(alongWall.x, alongWall.y, alongWall.z, 1f);
        }

        internal static Mesh UploadMesh(MeshData data, Vec3 origin, string name)
        {
            int count = data.VertexCount;
            var verts = new Vector3[count];
            var norms = new Vector3[count];
            var uvs = new Vector2[count];
            var tangents = new Vector4[count];

            for (int i = 0; i < count; i++)
            {
                Vec3 p = data.Positions[i] - origin;
                Vec3 n = data.Normals[i];
                verts[i] = new Vector3(p.X, p.Y, p.Z);
                norms[i] = new Vector3(n.X, n.Y, n.Z);
                uvs[i] = new Vector2(data.Uvs[i].X, data.Uvs[i].Z);
                // Planar tangent along +X for the flat normal map; upright curb walls need one that runs along the wall
                tangents[i] = n.Y >= 0.5f
                    ? new Vector4(1f, 0f, 0f, 1f)
                    : Tangent(new Vector3(n.Z, 0f, -n.X));
            }

            var mesh = new Mesh
            {
                name = name,
                hideFlags = HideFlags.DontSave,
                indexFormat = count <= 65000 ? IndexFormat.UInt16 : IndexFormat.UInt32,
                vertices = verts,
                normals = norms,
                uv = uvs,
                tangents = tangents
            };
            mesh.SetIndices(data.Indices.ToArray(), MeshTopology.Triangles, 0, false);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }

    /// <summary>
    /// Watches for roads moved or rebuilt by the game or by mods such as Move It. Runs in ModificationEnd, when the road
    /// geometry of this frame is final.
    /// </summary>
    internal sealed partial class RoadWatchSystem : GameSystemBase
    {
        private EntityQuery m_ChangedRoads;
        private readonly HashSet<Entity> m_Changed = new HashSet<Entity>();

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_ChangedRoads = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Updated>() },
                Any = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Node>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
        }

        [Preserve]
        protected override void OnUpdate()
        {
            JunctionRenderSystem render = JunctionRenderSystem.Instance;
            if (render == null || render.Entries.Count == 0 || GameManager.instance.gameMode != GameMode.Game) return;
            if (!m_ChangedRoads.IsEmptyIgnoreFilter)
            {
                m_Changed.Clear();
                using (NativeArray<Entity> roads = m_ChangedRoads.ToEntityArray(Allocator.Temp))
                {
                    for (int i = 0; i < roads.Length; i++)
                    {
                        m_Changed.Add(roads[i]);
                        if (!EntityManager.HasComponent<Edge>(roads[i])) continue;
                        Edge ends = EntityManager.GetComponentData<Edge>(roads[i]);
                        m_Changed.Add(ends.m_Start);
                        m_Changed.Add(ends.m_End);
                    }
                }
                render.RequestRoadChecks(m_Changed);
            }
            render.StepRoadChecks();
        }
    }
}
