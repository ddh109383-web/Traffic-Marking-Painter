using System;
using System.Collections.Generic;
using System.Diagnostics;
using Colossal.Serialization.Entities;
using Game;
using Game.SceneFlow;
using JunctionMarkings.Geo;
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
        }

        internal static JunctionRenderSystem Instance { get; private set; }

        private readonly Dictionary<string, JunctionEntry> m_Entries = new Dictionary<string, JunctionEntry>();
        private GameObject m_Root;
        private long m_TouchSeq;
        public int Revision { get; private set; }

        internal IReadOnlyDictionary<string, JunctionEntry> Entries => m_Entries;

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

        internal void RefreshGeometry(JunctionEntry entry)
        {
            if (entry == null) return;
            SavedJunctionDto snap = JunctionStoreCodec.Export(entry.Workspace);
            bool ok = entry.Workspace != null && entry.Workspace.IsRoadSegment
                ? JunctionExtractor.ExtractEdges(EntityManager, entry.Edges, out JunctionWorkspace freshWs, out SurfaceField freshSurf)
                : JunctionExtractor.Extract(EntityManager, entry.Nodes, entry.Edges, out freshWs, out freshSurf);
            if (!ok)
                return;
            JunctionStoreCodec.ApplyToWorkspace(snap, freshWs);
            entry.Workspace = freshWs;
            entry.Surface = freshSurf;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.CachedAutoLabel = null;
            entry.TouchOrder = ++m_TouchSeq;
            Revision++;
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
                if (!entry.Dirty) continue;
                RebuildEntryNow(entry);
                built++;
                if (built >= 4 || (Stopwatch.GetTimestamp() - startTick) >= maxTicks)
                    break;
            }
        }

        internal void RebuildEntryNow(JunctionEntry entry)
        {
            if (entry == null || entry.Workspace == null) return;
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
                    renderer.renderingLayerMask = MarkingMaterials.kRendererLayerMask;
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
                // Planar tangent along +X for road-paint normal map
                tangents[i] = new Vector4(1f, 0f, 0f, 1f);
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
}
