using System;
using System.Collections.Generic;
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
            public readonly List<Material> OwnedMaterials = new List<Material>();
            public readonly List<Texture2D> OwnedTextures = new List<Texture2D>();
            public bool Dirty = true;
            public int VertexCount;
            public int DecalTileCount;

            // Pre-sampled overlay geometry cache (eliminates per-frame SampleAdaptive + SurfaceField.SampleY storms on long highway corridors!)
            public bool OverlayCacheDirty = true;
            public readonly List<CachedBoundaryLine> CachedBoundaryLines = new List<CachedBoundaryLine>();
            public float3[] CachedAnchorPoints;
            public string CachedAutoLabel;

            // Undo / Redo snapshots (JSON of SavedJunctionDto)
            public readonly List<string> UndoStack = new List<string>();
            public readonly List<string> RedoStack = new List<string>();
        }

        internal static JunctionRenderSystem Instance { get; private set; }

        private readonly Dictionary<string, JunctionEntry> m_Entries = new Dictionary<string, JunctionEntry>();
        private GameObject m_Root;
        public int Revision { get; private set; }
        public bool UseDecalProjection { get; private set; } = true;

        internal IReadOnlyDictionary<string, JunctionEntry> Entries => m_Entries;

        public void SetUseDecalProjection(bool enabled)
        {
            if (UseDecalProjection == enabled) return;
            UseDecalProjection = enabled;
            foreach (JunctionEntry entry in m_Entries.Values)
                entry.Dirty = true;
            Revision++;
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
            if (m_Root != null)
            {
                UnityEngine.Object.Destroy(m_Root);
                m_Root = null;
            }
            Revision++;
        }

        internal JunctionEntry GetOrCreateForNodes(IReadOnlyList<Entity> nodes)
        {
            if (nodes == null || nodes.Count == 0) return null;

            // Check if any existing entry already owns the primary node
            foreach (JunctionEntry existing in m_Entries.Values)
            {
                if (existing.Nodes.Count == nodes.Count)
                {
                    bool same = true;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!existing.Nodes.Contains(nodes[i])) { same = false; break; }
                    }
                    if (same) return existing;
                }
            }

            if (!JunctionExtractor.Extract(EntityManager, nodes, out JunctionWorkspace ws, out SurfaceField surface))
                return null;

            if (m_Entries.TryGetValue(ws.Key, out JunctionEntry byKey))
                return byKey;

            var entry = new JunctionEntry
            {
                Key = ws.Key,
                Workspace = ws,
                Surface = surface,
                Dirty = true
            };
            entry.Nodes.AddRange(nodes);
            m_Entries[ws.Key] = entry;
            RebuildEntryNow(entry);
            Revision++;
            return entry;
        }

        internal JunctionEntry GetOrCreateForEdges(IReadOnlyList<Entity> edges)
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
                Dirty = true
            };
            entry.Edges.AddRange(edges);
            m_Entries[ws.Key] = entry;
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

        internal void MarkDirty(string key)
        {
            if (string.IsNullOrEmpty(key) || !m_Entries.TryGetValue(key, out JunctionEntry entry))
                return;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            Revision++;
        }

        internal void RefreshGeometry(JunctionEntry entry)
        {
            if (entry == null) return;
            SavedJunctionDto snap = JunctionStoreCodec.Export(entry.Workspace);
            bool ok = entry.Workspace != null && entry.Workspace.IsRoadSegment
                ? JunctionExtractor.ExtractEdges(EntityManager, entry.Edges, out JunctionWorkspace freshWs, out SurfaceField freshSurf)
                : JunctionExtractor.Extract(EntityManager, entry.Nodes, out freshWs, out freshSurf);
            if (!ok)
                return;
            JunctionStoreCodec.ApplyToWorkspace(snap, freshWs);
            entry.Workspace = freshWs;
            entry.Surface = freshSurf;
            entry.Dirty = true;
            entry.OverlayCacheDirty = true;
            entry.CachedAutoLabel = null;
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

            // Rebuild any dirty junctions (capped at 4 per frame to keep main thread snappy)
            int built = 0;
            foreach (JunctionEntry entry in m_Entries.Values)
            {
                if (!entry.Dirty) continue;
                RebuildEntryNow(entry);
                if (++built >= 4) break;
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

                bool usedDecal = false;
                if (UseDecalProjection)
                {
                    try
                    {
                        int tileCount = DecalBakeRenderer.BuildDecalProjectors(
                            built.Meshes, m_Root.transform, entry.Key,
                            entry.Objects, entry.OwnedMaterials, entry.OwnedTextures);
                        if (tileCount >= 0)
                        {
                            usedDecal = true;
                            entry.DecalTileCount = tileCount;
                            entry.VertexCount = built.Meshes.TotalVertices;
                        }
                    }
                    catch (Exception dex)
                    {
                        Mod.Log.Error($"JunctionRenderSystem: decal bake failed for {entry.Key}, falling back to 3D mesh: {dex}");
                        DestroyEntryVisuals(entry);
                        usedDecal = false;
                    }
                }

                foreach (var kv in built.Meshes.ByColor)
                {
                    // When HDRP Decal projection is active, all flat paint colors are projected via DecalProjectors;
                    // only 3D raised curbs (MarkingColor.Concrete) keep real 3D MeshRenderers.
                    if (usedDecal && kv.Key != MarkingColor.Concrete)
                        continue;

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
                    if (!usedDecal)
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
            for (int i = 0; i < entry.OwnedMaterials.Count; i++)
                if (entry.OwnedMaterials[i] != null) UnityEngine.Object.Destroy(entry.OwnedMaterials[i]);
            for (int i = 0; i < entry.OwnedTextures.Count; i++)
                if (entry.OwnedTextures[i] != null) UnityEngine.Object.Destroy(entry.OwnedTextures[i]);
            entry.Objects.Clear();
            entry.Meshes.Clear();
            entry.OwnedMaterials.Clear();
            entry.OwnedTextures.Clear();
            entry.VertexCount = 0;
            entry.DecalTileCount = 0;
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
