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
        private bool m_LoadPending;
        private bool m_LoadFailed;
        private int m_LoadedRenderRevision;
        private readonly List<SavedJunctionDto> m_UnmatchedSaved = new List<SavedJunctionDto>();
        private List<Entity> m_StrippedLanes;
        private EntityQuery m_AllRoadNodes;
        private EntityQuery m_AllRoadEdges;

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
            m_LoadDelayFrames = -1;
            m_LoadPending = false;
            m_LoadFailed = false;
            m_UnmatchedSaved.Clear();
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_CityId = "";
            m_SaveId = "";
            m_LoadDelayFrames = -1;
            m_LoadPending = false;
            m_LoadFailed = false;
            m_LoadedRenderRevision = JunctionRenderSystem.Instance?.Revision ?? 0;
            m_UnmatchedSaved.Clear();
            if (mode != GameMode.Game || purpose != Purpose.LoadGame)
                return;
            ReadCurrentSaveIds();
            m_LoadPending = true;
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

        /// <summary>
        /// A new game has no save to read the city ID from, so take the session ID the game is about to write into the save
        /// (SaveInfo.sessionGuid). That is the same ID ReadCurrentSaveIds finds when this city is loaded again.
        /// </summary>
        private void EnsureCityId()
        {
            if (!string.IsNullOrEmpty(m_CityId)) return;
            Guid session = Game.PSI.Telemetry.GetCurrentSession();
            if (session != Guid.Empty) m_CityId = session.ToString();
        }

        internal void OnBeforeSerialize()
        {
            m_StrippedLanes = VanillaClearSystem.Instance?.StripForSave();
        }

        internal void OnAfterSerialize()
        {
            VanillaClearSystem.Instance?.RestoreAfterSave(m_StrippedLanes);
            m_StrippedLanes = null;
            // The only automatic write per game save; GameManager.onGameSaveLoad would repeat it about a second later
            if (GameManager.instance.gameMode == GameMode.Game)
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
                EnsureCityId();
                string cityFolder = string.IsNullOrEmpty(m_CityId) ? "default_city" : Sanitize(m_CityId);
                string fileName = (string.IsNullOrEmpty(m_SaveId) ? "latest" : Sanitize(m_SaveId)) + ".json";
                string dir = Path.Combine(SavesRoot, cityFolder);
                string path = Path.Combine(dir, fileName);
                string latestPath = Path.Combine(dir, "latest.json");

                var orderedEntries = new List<JunctionRenderSystem.JunctionEntry>(render.Entries.Count);
                foreach (var entry in render.Entries.Values)
                {
                    if (entry?.Workspace != null)
                        orderedEntries.Add(entry);
                }
                orderedEntries.Sort((a, b) => JunctionListOrder.CompareForSave(a.Key, a.TouchOrder, b.Key, b.TouchOrder));

                var liveDtos = new List<SavedJunctionDto>(orderedEntries.Count);
                for (int i = 0; i < orderedEntries.Count; i++)
                    liveDtos.Add(JunctionStoreCodec.Export(orderedEntries[i].Workspace));

                List<SavedJunctionDto> merged = JunctionSaveGuard.MergeLiveAndUnmatched(liveDtos, m_UnmatchedSaved);
                bool primaryHasData = FileHasSavedJunctions(path);
                bool latestHasData = FileHasSavedJunctions(latestPath);
                bool userModified = render.Revision != m_LoadedRenderRevision;

                SaveOverwriteDecision decision = JunctionSaveGuard.DecideSaveTarget(
                    m_LoadPending, m_LoadFailed, merged.Count, primaryHasData, latestHasData, userModified);

                if (decision == SaveOverwriteDecision.SkipPreserveExisting)
                {
                    LastStatus = m_LoadFailed
                        ? "读档失败已开启写保护：保留原外置存档未被覆盖"
                        : "已跳过空写覆盖，原外置存档保持完好";
                    Mod.Log.Warn($"ExternalSaveSystem: skipped overwrite (pending={m_LoadPending}, failed={m_LoadFailed}, count={merged.Count}) to protect existing save files.");
                    return;
                }

                Directory.CreateDirectory(dir);
                var bundle = new SaveBundleDto
                {
                    FormatVersion = 1,
                    CityId = m_CityId,
                    SaveId = m_SaveId,
                    SavedUtcTicks = DateTime.UtcNow.Ticks,
                    Junctions = merged
                };
                string json = JsonConvert.SerializeObject(bundle, Formatting.Indented);

                if (decision == SaveOverwriteDecision.WriteRecoveryOnly)
                {
                    string recName = (string.IsNullOrEmpty(m_SaveId) ? "latest" : Sanitize(m_SaveId)) + ".recovery.json";
                    string recPath = Path.Combine(dir, recName);
                    WriteFileAtomicWithBackup(recPath, json);
                    LastStatus = $"原档受写保护，已将新画的 {merged.Count} 处写入恢复文件";
                    Mod.Log.Warn($"ExternalSaveSystem: load had failed earlier; wrote {merged.Count} junction(s) to recovery file {recPath} without overwriting original save or latest.json.");
                    return;
                }

                WriteFileAtomicWithBackup(path, json);
                if (decision == SaveOverwriteDecision.WritePrimaryAndLatest && fileName != "latest.json")
                    WriteFileAtomicWithBackup(latestPath, json);

                int preserved = merged.Count - liveDtos.Count;
                LastStatus = preserved > 0
                    ? $"已外置保存 {liveDtos.Count} 处标线（另保留 {preserved} 处未匹配原数据）"
                    : $"已外置保存 {bundle.Junctions.Count} 个路口标线";
                Mod.Log.Info($"ExternalSaveSystem: saved {bundle.Junctions.Count} junction(s) (live={liveDtos.Count}, preservedUnmatched={preserved}) to {path}");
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
            m_UnmatchedSaved.Clear();
            m_LoadFailed = false;
            try
            {
                string cityFolder = string.IsNullOrEmpty(m_CityId) ? "default_city" : Sanitize(m_CityId);
                string dir = Path.Combine(SavesRoot, cityFolder);
                if (!Directory.Exists(dir)) return;

                var candidates = new List<string>(4);
                void AddCandidate(string p)
                {
                    if (!string.IsNullOrEmpty(p) && File.Exists(p) && !candidates.Contains(p))
                        candidates.Add(p);
                }
                if (!string.IsNullOrEmpty(m_SaveId))
                {
                    string primary = Path.Combine(dir, Sanitize(m_SaveId) + ".json");
                    AddCandidate(primary);
                    AddCandidate(primary + ".bak");
                }
                string latest = Path.Combine(dir, "latest.json");
                AddCandidate(latest);
                AddCandidate(latest + ".bak");

                if (candidates.Count == 0) return;

                SaveBundleDto bundle = null;
                string loadedPath = null;
                Exception lastReadEx = null;
                for (int c = 0; c < candidates.Count; c++)
                {
                    try
                    {
                        var parsed = JsonConvert.DeserializeObject<SaveBundleDto>(File.ReadAllText(candidates[c]));
                        if (parsed != null && parsed.Junctions != null)
                        {
                            bundle = parsed;
                            loadedPath = candidates[c];
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        lastReadEx = ex;
                        Mod.Log.Warn($"ExternalSaveSystem: failed reading '{candidates[c]}': {ex.Message}");
                    }
                }

                if (bundle == null)
                {
                    m_LoadFailed = true;
                    LastStatus = "读取外置存档失败（已锁定写保护，不会覆盖原文件）";
                    Mod.Log.Error($"ExternalSaveSystem: all {candidates.Count} save candidate(s) failed to load; write-protection enabled. Last error: {lastReadEx}");
                    return;
                }

                if (bundle.Junctions.Count == 0)
                {
                    m_LoadedRenderRevision = JunctionRenderSystem.Instance?.Revision ?? 0;
                    return;
                }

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
                    if (saved == null) continue;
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

                        var edgeEntry = matchedEdges.Count > 0
                            ? JunctionRenderSystem.Instance?.GetOrCreateForEdges(matchedEdges, buildImmediately: false)
                            : null;
                        if (edgeEntry != null)
                        {
                            JunctionStoreCodec.ApplyToWorkspace(saved, edgeEntry.Workspace);
                            JunctionRenderSystem.Instance.MarkDirty(edgeEntry.Key);
                            restored++;
                        }
                        else if (JunctionSaveGuard.HasAnyMarkings(saved))
                        {
                            m_UnmatchedSaved.Add(saved);
                            Mod.Log.Warn($"ExternalSaveSystem: preserved unmatched road segment '{saved.Key}' ({saved.CustomName}) at ({saved.CenterX:0.0}, {saved.CenterZ:0.0})");
                        }
                        continue;
                    }

                    var matchedNodes = new List<Entity>();
                    if (saved.NodeCentersXYZ != null && saved.NodeCentersXYZ.Count >= 3)
                    {
                        for (int k = 0; k + 2 < saved.NodeCentersXYZ.Count; k += 3)
                        {
                            var target = new Vec3(saved.NodeCentersXYZ[k], saved.NodeCentersXYZ[k + 1], saved.NodeCentersXYZ[k + 2]);
                            Entity bestN = Entity.Null;
                            float bestD = JunctionStoreCodec.MaxMatchDistance;
                            for (int i = 0; i < liveNodes.Count; i++)
                            {
                                float d = Vec3.DistanceXZ(liveNodes[i].Pos, target);
                                if (d < bestD && Math.Abs(liveNodes[i].Pos.Y - target.Y) < 8f)
                                {
                                    bestD = d;
                                    bestN = liveNodes[i].Node;
                                }
                            }
                            if (bestN != Entity.Null && !matchedNodes.Contains(bestN))
                                matchedNodes.Add(bestN);
                        }
                    }

                    if (matchedNodes.Count == 0)
                    {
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

                        if (bestNode != Entity.Null)
                        {
                            if (saved.IsMultiNodeCluster)
                                matchedNodes.AddRange(JunctionExtractor.DetectRoundaboutCluster(EntityManager, bestNode));
                            else
                                matchedNodes.Add(bestNode);
                        }
                    }

                    List<Entity> hybridEdges = null;
                    if (saved.IsHybridCluster && saved.EdgeCentersXYZ != null && saved.EdgeCentersXYZ.Count >= 3)
                    {
                        hybridEdges = new List<Entity>();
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
                            if (bestEdge != Entity.Null && !hybridEdges.Contains(bestEdge))
                                hybridEdges.Add(bestEdge);
                        }
                    }

                    JunctionRenderSystem.JunctionEntry entry = null;
                    if (matchedNodes.Count > 0)
                    {
                        entry = (hybridEdges != null && hybridEdges.Count > 0)
                            ? JunctionRenderSystem.Instance?.GetOrCreateForHybrid(matchedNodes, hybridEdges, buildImmediately: false)
                            : JunctionRenderSystem.Instance?.GetOrCreateForNodes(matchedNodes, buildImmediately: false);
                    }

                    if (entry != null)
                    {
                        JunctionStoreCodec.ApplyToWorkspace(saved, entry.Workspace);
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        restored++;
                    }
                    else if (JunctionSaveGuard.HasAnyMarkings(saved))
                    {
                        m_UnmatchedSaved.Add(saved);
                        Mod.Log.Warn($"ExternalSaveSystem: preserved unmatched junction '{saved.Key}' ({saved.CustomName}) at ({saved.CenterX:0.0}, {saved.CenterZ:0.0})");
                    }
                }

                m_LoadedRenderRevision = JunctionRenderSystem.Instance?.Revision ?? 0;
                LastStatus = m_UnmatchedSaved.Count > 0
                    ? $"已恢复 {restored}/{bundle.Junctions.Count} 处标线（{m_UnmatchedSaved.Count} 处未匹配已原样保留）"
                    : $"已恢复 {restored}/{bundle.Junctions.Count} 个路口标线";
                Mod.Log.Info($"ExternalSaveSystem: restored {restored}/{bundle.Junctions.Count} junction(s) (preservedUnmatched={m_UnmatchedSaved.Count}) from {loadedPath}");
            }
            catch (Exception ex)
            {
                m_LoadFailed = true;
                LastStatus = "读取外置存档失败（已锁定写保护，不会覆盖原文件）";
                Mod.Log.Error("ExternalSaveSystem: load failed (write-protection enabled): " + ex);
            }
            finally
            {
                m_LoadPending = false;
            }
        }

        private static bool FileHasSavedJunctions(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                var info = new FileInfo(path);
                if (info.Length < 40) return false;
                if (StartsWithSavedJunction(path)) return true;
                var parsed = JsonConvert.DeserializeObject<SaveBundleDto>(File.ReadAllText(path));
                return parsed?.Junctions != null && parsed.Junctions.Count > 0;
            }
            catch
            {
                // If an existing file cannot even be parsed, treat it as precious data so we never overwrite it blindly!
                return true;
            }
        }

        /// <summary>Stops at the first element of the top-level "Junctions" array instead of parsing a multi-megabyte file.</summary>
        private static bool StartsWithSavedJunction(string path)
        {
            using (var reader = new JsonTextReader(new StreamReader(path)))
            {
                while (reader.Read())
                {
                    if (reader.Depth == 1 && reader.TokenType == JsonToken.PropertyName && (string)reader.Value == "Junctions")
                        return reader.Read() && reader.TokenType == JsonToken.StartArray &&
                               reader.Read() && reader.TokenType != JsonToken.EndArray;
                }
            }
            return false;
        }

        private static void WriteFileAtomicWithBackup(string targetPath, string content)
        {
            string tmpPath = targetPath + ".tmp";
            File.WriteAllText(tmpPath, content);
            if (File.Exists(targetPath))
            {
                try
                {
                    var existing = new FileInfo(targetPath);
                    if (existing.Length > 0)
                        File.Copy(targetPath, targetPath + ".bak", overwrite: true);
                }
                catch { }
            }
            File.Copy(tmpPath, targetPath, overwrite: true);
            try { File.Delete(tmpPath); } catch { }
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
