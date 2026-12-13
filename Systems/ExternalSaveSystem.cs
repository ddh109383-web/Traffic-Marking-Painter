using System;
using System.Collections.Generic;
using System.IO;
using Colossal.Entities;
using Colossal.IO.AssetDatabase;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.SceneFlow;
using Game.Serialization;
using JunctionMarkings.Geo;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Scripting;

namespace JunctionMarkings
{
    /// <summary>
    /// External save-safe persistence in ModsData/JunctionMarkings/Saves/&lt;cityGuid&gt;/&lt;saveGuid&gt;.json.
    /// Zero custom components are written into CS2 saves — uninstalling the mod never breaks a save!
    /// On load, matches saved junctions/roundabouts back to live Nodes/Clusters using world position + arm heading fingerprint.
    /// </summary>
    internal sealed partial class ExternalSaveSystem : GameSystemBase
    {
        internal static ExternalSaveSystem Instance { get; private set; }
        internal static string SavesRoot => Path.Combine(Application.persistentDataPath, "ModsData", Mod.kModName, "Saves");

        private string m_CityId = "";
        private string m_SaveId = "";
        private int m_LoadDelayFrames = -1;
        private List<Entity> m_StrippedLanes;
        private EntityQuery m_AllRoadNodes;
        private EntityQuery m_AllRoadEdges;
        private GameManager.EventGameSaveLoad m_OnSaveEvent;

        public string LastStatus { get; private set; } = "";

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_AllRoadNodes = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Node>(), ComponentType.ReadOnly<ConnectedEdge>(), ComponentType.ReadOnly<Road>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
            m_AllRoadEdges = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<EdgeGeometry>(), ComponentType.ReadOnly<Road>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
            m_OnSaveEvent = HandleGameSaveLoad;
            GameManager.instance.onGameSaveLoad += m_OnSaveEvent;
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (GameManager.instance != null && m_OnSaveEvent != null)
                GameManager.instance.onGameSaveLoad -= m_OnSaveEvent;
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_CityId = "";
            m_SaveId = "";
            m_LoadDelayFrames = -1;
            if (mode != GameMode.Game || purpose != Purpose.LoadGame)
                return;
            ReadCurrentSaveIds();
            m_LoadDelayFrames = 8; // Wait a few frames for CS2 ConnectedEdge & geometries to settle
        }

        private void ReadCurrentSaveIds()
        {
            try
            {
                Colossal.Hash128 guid = World.GetOrCreateSystemManaged<LoadGameSystem>().context.instigatorGuid;
                if (AssetDatabase.global.TryGetAsset(guid, out IAssetData asset) && asset is Game.Assets.SaveGameMetadata meta && meta.target != null)
                {
                    m_CityId = meta.target.sessionGuid.ToString();
                    if (meta.target.saveGameData != null)
                        m_SaveId = meta.target.saveGameData.id.guid.ToString();
                }
            }
            catch (Exception ex)
            {
                Mod.Log.Warn("ExternalSaveSystem: could not read save metadata: " + ex.Message);
            }
        }

        private void HandleGameSaveLoad(string saveName, string previewUri, bool start, bool success)
        {
            if (start || !success) return;
            SaveCurrentCity();
        }

        internal void OnBeforeSerialize()
        {
            m_StrippedLanes = VanillaClearSystem.Instance?.StripForSave();
        }

        internal void OnAfterSerialize()
        {
            VanillaClearSystem.Instance?.RestoreAfterSave(m_StrippedLanes);
            m_StrippedLanes = null;
            SaveCurrentCity();
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (GameManager.instance.gameMode != GameMode.Game || m_LoadDelayFrames < 0)
                return;
            if (--m_LoadDelayFrames > 0)
                return;
            m_LoadDelayFrames = -1;
            LoadForCurrentCity();
        }

        internal void SaveCurrentCity()
        {
            JunctionRenderSystem render = JunctionRenderSystem.Instance;
            if (render == null) return;
            try
            {
                string cityFolder = string.IsNullOrEmpty(m_CityId) ? "default_city" : Sanitize(m_CityId);
                string fileName = (string.IsNullOrEmpty(m_SaveId) ? "latest" : Sanitize(m_SaveId)) + ".json";
                string dir = Path.Combine(SavesRoot, cityFolder);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, fileName);

                var bundle = new SaveBundleDto
                {
                    FormatVersion = 1,
                    CityId = m_CityId,
                    SaveId = m_SaveId,
                    SavedUtcTicks = DateTime.UtcNow.Ticks
                };
                foreach (var entry in render.Entries.Values)
                {
                    if (entry.Workspace != null)
                        bundle.Junctions.Add(JunctionStoreCodec.Export(entry.Workspace));
                }

                string json = JsonConvert.SerializeObject(bundle, Formatting.Indented);
                File.WriteAllText(path, json);
                // Also update latest.json as city fallback
                if (fileName != "latest.json")
                    File.WriteAllText(Path.Combine(dir, "latest.json"), json);

                LastStatus = $"已外置保存 {bundle.Junctions.Count} 个路口标线";
                Mod.Log.Info($"ExternalSaveSystem: saved {bundle.Junctions.Count} junction(s) to {path}");
            }
            catch (Exception ex)
            {
                LastStatus = "保存失败: " + ex.Message;
                Mod.Log.Error("ExternalSaveSystem: save failed: " + ex);
            }
        }

        internal string ExportSelectedJson(JunctionRenderSystem.JunctionEntry entry)
        {
            if (entry?.Workspace == null) return "";
            return JsonConvert.SerializeObject(JunctionStoreCodec.Export(entry.Workspace), Formatting.Indented);
        }

        internal bool ImportJsonToEntry(JunctionRenderSystem.JunctionEntry entry, string json, out string error)
        {
            error = null;
            if (entry?.Workspace == null || string.IsNullOrWhiteSpace(json))
            {
                error = "未选中路口或 JSON 为空";
                return false;
            }
            try
            {
                var dto = JsonConvert.DeserializeObject<SavedJunctionDto>(json);
                if (dto == null) { error = "JSON 解析为空"; return false; }
                JunctionStoreCodec.ApplyToWorkspace(dto, entry.Workspace);
                JunctionRenderSystem.Instance?.MarkDirty(entry.Key);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void LoadForCurrentCity()
        {
            string cityFolder = string.IsNullOrEmpty(m_CityId) ? "default_city" : Sanitize(m_CityId);
            string dir = Path.Combine(SavesRoot, cityFolder);
            if (!Directory.Exists(dir)) return;

            string targetPath = !string.IsNullOrEmpty(m_SaveId) ? Path.Combine(dir, Sanitize(m_SaveId) + ".json") : null;
            if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath))
                targetPath = Path.Combine(dir, "latest.json");
            if (!File.Exists(targetPath)) return;

            try
            {
                var bundle = JsonConvert.DeserializeObject<SaveBundleDto>(File.ReadAllText(targetPath));
                if (bundle == null || bundle.Junctions == null || bundle.Junctions.Count == 0) return;

                // Collect live road nodes and road edges once for fast matching
                var liveNodes = new List<(Entity Node, Vec3 Pos)>();
                using (NativeArray<Entity> arr = m_AllRoadNodes.ToEntityArray(Allocator.Temp))
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Entity n = arr[i];
                        if (!JunctionExtractor.IsRoadNode(EntityManager, n)) continue;
                        float3 p = EntityManager.GetComponentData<Node>(n).m_Position;
                        liveNodes.Add((n, new Vec3(p.x, p.y, p.z)));
                    }
                }

                var liveEdges = new List<(Entity Edge, Vec3 Mid)>();
                using (NativeArray<Entity> arr = m_AllRoadEdges.ToEntityArray(Allocator.Temp))
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Entity e = arr[i];
                        if (!JunctionExtractor.IsLiveRoadEdge(EntityManager, e)) continue;
                        float3 mid = Colossal.Mathematics.MathUtils.Position(EntityManager.GetComponentData<Curve>(e).m_Bezier, 0.5f);
                        liveEdges.Add((e, new Vec3(mid.x, mid.y, mid.z)));
                    }
                }

                int restored = 0;
                foreach (SavedJunctionDto saved in bundle.Junctions)
                {
                    var savedCenter = new Vec3(saved.CenterX, saved.CenterY, saved.CenterZ);

                    if (saved.IsRoadSegment)
                    {
                        var matchedEdges = new List<Entity>();
                        if (saved.EdgeCentersXYZ != null && saved.EdgeCentersXYZ.Count >= 3)
                        {
                            for (int k = 0; k + 2 < saved.EdgeCentersXYZ.Count; k += 3)
                            {
                                var target = new Vec3(saved.EdgeCentersXYZ[k], saved.EdgeCentersXYZ[k + 1], saved.EdgeCentersXYZ[k + 2]);
                                Entity bestEdge = Entity.Null;
                                float bestDist = JunctionStoreCodec.MaxMatchDistance;
                                for (int i = 0; i < liveEdges.Count; i++)
                                {
                                    float d = Vec3.DistanceXZ(liveEdges[i].Mid, target);
                                    if (d < bestDist && Math.Abs(liveEdges[i].Mid.Y - target.Y) < 8f)
                                    {
                                        bestDist = d;
                                        bestEdge = liveEdges[i].Edge;
                                    }
                                }
                                if (bestEdge != Entity.Null && !matchedEdges.Contains(bestEdge))
                                    matchedEdges.Add(bestEdge);
                            }
                        }
                        else
                        {
                            Entity bestEdge = Entity.Null;
                            float bestDist = Math.Max(JunctionStoreCodec.MaxMatchDistance, saved.Radius);
                            for (int i = 0; i < liveEdges.Count; i++)
                            {
                                float d = Vec3.DistanceXZ(liveEdges[i].Mid, savedCenter);
                                if (d < bestDist && Math.Abs(liveEdges[i].Mid.Y - savedCenter.Y) < 8f)
                                {
                                    bestDist = d;
                                    bestEdge = liveEdges[i].Edge;
                                }
                            }
                            if (bestEdge != Entity.Null) matchedEdges.Add(bestEdge);
                        }

                        if (matchedEdges.Count == 0) continue;
                        var edgeEntry = JunctionRenderSystem.Instance?.GetOrCreateForEdges(matchedEdges);
                        if (edgeEntry != null)
                        {
                            JunctionStoreCodec.ApplyToWorkspace(saved, edgeEntry.Workspace);
                            JunctionRenderSystem.Instance.MarkDirty(edgeEntry.Key);
                            restored++;
                        }
                        continue;
                    }

                    Entity bestNode = Entity.Null;
                    float bestNodeDist = saved.IsMultiNodeCluster ? Math.Max(18f, saved.Radius) : JunctionStoreCodec.MaxMatchDistance;

                    for (int i = 0; i < liveNodes.Count; i++)
                    {
                        float d = Vec3.DistanceXZ(liveNodes[i].Pos, savedCenter);
                        if (d < bestNodeDist && Math.Abs(liveNodes[i].Pos.Y - savedCenter.Y) < 8f)
                        {
                            bestNodeDist = d;
                            bestNode = liveNodes[i].Node;
                        }
                    }

                    if (bestNode == Entity.Null) continue;
                    List<Entity> nodes = saved.IsMultiNodeCluster
                        ? JunctionExtractor.DetectRoundaboutCluster(EntityManager, bestNode)
                        : new List<Entity> { bestNode };

                    var entry = JunctionRenderSystem.Instance?.GetOrCreateForNodes(nodes);
                    if (entry != null)
                    {
                        JunctionStoreCodec.ApplyToWorkspace(saved, entry.Workspace);
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        restored++;
                    }
                }

                LastStatus = $"已恢复 {restored}/{bundle.Junctions.Count} 个路口标线";
                Mod.Log.Info($"ExternalSaveSystem: restored {restored}/{bundle.Junctions.Count} junction(s) from {targetPath}");
            }
            catch (Exception ex)
            {
                LastStatus = "读取外置存档失败: " + ex.Message;
                Mod.Log.Error("ExternalSaveSystem: load failed: " + ex);
            }
        }

        private static string Sanitize(string raw)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                raw = raw.Replace(c, '_');
            return raw;
        }
    }

    internal sealed partial class SaveStripSystem : GameSystemBase
    {
        [Preserve]
        protected override void OnUpdate() => ExternalSaveSystem.Instance?.OnBeforeSerialize();
    }

    internal sealed partial class SaveRestoreSystem : GameSystemBase
    {
        [Preserve]
        protected override void OnUpdate() => ExternalSaveSystem.Instance?.OnAfterSerialize();
    }
}
