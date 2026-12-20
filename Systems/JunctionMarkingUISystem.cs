using System;
using System.Collections.Generic;
using System.IO;
using Colossal.Entities;
using Colossal.UI.Binding;
using Game;
using Game.Net;
using Game.SceneFlow;
using Game.UI;
using JunctionMarkings.Geo;
using Newtonsoft.Json;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Scripting;

namespace JunctionMarkings
{
    /// <summary>
    /// Exposes JunctionMarkings state and commands to the standalone Cohtml React panel (UI/JunctionMarkings.mjs).
    /// </summary>
    internal sealed partial class JunctionMarkingUISystem : UISystemBase
    {
        private ValueBinding<string> m_State;
        private ValueBinding<string> m_Strings;
        private ValueBinding<string> m_Areas;     // list of all areas in the city; separate from state so that editing one area does not resend it
        private ValueBinding<string> m_Exported;  // can be long, changes only on export
        private ValueBinding<string> m_PickHover; // separate from state: it changes with the mouse
        private NameSystem m_NameSystem;
        private string m_LastJson = "";
        private string m_LastAreasJson = "";
        private bool m_PublishPending;
        private string m_Toast = "";
        private bool m_WasEditing, m_WasActive;
        private int m_SeenToolRev = -1;
        private int m_SeenRenderRev = -1;
        private const string kWelcomeVersion = "0.3.0";
        private string m_SeenWelcomeVersion = "";
        private bool m_WasInGame;
        private readonly List<SavedStyleTemplate> m_StyleTemplates = new List<SavedStyleTemplate>();

        private static string PrefsFilePath =>
            Path.Combine(Application.persistentDataPath, "ModsSettings", Mod.kModName, "ui_prefs.json");

        private void LoadUiPrefs()
        {
            try
            {
                string path = PrefsFilePath;
                if (File.Exists(path))
                {
                    var dto = JsonConvert.DeserializeObject<UiPrefsDto>(File.ReadAllText(path));
                    if (dto != null)
                    {
                        m_SeenWelcomeVersion = dto.SeenWelcomeVersion ?? "";
                        MarkingMaterials.SetAcceptDecals(dto.AcceptDecals);
                        m_StyleTemplates.Clear();
                        if (dto.StyleTemplates != null)
                        {
                            for (int i = 0; i < dto.StyleTemplates.Count && m_StyleTemplates.Count < StyleTemplateStore.DefaultMaxItems; i++)
                            {
                                var tpl = dto.StyleTemplates[i];
                                if (tpl != null && !string.IsNullOrWhiteSpace(tpl.Name) && tpl.Style != null && tpl.Style.Kind != LineStyleKind.None)
                                {
                                    var copy = tpl.Clone();
                                    if (string.IsNullOrEmpty(copy.Id))
                                        copy.Id = $"tpl_{i + 1}";
                                    m_StyleTemplates.Add(copy);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void SaveUiPrefs()
        {
            try
            {
                string path = PrefsFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var dto = new UiPrefsDto
                {
                    SeenWelcomeVersion = m_SeenWelcomeVersion,
                    AcceptDecals = MarkingMaterials.AcceptDecals,
                    StyleTemplates = new List<SavedStyleTemplate>(m_StyleTemplates)
                };
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(dto));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_NameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            m_State = new ValueBinding<string>("JunctionMarkings", "state", "{}");
            AddBinding(m_State);
            m_Areas = new ValueBinding<string>("JunctionMarkings", "areas", "[]");
            AddBinding(m_Areas);
            m_Exported = new ValueBinding<string>("JunctionMarkings", "exported", "");
            AddBinding(m_Exported);
            L.Refresh(true);
            LoadUiPrefs();
            m_Strings = new ValueBinding<string>("JunctionMarkings", "strings", L.UiJson());
            AddBinding(m_Strings);
            m_PickHover = new ValueBinding<string>("JunctionMarkings", "pickHover", "");
            AddBinding(m_PickHover);

            AddBinding(new TriggerBinding("JunctionMarkings", "dismissWelcome", () =>
            {
                m_SeenWelcomeVersion = kWelcomeVersion;
                SaveUiPrefs();
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "saveStyleTemplate", name =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null || tool.ActiveLineStyle == null || tool.ActiveLineStyle.Kind == LineStyleKind.None) return;
                var saved = StyleTemplateStore.SaveOrUpdate(m_StyleTemplates, name, tool.ActiveLineStyle, out bool updated);
                if (saved != null)
                {
                    SaveUiPrefs();
                    m_Toast = updated ? $"已更新模板「{saved.Name}」" : $"已保存模板「{saved.Name}」";
                }
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "applyStyleTemplate", id =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null || string.IsNullOrEmpty(id)) return;
                var tpl = m_StyleTemplates.Find(t => t != null && string.Equals(t.Id, id, StringComparison.Ordinal));
                if (tpl?.Style == null) return;

                LineStyle s = tpl.Style.Clone();
                tool.ActiveLineStyle = s;
                var entry = tool.ActiveEntry;
                if (entry != null && !string.IsNullOrEmpty(tool.SelectedCurveId))
                {
                    MarkingCurve c = entry.Workspace.FindCurve(tool.SelectedCurveId);
                    CurveRule r = JunctionWorkspace.ResolvePrimaryRule(c, tool.SelectedRuleId);
                    if (r != null)
                    {
                        if (tool.AutoSelectedJustDrawn && r.Style != null && r.Style.Kind != s.Kind)
                        {
                            tool.SelectedCurveId = "";
                            tool.SelectedRuleId = "";
                            tool.SelectedStrokeCurveIds.Clear();
                            tool.AutoSelectedJustDrawn = false;
                        }
                        else
                        {
                            string resolvedRuleId = tool.SelectedRuleId;
                            if (entry.Workspace.ApplyStyleToSelection(tool.SelectedCurveId, ref resolvedRuleId, tool.SelectedStrokeCurveIds, tool.Mode == EditMode.RuleSegment, s))
                            {
                                tool.SelectedRuleId = resolvedRuleId;
                                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                            }
                        }
                    }
                }
                m_Toast = $"已套用模板「{tpl.Name}」";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "renameStyleTemplate", json =>
            {
                try
                {
                    var req = JsonConvert.DeserializeObject<RenameTemplateDto>(json);
                    if (req != null && StyleTemplateStore.Rename(m_StyleTemplates, req.Id, req.Name))
                    {
                        SaveUiPrefs();
                        m_Toast = $"模板已重命名为「{req.Name.Trim()}」";
                        RequestPublish();
                    }
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteStyleTemplate", id =>
            {
                if (StyleTemplateStore.Delete(m_StyleTemplates, id, out string removedName))
                {
                    SaveUiPrefs();
                    m_Toast = string.IsNullOrEmpty(removedName) ? "已删除标线模板" : $"已删除模板「{removedName}」";
                    RequestPublish();
                }
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "exportLangTemplate", () =>
            {
                string path = L.ExportTemplate();
                if (path != null)
                {
                    Mod.Log.Info("翻译模板已导出：" + path);
                    L.OpenFolder();
                    m_Toast = "已导出翻译模板并打开语言文件夹";
                }
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "openLangFolder", () =>
            {
                L.OpenFolder();
                if (L.Refresh(true))
                    m_Strings.Update(L.UiJson());
                m_Toast = "已打开语言文件夹并重新加载";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "toggleTool", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                if (tool.IsActive) tool.CloseTool();
                else tool.OpenTool();
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<int>("JunctionMarkings", "setMode", mode =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool != null)
                {
                    var next = (EditMode)mode;
                    tool.SetMode(next);
                    if (next == EditMode.ConnectLine && tool.ActiveLineStyle.Kind == LineStyleKind.None)
                        tool.ActiveLineStyle.Kind = LineStyleKind.Solid;
                }
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "deselectJunction", () =>
            {
                JunctionMarkingTool.Instance?.DeselectJunction();
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "selectJunction", key =>
            {
                JunctionMarkingTool.Instance?.SelectJunctionByKey(key);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "renameJunction", json =>
            {
                var render = JunctionRenderSystem.Instance;
                if (render == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<RenameJunctionDto>(json);
                    if (req == null || string.IsNullOrEmpty(req.Key)) return;
                    if (!render.Entries.TryGetValue(req.Key, out var je) || je?.Workspace == null) return;
                    string clean = (req.Name ?? "").Trim();
                    je.Workspace.CustomName = clean;
                    render.TouchEntry(je);
                    m_Toast = string.IsNullOrEmpty(clean) ? "已恢复自动路名" : $"已重命名为「{clean}」";
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "selectCurve", id =>
            {
                JunctionMarkingTool.Instance?.SelectCurve(id);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "selectFiller", id =>
            {
                JunctionMarkingTool.Instance?.SelectFiller(id);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setBendLockTangent", locked =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.BendLockTangent = locked;
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setBendDetachEndpoint", detach =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.BendDetachEndpoint = detach;
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setShowSetbackAnchors", show =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.ShowSetbackAnchors = show;
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setAcceptDecals", accept =>
            {
                if (JunctionRenderSystem.Instance != null) JunctionRenderSystem.Instance.SetAcceptDecals(accept);
                else MarkingMaterials.SetAcceptDecals(accept);
                SaveUiPrefs();
                m_Toast = accept ? "污渍贴花现在会盖在标线上；未隐藏的原版线也会盖上来" : "标线已恢复为不受贴花影响";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setShowDoubleLineAnchors", show =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.ShowDoubleLineAnchors = show;
                m_Toast = show ? "已开启双黄线左右锚点常显" : "双黄线左右锚点已设为拉近/靠近自动显现";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "setHoverItem", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<HoverItemDto>(json);
                    tool.HoveredUiItemKind = req?.Kind ?? "";
                    tool.HoveredUiItemId = req?.Id ?? "";
                }
                catch
                {
                    tool.HoveredUiItemKind = "";
                    tool.HoveredUiItemId = "";
                }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "alignCurveEndpoint", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<AlignEndpointDto>(json);
                    if (req != null && tool.AlignSelectedCurveEndpoint(req.IsStart, req.Side))
                    {
                        m_Toast = req.Side < 0
                            ? "已将当前标线端点贴齐左侧黄线"
                            : req.Side > 0
                                ? "已将当前标线端点贴齐右侧黄线"
                                : "已将当前标线端点对齐双线中心";
                    }
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<int>("JunctionMarkings", "setPickTargetFilter", filter =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.PickTargetFilter = filter < 0 ? 0 : (filter > 2 ? 2 : filter);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "toggleHideGuides", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.HideGuides = !tool.HideGuides;
                m_Toast = tool.HideGuides ? "纯画线预览已开启（所有辅助点线已隐藏，快捷键 H）" : "已恢复显示锚点与辅助线";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setPickExistingMode", on =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.PickExistingMode = on;
                m_Toast = on ? "已开启路面点选：直接单击路面上的任意标线即可选中修改或删除" : "已切回画线模式";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setTrimEraseMode", erase =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.TrimEraseMode = erase;
                m_Toast = erase
                    ? "已切换至 CAD 剪切删除 (TRIM)：左键切断红亮线段，Shift+左键自由打断"
                    : "已切换至交点分段换线：左键可将两交点间子段改为指定线型";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setFreePolyFillMode", on =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                tool.FreePolyFillMode = on;
                if (!on) tool.ClearFreePolyPoints();
                m_Toast = on
                    ? "自由多边形填充已开启：依次点选缺口三角形各角，点回起点或右键立即填充"
                    : "已切回自动识别闭合区模式";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "commitFreePolyFill", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool != null && tool.CommitFreePolyFiller())
                    m_Toast = "已完成自由多边形导流填充";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "popFreePolyPoint", () =>
            {
                JunctionMarkingTool.Instance?.PopFreePolyPoint();
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "clearFreePolyFill", () =>
            {
                JunctionMarkingTool.Instance?.ClearFreePolyPoints();
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "selectJunctionCurve", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<JunctionCurveRefDto>(json);
                    if (req != null)
                        tool.SelectJunctionAndCurve(req.Key, req.CurveId);
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteJunctionCurve", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<JunctionCurveRefDto>(json);
                    if (req != null && tool.DeleteCurveOrStroke(req.Key, req.CurveId))
                        m_Toast = "已删除该标线/连续涂装组";
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "selectJunctionFiller", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                var render = JunctionRenderSystem.Instance;
                if (tool == null || render == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<JunctionCurveRefDto>(json);
                    if (req == null || string.IsNullOrEmpty(req.Key) || !render.Entries.ContainsKey(req.Key)) return;
                    if (tool.ActiveKey != req.Key) tool.SelectJunctionByKey(req.Key);
                    tool.SetMode(EditMode.FillFace);
                    tool.SelectFiller(req.CurveId);
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteJunctionFiller", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                var render = JunctionRenderSystem.Instance;
                if (tool == null || render == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<JunctionCurveRefDto>(json);
                    if (req == null || string.IsNullOrEmpty(req.Key) || !render.Entries.TryGetValue(req.Key, out var je) || je?.Workspace == null) return;
                    tool.PushUndo(je);
                    int removed = je.Workspace.Fillers.RemoveAll(f => f.Id == req.CurveId);
                    if (removed > 0)
                    {
                        if (tool.ActiveKey == req.Key && tool.SelectedFillerId == req.CurveId)
                            tool.SelectedFillerId = "";
                        render.MarkDirty(req.Key);
                        m_Toast = "已删除该导流填充区";
                    }
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteJunctionSymbol", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                var render = JunctionRenderSystem.Instance;
                if (tool == null || render == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<JunctionCurveRefDto>(json);
                    if (req == null || string.IsNullOrEmpty(req.Key) || !render.Entries.TryGetValue(req.Key, out var je) || je?.Workspace == null) return;
                    tool.PushUndo(je);
                    int removed = je.Workspace.Symbols.RemoveAll(s => s.Id == req.CurveId);
                    if (removed > 0)
                    {
                        if (tool.ActiveKey == req.Key && tool.SelectedSymbolId == req.CurveId)
                            tool.SelectedSymbolId = "";
                        render.MarkDirty(req.Key);
                        m_Toast = "已删除该箭头/文字";
                    }
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "setRuleRange", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<RuleRangeDto>(json);
                    if (req != null)
                        tool.SetRuleRange(req.FromT, req.ToT);
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "paintAllLanes", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                int count = tool.PaintAllLanesWithActiveStyle();
                m_Toast = count > 0 ? $"已一键涂装全部 {count} 条车道" : "当前选区无可涂装车道";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "applyShutoPreset", presetId =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                var s = tool.ActiveLineStyle.Clone();
                s.EndLaneWidth = 0f;
                s.LateralOffset = 0f;
                s.ArrowWidth = 0f;
                switch (presetId)
                {
                    case "wangan_blue":
                        s.Kind = LineStyleKind.ShutoBlockLane; s.Color = MarkingColor.ShutoSkyBlue;
                        s.Width = 0.42f; s.DashLength = 0.90f; s.GapLength = 1.05f; s.CrosswalkLength = 3.2f; s.FlipSide = false;
                        m_Toast = "已切换首都高「湾岸线蓝块」画笔";
                        break;
                    case "shuto_coral":
                        s.Kind = LineStyleKind.ShutoBlockLane; s.Color = MarkingColor.ShutoCoral;
                        s.Width = 0.42f; s.DashLength = 0.90f; s.GapLength = 1.05f; s.CrosswalkLength = 3.2f; s.FlipSide = false;
                        m_Toast = "已切换首都高「珊瑚红块」画笔";
                        break;
                    case "terracotta_chevron":
                        s.Kind = LineStyleKind.ShutoChevronLane; s.Color = MarkingColor.ShutoTerracotta;
                        s.Width = 0.22f; s.GapLength = 4.2f; s.CrosswalkLength = 3.2f; s.FlipSide = false;
                        m_Toast = "已切换「砖橙白边 > 导流车道」画笔";
                        break;
                    case "blue_band":
                        s.Kind = LineStyleKind.ColoredLaneBand; s.Color = MarkingColor.ShutoSkyBlue;
                        s.Width = 0.16f; s.CrosswalkLength = 3.2f; s.FlipSide = true;
                        m_Toast = "已切换「湾岸蓝整车道铺装」画笔";
                        break;
                    case "red_band":
                        s.Kind = LineStyleKind.ColoredLaneBand; s.Color = MarkingColor.Red;
                        s.Width = 0.16f; s.CrosswalkLength = 3.2f; s.FlipSide = false;
                        m_Toast = "已切换「砖红专用/合流车道铺装」画笔";
                        break;
                    case "fishbone":
                        s.Kind = LineStyleKind.SpeedReductionTeeth; s.Color = MarkingColor.White;
                        s.Width = 0.38f; s.GapLength = 1.45f; s.SharkBase = 0.50f; s.CrosswalkLength = 3.2f;
                        m_Toast = "已切换「纵向减速锯齿（鱼骨线）」画笔";
                        break;
                    case "rumble_yellow":
                        s.Kind = LineStyleKind.RumbleStripBars; s.Color = MarkingColor.Yellow;
                        s.Width = 0.34f; s.GapLength = 1.65f; s.CrosswalkLength = 3.2f;
                        m_Toast = "已切换「黄色横向减速震荡条」画笔";
                        break;
                    case "shoulder_hatch":
                        s.Kind = LineStyleKind.ShutoShoulderHatch; s.Color = MarkingColor.White;
                        s.Width = 0.16f; s.DashLength = 0.28f; s.GapLength = 1.25f; s.CrosswalkLength = 1.25f; s.FlipSide = false;
                        m_Toast = "已切换「首都高曲边斜纹路肩」画笔（连起止边线锚点即自动贴合弯道）";
                        break;
                }
                tool.ActiveLineStyle = s;
                // Clicking a Shuto preset always starts a fresh brush unless user explicitly clicked a curve in the list
                if (tool.AutoSelectedJustDrawn)
                {
                    tool.SelectedCurveId = "";
                    tool.SelectedRuleId = "";
                    tool.SelectedStrokeCurveIds.Clear();
                    tool.AutoSelectedJustDrawn = false;
                }
                if (tool.ActiveEntry != null && tool.Mode == EditMode.PickJunction)
                    tool.SetMode(EditMode.ConnectLine);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "resetAnchorOffsets", () =>
            {
                if (JunctionMarkingTool.Instance?.ActiveEntry != null)
                    m_Toast = JunctionMarkingTool.Instance.ResetAllAnchorOffsets() ? "已将所有手动校准的锚点恢复到默认位置" : "锚点已与当前路面对齐";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "resetCurveHandles", () =>
            {
                if (JunctionMarkingTool.Instance?.ResetSelectedCurveHandles() == true)
                    m_Toast = "已重置当前曲线控制柄为默认贴合";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "toggleCurveStraight", () =>
            {
                if (JunctionMarkingTool.Instance?.ToggleSelectedCurveStraight() == true)
                    m_Toast = "已切换当前线条直线/曲线形态";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "splitCurveMidpoint", () =>
            {
                if (JunctionMarkingTool.Instance?.SplitSelectedCurve(0.5f) == true)
                    m_Toast = "已在中点拆分曲线并生成可拖拽控制点";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "autoAlignFiller", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                AreaFiller f = !string.IsNullOrEmpty(tool.SelectedFillerId)
                    ? entry.Workspace.Fillers.Find(x => x.Id == tool.SelectedFillerId)
                    : (entry.Workspace.Fillers.Count > 0 ? entry.Workspace.Fillers[entry.Workspace.Fillers.Count - 1] : null);
                if (f == null)
                {
                    m_Toast = "请先填充或选中一个导流区";
                    RequestPublish();
                    return;
                }
                var poly = PlanarTopology.ResolveFillerPolygon(f, entry.Workspace, entry.Faces);
                if (poly == null || poly.Count < 3) return;
                float deg = FillerMeshGenerator.ComputeGoreTipAngleDeg(poly);
                tool.ActiveFillerAngleDeg = deg;
                f.AngleDeg = deg;
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                m_Toast = $"已自动对准导流尖角（{deg:0}°）";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "clearJunctionByKey", key =>
            {
                var render = JunctionRenderSystem.Instance;
                var tool = JunctionMarkingTool.Instance;
                if (render == null || string.IsNullOrEmpty(key) || !render.Entries.ContainsKey(key)) return;
                render.RemoveEntry(key);
                if (tool != null && tool.ActiveKey == key)
                    tool.DeselectJunction();
                m_Toast = "已移除该路口配置并恢复原版标线";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "setLineStyle", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var s = JsonConvert.DeserializeObject<LineStyle>(json);
                    if (s == null) return;
                    if (tool.Mode == EditMode.ConnectLine && s.Kind == LineStyleKind.None)
                        s.Kind = LineStyleKind.Solid;
                    tool.ActiveLineStyle = s;
                    // Live-update currently selected rule (or entire multi-segment continuous stroke group!):
                    // - If auto-selected right after drawing AND user switched to a DIFFERENT LineStyleKind,
                    //   auto-detach so switching brush to draw the NEXT line never overwrites the previous line!
                    // - Otherwise (tweaking width/gap/color/flip/trim, or explicitly selected in list), update live!
                    var entry = tool.ActiveEntry;
                    if (entry != null && !string.IsNullOrEmpty(tool.SelectedCurveId))
                    {
                        MarkingCurve c = entry.Workspace.FindCurve(tool.SelectedCurveId);
                        CurveRule r = JunctionWorkspace.ResolvePrimaryRule(c, tool.SelectedRuleId);
                        if (r != null)
                        {
                            if (tool.AutoSelectedJustDrawn && r.Style != null && r.Style.Kind != s.Kind)
                            {
                                tool.SelectedCurveId = "";
                                tool.SelectedRuleId = "";
                                tool.SelectedStrokeCurveIds.Clear();
                                tool.AutoSelectedJustDrawn = false;
                            }
                            else
                            {
                                string resolvedRuleId = tool.SelectedRuleId;
                                bool singleRuleOnly = tool.Mode == EditMode.RuleSegment;
                                if (entry.Workspace.ApplyStyleToSelection(
                                        tool.SelectedCurveId,
                                        ref resolvedRuleId,
                                        tool.SelectedStrokeCurveIds,
                                        singleRuleOnly,
                                        s))
                                {
                                    tool.SelectedRuleId = resolvedRuleId;
                                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                                }
                            }
                        }
                    }
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "setFillerBrush", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<FillerBrushDto>(json);
                    if (req == null) return;
                    tool.ActiveFillerKind = (FillerKind)req.Kind;
                    tool.ActiveFillerColor = (MarkingColor)req.Color;
                    tool.ActiveFillerBorderColor = (MarkingColor)req.BorderColor;
                    tool.ActiveFillerBorder = req.DrawBorder;
                    tool.ActiveFillerBorderWidth = req.BorderWidth;
                    tool.ActiveFillerStripeWidth = req.StripeWidth;
                    tool.ActiveFillerStripeSpacing = req.StripeSpacing;
                    tool.ActiveFillerAngleDeg = req.AngleDeg;
                    tool.ActiveFillerHeightOffset = CubicBezier.Clamp(req.HeightOffset, 0f, 0.20f);

                    var entry = tool.ActiveEntry;
                    if (entry != null && !string.IsNullOrEmpty(tool.SelectedFillerId))
                    {
                        AreaFiller f = entry.Workspace.Fillers.Find(x => x.Id == tool.SelectedFillerId);
                        if (f != null)
                        {
                            f.Kind = tool.ActiveFillerKind;
                            f.Color = tool.ActiveFillerColor;
                            f.BorderColor = tool.ActiveFillerBorderColor;
                            f.DrawBorder = tool.ActiveFillerBorder;
                            f.BorderWidth = tool.ActiveFillerBorderWidth;
                            f.StripeWidth = tool.ActiveFillerStripeWidth;
                            f.StripeSpacing = tool.ActiveFillerStripeSpacing;
                            f.AngleDeg = tool.ActiveFillerAngleDeg;
                            f.HeightOffset = tool.ActiveFillerHeightOffset;
                            f.Layer = f.Kind == FillerKind.Solid && f.Color != MarkingColor.White ? 0 : 1;
                            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        }
                    }
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "setSymbolBrush", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool == null) return;
                try
                {
                    var req = JsonConvert.DeserializeObject<SymbolBrushDto>(json);
                    if (req == null) return;
                    tool.ActiveSymbolKind = (SymbolKind)req.Kind;
                    tool.ActiveSymbolColor = (MarkingColor)req.Color;
                    tool.ActiveSymbolText = string.IsNullOrEmpty(req.Text) ? "BUS" : req.Text;
                    tool.ActiveSymbolWidth = req.Width;
                    tool.ActiveSymbolLength = req.Length;
                    if (req.YawOffsetDeg.HasValue)
                        tool.ActiveSymbolYawOffsetRad = req.YawOffsetDeg.Value * (float)(Math.PI / 180.0);
                    if (req.RepeatCount.HasValue)
                        tool.ActiveSymbolRepeatCount = req.RepeatCount.Value < 1 ? 1 : (req.RepeatCount.Value > 10 ? 10 : req.RepeatCount.Value);
                    RequestPublish();
                }
                catch { }
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "autoSkeleton", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                tool.PushUndo(entry);
                AutoSkeleton.Generate(entry.Workspace, clearExisting: true);
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                m_Toast = $"已一键生成标线（{entry.Workspace.Curves.Count} 曲线，{entry.Workspace.Fillers.Count} 导流区，{entry.Workspace.Symbols.Count} 符号）";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setHideVanillaLines", hide =>
            {
                var entry = JunctionMarkingTool.Instance?.ActiveEntry;
                if (entry == null) return;
                entry.Workspace.HideVanillaLines = hide;
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<bool>("JunctionMarkings", "setHideVanillaArrows", hide =>
            {
                var entry = JunctionMarkingTool.Instance?.ActiveEntry;
                if (entry == null) return;
                entry.Workspace.HideVanillaArrows = hide;
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "restoreAllVanilla", () =>
            {
                VanillaClearSystem.Instance?.RestoreAll();
                m_Toast = "已恢复全部原版路口标线与箭头";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "undo", () =>
            {
                if (JunctionMarkingTool.Instance?.Undo() == true) m_Toast = "已撤销";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "redo", () =>
            {
                if (JunctionMarkingTool.Instance?.Redo() == true) m_Toast = "已重做";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteCurve", id =>
            {
                var tool = JunctionMarkingTool.Instance;
                if (tool != null && tool.DeleteCurveOrStroke(tool.ActiveKey, id))
                    m_Toast = "已删除选中的标线";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteFiller", id =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                tool.PushUndo(entry);
                entry.Workspace.Fillers.RemoveAll(f => f.Id == id);
                if (tool.SelectedFillerId == id) tool.SelectedFillerId = "";
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "deleteSymbol", id =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                tool.PushUndo(entry);
                entry.Workspace.Symbols.RemoveAll(s => s.Id == id);
                if (tool.SelectedSymbolId == id) tool.SelectedSymbolId = "";
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "clearActiveJunction", () =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                tool.PushUndo(entry);
                entry.Workspace.Curves.RemoveAll(c => !c.IsBoundary);
                foreach (var c in entry.Workspace.Curves) c.Rules.Clear();
                entry.Workspace.Fillers.Clear();
                entry.Workspace.Symbols.Clear();
                entry.Workspace.Anchors.RemoveAll(a => a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint);
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                m_Toast = "已清空当前路口全部标线";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "saveNow", () =>
            {
                ExternalSaveSystem.Instance?.SaveCurrentCity();
                m_Toast = ExternalSaveSystem.Instance?.LastStatus ?? "已保存";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding("JunctionMarkings", "exportJson", () =>
            {
                var entry = JunctionMarkingTool.Instance?.ActiveEntry;
                string exported = ExternalSaveSystem.Instance?.ExportSelectedJson(entry) ?? "";
                m_Exported.Update(exported);
                m_Toast = exported.Length > 0 ? "已导出当前路口 JSON" : "未选中路口";
                RequestPublish();
            }));

            AddBinding(new TriggerBinding<string>("JunctionMarkings", "importJson", json =>
            {
                var tool = JunctionMarkingTool.Instance;
                var entry = tool?.ActiveEntry;
                if (entry == null) return;
                tool.PushUndo(entry);
                if (ExternalSaveSystem.Instance.ImportJsonToEntry(entry, json, out string err))
                    m_Toast = "已导入路口标线配置";
                else
                    m_Toast = "导入失败: " + err;
                RequestPublish();
            }));
        }

        [Preserve]
        protected override void OnUpdate()
        {
            base.OnUpdate();
            if (L.Refresh())
            {
                m_Strings.Update(L.UiJson());
                m_LastJson = "";
            }
            var tool = JunctionMarkingTool.Instance;
            var render = JunctionRenderSystem.Instance;
            if (tool == null || render == null) return;
            m_PickHover.Update(string.IsNullOrEmpty(tool.PickHoverCurveId) ? "" : ListedCurveId(tool.ActiveEntry?.Workspace, tool.PickHoverCurveId));

            // The last-action message belongs to the area being edited: forget it when that area is released or the panel closes
            bool editing = tool.IsActive && tool.ActiveEntry != null;
            bool clearToast = m_Toast.Length > 0 && ((m_WasEditing && !editing) || (m_WasActive && !tool.IsActive));
            m_WasEditing = editing;
            m_WasActive = tool.IsActive;
            if (clearToast) m_Toast = "";

            bool inGame = GameManager.instance != null && GameManager.instance.gameMode == GameMode.Game;
            bool modeChanged = inGame != m_WasInGame;
            m_WasInGame = inGame;

            if (m_PublishPending || clearToast || modeChanged || tool.UiRevision != m_SeenToolRev || render.Revision != m_SeenRenderRev)
            {
                m_SeenToolRev = tool.UiRevision;
                m_SeenRenderRev = render.Revision;
                Publish();
            }
        }

        /// <summary>Sends the state on the next update, so a button that also changes a revision sends it once instead of twice.</summary>
        private void RequestPublish() => m_PublishPending = true;

        private void Publish()
        {
            m_PublishPending = false;
            var tool = JunctionMarkingTool.Instance;
            var render = JunctionRenderSystem.Instance;
            var entry = tool?.ActiveEntry;
            JunctionWorkspace ws = entry?.Workspace;

            var curvesList = new List<object>();
            var fillersList = new List<object>();
            var symbolsList = new List<object>();
            var junctionsList = new List<object>();
            if (render != null)
            {
                string activeKey = entry?.Key ?? "";
                var ordered = new List<JunctionRenderSystem.JunctionEntry>(render.Entries.Count);
                foreach (var kv in render.Entries)
                {
                    if (kv.Value?.Workspace != null)
                        ordered.Add(kv.Value);
                }
                ordered.Sort((a, b) => JunctionListOrder.CompareForDisplay(a.Key, a.TouchOrder, b.Key, b.TouchOrder, activeKey));

                for (int ji = 0; ji < ordered.Count; ji++)
                {
                    var je = ordered[ji];
                    var jws = je.Workspace;
                    string autoName = ResolveAutoRoadLabel(je);
                    string customName = jws.CustomName ?? "";
                    string displayName = !string.IsNullOrEmpty(customName) ? customName : autoName;
                    junctionsList.Add(new
                    {
                        Key = je.Key,
                        DisplayName = displayName,
                        AutoName = autoName,
                        CustomName = customName,
                        jws.IsRoadSegment,
                        jws.IsHybridCluster,
                        NodeCount = je.Nodes.Count,
                        EdgeCount = je.Edges.Count,
                        ArmCount = jws.Arms.Count,
                        CurveCount = CountCurveRows(jws),
                        FillerCount = jws.Fillers.Count,
                        SymbolCount = jws.Symbols.Count
                    });
                }
            }
            if (ws != null)
            {
                curvesList.AddRange(BuildGroupedCurveDtos(ws));
                foreach (var f in ws.Fillers)
                    fillersList.Add(new { f.Id, Kind = (int)f.Kind, Color = (int)f.Color, f.AngleDeg, f.DrawBorder });
                foreach (var s in ws.Symbols)
                    symbolsList.Add(new { s.Id, Kind = (int)s.Kind, s.Text, Color = (int)s.Color });
            }

            string activeAutoName = entry != null ? ResolveAutoRoadLabel(entry) : "";
            string activeCustomName = ws?.CustomName ?? "";
            string activeDisplayName = !string.IsNullOrEmpty(activeCustomName) ? activeCustomName : activeAutoName;

            bool selStartHasDL = false, selEndHasDL = false;
            bool selStartOff = false, selEndOff = false;
            if (ws != null && !string.IsNullOrEmpty(tool?.SelectedCurveId))
            {
                MarkingCurve selCurve = ws.FindCurve(tool.SelectedCurveId);
                if (selCurve != null && !selCurve.IsBoundary)
                {
                    selStartHasDL = ws.ResolveDoubleLineFamily(selCurve.StartAnchorId, out _, out _, out _, out int sSide);
                    selEndHasDL = ws.ResolveDoubleLineFamily(selCurve.EndAnchorId, out _, out _, out _, out int eSide);
                    JunctionAnchor sa = ws.FindAnchor(selCurve.StartAnchorId);
                    JunctionAnchor ea = ws.FindAnchor(selCurve.EndAnchorId);
                    selStartOff = sSide != 0 || (sa != null && sa.DoubleLineSide != 0);
                    selEndOff = eSide != 0 || (ea != null && ea.DoubleLineSide != 0);
                }
            }

            bool inGame = GameManager.instance != null && GameManager.instance.gameMode == GameMode.Game;
            var payload = new
            {
                Version = Mod.kVersion,
                ShowWelcome = inGame && !string.Equals(m_SeenWelcomeVersion, kWelcomeVersion, StringComparison.Ordinal),
                Active = tool?.IsActive ?? false,
                Locale = L.Locale,
                Mode = (int)(tool?.Mode ?? EditMode.PickJunction),
                StatusHint = tool?.StatusHint ?? "",
                Toast = m_Toast,
                SaveStatus = ExternalSaveSystem.Instance?.LastStatus ?? "",
                TotalJunctions = render?.Entries.Count ?? 0,
                HasJunction = entry != null,
                JunctionKey = entry?.Key ?? "",
                DisplayName = activeDisplayName,
                AutoName = activeAutoName,
                CustomName = activeCustomName,
                IsVanillaRoundabout = ws?.IsVanillaRoundabout ?? false,
                IsMultiNodeCluster = ws?.IsMultiNodeCluster ?? false,
                IsRoadSegment = ws?.IsRoadSegment ?? false,
                IsHybridCluster = ws?.IsHybridCluster ?? false,
                NodeCount = entry?.Nodes.Count ?? 0,
                EdgeCount = entry?.Edges.Count ?? 0,
                LanePathCount = ws?.LanePaths.Count ?? 0,
                PickTargetFilter = tool?.PickTargetFilter ?? 0,
                RuleFromT = tool?.ActiveRuleFromT ?? 0f,
                RuleToT = tool?.ActiveRuleToT ?? 1f,
                ArmCount = ws?.Arms.Count ?? 0,
                AnchorCount = ws?.Anchors.Count ?? 0,
                IntersectionCount = entry?.Intersections.Count ?? 0,
                FaceCount = entry?.Faces.Count ?? 0,
                VertexCount = entry?.VertexCount ?? 0,
                HideVanillaLines = ws?.HideVanillaLines ?? false,
                HideVanillaArrows = ws?.HideVanillaArrows ?? false,
                CanUndo = entry != null && entry.UndoStack.Count > 0,
                CanRedo = entry != null && entry.RedoStack.Count > 0,
                SelectedCurveId = ListedCurveId(ws, tool?.SelectedCurveId),
                SelectedCurveIsStraight = ws?.FindCurve(tool?.SelectedCurveId)?.IsStraight ?? false,
                SelectedStrokeCount = tool?.SelectedStrokeCurveIds.Count ?? 0,
                AutoSelectedJustDrawn = tool?.AutoSelectedJustDrawn ?? false,
                HideGuides = tool?.HideGuides ?? false,
                PickExistingMode = tool?.PickExistingMode ?? false,
                TrimEraseMode = tool?.TrimEraseMode ?? true,
                FreePolyFillMode = tool?.FreePolyFillMode ?? false,
                FreePolyVertexCount = tool?.FreePolyVertexCount ?? 0,
                BendLockTangent = tool?.BendLockTangent ?? false,
                BendDetachEndpoint = tool?.BendDetachEndpoint ?? true,
                ShowSetbackAnchors = tool?.ShowSetbackAnchors ?? false,
                ShowDoubleLineAnchors = tool?.ShowDoubleLineAnchors ?? false,
                AcceptDecals = MarkingMaterials.AcceptDecals,
                SelCurveStartHasDL = selStartHasDL,
                SelCurveEndHasDL = selEndHasDL,
                SelCurveStartOff = selStartOff,
                SelCurveEndOff = selEndOff,
                CalibratedAnchorCount = ws != null ? ws.AnchorOffsets.Count + ws.CountUnusedPoints() : 0,
                SelectedFillerId = tool?.SelectedFillerId ?? "",
                LineStyle = tool?.ActiveLineStyle,
                StyleTemplates = m_StyleTemplates,
                FillerBrush = tool != null ? new FillerBrushDto
                {
                    Kind = (int)tool.ActiveFillerKind,
                    Color = (int)tool.ActiveFillerColor,
                    BorderColor = (int)tool.ActiveFillerBorderColor,
                    DrawBorder = tool.ActiveFillerBorder,
                    BorderWidth = tool.ActiveFillerBorderWidth,
                    StripeWidth = tool.ActiveFillerStripeWidth,
                    StripeSpacing = tool.ActiveFillerStripeSpacing,
                    AngleDeg = tool.ActiveFillerAngleDeg,
                    HeightOffset = tool.ActiveFillerHeightOffset
                } : null,
                SymbolBrush = tool != null ? new SymbolBrushDto
                {
                    Kind = (int)tool.ActiveSymbolKind,
                    Color = (int)tool.ActiveSymbolColor,
                    Text = tool.ActiveSymbolText,
                    Width = tool.ActiveSymbolWidth,
                    Length = tool.ActiveSymbolLength,
                    YawOffsetDeg = (float)Math.Round(tool.ActiveSymbolYawOffsetRad * 180.0 / Math.PI),
                    RepeatCount = tool.ActiveSymbolRepeatCount
                } : null,
                Curves = curvesList,
                Fillers = fillersList,
                Symbols = symbolsList
            };

            string json = JsonConvert.SerializeObject(payload);
            if (json != m_LastJson)
            {
                m_LastJson = json;
                m_State.Update(json);
            }
            string areasJson = JsonConvert.SerializeObject(junctionsList);
            if (areasJson != m_LastAreasJson)
            {
                m_LastAreasJson = areasJson;
                m_Areas.Update(areasJson);
            }
        }

        private sealed class FillerBrushDto
        {
            public int Kind;
            public int Color;
            public int BorderColor;
            public bool DrawBorder = true;
            public float BorderWidth = 0.18f;
            public float StripeWidth = 0.40f;
            public float StripeSpacing = 0.95f;
            public float AngleDeg = 45f;
            public float HeightOffset = 0f;
        }

        private sealed class SymbolBrushDto
        {
            public int Kind;
            public int Color;
            public string Text = "BUS";
            public float Width = 1.6f;
            public float Length = 3.5f;
            public float? YawOffsetDeg;
            public int? RepeatCount;
        }

        private sealed class RuleRangeDto
        {
            public float FromT = 0f;
            public float ToT = 1f;
        }

        private sealed class JunctionCurveRefDto
        {
            public string Key = "";
            public string CurveId = "";
        }

        private sealed class RenameJunctionDto
        {
            public string Key = "";
            public string Name = "";
        }

        private sealed class AlignEndpointDto
        {
            public bool IsStart = false;
            public int Side = 0;
        }

        private sealed class HoverItemDto
        {
            public string Kind = "";
            public string Id = "";
        }

        private sealed class RenameTemplateDto
        {
            public string Id = "";
            public string Name = "";
        }

        private sealed class UiPrefsDto
        {
            public string SeenWelcomeVersion = "";
            public bool AcceptDecals;
            public List<SavedStyleTemplate> StyleTemplates = new List<SavedStyleTemplate>();
        }

        private string ResolveAutoRoadLabel(JunctionRenderSystem.JunctionEntry entry)
        {
            if (entry?.Workspace == null) return "";
            if (!string.IsNullOrEmpty(entry.CachedAutoLabel))
                return entry.CachedAutoLabel;
            JunctionWorkspace ws = entry.Workspace;
            var names = new List<string>(4);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryCollectEdgeName(Entity edge)
            {
                if (m_NameSystem == null || edge == Entity.Null || !EntityManager.Exists(edge)) return;
                if (!EntityManager.TryGetComponent(edge, out Aggregated agg) || agg.m_Aggregate == Entity.Null || !EntityManager.Exists(agg.m_Aggregate))
                    return;
                try
                {
                    string lbl = m_NameSystem.GetRenderedLabelName(agg.m_Aggregate);
                    if (string.IsNullOrWhiteSpace(lbl)) return;
                    lbl = lbl.Trim();
                    // Skip unresolved raw localization keys
                    if (lbl.Contains("Assets.") || lbl.Contains("[")) return;
                    if (seen.Add(lbl))
                        names.Add(lbl);
                }
                catch { }
            }

            string resolved;
            if (ws.IsRoadSegment)
            {
                for (int i = 0; i < entry.Edges.Count; i++)
                    TryCollectEdgeName(entry.Edges[i]);

                if (names.Count == 1) resolved = names[0];
                else if (names.Count == 2) resolved = $"{names[0]} → {names[1]}";
                else if (names.Count >= 3) resolved = $"{names[0]} → {names[names.Count - 1]}";
                else resolved = $"路段 / 高架 ({entry.Edges.Count}段)";
                entry.CachedAutoLabel = resolved;
                return resolved;
            }

            for (int i = 0; i < entry.Nodes.Count; i++)
            {
                Entity n = entry.Nodes[i];
                if (n == Entity.Null || !EntityManager.Exists(n)) continue;
                if (!EntityManager.TryGetBuffer(n, true, out DynamicBuffer<ConnectedEdge> connected)) continue;
                for (int k = 0; k < connected.Length; k++)
                    TryCollectEdgeName(connected[k].m_Edge);
            }

            string suffix = ws.IsVanillaRoundabout || ws.IsMultiNodeCluster ? "环岛" : "路口";
            if (names.Count == 1) resolved = $"{names[0]} {suffix}";
            else if (names.Count == 2) resolved = $"{names[0]} × {names[1]}";
            else if (names.Count >= 3) resolved = $"{names[0]} × {names[1]} 等{names.Count}路";
            else resolved = ws.IsVanillaRoundabout ? "原版环岛" : ws.IsMultiNodeCluster ? $"多节点环岛({entry.Nodes.Count})" : "标准路口";
            if (ws.IsHybridCluster && entry.Edges.Count > 0)
                resolved = $"{resolved} (+{entry.Edges.Count}段)";
            entry.CachedAutoLabel = resolved;
            return resolved;
        }

        /// <summary>A multi-segment stroke is one list row, carried by its first painted segment; picking any segment must select that row.</summary>
        private static string ListedCurveId(JunctionWorkspace ws, string selectedId)
        {
            string groupId = ws?.FindCurve(selectedId)?.StrokeGroupId;
            if (string.IsNullOrEmpty(groupId)) return selectedId ?? "";
            return ws.Curves.Find(c => c.StrokeGroupId == groupId && c.Rules.Count > 0)?.Id ?? selectedId;
        }

        /// <summary>Number of rows BuildGroupedCurveDtos would list.</summary>
        private static int CountCurveRows(JunctionWorkspace ws)
        {
            int rows = 0;
            HashSet<string> groups = null;
            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve c = ws.Curves[i];
                if (c.Rules.Count == 0) continue;
                if (string.IsNullOrEmpty(c.StrokeGroupId) || (groups ?? (groups = new HashSet<string>())).Add(c.StrokeGroupId)) rows++;
            }
            return rows;
        }

        private static List<object> BuildGroupedCurveDtos(JunctionWorkspace ws)
        {
            var result = new List<object>();
            var groupIndex = new Dictionary<string, int>();
            var groupCounts = new Dictionary<string, int>();
            var groupCurves = new List<(MarkingCurve Rep, int Count)>();

            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve c = ws.Curves[i];
                if (c.Rules.Count == 0) continue;
                if (!string.IsNullOrEmpty(c.StrokeGroupId))
                {
                    if (groupIndex.TryGetValue(c.StrokeGroupId, out int idx))
                    {
                        groupCounts[c.StrokeGroupId] = groupCounts[c.StrokeGroupId] + 1;
                        var cur = groupCurves[idx];
                        groupCurves[idx] = (cur.Rep, cur.Count + 1);
                    }
                    else
                    {
                        groupIndex[c.StrokeGroupId] = groupCurves.Count;
                        groupCounts[c.StrokeGroupId] = 1;
                        groupCurves.Add((c, 1));
                    }
                }
                else
                {
                    groupCurves.Add((c, 1));
                }
            }

            for (int i = 0; i < groupCurves.Count; i++)
            {
                MarkingCurve c = groupCurves[i].Rep;
                int segCount = groupCurves[i].Count;
                var firstRule = c.Rules.Count > 0 ? c.Rules[0] : null;
                result.Add(new
                {
                    c.Id,
                    c.IsBoundary,
                    StrokeGroupId = c.StrokeGroupId ?? "",
                    SegmentCount = segCount,
                    RuleCount = c.Rules.Count,
                    Kind = firstRule != null ? (int)firstRule.Style.Kind : 1,
                    Color = firstRule != null ? (int)firstRule.Style.Color : 0,
                    Width = firstRule != null ? firstRule.Style.Width : 0.16f,
                    CrosswalkLength = firstRule != null ? firstRule.Style.CrosswalkLength : 3.0f,
                    FromT = firstRule != null ? firstRule.FromT : 0f,
                    ToT = firstRule != null ? firstRule.ToT : 1f
                });
            }
            return result;
        }
    }
}
