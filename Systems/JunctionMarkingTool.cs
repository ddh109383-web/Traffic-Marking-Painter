using System;
using System.Collections.Generic;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;
using Game.Tools;
using JunctionMarkings.Geo;
using Newtonsoft.Json;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Scripting;
using RaycastHit = Game.Common.RaycastHit;

namespace JunctionMarkings
{
    public enum EditMode
    {
        PickJunction = 0, // Click any intersection, vanilla roundabout, or multi-node roundabout cluster
        ConnectLine = 1,  // Click anchor A -> anchor B to create Bezier curve (Shift=free point, Ctrl=curve point)
        BendHandle = 2,   // Click & drag Bezier tangent handles of selected curve
        RuleSegment = 3,  // Hover sub-segment between curve intersections -> click to assign LineStyle
        FillFace = 4,     // Hover ANY enclosed curved region -> click to fill (Hatch / Chevron / Solid / BoxGrid)
        PlaceSymbol = 5   // Place Arrow / YieldTriangle / TrueType Text aligned to curve or road
    }

    /// <summary>
    /// Interactive CS2 ToolBaseSystem for IMT-grade junction &amp; roundabout marking design.
    /// Draws live anchors, Bezier handles, intersection-clipped sub-segments, and curved closed-face highlights via OverlayRenderSystem.
    /// </summary>
    internal sealed partial class JunctionMarkingTool : ToolBaseSystem
    {
        internal static JunctionMarkingTool Instance { get; private set; }
        public override string toolID => "JunctionMarkings.Tool";

        private OverlayRenderSystem m_Overlay;
        public bool IsActive => m_ToolSystem != null && m_ToolSystem.activeTool == this;

        public EditMode Mode { get; set; } = EditMode.PickJunction;
        public string ActiveKey { get; private set; } = "";
        public string SelectedCurveId { get; set; } = "";
        public string SelectedRuleId { get; set; } = "";
        public string SelectedFillerId { get; set; } = "";
        public string SelectedSymbolId { get; set; } = "";
        public string HoveredUiItemKind { get; set; } = "";
        public string HoveredUiItemId { get; set; } = "";

        // Active brush presets configured by UI
        public LineStyle ActiveLineStyle = new LineStyle();
        public FillerKind ActiveFillerKind = FillerKind.Hatch;
        public MarkingColor ActiveFillerColor = MarkingColor.White;
        public MarkingColor ActiveFillerBorderColor = MarkingColor.White;
        public bool ActiveFillerBorder = true;
        public float ActiveFillerBorderWidth = 0.18f;
        public float ActiveFillerStripeWidth = 0.40f;
        public float ActiveFillerStripeSpacing = 0.95f;
        public float ActiveFillerAngleDeg = 45f;
        public float ActiveFillerHeightOffset = 0f;

        public SymbolKind ActiveSymbolKind = SymbolKind.ArrowStraight;
        public MarkingColor ActiveSymbolColor = MarkingColor.White;
        public string ActiveSymbolText = "BUS";
        public float ActiveSymbolWidth = 1.6f;
        public float ActiveSymbolLength = 3.5f;
        public float ActiveSymbolYawOffsetRad = 0f;
        public int ActiveSymbolRepeatCount = 1;

        public string StatusHint { get; private set; } = "点击任意路口、环岛或普通路段开始编辑";
        public int UiRevision { get; private set; }
        public bool BendLockTangent { get; set; } = false;
        public bool BendDetachEndpoint { get; set; } = true;
        public bool ShowSetbackAnchors { get; set; } = false;
        public bool ShowDoubleLineAnchors { get; set; } = false;
        public int PickTargetFilter { get; set; } = 0; // 0 = Auto (junction near node, road on mid-edge), 1 = Junction only, 2 = Road segment only
        public float ActiveRuleFromT { get; set; } = 0f;
        public float ActiveRuleToT { get; set; } = 1f;
        public bool AutoSelectedJustDrawn { get; set; } = false;
        public bool HideGuides { get; set; } = false;
        public bool PickExistingMode { get; set; } = false;
        /// <summary>Painted curve of the active area under the cursor in pick mode; the panel lights its list row.</summary>
        public string PickHoverCurveId { get; private set; } = "";
        public bool TrimEraseMode { get; set; } = true;
        public bool FreePolyFillMode { get; set; } = false;
        private readonly List<Vec2> m_FreePolyPts = new List<Vec2>();
        public int FreePolyVertexCount => m_FreePolyPts.Count;
        private bool m_TrimDragUndoPushed;
        private bool m_TrimClickActive;
        private bool m_TrimFenceActive;
        private Vec2 m_TrimClickStartXZ;
        private Vec2 m_LastCursorXZ;
        private bool m_HasLastCursor;
        private readonly Plane[] m_FrustumPlanes = new Plane[6];

        public static bool IsFullLaneStyle(LineStyleKind k) =>
            k == LineStyleKind.ShutoBlockLane ||
            k == LineStyleKind.ShutoChevronLane ||
            k == LineStyleKind.ColoredLaneBand ||
            k == LineStyleKind.SpeedReductionTeeth ||
            k == LineStyleKind.RumbleStripBars;

        public bool SetRuleRange(float fromT, float toT)
        {
            float f = CubicBezier.Clamp(fromT, 0f, 0.995f);
            float t = CubicBezier.Clamp(toT, f + 0.005f, 1f);
            ActiveRuleFromT = f;
            ActiveRuleToT = t;

            var entry = ActiveEntry;
            if (entry != null && !string.IsNullOrEmpty(SelectedCurveId))
            {
                MarkingCurve c = entry.Workspace.FindCurve(SelectedCurveId);
                CurveRule r = JunctionWorkspace.ResolvePrimaryRule(c, SelectedRuleId);
                if (r != null)
                {
                    SelectedRuleId = r.Id ?? "";
                    r.FromCurveId = null;
                    r.ToCurveId = null;
                    r.FromT = f;
                    r.ToT = t;
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                }
            }
            UiRevision++;
            return true;
        }

        public int PaintAllLanesWithActiveStyle()
        {
            var entry = ActiveEntry;
            if (entry?.Workspace == null) return 0;
            JunctionWorkspace ws = entry.Workspace;
            if (ws.LanePaths.Count == 0) return 0;

            LineStyle baseStyle = ActiveLineStyle.Clone();
            if (baseStyle.Kind == LineStyleKind.None)
                baseStyle.Kind = LineStyleKind.ShutoBlockLane;

            PushUndo(entry);
            int painted = 0;
            for (int i = 0; i < ws.LanePaths.Count; i++)
            {
                LanePathHint lp = ws.LanePaths[i];
                if (string.IsNullOrEmpty(lp.StartAnchorId) || string.IsNullOrEmpty(lp.EndAnchorId))
                    continue;
                LineStyle s = baseStyle.Clone();
                if (IsFullLaneStyle(s.Kind) && Math.Abs(s.CrosswalkLength - 3.2f) < 0.05f && lp.Width > 1.8f)
                    s.CrosswalkLength = lp.Width;
                UpsertLaneCurve(ws, lp.StartAnchorId, lp.EndAnchorId, s, ActiveRuleFromT, ActiveRuleToT);
                painted++;
            }
            if (painted > 0)
            {
                SelectedCurveId = "";
                SelectedRuleId = "";
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                StatusHint = $"已一键涂装 {painted} 条车道";
                UiRevision++;
            }
            return painted;
        }

        private MarkingCurve UpsertLaneCurve(JunctionWorkspace ws, string startId, string endId, LineStyle style, float fromT, float toT)
        {
            MarkingCurve existing = ws.Curves.Find(c => !c.IsBoundary &&
                ((c.StartAnchorId == startId && c.EndAnchorId == endId) ||
                 (c.StartAnchorId == endId && c.EndAnchorId == startId)));
            if (existing != null)
            {
                // Re-align orientation to match traffic direction when painting full-lane styles
                existing.StartAnchorId = startId;
                existing.EndAnchorId = endId;
                existing.IsStraight = false;
                if (existing.Rules.Count == 0)
                    existing.Rules.Add(new CurveRule { Id = NextId(ws, "r"), FromT = fromT, ToT = toT, Style = style });
                else
                {
                    existing.Rules[0].FromT = fromT;
                    existing.Rules[0].ToT = toT;
                    existing.Rules[0].Style = style;
                }
                return existing;
            }
            var curve = new MarkingCurve
            {
                Id = NextId(ws, "c"),
                StartAnchorId = startId,
                EndAnchorId = endId,
                IsStraight = false
            };
            curve.Rules.Add(new CurveRule
            {
                Id = NextId(ws, "r"),
                FromT = fromT,
                ToT = toT,
                Style = style
            });
            ws.Curves.Add(curve);
            return curve;
        }

        public bool AlignSelectedCurveEndpoint(bool isStart, int side)
        {
            var entry = ActiveEntry;
            if (entry?.Workspace == null || string.IsNullOrEmpty(SelectedCurveId))
                return false;
            MarkingCurve c = entry.Workspace.FindCurve(SelectedCurveId);
            if (c == null || c.IsBoundary)
                return false;

            Vec2 screenRight = Vec2.Zero;
            Camera cam = Camera.main;
            if (cam != null)
            {
                Vector3 r = cam.transform.right;
                screenRight = new Vec2(r.x, r.z);
            }

            PushUndo(entry);
            bool ok = entry.Workspace.AlignCurveEndpointToDoubleLine(
                SelectedCurveId, isStart, side, screenRight, p => NextId(entry.Workspace, p));
            if (!ok) return false;

            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            StatusHint = side < 0
                ? "已将当前标线端点贴齐左侧黄线"
                : side > 0
                    ? "已将当前标线端点贴齐右侧黄线"
                    : "已将当前标线端点对齐双线中心";
            UiRevision++;
            return true;
        }

        private void DropMissingPendingStart(JunctionRenderSystem.JunctionEntry entry)
        {
            if (entry == ActiveEntry && !string.IsNullOrEmpty(m_PendingStartAnchorId) && entry.Workspace.FindAnchor(m_PendingStartAnchorId) == null)
                m_PendingStartAnchorId = null;
        }

        /// <summary>Reads the road again, then drops manual anchor moves and leftover points. True when there was anything to drop.</summary>
        public bool ResetAllAnchorOffsets()
        {
            var entry = ActiveEntry;
            if (entry == null) return false;
            JunctionRenderSystem.Instance.RefreshGeometry(entry, keepLayout: false);
            DropMissingPendingStart(entry);
            UiRevision++;
            if (entry.Workspace.AnchorOffsets.Count == 0 && entry.Workspace.CountUnusedPoints() == 0) return false;
            PushUndo(entry);
            entry.Workspace.ResetAnchorOffsets();
            entry.Workspace.RemoveUnusedPoints();
            DropMissingPendingStart(entry);
            entry.Workspace.RebuildCurveGeometries();
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        // Interactive sub-states
        private string m_PendingStartAnchorId;
        private Entity m_CorridorStartEdge;
        private Vec3 m_CorridorStartPos;
        private bool m_CorridorTrackLaneCenter;
        private string m_CorridorStartAnchorId;
        private Entity m_CorridorLastEndEdge;
        public readonly List<string> SelectedStrokeCurveIds = new List<string>();
        private int m_DraggingHandle; // 0=none, 1=handle B, 2=handle C, 3=belly pull, 4=start anchor, 5=end anchor, 6=free anchor
        internal bool IsDraggingHandle => m_DraggingHandle != 0 && m_ToolSystem.activeTool == this;
        private float m_DragBellyT = 0.5f;
        private Vec2 m_DragStartCursor;
        private Vec2 m_DragInitStartOffset;
        private Vec2 m_DragInitEndOffset;
        private string m_DragAnchorId = "";
        private string m_DragDetachedFromId = "";
        private int m_Seq = 1;
        private string NextId(JunctionWorkspace ws, string prefix) =>
            ws != null ? ws.AllocateId(prefix, ref m_Seq) : $"{prefix}_{m_Seq++}";

        internal JunctionRenderSystem.JunctionEntry ActiveEntry =>
            !string.IsNullOrEmpty(ActiveKey) && JunctionRenderSystem.Instance != null &&
            JunctionRenderSystem.Instance.Entries.TryGetValue(ActiveKey, out var e)
                ? e
                : null;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        public override PrefabBase GetPrefab() => null;
        public override bool TrySetPrefab(PrefabBase prefab) => false;
        protected override bool GetAllowApply() => true;

        public void OpenTool()
        {
            DeselectJunction();
            m_ToolSystem.activeTool = this;
            UiRevision++;
        }

        public void CloseTool()
        {
            DeselectJunction();
            if (IsActive)
                m_ToolSystem.activeTool = m_DefaultToolSystem;
            UiRevision++;
        }

        public void SetMode(EditMode mode)
        {
            if (ActiveEntry == null && mode != EditMode.PickJunction)
                return;
            EditMode prev = Mode;
            Mode = mode;
            m_PendingStartAnchorId = null;
            m_CorridorStartEdge = Entity.Null;
            m_CorridorStartAnchorId = null;
            m_FreePolyPts.Clear();
            m_DraggingHandle = 0;
            m_TrimDragUndoPushed = false;
            m_TrimClickActive = false;
            m_TrimFenceActive = false;
            HoveredUiItemKind = "";
            HoveredUiItemId = "";
            if (mode == EditMode.ConnectLine)
            {
                PickExistingMode = false;
                // Preserve explicitly selected curve when switching between BendHandle/RuleSegment <-> ConnectLine inside the unified Lines studio!
                if (prev != EditMode.BendHandle && prev != EditMode.RuleSegment)
                {
                    SelectedCurveId = "";
                    SelectedRuleId = "";
                    SelectedStrokeCurveIds.Clear();
                    AutoSelectedJustDrawn = false;
                }
            }
            UiRevision++;
        }

        public void DeselectJunction()
        {
            ActiveKey = "";
            SelectedCurveId = "";
            SelectedRuleId = "";
            SelectedStrokeCurveIds.Clear();
            AutoSelectedJustDrawn = false;
            PickExistingMode = false;
            SelectedFillerId = "";
            SelectedSymbolId = "";
            HoveredUiItemKind = "";
            HoveredUiItemId = "";
            m_PendingStartAnchorId = null;
            m_CorridorStartEdge = Entity.Null;
            m_CorridorStartAnchorId = null;
            m_CorridorLastEndEdge = Entity.Null;
            m_FreePolyPts.Clear();
            m_DraggingHandle = 0;
            m_TrimDragUndoPushed = false;
            m_TrimClickActive = false;
            m_TrimFenceActive = false;
            Mode = EditMode.PickJunction;
            StatusHint = "点击任意路口、环岛或路段开始编辑";
            UiRevision++;
        }

        public void SelectJunctionByKey(string key)
        {
            if (string.IsNullOrEmpty(key) || JunctionRenderSystem.Instance == null) return;
            if (!JunctionRenderSystem.Instance.Entries.TryGetValue(key, out var entry)) return;
            ActiveKey = key;
            JunctionRenderSystem.Instance.RequestRoadCheck(entry, 1);
            SelectedCurveId = "";
            SelectedRuleId = "";
            SelectedStrokeCurveIds.Clear();
            AutoSelectedJustDrawn = false;
            SelectedFillerId = "";
            SelectedSymbolId = "";
            HoveredUiItemKind = "";
            HoveredUiItemId = "";
            m_PendingStartAnchorId = null;
            m_DraggingHandle = 0;
            m_TrimDragUndoPushed = false;
            m_TrimClickActive = false;
            m_TrimFenceActive = false;
            if (Mode == EditMode.PickJunction)
                Mode = EditMode.ConnectLine;
            StatusHint = $"已切换至 {(entry.Workspace.IsHybridCluster ? $"联合区域({entry.Nodes.Count}路口+{entry.Edges.Count}段)" : entry.Workspace.IsRoadSegment ? $"路段/高架({entry.Edges.Count}段)" : entry.Workspace.IsVanillaRoundabout ? "原版环岛" : entry.Workspace.IsMultiNodeCluster ? $"多节点环岛({entry.Nodes.Count})" : "标准路口")}";
            UiRevision++;
        }

        public void SelectCurve(string curveId, bool toggleIfSame = true)
        {
            var entry = ActiveEntry;
            if (entry == null) return;
            if (string.IsNullOrEmpty(curveId) || (toggleIfSame && curveId == SelectedCurveId && Mode != EditMode.BendHandle))
            {
                SelectedCurveId = "";
                SelectedRuleId = "";
                SelectedStrokeCurveIds.Clear();
                AutoSelectedJustDrawn = false;
                ActiveRuleFromT = 0f;
                ActiveRuleToT = 1f;
                UiRevision++;
                return;
            }
            var c = entry.Workspace.FindCurve(curveId);
            if (c == null) return;
            CurveRule primary = JunctionWorkspace.ResolvePrimaryRule(c, null);
            SelectedCurveId = c.Id;
            SelectedRuleId = primary != null ? (primary.Id ?? "") : "";
            SelectedStrokeCurveIds.Clear();
            if (!string.IsNullOrEmpty(c.StrokeGroupId))
            {
                for (int i = 0; i < entry.Workspace.Curves.Count; i++)
                {
                    if (entry.Workspace.Curves[i].StrokeGroupId == c.StrokeGroupId)
                        SelectedStrokeCurveIds.Add(entry.Workspace.Curves[i].Id);
                }
            }
            if (SelectedStrokeCurveIds.Count == 0)
                SelectedStrokeCurveIds.Add(c.Id);
            AutoSelectedJustDrawn = false;
            if (primary != null && primary.Style != null)
            {
                ActiveLineStyle = primary.Style.Clone();
                ActiveRuleFromT = primary.FromT;
                ActiveRuleToT = primary.ToT;
                // For multi-segment tapered strokes, read start width from the first segment and end width from the last segment
                if (SelectedStrokeCurveIds.Count > 1)
                {
                    MarkingCurve firstC = entry.Workspace.FindCurve(SelectedStrokeCurveIds[0]);
                    MarkingCurve lastC = entry.Workspace.FindCurve(SelectedStrokeCurveIds[SelectedStrokeCurveIds.Count - 1]);
                    CurveRule firstR = JunctionWorkspace.ResolvePrimaryRule(firstC, null);
                    CurveRule lastR = JunctionWorkspace.ResolvePrimaryRule(lastC, null);
                    if (firstR?.Style != null)
                        ActiveLineStyle.CrosswalkLength = firstR.Style.CrosswalkLength;
                    if (lastR?.Style != null && lastR.Style.EndLaneWidth > 0.05f)
                        ActiveLineStyle.EndLaneWidth = lastR.Style.EndLaneWidth;
                }
            }
            UiRevision++;
        }

        /// <summary>
        /// Applies a base LineStyle across a multi-segment StrokeGroupId, smoothly interpolating start->end
        /// tapered lane/shoulder widths across the total cumulative arc length (never resetting per segment!).
        /// </summary>
        public static void ApplyStyleToStrokeGroup(JunctionWorkspace ws, IReadOnlyList<string> curveIds, LineStyle baseStyle)
        {
            ws?.ApplyStyleToStrokeGroup(curveIds, baseStyle);
        }

        public void SelectJunctionAndCurve(string junctionKey, string curveId)
        {
            if (string.IsNullOrEmpty(junctionKey) || JunctionRenderSystem.Instance == null) return;
            if (!JunctionRenderSystem.Instance.Entries.ContainsKey(junctionKey)) return;
            if (ActiveKey != junctionKey)
                SelectJunctionByKey(junctionKey);
            if (Mode == EditMode.PickJunction)
                Mode = EditMode.ConnectLine;
            if (!string.IsNullOrEmpty(curveId))
            {
                SelectedCurveId = ""; // Force fresh select even if same ID
                SelectCurve(curveId);
            }
            UiRevision++;
        }

        public bool DeleteCurveOrStroke(string junctionKey, string curveId)
        {
            if (string.IsNullOrEmpty(curveId) || JunctionRenderSystem.Instance == null) return false;
            string key = string.IsNullOrEmpty(junctionKey) ? ActiveKey : junctionKey;
            if (string.IsNullOrEmpty(key) || !JunctionRenderSystem.Instance.Entries.TryGetValue(key, out var entry))
                return false;
            MarkingCurve target = entry.Workspace.FindCurve(curveId);
            if (target == null || target.IsBoundary) return false;

            PushUndo(entry);
            if (!string.IsNullOrEmpty(target.StrokeGroupId))
            {
                string gid = target.StrokeGroupId;
                entry.Workspace.RemoveCurves(c => c.StrokeGroupId == gid);
            }
            else
            {
                entry.Workspace.RemoveCurves(c => c == target);
            }
            DropMissingPendingStart(entry);

            if (ActiveKey == key && (SelectedCurveId == curveId || SelectedStrokeCurveIds.Contains(curveId)))
            {
                SelectedCurveId = "";
                SelectedRuleId = "";
                SelectedStrokeCurveIds.Clear();
                AutoSelectedJustDrawn = false;
            }
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        public void SelectFiller(string fillerId)
        {
            var entry = ActiveEntry;
            if (entry == null) return;
            var f = entry.Workspace.Fillers.Find(x => x.Id == fillerId);
            if (f == null) return;
            SelectedFillerId = f.Id;
            ActiveFillerKind = f.Kind;
            ActiveFillerColor = f.Color;
            ActiveFillerBorderColor = f.BorderColor;
            ActiveFillerBorder = f.DrawBorder;
            ActiveFillerBorderWidth = f.BorderWidth;
            ActiveFillerStripeWidth = f.StripeWidth;
            ActiveFillerStripeSpacing = f.StripeSpacing;
            ActiveFillerAngleDeg = f.AngleDeg;
            ActiveFillerHeightOffset = f.HeightOffset;
            UiRevision++;
        }

        public bool ResetSelectedCurveHandles()
        {
            var entry = ActiveEntry;
            var c = entry?.Workspace.FindCurve(SelectedCurveId);
            if (entry == null || c == null || c.IsBoundary) return false;
            PushUndo(entry);
            c.IsStraight = false;
            c.StartHandleScale = 1f;
            c.EndHandleScale = 1f;
            c.StartHandleOffset = Vec2.Zero;
            c.EndHandleOffset = Vec2.Zero;
            entry.Workspace.RebuildCurveGeometries();
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        public bool ToggleSelectedCurveStraight()
        {
            var entry = ActiveEntry;
            var c = entry?.Workspace.FindCurve(SelectedCurveId);
            if (entry == null || c == null || c.IsBoundary) return false;
            PushUndo(entry);
            c.IsStraight = !c.IsStraight;
            if (c.IsStraight)
            {
                c.StartHandleOffset = Vec2.Zero;
                c.EndHandleOffset = Vec2.Zero;
            }
            entry.Workspace.RebuildCurveGeometries();
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        public bool SplitSelectedCurve(float t = 0.5f)
        {
            var entry = ActiveEntry;
            var c = entry?.Workspace.FindCurve(SelectedCurveId);
            if (entry == null || c == null || c.IsBoundary) return false;
            PushUndo(entry);
            if (!entry.Workspace.SplitCurve(c.Id, t, prefix => NextId(entry.Workspace, prefix), out string leftId, out _, out _))
                return false;
            SelectedCurveId = leftId;
            var leftCurve = entry.Workspace.FindCurve(leftId);
            SelectedRuleId = leftCurve != null && leftCurve.Rules.Count > 0 ? leftCurve.Rules[0].Id : "";
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            StatusHint = "已拆分曲线并添加可拖拽中间点（拖动绿色中点或橙色手柄自由塑形）";
            UiRevision++;
            return true;
        }

        public void PushUndo(JunctionRenderSystem.JunctionEntry entry)
        {
            if (entry?.Workspace == null) return;
            string snap = JsonConvert.SerializeObject(JunctionStoreCodec.Export(entry.Workspace));
            entry.UndoStack.Add(snap);
            if (entry.UndoStack.Count > 40) entry.UndoStack.RemoveAt(0);
            entry.RedoStack.Clear();
        }

        public bool Undo()
        {
            var entry = ActiveEntry;
            if (entry == null || entry.UndoStack.Count == 0) return false;
            string current = JsonConvert.SerializeObject(JunctionStoreCodec.Export(entry.Workspace));
            entry.RedoStack.Add(current);
            string prev = entry.UndoStack[entry.UndoStack.Count - 1];
            entry.UndoStack.RemoveAt(entry.UndoStack.Count - 1);
            var dto = JsonConvert.DeserializeObject<SavedJunctionDto>(prev);
            JunctionStoreCodec.ApplyToWorkspace(dto, entry.Workspace);
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        public bool Redo()
        {
            var entry = ActiveEntry;
            if (entry == null || entry.RedoStack.Count == 0) return false;
            string current = JsonConvert.SerializeObject(JunctionStoreCodec.Export(entry.Workspace));
            entry.UndoStack.Add(current);
            string next = entry.RedoStack[entry.RedoStack.Count - 1];
            entry.RedoStack.RemoveAt(entry.RedoStack.Count - 1);
            var dto = JsonConvert.DeserializeObject<SavedJunctionDto>(next);
            JunctionStoreCodec.ApplyToWorkspace(dto, entry.Workspace);
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        protected override void OnStartRunning()
        {
            base.OnStartRunning();
            applyAction.shouldBeEnabled = true;
            secondaryApplyAction.shouldBeEnabled = true;
        }

        protected override void OnStopRunning()
        {
            applyAction.shouldBeEnabled = false;
            secondaryApplyAction.shouldBeEnabled = false;
            m_HasLastCursor = false;
            PickHoverCurveId = "";
            DeselectJunction();
            base.OnStopRunning();
        }

        public override void InitializeRaycast()
        {
            base.InitializeRaycast();
            m_ToolRaycastSystem.typeMask = TypeMask.Net | TypeMask.Terrain;
            m_ToolRaycastSystem.netLayerMask = Layer.Road | Layer.PublicTransportRoad;
            m_ToolRaycastSystem.collisionMask = CollisionMask.OnGround | CollisionMask.Overground;
            m_ToolRaycastSystem.raycastFlags = RaycastFlags.SubElements | RaycastFlags.Markers;
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            PickHoverCurveId = "";
            // Keyboard shortcuts: Ctrl+Z / Ctrl+Y undo/redo, [ ] rotate symbol/hatch angle
            HandleHotkeys();

            bool modHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ||
                           Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                           Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            bool leftClick = applyAction.WasPressedThisFrame() || (modHeld && Input.GetMouseButtonDown(0));
            bool leftHeld = applyAction.IsPressed() || ((m_DraggingHandle != 0 || modHeld) && Input.GetMouseButton(0));
            bool leftReleased = applyAction.WasReleasedThisFrame() || Input.GetMouseButtonUp(0);
            bool rightClick = secondaryApplyAction.WasReleasedThisFrame();

            if (rightClick)
            {
                HandleRightClick();
                return inputDeps;
            }

            OverlayRenderSystem.Buffer overlay = m_Overlay.GetBuffer(out JobHandle overlayDeps);
            overlayDeps.Complete();

            if (!GetRaycastResult(out Entity hitEntity, out RaycastHit hit))
            {
                m_HasLastCursor = false;
                // While actively dragging a Bezier handle on an overpass/bridge, project onto junction deck plane so drag never stalls over water/void
                if (Mode == EditMode.BendHandle && m_DraggingHandle != 0 && ActiveEntry != null &&
                    TryProjectMouseToPlane(ActiveEntry.Workspace.Center.Y, out Vec3 planeCursor))
                {
                    m_LastCursorXZ = planeCursor.XZ;
                    m_HasLastCursor = true;
                    UpdateBendHandle(planeCursor, false, leftHeld, leftReleased, overlay);
                    return inputDeps;
                }

                if (Mode == EditMode.PickJunction && ActiveEntry != null)
                    DrawSelectedJunctionContour(ActiveEntry, overlay);
                else if (ActiveEntry != null)
                    DrawWorkspaceGuides(ActiveEntry, overlay);
                return inputDeps;
            }

            var cursor = new Vec3(hit.m_HitPosition.x, hit.m_HitPosition.y, hit.m_HitPosition.z);
            m_LastCursorXZ = cursor.XZ;
            m_HasLastCursor = true;

            switch (Mode)
            {
                case EditMode.PickJunction:
                    UpdatePickJunction(hitEntity, hit.m_HitPosition, leftClick, overlay);
                    break;
                case EditMode.ConnectLine:
                    UpdateConnectLine(hitEntity, cursor, leftClick, overlay);
                    break;
                case EditMode.BendHandle:
                    UpdateBendHandle(cursor, leftClick, leftHeld, leftReleased, overlay);
                    break;
                case EditMode.RuleSegment:
                    UpdateRuleSegment(cursor, leftClick, leftHeld, leftReleased, overlay);
                    break;
                case EditMode.FillFace:
                    UpdateFillFace(cursor, leftClick, overlay);
                    break;
                case EditMode.PlaceSymbol:
                    UpdatePlaceSymbol(cursor, leftClick, overlay);
                    break;
            }

            return inputDeps;
        }

        private void HandleHotkeys()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Z)) Undo();
            else if (ctrl && Input.GetKeyDown(KeyCode.Y)) Redo();
            else if (!ctrl && Input.GetKeyDown(KeyCode.H) && ActiveEntry != null)
            {
                HideGuides = !HideGuides;
                StatusHint = HideGuides ? "已开启纯画线预览（隐藏全部锚点与辅助线，按 H 恢复）" : "已恢复显示锚点与辅助线";
                UiRevision++;
            }
            else if (!ctrl && Input.GetKeyDown(KeyCode.X) && ActiveEntry != null)
            {
                Mode = EditMode.RuleSegment;
                TrimEraseMode = true;
                PickExistingMode = false;
                m_PendingStartAnchorId = null;
                m_CorridorStartEdge = Entity.Null;
                StatusHint = "CAD 剪切删除模式（快捷键 X）：左键单击或划过切断删除，Shift+左键自由打断";
                UiRevision++;
            }

            if (Input.GetKeyDown(KeyCode.Delete) && ActiveEntry != null)
            {
                if ((Mode == EditMode.ConnectLine || Mode == EditMode.BendHandle || Mode == EditMode.RuleSegment) && !string.IsNullOrEmpty(SelectedCurveId))
                {
                    var entry = ActiveEntry;
                    if (SelectedStrokeCurveIds.Count > 1)
                    {
                        PushUndo(entry);
                        var doomed = new HashSet<string>(SelectedStrokeCurveIds);
                        entry.Workspace.RemoveCurves(c => doomed.Contains(c.Id));
                        DropMissingPendingStart(entry);
                        SelectedCurveId = "";
                        SelectedRuleId = "";
                        SelectedStrokeCurveIds.Clear();
                        AutoSelectedJustDrawn = false;
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        StatusHint = $"已删除连续涂装组（{doomed.Count} 段）";
                        UiRevision++;
                    }
                    else
                    {
                        MarkingCurve c = entry.Workspace.FindCurve(SelectedCurveId);
                        if (c != null && !c.IsBoundary)
                        {
                            PushUndo(entry);
                            entry.Workspace.RemoveCurves(x => x == c);
                            DropMissingPendingStart(entry);
                            SelectedCurveId = "";
                            SelectedRuleId = "";
                            SelectedStrokeCurveIds.Clear();
                            AutoSelectedJustDrawn = false;
                            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                            StatusHint = "已删除选中的标线/路缘";
                            UiRevision++;
                        }
                    }
                }
                else if (Mode == EditMode.FillFace && !string.IsNullOrEmpty(SelectedFillerId))
                {
                    var entry = ActiveEntry;
                    PushUndo(entry);
                    entry.Workspace.Fillers.RemoveAll(f => f.Id == SelectedFillerId);
                    SelectedFillerId = "";
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                    StatusHint = "已删除选中的导流填充区";
                    UiRevision++;
                }
                else if (Mode == EditMode.PlaceSymbol && !string.IsNullOrEmpty(SelectedSymbolId))
                {
                    var entry = ActiveEntry;
                    PushUndo(entry);
                    entry.Workspace.Symbols.RemoveAll(s => s.Id == SelectedSymbolId);
                    SelectedSymbolId = "";
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                    StatusHint = "已删除选中的箭头/文字";
                    UiRevision++;
                }
            }

            if (Input.GetKeyDown(KeyCode.LeftBracket))
            {
                if (Mode == EditMode.FillFace) { ActiveFillerAngleDeg = (ActiveFillerAngleDeg - 15f + 360f) % 360f; UiRevision++; }
                else if (Mode == EditMode.PlaceSymbol) { ActiveSymbolYawOffsetRad -= Mathf.Deg2Rad * 15f; UiRevision++; }
            }
            if (Input.GetKeyDown(KeyCode.RightBracket))
            {
                if (Mode == EditMode.FillFace) { ActiveFillerAngleDeg = (ActiveFillerAngleDeg + 15f) % 360f; UiRevision++; }
                else if (Mode == EditMode.PlaceSymbol) { ActiveSymbolYawOffsetRad += Mathf.Deg2Rad * 15f; UiRevision++; }
            }

            if (Mode == EditMode.FillFace && FreePolyFillMode && ActiveEntry != null)
            {
                if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && m_FreePolyPts.Count >= 3)
                    CommitFreePolyFiller();
                else if (Input.GetKeyDown(KeyCode.Backspace) && m_FreePolyPts.Count > 0)
                    PopFreePolyPoint();
            }
        }

        public void PopFreePolyPoint()
        {
            if (m_FreePolyPts.Count == 0) return;
            m_FreePolyPts.RemoveAt(m_FreePolyPts.Count - 1);
            StatusHint = m_FreePolyPts.Count > 0 ? $"已撤回上一点（当前 {m_FreePolyPts.Count} 个顶点）" : "自由多边形填充：单击放置第 1 个顶点";
            UiRevision++;
        }

        public void ClearFreePolyPoints()
        {
            if (m_FreePolyPts.Count == 0) return;
            m_FreePolyPts.Clear();
            StatusHint = "已清空当前多边形顶点，可重新点选";
            UiRevision++;
        }

        public bool CommitFreePolyFiller()
        {
            var entry = ActiveEntry;
            if (entry == null || m_FreePolyPts.Count < 3) return false;
            var clean = FillerMeshGenerator.CleanCCW(m_FreePolyPts);
            if (clean.Count < 3 || PlanarTopology.SignedArea(clean) < 0.05f)
            {
                StatusHint = "多边形面积过小或顶点共线，请再点选构成有效区域";
                return false;
            }
            Vec2 sum = Vec2.Zero;
            for (int i = 0; i < clean.Count; i++) sum += clean[i];
            Vec2 seed = sum * (1f / clean.Count);

            PushUndo(entry);
            var filler = new AreaFiller
            {
                Id = NextId(entry.Workspace, "f"),
                Kind = ActiveFillerKind,
                Color = ActiveFillerColor,
                BorderColor = ActiveFillerBorderColor,
                DrawBorder = ActiveFillerBorder,
                BorderWidth = ActiveFillerBorderWidth,
                StripeWidth = ActiveFillerStripeWidth,
                StripeSpacing = ActiveFillerStripeSpacing,
                AngleDeg = ActiveFillerAngleDeg,
                HeightOffset = ActiveFillerHeightOffset,
                Layer = ActiveFillerKind == FillerKind.Solid ? 0 : 1,
                SeedPoint = seed
            };
            filler.FallbackPolygon.AddRange(clean);
            entry.Workspace.Fillers.Add(filler);
            SelectedFillerId = filler.Id;
            m_FreePolyPts.Clear();
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            StatusHint = $"已完成自由多边形填充（{clean.Count} 个顶点，面积 {PlanarTopology.SignedArea(clean):0.1} m²）！左侧滑块可实时微调";
            UiRevision++;
            return true;
        }

        private void HandleRightClick()
        {
            // Right-click progressively steps back / deselects and NEVER closes the panel (close with X, Esc, or toolbar button),
            // matching CS2-TrafficToolbox's WasReleasedThisFrame() camera-safe right-click convention.
            if (Mode == EditMode.FillFace && m_FreePolyPts.Count > 0)
            {
                if (m_FreePolyPts.Count >= 3)
                    CommitFreePolyFiller();
                else
                    PopFreePolyPoint();
                return;
            }
            if (m_DraggingHandle != 0)
            {
                m_DraggingHandle = 0;
                return;
            }
            if (m_CorridorStartEdge != Entity.Null)
            {
                m_CorridorStartEdge = Entity.Null;
                m_CorridorStartAnchorId = null;
                StatusHint = "已取消连续跟线起点";
                UiRevision++;
                return;
            }
            if (m_PendingStartAnchorId != null)
            {
                m_PendingStartAnchorId = null;
                StatusHint = "已取消当前连线起点";
                UiRevision++;
                return;
            }
            if (PickExistingMode)
            {
                PickExistingMode = false;
                StatusHint = "已退出点选标线模式，回到画线状态";
                UiRevision++;
                return;
            }
            if (Mode == EditMode.PickJunction && ActiveEntry != null)
            {
                Mode = EditMode.ConnectLine;
                StatusHint = "已退出扩选模式，返回画线";
                UiRevision++;
                return;
            }
            if (!string.IsNullOrEmpty(SelectedCurveId))
            {
                SelectedCurveId = "";
                SelectedRuleId = "";
                SelectedStrokeCurveIds.Clear();
                AutoSelectedJustDrawn = false;
                StatusHint = "已取消选中当前标线";
                UiRevision++;
                return;
            }
            if (!string.IsNullOrEmpty(SelectedFillerId))
            {
                SelectedFillerId = "";
                StatusHint = "已取消选中当前填充";
                UiRevision++;
                return;
            }
            if (!string.IsNullOrEmpty(SelectedSymbolId))
            {
                SelectedSymbolId = "";
                StatusHint = "已取消选中当前字标";
                UiRevision++;
                return;
            }
            if (ActiveEntry != null && Mode != EditMode.ConnectLine && Mode != EditMode.PickJunction)
            {
                Mode = EditMode.ConnectLine;
                StatusHint = "已返回画线模式";
                UiRevision++;
                return;
            }
            if (ActiveEntry != null)
            {
                DeselectJunction();
                StatusHint = "已放开当前区域，左键可另选路口/路段（关闭面板请按 Esc 或点 ×）";
                UiRevision++;
            }
            // With nothing selected, right-click intentionally does nothing (close with X / Esc / toolbar button).
        }

        // -------------------- Mode 0: Pick Junction / Roundabout / Road Segment --------------------

        private void UpdatePickJunction(Entity hitEntity, float3 hitPos, bool click, OverlayRenderSystem.Buffer overlay)
        {
            var curEntry = ActiveEntry;
            if (curEntry != null && curEntry.Workspace != null)
                DrawSelectedJunctionContour(curEntry, overlay);

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            Entity hitEdge = ResolveRoadEdgeForCorridor(hitEntity, new Vec3(hitPos.x, hitPos.y, hitPos.z), null, null);
            Entity node = ResolveRoadNode(hitEntity, hitPos, out float nodeDist);
            bool trueIntersection = node != Entity.Null && JunctionExtractor.IsTrueIntersectionNode(EntityManager, node);
            float transSpan = 0f;
            Vec3 transCenter = Vec3.Zero;
            bool transitionNode = node != Entity.Null && !trueIntersection &&
                JunctionExtractor.IsEditableTransitionNode(EntityManager, node, out transSpan, out transCenter);
            if (transitionNode)
            {
                float dVis = math.distance(new float2(transCenter.X, transCenter.Z), hitPos.xz);
                if (dVis < nodeDist) nodeDist = dVis;
            }
            bool editableNode = trueIntersection || transitionNode;
            float nodePickRadius = trueIntersection ? 10.5f : Math.Max(7.5f, Math.Min(24f, transSpan * 0.62f));

            // Determine whether to pick a road segment (Edge) or a junction/transition (Node) based on PickTargetFilter
            bool pickEdge = false;
            if (PickTargetFilter == 2)
                pickEdge = hitEdge != Entity.Null;
            else if (PickTargetFilter == 1)
                pickEdge = false;
            else
            {
                // Auto mode:
                // - When Shift is held with an active road-segment AND hovering a junction node within pick radius -> allow promoting to Hybrid!
                // - When Shift is held with an active junction/hybrid AND hovering an adjacent road edge outside node core -> allow absorbing edge into Hybrid!
                if (shift && curEntry != null && curEntry.Workspace != null)
                {
                    if (curEntry.Workspace.IsRoadSegment && editableNode && nodeDist <= nodePickRadius)
                        pickEdge = false;
                    else if (!curEntry.Workspace.IsRoadSegment && hitEdge != Entity.Null && (!editableNode || nodeDist > nodePickRadius))
                        pickEdge = true;
                    else if (curEntry.Workspace.IsRoadSegment && hitEdge != Entity.Null)
                        pickEdge = true;
                    else if (hitEdge != Entity.Null && (!editableNode || nodeDist > nodePickRadius))
                        pickEdge = true;
                }
                else if (hitEdge != Entity.Null && (!editableNode || nodeDist > nodePickRadius))
                {
                    pickEdge = true;
                }
            }

            if (pickEdge && hitEdge != Entity.Null)
            {
                // Hybrid Shift-attach: active entry is a junction/hybrid (Nodes > 0) and user Shift-clicks an adjacent road edge!
                if (shift && curEntry != null && curEntry.Workspace != null && !curEntry.Workspace.IsRoadSegment && curEntry.Nodes.Count > 0)
                {
                    var nextEdges = new List<Entity>(curEntry.Edges);
                    bool removing = nextEdges.Contains(hitEdge);
                    if (removing) nextEdges.Remove(hitEdge);
                    else nextEdges.Add(hitEdge);

                    var hybridCol = new Color(0.85f, 0.35f, 1.0f, 0.94f);
                    for (int i = 0; i < nextEdges.Count; i++)
                        DrawEdgeOutlineOverlay(overlay, nextEdges[i], hybridCol, 0.38f);
                    if (removing)
                        DrawEdgeOutlineOverlay(overlay, hitEdge, new Color(1f, 0.35f, 0.35f, 0.92f), 0.38f);

                    StatusHint = removing
                        ? $"Shift+左键从联合选区移除此路段（剩余 {nextEdges.Count} 段）"
                        : $"Shift+左键将此路段并入当前路口联合编辑（{curEntry.Nodes.Count} 路口 + {nextEdges.Count} 段，跨接缝连续画线与填充）";

                    if (click)
                    {
                        var render = JunctionRenderSystem.Instance;
                        if (render != null && render.ExpandHybridForEntry(curEntry, curEntry.Nodes, nextEdges))
                        {
                            ActiveKey = curEntry.Key;
                            // Remove any untouched standalone empty single-edge stub matching hitEdge
                            if (!removing)
                                RemoveEmptyStandaloneEdgeEntry(render, hitEdge, curEntry.Key);
                            StatusHint = curEntry.Edges.Count > 0
                                ? $"已合并为联合区域（{curEntry.Nodes.Count} 路口 + {curEntry.Edges.Count} 段道路）— 右键或点「完成扩选」开始跨区画线"
                                : "已恢复为单路口选区";
                            UiRevision++;
                        }
                    }
                    return;
                }

                List<Entity> edges = shift && curEntry?.Workspace?.IsRoadSegment == true
                    ? BuildModifiedCluster(curEntry.Edges, hitEdge)
                    : new List<Entity> { hitEdge };

                var hoverCol = new Color(0.22f, 0.90f, 0.98f, 0.88f);
                for (int i = 0; i < edges.Count; i++)
                    DrawEdgeOutlineOverlay(overlay, edges[i], hoverCol, 0.36f);

                StatusHint = edges.Count > 1
                    ? $"检测到连续路段/高架组合（{edges.Count} 段）— 左键选定"
                    : "检测到普通路段/高架桥 — 左键选定（Shift+左键可串选相邻路段或合并路口）";

                if (click)
                {
                    var prevEntry = curEntry;
                    var entry = JunctionRenderSystem.Instance?.GetOrCreateForEdges(edges);
                    if (entry != null)
                    {
                        // If user Shift-chained an untouched single edge into a multi-edge chain, clean up the empty single-edge entry
                        if (shift && prevEntry != null && prevEntry != entry && prevEntry.Workspace != null && prevEntry.Workspace.IsRoadSegment &&
                            prevEntry.Workspace.Fillers.Count == 0 && prevEntry.Workspace.Symbols.Count == 0 &&
                            !prevEntry.Workspace.Curves.Exists(c => !c.IsBoundary || c.Rules.Count > 0))
                        {
                            JunctionRenderSystem.Instance.RemoveEntry(prevEntry.Key);
                        }
                        ActiveKey = entry.Key;
                        JunctionRenderSystem.Instance.RequestRoadCheck(entry, 1);
                        SelectedCurveId = "";
                        SelectedRuleId = "";
                        SelectedFillerId = "";
                        SelectedSymbolId = "";
                        if (!shift) Mode = EditMode.ConnectLine;
                        StatusHint = $"已选定路段/高架（{entry.Edges.Count} 段道路，{entry.Workspace.LanePaths.Count} 条车道，{entry.Workspace.Anchors.Count} 个锚点）";
                        UiRevision++;
                    }
                }
                return;
            }

            if (node == Entity.Null)
            {
                StatusHint = curEntry != null
                    ? "扩选模式：Shift+左键合并相邻路段或路口（右键返回画线）"
                    : PickTargetFilter == 2
                        ? "仅选路段模式：将鼠标移到任意普通道路或高架桥段上左键选定（Shift+左键串选多段）"
                        : "将鼠标移到路口/环岛或道路中段上左键选定（Shift+左键可联合合并路口与相邻路段）";
                return;
            }

            // Hybrid Shift-promote: active entry is a Road Segment and user Shift-clicks an adjacent junction node!
            if (shift && curEntry != null && curEntry.Workspace != null && curEntry.Workspace.IsRoadSegment && curEntry.Edges.Count > 0)
            {
                var hybridCol = new Color(0.85f, 0.35f, 1.0f, 0.94f);
                float3 np = transitionNode
                    ? new float3(transCenter.X, transCenter.Y, transCenter.Z)
                    : EntityManager.GetComponentData<Node>(node).m_Position;
                DrawRingOverlay(overlay, np + new float3(0, 0.22f, 0), 8.0f, hybridCol, 0.38f);
                for (int i = 0; i < curEntry.Edges.Count; i++)
                    DrawEdgeOutlineOverlay(overlay, curEntry.Edges[i], hybridCol, 0.36f);
                StatusHint = $"Shift+左键将此路口并入当前 {curEntry.Edges.Count} 段道路形成联合编辑区";
                if (click)
                {
                    var render = JunctionRenderSystem.Instance;
                    var nextNodes = new List<Entity> { node };
                    if (render != null && render.ExpandHybridForEntry(curEntry, nextNodes, curEntry.Edges))
                    {
                        ActiveKey = curEntry.Key;
                        StatusHint = $"已合并为联合区域（{curEntry.Nodes.Count} 路口 + {curEntry.Edges.Count} 段道路）— 右键或点「完成扩选」开始跨区画线";
                        UiRevision++;
                    }
                }
                return;
            }

            List<Entity> cluster = shift && curEntry != null && curEntry.Workspace != null && !curEntry.Workspace.IsRoadSegment
                ? BuildModifiedCluster(curEntry.Nodes, node)
                : JunctionExtractor.DetectRoundaboutCluster(EntityManager, node);

            // Draw clean hollow ring highlight over hovered candidate node(s) so road markings underneath stay visible
            var nodeHoverCol = new Color(0.22f, 0.90f, 0.98f, 0.85f);
            for (int i = 0; i < cluster.Count; i++)
            {
                if (!EntityManager.TryGetComponent(cluster[i], out Node clusterNode)) continue;
                float3 p = transitionNode && cluster.Count == 1
                    ? new float3(transCenter.X, transCenter.Y, transCenter.Z)
                    : clusterNode.m_Position;
                float r = EntityManager.TryGetComponent(cluster[i], out Roundabout rb)
                    ? math.max(8f, rb.m_Radius)
                    : (transitionNode && cluster.Count == 1 ? Math.Max(7.5f, transSpan * 0.50f) : 7.5f);
                DrawRingOverlay(overlay, p + new float3(0, 0.22f, 0), r, nodeHoverCol, 0.35f);
            }

            bool isVanillaRb = cluster.Count == 1 && EntityManager.HasComponent<Roundabout>(node);
            StatusHint = cluster.Count > 1
                ? $"检测到多节点环岛/组合路口（{cluster.Count} 个节点）— 左键选定"
                : isVanillaRb
                    ? "检测到原版单节点环岛 — 左键选定"
                    : transitionNode
                        ? $"检测到变宽/拉伸过渡节点（跨度 {transSpan:0.0}m）— 左键选定（支持曲边连线与导流填充）"
                        : "检测到路口节点 — 左键选定（点右上「+扩选」可 Shift+左键合并相邻路段）";

            if (click)
            {
                if (shift && curEntry != null && curEntry.Workspace != null && !curEntry.Workspace.IsRoadSegment && curEntry.Edges.Count > 0)
                {
                    if (JunctionRenderSystem.Instance?.ExpandHybridForEntry(curEntry, cluster, curEntry.Edges) == true)
                    {
                        ActiveKey = curEntry.Key;
                        StatusHint = $"已更新联合区域（{curEntry.Nodes.Count} 路口 + {curEntry.Edges.Count} 段道路）";
                        UiRevision++;
                    }
                    return;
                }
                var entry = JunctionRenderSystem.Instance?.GetOrCreateForNodes(cluster);
                if (entry != null)
                {
                    ActiveKey = entry.Key;
                    JunctionRenderSystem.Instance.RequestRoadCheck(entry, 1);
                    SelectedCurveId = "";
                    SelectedRuleId = "";
                    SelectedFillerId = "";
                    SelectedSymbolId = "";
                    if (!shift) Mode = EditMode.ConnectLine;
                    StatusHint = $"已选定路口（{entry.Workspace.Arms.Count} 条接入道路，{entry.Workspace.Anchors.Count} 个锚点）";
                    UiRevision++;
                }
            }
        }

        private void DrawEdgeOutlineOverlay(OverlayRenderSystem.Buffer overlay, Entity edge, Color color, float width)
        {
            if (!EntityManager.TryGetComponent(edge, out EdgeGeometry eg)) return;
            foreach (Segment seg in new[] { eg.m_Start, eg.m_End })
            {
                if (seg.m_Length.x < 0.05f && seg.m_Length.y < 0.05f) continue;
                DrawRawBezier(overlay, seg.m_Left, color, width);
                DrawRawBezier(overlay, seg.m_Right, color, width);
            }
        }

        private static void DrawRawBezier(OverlayRenderSystem.Buffer overlay, in Bezier4x3 b, Color color, float width)
        {
            const int steps = 12;
            float3 prev = MathUtils.Position(b, 0f) + new float3(0f, 0.18f, 0f);
            for (int i = 1; i <= steps; i++)
            {
                float3 cur = MathUtils.Position(b, i / (float)steps) + new float3(0f, 0.18f, 0f);
                overlay.DrawLine(color, new Line3.Segment(prev, cur), width);
                prev = cur;
            }
        }

        private static void RemoveEmptyStandaloneEdgeEntry(JunctionRenderSystem render, Entity edge, string keepKey)
        {
            string doomed = null;
            foreach (var kv in render.Entries)
            {
                var e = kv.Value;
                if (e == null || e.Key == keepKey || e.Workspace == null || !e.Workspace.IsRoadSegment) continue;
                if (e.Edges.Count == 1 && e.Edges[0] == edge &&
                    e.Workspace.Fillers.Count == 0 && e.Workspace.Symbols.Count == 0 &&
                    !e.Workspace.Curves.Exists(c => !c.IsBoundary || c.Rules.Count > 0))
                {
                    doomed = e.Key;
                    break;
                }
            }
            if (!string.IsNullOrEmpty(doomed))
                render.RemoveEntry(doomed);
        }

        private List<Entity> BuildModifiedCluster(List<Entity> existing, Entity toggleEntity)
        {
            var next = new List<Entity>(existing);
            if (next.Contains(toggleEntity))
            {
                if (next.Count > 1) next.Remove(toggleEntity);
            }
            else
            {
                next.Add(toggleEntity);
            }
            return next;
        }

        private Entity ResolveRoadNode(Entity hit, float3 pos, out float nearestDist)
        {
            nearestDist = float.MaxValue;
            if (JunctionExtractor.IsRoadNode(EntityManager, hit))
            {
                nearestDist = math.distance(EntityManager.GetComponentData<Node>(hit).m_Position.xz, pos.xz);
                return hit;
            }
            if (EntityManager.Exists(hit) && EntityManager.TryGetComponent(hit, out Edge edge))
            {
                Entity best = Entity.Null;
                float nearest = 42f;
                foreach (Entity n in new[] { edge.m_Start, edge.m_End })
                {
                    if (!JunctionExtractor.IsRoadNode(EntityManager, n)) continue;
                    float d = math.distance(EntityManager.GetComponentData<Node>(n).m_Position.xz, pos.xz);
                    if (d < nearest) { nearest = d; best = n; }
                }
                nearestDist = nearest;
                return best;
            }
            return Entity.Null;
        }

        // -------------------- Mode 1: Connect Anchors & Continuous Road Corridor Brush --------------------

        private void UpdateConnectLine(Entity hitEntity, Vec3 cursor, bool click, OverlayRenderSystem.Buffer overlay)
        {
            var entry = ActiveEntry;
            if (entry == null) { Mode = EditMode.PickJunction; return; }
            JunctionWorkspace ws = entry.Workspace;

            DrawWorkspaceGuides(entry, overlay);

            JunctionAnchor hovered = FindNearestAnchor(ws, cursor.XZ, 1.35f, ShowSetbackAnchors);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            // Direct In-World Line Picking: toggle "点选路面标线" OR hold Alt+LeftClick anywhere on any painted curve!
            if ((PickExistingMode || (alt && string.IsNullOrEmpty(m_PendingStartAnchorId) && m_CorridorStartEdge == Entity.Null)))
            {
                UpdatePickExistingCurve(cursor, click, overlay);
                return;
            }

            if (hovered != null)
            {
                bool tightHover = hovered.Kind == AnchorKind.DoubleLineSub ||
                    (hovered.Kind == AnchorKind.LaneDivider && HasVisibleDoubleLineSub(ws, hovered.Id));
                float hovRad = tightHover ? 0.145f : 0.56f;
                float hovStroke = tightHover ? 0.036f : 0.09f;
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, hovered.Position, 0.055f), hovRad, new Color(1f, 0.95f, 0.2f, 1f), hovStroke);
            }

            // Continuous multi-segment corridor brush on regular roads & elevated highways!
            // Click start anywhere on a lane or road edge -> sweep mouse across 1..24 road segments -> click end to commit seamlessly!
            if (ws.IsRoadSegment && !shift && !ctrl && string.IsNullOrEmpty(m_PendingStartAnchorId))
            {
                if (UpdateRoadCorridorBrush(entry, hitEntity, cursor, hovered, click, overlay))
                    return;
            }

            // 1-Click Lane Painting fallback (for junctions/roundabouts with bound LanePaths)
            LanePathHint hoveredLane = null;
            if (string.IsNullOrEmpty(m_PendingStartAnchorId) && hovered == null && !shift && !ctrl &&
                IsFullLaneStyle(ActiveLineStyle.Kind) && ws.LanePaths.Count > 0)
            {
                float bestLaneDist = float.MaxValue;
                for (int i = 0; i < ws.LanePaths.Count; i++)
                {
                    LanePathHint lp = ws.LanePaths[i];
                    if (string.IsNullOrEmpty(lp.StartAnchorId) || string.IsNullOrEmpty(lp.EndAnchorId))
                        continue;
                    float t = lp.Curve.ClosestT(cursor.XZ, 24);
                    float d = Vec2.Distance(lp.Curve.EvaluateXZ(t), cursor.XZ);
                    float tol = Math.Max(1.25f, lp.Width * 0.52f);
                    if (d < tol && d < bestLaneDist)
                    {
                        bestLaneDist = d;
                        hoveredLane = lp;
                    }
                }
                if (hoveredLane != null)
                {
                    CubicBezier sub = hoveredLane.Curve.SubCurve(ActiveRuleFromT, ActiveRuleToT);
                    DrawStyledPreviewOverlay(overlay, entry.Surface, sub, ActiveLineStyle, hoveredLane.Width, 0f, 1f, direct3D: false);

                    StatusHint = "一键车道涂装：左键直接涂装此车道（选中下方曲线可微调起止裁剪范围与样式）";
                    if (click)
                    {
                        LineStyle laneStyle = ActiveLineStyle.Clone();
                        if (Math.Abs(laneStyle.CrosswalkLength - 3.2f) < 0.05f && hoveredLane.Width > 1.8f)
                            laneStyle.CrosswalkLength = hoveredLane.Width;
                        PushUndo(entry);
                        MarkingCurve painted = UpsertLaneCurve(ws, hoveredLane.StartAnchorId, hoveredLane.EndAnchorId, laneStyle, ActiveRuleFromT, ActiveRuleToT);
                        // Auto-select for live width/color/trim tweaking; switching to a different style kind auto-detaches so next line never overwrites this one!
                        SelectedCurveId = painted.Id;
                        SelectedRuleId = painted.Rules.Count > 0 ? painted.Rules[0].Id : "";
                        AutoSelectedJustDrawn = true;
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        StatusHint = "已完成该车道涂装：直接拖左侧滑块或改色可实时生效；切其他线型将自动开始画下一条";
                        UiRevision++;
                    }
                    return;
                }
            }

            // Live preview of Bezier being connected
            string previewSource = null;
            if (!string.IsNullOrEmpty(m_PendingStartAnchorId))
            {
                JunctionAnchor startA = ws.FindAnchor(m_PendingStartAnchorId);
                if (startA != null)
                {
                    float zs = GetOverlayZoomScale(startA.Position);
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, startA.Position, 0.06f), 0.56f * zs, new Color(0.2f, 1f, 0.4f, 1f), 0.09f * zs);
                    Vec3 targetPos = hovered != null ? hovered.Position : cursor;
                    bool sameArmMouth = hovered != null && startA.ArmIndex >= 0 && startA.ArmIndex == hovered.ArmIndex &&
                        startA.Kind != AnchorKind.Setback && hovered.Kind != AnchorKind.Setback;
                    Vec2 d0 = startA.InwardDir;
                    Vec2 d1 = hovered != null ? hovered.InwardDir : Vec2.Zero;
                    CubicBezier preview = (shift || sameArmMouth)
                        ? CubicBezier.Straight(startA.Position, targetPos)
                        : ws.ConnectAnchors(startA.Position, d0, targetPos, d1, 1f, 1f, out previewSource);
                    if (ActiveRuleFromT > 0.001f || ActiveRuleToT < 0.999f)
                    {
                        // The brush still carries a trim range: show the whole connection faintly and only the painted part in full
                        DrawBezierOverlay(overlay, entry.Surface, preview, new Color(0.22f, 1.0f, 0.52f, 0.22f), Math.Max(0.035f, 0.10f * zs));
                        preview = preview.SubCurve(ActiveRuleFromT, ActiveRuleToT);
                    }
                    DrawStyledPreviewOverlay(overlay, entry.Surface, preview, ActiveLineStyle, 0f, 0f, 1f, direct3D: false);
                }
            }

            StatusHint = string.IsNullOrEmpty(m_PendingStartAnchorId)
                ? (IsFullLaneStyle(ActiveLineStyle.Kind) && ws.IsRoadSegment
                    ? "首都高涂装模式：直接左键点击任意车道一键涂装，或点击锚点手动连线"
                    : "连线模式：点击起点锚点（Shift+点击放自由点，Ctrl+点击在线上加点）")
                : string.IsNullOrEmpty(previewSource)
                    ? "点击终点锚点完成直线连接（右键取消）"
                    : $"点击终点完成连线（当前拟合：{previewSource}；Shift 直线，右键取消）";

            if (!click) return;

            JunctionAnchor picked = hovered;
            if (picked == null && ctrl && TryFindNearestCurvePoint(ws, cursor.XZ, 1.5f, out MarkingCurve hostCurve, out float hostT))
            {
                PushUndo(entry);
                picked = new JunctionAnchor
                {
                    Id = NextId(ws, "cp"),
                    Kind = AnchorKind.CurvePoint,
                    ArmIndex = -1,
                    HostCurveId = hostCurve.Id,
                    HostT = hostT,
                    Position = hostCurve.Geometry.Evaluate(hostT),
                    InwardDir = hostCurve.Geometry.TangentXZ(hostT)
                };
                ws.Anchors.Add(picked);
            }
            else if (picked == null && shift)
            {
                PushUndo(entry);
                float y = entry.Surface != null ? entry.Surface.SampleY(cursor.X, cursor.Z, cursor.Y) : cursor.Y;
                picked = new JunctionAnchor
                {
                    Id = NextId(ws, "fp"),
                    Kind = AnchorKind.FreePoint,
                    ArmIndex = -1,
                    Position = new Vec3(cursor.X, y, cursor.Z),
                    InwardDir = Vec2.Zero
                };
                ws.Anchors.Add(picked);
            }

            if (picked == null) return;

            if (string.IsNullOrEmpty(m_PendingStartAnchorId))
            {
                m_PendingStartAnchorId = picked.Id;
                SelectedCurveId = "";
                SelectedRuleId = "";
                StatusHint = "点击终点锚点完成 Bezier 连线（按住 Shift 画直线；右键取消）";
                UiRevision++;
                return;
            }

            if (picked.Id == m_PendingStartAnchorId) return;

            LineStyle drawStyle = ActiveLineStyle.Clone();
            if (drawStyle.Kind == LineStyleKind.None)
                drawStyle.Kind = LineStyleKind.Solid;

            // Avoid stacking a duplicate overlapping curve between the exact same two anchors: update existing instead
            MarkingCurve existingSame = ws.Curves.Find(c => !c.IsBoundary &&
                ((c.StartAnchorId == m_PendingStartAnchorId && c.EndAnchorId == picked.Id) ||
                 (c.StartAnchorId == picked.Id && c.EndAnchorId == m_PendingStartAnchorId)));

            PushUndo(entry);
            JunctionAnchor commitStart = ws.FindAnchor(m_PendingStartAnchorId);
            bool commitSameArm = commitStart != null && commitStart.ArmIndex >= 0 && commitStart.ArmIndex == picked.ArmIndex &&
                commitStart.Kind != AnchorKind.Setback && picked.Kind != AnchorKind.Setback;
            bool makeStraight = shift || commitSameArm;
            MarkingCurve committed;
            if (existingSame != null)
            {
                existingSame.IsStraight = makeStraight;
                if (existingSame.Rules.Count == 0)
                    existingSame.Rules.Add(new CurveRule { Id = NextId(ws, "r"), FromT = ActiveRuleFromT, ToT = ActiveRuleToT, Style = drawStyle });
                else
                {
                    existingSame.Rules[0].FromT = ActiveRuleFromT;
                    existingSame.Rules[0].ToT = ActiveRuleToT;
                    existingSame.Rules[0].Style = drawStyle;
                }
                committed = existingSame;
            }
            else
            {
                var curve = new MarkingCurve
                {
                    Id = NextId(ws, "c"),
                    StartAnchorId = m_PendingStartAnchorId,
                    EndAnchorId = picked.Id,
                    IsStraight = makeStraight
                };
                curve.Rules.Add(new CurveRule
                {
                    Id = NextId(ws, "r"),
                    FromT = ActiveRuleFromT,
                    ToT = ActiveRuleToT,
                    Style = drawStyle
                });
                ws.Curves.Add(curve);
                committed = curve;
            }
            // Auto-select for live width/gap/color/trim tweaking without green overlay; switching line kind auto-detaches!
            SelectedCurveId = committed.Id;
            SelectedRuleId = committed.Rules.Count > 0 ? committed.Rules[0].Id : "";
            SelectedStrokeCurveIds.Clear();
            SelectedStrokeCurveIds.Add(committed.Id);
            AutoSelectedJustDrawn = true;
            m_PendingStartAnchorId = null;
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
        }

        private Entity ResolveRoadEdgeForCorridor(Entity hit, Vec3 cursor, JunctionRenderSystem.JunctionEntry entry, JunctionAnchor hoveredAnchor)
        {
            if (JunctionExtractor.IsLiveRoadEdge(EntityManager, hit))
                return hit;
            if (hit != Entity.Null && EntityManager.Exists(hit) && EntityManager.TryGetBuffer(hit, true, out DynamicBuffer<ConnectedEdge> conn))
            {
                Entity best = Entity.Null;
                float bestD = float.MaxValue;
                for (int i = 0; i < conn.Length; i++)
                {
                    Entity e = conn[i].m_Edge;
                    if (!JunctionExtractor.IsLiveRoadEdge(EntityManager, e) || !EntityManager.TryGetComponent(e, out Curve ec))
                        continue;
                    var b = new CubicBezier(
                        new Vec3(ec.m_Bezier.a.x, ec.m_Bezier.a.y, ec.m_Bezier.a.z),
                        new Vec3(ec.m_Bezier.b.x, ec.m_Bezier.b.y, ec.m_Bezier.b.z),
                        new Vec3(ec.m_Bezier.c.x, ec.m_Bezier.c.y, ec.m_Bezier.c.z),
                        new Vec3(ec.m_Bezier.d.x, ec.m_Bezier.d.y, ec.m_Bezier.d.z));
                    float t = b.ClosestT(cursor.XZ, 16);
                    float d = Vec2.Distance(b.EvaluateXZ(t), cursor.XZ);
                    if (d < bestD) { bestD = d; best = e; }
                }
                if (best != Entity.Null) return best;
            }
            if (hoveredAnchor != null && hoveredAnchor.ArmIndex >= 0 && entry != null)
            {
                int idx = hoveredAnchor.ArmIndex / 2;
                if (idx >= 0 && idx < entry.Edges.Count && JunctionExtractor.IsLiveRoadEdge(EntityManager, entry.Edges[idx]))
                    return entry.Edges[idx];
            }
            return Entity.Null;
        }

        private bool UpdateRoadCorridorBrush(
            JunctionRenderSystem.JunctionEntry entry,
            Entity hitEntity,
            Vec3 cursor,
            JunctionAnchor hovered,
            bool click,
            OverlayRenderSystem.Buffer overlay)
        {
            JunctionWorkspace ws = entry.Workspace;
            bool fullLane = IsFullLaneStyle(ActiveLineStyle.Kind);

            // Stage 1: Pick start point anywhere on the road/lane/anchor
            if (m_CorridorStartEdge == Entity.Null)
            {
                Entity hoverEdge = ResolveRoadEdgeForCorridor(hitEntity, cursor, entry, hovered);
                if (hoverEdge == Entity.Null) return false;

                Vec3 startPos = cursor;
                bool trackCenter = fullLane;
                float snapLaneW = 3.2f;

                if (hovered != null)
                {
                    startPos = hovered.Position;
                    trackCenter = fullLane || hovered.Kind == AnchorKind.LaneCenter;
                }
                else if (fullLane && JunctionExtractor.BuildCorridorTrace(EntityManager, hoverEdge, cursor, hoverEdge, cursor, true, out var probe) && probe.Count > 0)
                {
                    CubicBezier lc = probe[0].FullCurve;
                    float t = lc.ClosestT(cursor.XZ, 24);
                    startPos = lc.Evaluate(t);
                    snapLaneW = probe[0].LaneWidth;
                    var spec0 = LineMeshGenerator.ComputePreviewSpec(ActiveLineStyle, snapLaneW, 0f, 0f);
                    Vec2 rightAxis = lc.TangentXZ(t).Right();
                    float leftOff = spec0.HasSideRails ? spec0.Rail1StartOff : -snapLaneW * 0.5f;
                    float rightOff = spec0.HasSecondRail ? spec0.Rail2StartOff : snapLaneW * 0.5f;
                    float3 pL = new float3(startPos.X + rightAxis.X * leftOff, startPos.Y + 0.10f, startPos.Z + rightAxis.Z * leftOff);
                    float3 pR = new float3(startPos.X + rightAxis.X * rightOff, startPos.Y + 0.10f, startPos.Z + rightAxis.Z * rightOff);
                    overlay.DrawLine(new Color(0.20f, 1.0f, 0.55f, 0.95f), new Line3.Segment(pL, pR), 0.18f);
                }

                float zs0 = GetOverlayZoomScale(startPos);
                DrawRingOverlay(overlay, new float3(startPos.X, startPos.Y + 0.10f, startPos.Z), 0.52f * zs0, new Color(0.20f, 1.0f, 0.50f, 0.98f), Math.Max(0.018f, 0.09f * zs0));
                StatusHint = fullLane
                    ? "连续跟线涂装：在任意车道点一下定起点，往哪拉就画到哪（可跨多段高架/弯道）"
                    : "连续跟线画线：点任意边线/护栏锚点定起点，沿道路拉到任意位置左键落笔（按住 Shift 可任意两点直连）";

                if (click)
                {
                    m_CorridorStartEdge = hoverEdge;
                    m_CorridorStartPos = startPos;
                    m_CorridorTrackLaneCenter = trackCenter;
                    m_CorridorStartAnchorId = hovered != null ? hovered.Id : null;
                    m_CorridorLastEndEdge = hoverEdge;
                    StatusHint = "已定起点 — 沿道路拖动鼠标（可跨越多段高架与弯道），左键落笔，右键取消";
                    UiRevision++;
                }
                return true;
            }

            // Stage 2: Live corridor tracking from start point to cursor across 1..24 road segments!
            float zsStart = GetOverlayZoomScale(m_CorridorStartPos);
            DrawRingOverlay(overlay, new float3(m_CorridorStartPos.X, m_CorridorStartPos.Y + 0.12f, m_CorridorStartPos.Z), 0.54f * zsStart, new Color(0.20f, 1.0f, 0.45f, 1f), Math.Max(0.018f, 0.09f * zsStart));

            bool shiftDirect = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool isShoulderBrush = ActiveLineStyle.Kind == LineStyleKind.ShutoShoulderHatch;
            JunctionAnchor startAnchor = !string.IsNullOrEmpty(m_CorridorStartAnchorId) ? ws.FindAnchor(m_CorridorStartAnchorId) : null;
            bool sameSeam = startAnchor != null && hovered != null && hovered.Id != startAnchor.Id &&
                            startAnchor.ArmIndex >= 0 && startAnchor.ArmIndex == hovered.ArmIndex &&
                            startAnchor.Kind != AnchorKind.Setback && hovered.Kind != AnchorKind.Setback;
            bool closeCrossAnchor = !fullLane && !isShoulderBrush && startAnchor != null && hovered != null &&
                                    hovered.Id != startAnchor.Id &&
                                    Vec3.DistanceXZ(startAnchor.Position, hovered.Position) <= 5.0f;

            // Direct anchor-to-anchor / Shift point-to-point straight line (fixes connecting close V-nose dots & diagonal gore lines in Road Segment mode!)
            if (shiftDirect || sameSeam || closeCrossAnchor)
            {
                Vec3 pA = startAnchor != null ? startAnchor.Position : m_CorridorStartPos;
                Vec3 pB = hovered != null ? hovered.Position : cursor;
                if (Vec3.DistanceXZ(pA, pB) > 0.08f)
                {
                    float zsEnd = GetOverlayZoomScale(pB);
                    CubicBezier straight = CubicBezier.Straight(pA, pB);
                    DrawStyledPreviewOverlay(overlay, entry.Surface, straight, ActiveLineStyle, 0f, 0f, 1f, direct3D: false);
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, pB, 0.06f), 0.48f * zsEnd, new Color(1f, 0.92f, 0.25f, 1f), Math.Max(0.018f, 0.085f * zsEnd));
                    StatusHint = shiftDirect
                        ? "Shift 任意两点直线连接：左键完成直连（支持跨匝道/分流尖角，右键取消）"
                        : sameSeam
                            ? "同端面直线连接：左键完成横向标线（右键取消）"
                            : "近距锚点直连：左键连接这两枚端点（如需沿路拉线请移开光标，右键取消）";

                    if (click)
                    {
                        LineStyle drawStyle = ActiveLineStyle.Clone();
                        if (drawStyle.Kind == LineStyleKind.None) drawStyle.Kind = LineStyleKind.Solid;
                        PushUndo(entry);

                        string idA = startAnchor != null ? startAnchor.Id : null;
                        if (string.IsNullOrEmpty(idA))
                        {
                            var fa = new JunctionAnchor { Id = NextId(ws, "fp"), Kind = AnchorKind.FreePoint, ArmIndex = -1, Position = pA, DefaultPosition = pA };
                            ws.Anchors.Add(fa);
                            idA = fa.Id;
                        }
                        string idB = hovered != null ? hovered.Id : null;
                        if (string.IsNullOrEmpty(idB))
                        {
                            var fb = new JunctionAnchor { Id = NextId(ws, "fp"), Kind = AnchorKind.FreePoint, ArmIndex = -1, Position = pB, DefaultPosition = pB };
                            ws.Anchors.Add(fb);
                            idB = fb.Id;
                        }

                        var curve = new MarkingCurve
                        {
                            Id = NextId(ws, "c"),
                            StartAnchorId = idA,
                            EndAnchorId = idB,
                            IsStraight = true
                        };
                        curve.Rules.Add(new CurveRule { Id = NextId(ws, "r"), FromT = 0f, ToT = 1f, Style = drawStyle });
                        ws.Curves.Add(curve);
                        SelectedCurveId = curve.Id;
                        SelectedRuleId = curve.Rules[0].Id;
                        SelectedStrokeCurveIds.Clear();
                        SelectedStrokeCurveIds.Add(curve.Id);
                        AutoSelectedJustDrawn = true;
                        m_CorridorStartEdge = Entity.Null;
                        m_CorridorStartAnchorId = null;
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        UiRevision++;
                    }
                    return true;
                }
            }

            Entity endEdge = ResolveRoadEdgeForCorridor(hitEntity, cursor, entry, hovered);
            if (endEdge == Entity.Null) endEdge = m_CorridorLastEndEdge;
            if (endEdge == Entity.Null) endEdge = m_CorridorStartEdge;

            Vec3 targetEndPos = hovered != null ? hovered.Position : cursor;
            if (!JunctionExtractor.BuildCorridorTrace(EntityManager, m_CorridorStartEdge, m_CorridorStartPos, endEdge, targetEndPos, m_CorridorTrackLaneCenter, out var steps) ||
                steps.Count == 0)
            {
                // Keep showing last valid edge if cursor briefly strays onto an unconnected side road
                if (m_CorridorLastEndEdge != Entity.Null && m_CorridorLastEndEdge != endEdge)
                    JunctionExtractor.BuildCorridorTrace(EntityManager, m_CorridorStartEdge, m_CorridorStartPos, m_CorridorLastEndEdge, targetEndPos, m_CorridorTrackLaneCenter, out steps);
                if (steps == null || steps.Count == 0)
                {
                    StatusHint = "请将鼠标沿相连道路移动（当前路段未与起点连通；右键取消）";
                    return true;
                }
            }
            else
            {
                m_CorridorLastEndEdge = endEdge;
            }

            // If user explicitly points at a specific target anchor across a road-width/median transition (e.g. 8-lane median -> 6-lane double-yellow)
            // and automatic rail propagation drifted onto a different lane (> 0.65m away), honor the user's exact hovered anchor with a smooth C1 curve!
            Vec3 traceEndTip = steps[steps.Count - 1].PreviewSubCurve.D;
            if (!fullLane && !isShoulderBrush && startAnchor != null && hovered != null && hovered.Id != startAnchor.Id &&
                steps.Count <= 3 && Vec2.Distance(traceEndTip.XZ, hovered.Position.XZ) > 0.65f &&
                Vec3.DistanceXZ(startAnchor.Position, hovered.Position) > 0.25f)
            {
                Vec2 chord = (hovered.Position.XZ - startAnchor.Position.XZ).Normalized();
                Vec2 dirA = startAnchor.InwardDir.LengthSq > 1e-4f
                    ? (Vec2.Dot(startAnchor.InwardDir, chord) >= 0f ? startAnchor.InwardDir : -startAnchor.InwardDir)
                    : chord;
                Vec2 dirB = hovered.InwardDir.LengthSq > 1e-4f
                    ? (Vec2.Dot(hovered.InwardDir, -chord) >= 0f ? hovered.InwardDir : -hovered.InwardDir)
                    : -chord;
                CubicBezier smoothTrans = CubicBezier.Connect(startAnchor.Position, dirA.Normalized(), hovered.Position, dirB.Normalized());

                float zsEnd = GetOverlayZoomScale(hovered.Position);
                DrawStyledPreviewOverlay(overlay, entry.Surface, smoothTrans, ActiveLineStyle, 0f, 0f, 1f, direct3D: false);
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, hovered.Position, 0.06f), 0.52f * zsEnd, new Color(1.0f, 0.92f, 0.25f, 1f), Math.Max(0.018f, 0.09f * zsEnd));
                StatusHint = "跨车道平滑过渡连接：左键落笔精确连接这两枚锚点（按住 Shift 拉直线，右键取消）";

                if (click)
                {
                    LineStyle drawStyle = ActiveLineStyle.Clone();
                    if (drawStyle.Kind == LineStyleKind.None) drawStyle.Kind = LineStyleKind.Solid;
                    PushUndo(entry);
                    var curve = new MarkingCurve
                    {
                        Id = NextId(ws, "c"),
                        StartAnchorId = startAnchor.Id,
                        EndAnchorId = hovered.Id,
                        IsStraight = false,
                        UseFixedGeometry = true,
                        Geometry = smoothTrans
                    };
                    curve.Rules.Add(new CurveRule { Id = NextId(ws, "r"), FromT = 0f, ToT = 1f, Style = drawStyle });
                    ws.Curves.Add(curve);
                    SelectedCurveId = curve.Id;
                    SelectedRuleId = curve.Rules[0].Id;
                    SelectedStrokeCurveIds.Clear();
                    SelectedStrokeCurveIds.Add(curve.Id);
                    AutoSelectedJustDrawn = true;
                    m_CorridorStartEdge = Entity.Null;
                    m_CorridorStartAnchorId = null;
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                    UiRevision++;
                }
                return true;
            }

            // Draw glowing 60fps 3D preview across ALL traversed segments, faithfully reflecting live width, end taper, lateral offset, double gap & flip!
            var stepLens = new float[steps.Count];
            float totalLen = 0f;
            for (int i = 0; i < steps.Count; i++)
            {
                stepLens[i] = Math.Max(0.05f, steps[i].PreviewSubCurve.EstimateLengthXZ(16));
                totalLen += stepLens[i];
            }
            float accLen = 0f;
            for (int i = 0; i < steps.Count; i++)
            {
                float u0 = totalLen > 0.1f ? accLen / totalLen : 0f;
                float u1 = totalLen > 0.1f ? (accLen + stepLens[i]) / totalLen : 1f;
                DrawStyledPreviewOverlay(overlay, null, steps[i].PreviewSubCurve, ActiveLineStyle, steps[i].LaneWidth, u0, u1, direct3D: true);
                accLen += stepLens[i];
            }

            Vec3 endTip = steps[steps.Count - 1].PreviewSubCurve.D;
            float zsTip = GetOverlayZoomScale(endTip);
            DrawRingOverlay(overlay, new float3(endTip.X, endTip.Y + 0.12f, endTip.Z), 0.52f * zsTip, new Color(1.0f, 0.92f, 0.25f, 1f), Math.Max(0.018f, 0.09f * zsTip));
            StatusHint = $"连续跟线涂装：已跟进 {steps.Count} 段道路（约 {totalLen:0} m）— 左键落笔（按住 Shift 任意直连，右键取消）";

            if (!click) return true;

            // Commit the entire continuous corridor using exact CS2 EdgeGeometry half-beziers + C1 bridges (0.0mm fidelity)!
            var stepEdges = new List<Entity>(steps.Count);
            for (int i = 0; i < steps.Count; i++)
                if (!stepEdges.Contains(steps[i].Edge)) stepEdges.Add(steps[i].Edge);

            if (!JunctionRenderSystem.Instance.ExpandEdgesForEntry(entry, stepEdges))
                return true;
            ActiveKey = entry.Key;
            ws = entry.Workspace;

            PushUndo(entry);
            SelectedStrokeCurveIds.Clear();
            string strokeGroupId = NextId(ws, "sg");
            LineStyle baseStyle = ActiveLineStyle.Clone();
            if (baseStyle.Kind == LineStyleKind.None) baseStyle.Kind = LineStyleKind.Solid;

            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                LineStyle segStyle = baseStyle.Clone();
                if (fullLane && baseStyle.EndLaneWidth <= 0.05f && Math.Abs(segStyle.CrosswalkLength - 3.2f) < 0.05f && step.LaneWidth > 1.8f)
                    segStyle.CrosswalkLength = step.LaneWidth;

                var curve = new MarkingCurve
                {
                    Id = NextId(ws, "c"),
                    UseFixedGeometry = true,
                    StrokeGroupId = strokeGroupId,
                    Geometry = step.FullCurve
                };
                curve.Rules.Add(new CurveRule
                {
                    Id = NextId(ws, "r"),
                    FromT = step.FromT,
                    ToT = step.ToT,
                    Style = segStyle
                });
                ws.Curves.Add(curve);
                SelectedStrokeCurveIds.Add(curve.Id);
            }

            if (SelectedStrokeCurveIds.Count > 1 && (baseStyle.EndLaneWidth > 0.05f || Math.Abs(baseStyle.LateralOffset) > 1e-4f))
                ApplyStyleToStrokeGroup(ws, SelectedStrokeCurveIds, baseStyle);

            if (SelectedStrokeCurveIds.Count > 0)
            {
                MarkingCurve first = ws.FindCurve(SelectedStrokeCurveIds[0]);
                SelectedCurveId = first != null ? first.Id : "";
                SelectedRuleId = first != null && first.Rules.Count > 0 ? first.Rules[0].Id : "";
                AutoSelectedJustDrawn = true;
                StatusHint = $"已完成连续涂装（{stepEdges.Count} 段道路，约 {totalLen:0} m）！直接调左侧宽/色/间距整条同步生效";
            }

            m_CorridorStartEdge = Entity.Null;
            m_CorridorStartAnchorId = null;
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
            return true;
        }

        private void UpdatePickExistingCurve(Vec3 cursor, bool click, OverlayRenderSystem.Buffer overlay)
        {
            var render = JunctionRenderSystem.Instance;
            if (render == null) return;

            JunctionRenderSystem.JunctionEntry bestEntry = null;
            MarkingCurve bestCurve = null;
            CurveRule bestRule = null;
            float bestDist = float.MaxValue;

            foreach (var je in render.Entries.Values)
            {
                JunctionWorkspace jws = je?.Workspace;
                if (jws == null) continue;
                if (Math.Abs(jws.Center.Y - cursor.Y) > 18f) continue;
                if (Vec3.DistanceXZ(jws.Center, cursor) > jws.Radius + 40f) continue;

                for (int i = 0; i < jws.Curves.Count; i++)
                {
                    MarkingCurve c = jws.Curves[i];
                    if (c.IsBoundary || c.Rules.Count == 0) continue;

                    for (int ri = 0; ri < c.Rules.Count; ri++)
                    {
                        CurveRule rule = c.Rules[ri];
                        LineStyle st = rule?.Style;
                        if (st == null || st.Kind == LineStyleKind.None) continue;

                        PlanarTopology.ResolveRuleBounds(c, rule, je.Intersections, out float rt0, out float rt1);
                        if (rt1 - rt0 < 1e-4f) continue;

                        float pickRadius = IsFullLaneStyle(st.Kind) || st.Kind == LineStyleKind.ShutoShoulderHatch
                            ? Math.Max(1.6f, Math.Max(st.CrosswalkLength, st.EndLaneWidth) * 0.55f)
                            : Math.Max(1.65f, st.Width * 0.65f + 0.8f);
                        float boundPad = pickRadius + Math.Abs(st.LateralOffset) + 1.5f;
                        if (!c.Geometry.ControlBoundsXZ().Contains(cursor.XZ, boundPad))
                            continue;

                        CubicBezier rendered = c.Geometry.SubCurve(rt0, rt1);
                        if (Math.Abs(st.LateralOffset) > 1e-4f)
                            rendered = LineMeshGenerator.OffsetBezierLateral(rendered, st.LateralOffset);

                        float t = rendered.ClosestT(cursor.XZ, 24);
                        Vec3 pt = rendered.Evaluate(t);
                        if (Math.Abs(pt.Y - cursor.Y) > 5.5f) continue;
                        float d = Vec2.Distance(pt.XZ, cursor.XZ);
                        if (d <= pickRadius && d < bestDist)
                        {
                            bestDist = d;
                            bestEntry = je;
                            bestCurve = c;
                            bestRule = rule;
                        }
                    }
                }
            }

            if (bestCurve != null && bestEntry != null)
            {
                if (bestEntry.Key == ActiveKey) PickHoverCurveId = bestCurve.Id;
                var hlCol = new Color(1.0f, 0.85f, 0.18f, 0.98f);
                string gid = bestCurve.StrokeGroupId;
                int segCount = 0;
                for (int i = 0; i < bestEntry.Workspace.Curves.Count; i++)
                {
                    MarkingCurve sc = bestEntry.Workspace.Curves[i];
                    if (sc == bestCurve || (!string.IsNullOrEmpty(gid) && sc.StrokeGroupId == gid))
                    {
                        DrawCurveRenderedHighlight(overlay, bestEntry, sc, hlCol, 0.24f, direct3D: true);
                        segCount++;
                    }
                }

                LineStyle bestSt = bestRule?.Style ?? JunctionWorkspace.ResolvePrimaryRule(bestCurve, null)?.Style;
                string kindLabel = bestSt != null ? LineKindLabel(bestSt.Kind) : "标线";
                StatusHint = segCount > 1
                    ? $"检测到连续标线组（{segCount} 段）— 左键选中后可编辑，再按 Delete 删除（右键退出点选）"
                    : $"检测到已画标线 ({kindLabel}) — 左键选中后可编辑，再按 Delete 删除（右键退出点选）";

                if (click)
                {
                    SelectJunctionAndCurve(bestEntry.Key, bestCurve.Id);
                    if (bestRule != null && !string.IsNullOrEmpty(bestRule.Id))
                    {
                        SelectedRuleId = bestRule.Id;
                        if (bestRule.Style != null)
                            ActiveLineStyle = bestRule.Style.Clone();
                        ActiveRuleFromT = bestRule.FromT;
                        ActiveRuleToT = bestRule.ToT;
                    }
                    StatusHint = segCount > 1
                        ? $"已点选连续标线组（{segCount} 段）— 直接调左侧滑块修改或按 Delete 删除"
                        : "已点选该标线 — 直接调左侧滑块修改或按 Delete 删除";
                    UiRevision++;
                }
            }
            else
            {
                StatusHint = "点选标线模式：将鼠标悬停在路面上任意已画标线/彩带上左键直接选中（右键退出点选）";
            }
        }

        private static void DrawCurveSelectionBracket(
            OverlayRenderSystem.Buffer overlay,
            JunctionRenderSystem.JunctionEntry entry,
            MarkingCurve curve,
            Color color,
            float zs)
        {
            if (curve == null) return;
            float railW = Math.Max(0.038f, 0.085f * zs);
            float margin = Math.Max(0.14f, 0.22f * zs);
            float ringR = Math.Max(0.18f, 0.36f * zs);
            float ringW = Math.Max(0.035f, 0.075f * zs);
            Color endCol = new Color(0.35f, 1.0f, 1.0f, 0.98f);

            bool drewAny = false;
            for (int r = 0; r < curve.Rules.Count; r++)
            {
                CurveRule rule = curve.Rules[r];
                if (rule?.Style == null || rule.Style.Kind == LineStyleKind.None) continue;
                PlanarTopology.ResolveRuleBounds(curve, rule, entry.Intersections, out float t0, out float t1);
                if (t1 - t0 < 1e-4f) continue;

                CubicBezier sub = curve.Geometry.SubCurve(t0, t1);
                LineStyle st = rule.Style;
                var spec = LineMeshGenerator.ComputePreviewSpec(st, autoLaneWidth: 3.2f);
                float leftStart, leftEnd, rightStart, rightEnd;
                if (spec.HasSideRails && spec.HasSecondRail)
                {
                    leftStart = Math.Min(spec.Rail1StartOff, spec.Rail2StartOff) - margin;
                    rightStart = Math.Max(spec.Rail1StartOff, spec.Rail2StartOff) + margin;
                    leftEnd = Math.Min(spec.Rail1EndOff, spec.Rail2EndOff) - margin;
                    rightEnd = Math.Max(spec.Rail1EndOff, spec.Rail2EndOff) + margin;
                }
                else if (spec.HasSideRails)
                {
                    leftStart = Math.Min(spec.CenterStartOff, spec.Rail1StartOff) - margin;
                    rightStart = Math.Max(spec.CenterStartOff, spec.Rail1StartOff) + margin;
                    leftEnd = Math.Min(spec.CenterEndOff, spec.Rail1EndOff) - margin;
                    rightEnd = Math.Max(spec.CenterEndOff, spec.Rail1EndOff) + margin;
                }
                else
                {
                    float halfW = Math.Max(0.08f, spec.CenterStrokeWidth * 0.5f);
                    leftStart = spec.CenterStartOff - halfW - margin;
                    rightStart = spec.CenterStartOff + halfW + margin;
                    leftEnd = spec.CenterEndOff - halfW - margin;
                    rightEnd = spec.CenterEndOff + halfW + margin;
                }

                // Draw two crisp outer cyan rails hugging the outside of the paint (never hiding paint color/width!)
                DrawSurfaceTaperedOverlay(overlay, entry.Surface, sub, leftStart, leftEnd, color, railW);
                DrawSurfaceTaperedOverlay(overlay, entry.Surface, sub, rightStart, rightEnd, color, railW);

                // Draw end caps + bright start/end halos so endpoints & trim positions are unmistakable
                Vec2 r0 = sub.TangentXZ(0f).Right();
                Vec2 r1 = sub.TangentXZ(1f).Right();
                Vec3 aL = new Vec3(sub.A.X + r0.X * leftStart, sub.A.Y, sub.A.Z + r0.Z * leftStart);
                Vec3 aR = new Vec3(sub.A.X + r0.X * rightStart, sub.A.Y, sub.A.Z + r0.Z * rightStart);
                Vec3 dL = new Vec3(sub.D.X + r1.X * leftEnd, sub.D.Y, sub.D.Z + r1.Z * leftEnd);
                Vec3 dR = new Vec3(sub.D.X + r1.X * rightEnd, sub.D.Y, sub.D.Z + r1.Z * rightEnd);
                overlay.DrawLine(endCol, new Line3.Segment(ToSurfaceF3(entry.Surface, aL, 0.07f), ToSurfaceF3(entry.Surface, aR, 0.07f)), railW * 1.15f);
                overlay.DrawLine(endCol, new Line3.Segment(ToSurfaceF3(entry.Surface, dL, 0.07f), ToSurfaceF3(entry.Surface, dR, 0.07f)), railW * 1.15f);

                Vec3 aMid = new Vec3(sub.A.X + r0.X * spec.CenterStartOff, sub.A.Y, sub.A.Z + r0.Z * spec.CenterStartOff);
                Vec3 dMid = new Vec3(sub.D.X + r1.X * spec.CenterEndOff, sub.D.Y, sub.D.Z + r1.Z * spec.CenterEndOff);
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, aMid, 0.075f), ringR, endCol, ringW);
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, dMid, 0.075f), ringR, endCol, ringW);
                drewAny = true;
            }
            if (!drewAny)
                DrawBezierOverlay(overlay, entry.Surface, curve.Geometry, color, railW);
        }

        private static void DrawCurveRenderedHighlight(
            OverlayRenderSystem.Buffer overlay,
            JunctionRenderSystem.JunctionEntry entry,
            MarkingCurve curve,
            Color color,
            float width,
            bool direct3D)
        {
            if (curve == null) return;
            bool drewAny = false;
            for (int r = 0; r < curve.Rules.Count; r++)
            {
                CurveRule rule = curve.Rules[r];
                if (rule?.Style == null || rule.Style.Kind == LineStyleKind.None) continue;
                PlanarTopology.ResolveRuleBounds(curve, rule, entry.Intersections, out float t0, out float t1);
                if (t1 - t0 < 1e-4f) continue;
                CubicBezier sub = curve.Geometry.SubCurve(t0, t1);
                if (Math.Abs(rule.Style.LateralOffset) > 1e-4f)
                    sub = LineMeshGenerator.OffsetBezierLateral(sub, rule.Style.LateralOffset);
                if (direct3D) DrawDirect3DBezierOverlay(overlay, sub, 0f, color, width);
                else DrawBezierOverlay(overlay, entry.Surface, sub, color, width);
                drewAny = true;
            }
            if (!drewAny)
            {
                if (direct3D) DrawDirect3DBezierOverlay(overlay, curve.Geometry, 0f, color, width);
                else DrawBezierOverlay(overlay, entry.Surface, curve.Geometry, color, width);
            }
        }

        private static JunctionAnchor FindClosestCorridorAnchor(JunctionWorkspace ws, Vec3 hint, int armA, int armB, bool wantLaneCenter)
        {
            JunctionAnchor best = null;
            float bestD = 2.6f;
            for (int pass = 0; pass < 2 && best == null; pass++)
            {
                for (int i = 0; i < ws.Anchors.Count; i++)
                {
                    JunctionAnchor a = ws.Anchors[i];
                    if (a.ArmIndex != armA && a.ArmIndex != armB) continue;
                    if (a.Kind == AnchorKind.Setback || a.Kind == AnchorKind.Corner || a.Kind == AnchorKind.DoubleLineSub) continue;
                    if (pass == 0)
                    {
                        if (wantLaneCenter && a.Kind != AnchorKind.LaneCenter) continue;
                        if (!wantLaneCenter && a.Kind == AnchorKind.LaneCenter) continue;
                    }
                    float d = Vec3.DistanceXZ(a.Position, hint);
                    if (d < bestD) { bestD = d; best = a; }
                }
            }
            return best;
        }

        private static void DrawDirect3DBezierOverlay(OverlayRenderSystem.Buffer overlay, CubicBezier b, float lateralOffset, Color color, float width) =>
            DrawDirect3DTaperedOverlay(overlay, b, lateralOffset, lateralOffset, color, width);

        private static void DrawDirect3DTaperedOverlay(OverlayRenderSystem.Buffer overlay, CubicBezier b, float startOff, float endOff, Color color, float width)
        {
            var pts = (Math.Abs(startOff) > 1e-4f || Math.Abs(endOff) > 1e-4f)
                ? LineMeshGenerator.SampleTaperedOffsetCurve(b, startOff, endOff, 1.4f, 0.05f)
                : b.SampleAdaptive(1.4f, 0.05f);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                var p0 = new float3(pts[i].X, pts[i].Y + 0.10f, pts[i].Z);
                var p1 = new float3(pts[i + 1].X, pts[i + 1].Y + 0.10f, pts[i + 1].Z);
                overlay.DrawLine(color, new Line3.Segment(p0, p1), width);
            }
        }

        private static void DrawSurfaceTaperedOverlay(OverlayRenderSystem.Buffer overlay, SurfaceField surface, CubicBezier b, float startOff, float endOff, Color color, float width)
        {
            var pts = (Math.Abs(startOff) > 1e-4f || Math.Abs(endOff) > 1e-4f)
                ? LineMeshGenerator.SampleTaperedOffsetCurve(b, startOff, endOff, 1.0f, 0.03f)
                : b.SampleAdaptive(1.0f, 0.03f);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                float3 p0 = ToSurfaceF3(surface, pts[i], 0.05f);
                float3 p1 = ToSurfaceF3(surface, pts[i + 1], 0.05f);
                overlay.DrawLine(color, new Line3.Segment(p0, p1), width);
            }
        }

        private static void DrawStyledPreviewOverlay(
            OverlayRenderSystem.Buffer overlay,
            SurfaceField surface,
            CubicBezier curve,
            LineStyle style,
            float autoLaneWidth,
            float u0,
            float u1,
            bool direct3D)
        {
            var spec = LineMeshGenerator.ComputePreviewSpec(style, autoLaneWidth, u0, u1);
            var greenCol = new Color(0.22f, 1.0f, 0.52f, 0.96f);
            var cyanCol = new Color(0.20f, 0.92f, 1.0f, 0.92f);

            void DrawPath(float off0, float off1, Color col, float w)
            {
                if (direct3D || surface == null)
                    DrawDirect3DTaperedOverlay(overlay, curve, off0, off1, col, w);
                else
                    DrawSurfaceTaperedOverlay(overlay, surface, curve, off0, off1, col, w);
            }

            DrawPath(spec.CenterStartOff, spec.CenterEndOff, greenCol, spec.CenterStrokeWidth);
            if (spec.HasSideRails)
            {
                DrawPath(spec.Rail1StartOff, spec.Rail1EndOff, cyanCol, spec.RailStrokeWidth);
                if (spec.HasSecondRail)
                    DrawPath(spec.Rail2StartOff, spec.Rail2EndOff, cyanCol, spec.RailStrokeWidth);
            }
        }

        /// <summary>
        /// Detaches one endpoint (Start or End) of <paramref name="curve"/> into its own dedicated draggable FreePoint
        /// if the endpoint is currently a road-boundary anchor or shared with another user curve —
        /// allowing e.g. two yellow lines sharing one center anchor to be split apart cleanly onto vanilla double-yellow lines!
        /// </summary>
        private JunctionAnchor EnsureIndependentEndpoint(JunctionWorkspace ws, MarkingCurve curve, bool isStart, out string detachedFromId)
        {
            detachedFromId = "";
            string curId = isStart ? curve.StartAnchorId : curve.EndAnchorId;
            JunctionAnchor existing = ws.FindAnchor(curId);
            if (existing == null) return null;

            bool shared = false;
            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve other = ws.Curves[i];
                if (other == curve || other.IsBoundary) continue;
                if (other.StartAnchorId == curId || other.EndAnchorId == curId) { shared = true; break; }
            }

            // Already a private FreePoint owned solely by this curve — move it directly without duplicating
            if (existing.Kind == AnchorKind.FreePoint && !shared)
                return existing;

            detachedFromId = existing.Id;
            var detached = new JunctionAnchor
            {
                Id = NextId(ws, "fp"),
                Kind = AnchorKind.FreePoint,
                ArmIndex = -1,
                Position = existing.Position,
                DefaultPosition = existing.Position,
                InwardDir = existing.InwardDir,
                IsIncoming = existing.IsIncoming,
                IsOutgoing = existing.IsOutgoing
            };
            ws.Anchors.Add(detached);
            if (isStart) curve.StartAnchorId = detached.Id;
            else curve.EndAnchorId = detached.Id;
            return detached;
        }

        // -------------------- Mode 2: Illustrator-Grade Bezier Curve & Handle Editor --------------------

        private void UpdateBendHandle(Vec3 cursor, bool click, bool held, bool released, OverlayRenderSystem.Buffer overlay)
        {
            var entry = ActiveEntry;
            if (entry == null) { Mode = EditMode.PickJunction; return; }
            JunctionWorkspace ws = entry.Workspace;
            DrawWorkspaceGuides(entry, overlay);

            // Auto-select first user curve so handles are immediately visible upon entering BendHandle mode
            MarkingCurve selected = ws.FindCurve(SelectedCurveId);
            if (selected == null || selected.IsBoundary)
            {
                selected = ws.Curves.Find(c => !c.IsBoundary);
                if (selected != null)
                    SelectCurve(selected.Id, toggleIfSame: false);
            }

            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            // Default free 360° pen-tool dragging; hold Shift or toggle BendLockTangent to lock C1 road tangent (Alt temporarily unlocks)
            bool lockTan = (BendLockTangent || shiftHeld) && !altHeld;

            // Draw hover highlight on ANY draggable anchor (boundary yellow/cyan/green, corner, setback, FreePoint, CurvePoint!)
            float zs = GetOverlayZoomScale(cursor);
            float pickR = Math.Max(0.28f, 1.25f * zs);
            float handleR = Math.Max(0.32f, 1.45f * zs);

            JunctionAnchor hoveredAnchor = FindNearestAnchor(ws, cursor.XZ, pickR, ShowSetbackAnchors);
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind == AnchorKind.Setback && !ShowSetbackAnchors) continue;
                if (a.Kind == AnchorKind.DoubleLineSub && !IsDoubleLineSubVisible(ws, a)) continue;
                bool hov = hoveredAnchor == a || (m_DraggingHandle == 6 && m_DragAnchorId == a.Id);
                if (a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint)
                {
                    Color ac = a.Kind == AnchorKind.FreePoint
                        ? (hov ? new Color(0.4f, 1f, 0.7f, 1f) : new Color(0.15f, 0.92f, 0.55f, 0.95f))
                        : (hov ? new Color(0.5f, 0.9f, 1f, 1f) : new Color(0.25f, 0.75f, 1f, 0.95f));
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, a.Position, 0.06f), (hov ? 0.52f : 0.40f) * zs, ac, (hov ? 0.09f : 0.065f) * zs);
                }
                else if (hov)
                {
                    bool tightHover = a.Kind == AnchorKind.DoubleLineSub ||
                        (a.Kind == AnchorKind.LaneDivider && HasVisibleDoubleLineSub(ws, a.Id));
                    float hr = tightHover ? 0.105f : 0.52f * zs;
                    float hs = tightHover ? 0.028f : 0.09f * zs;
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, a.Position, 0.06f), hr, new Color(1f, 0.96f, 0.45f, 1f), hs);
                }
            }

            if (selected != null && !selected.IsBoundary)
            {
                DrawBezierOverlay(overlay, entry.Surface, selected.Geometry, new Color(0.25f, 1f, 0.55f, 0.92f), Math.Max(0.035f, 0.14f * zs));

                bool hovB = Vec2.Distance(cursor.XZ, selected.Geometry.B.XZ) < handleR;
                bool hovC = Vec2.Distance(cursor.XZ, selected.Geometry.C.XZ) < handleR;

                // Tangent guide rail when tangent-locked
                if (lockTan && (hovB || m_DraggingHandle == 1))
                {
                    JunctionAnchor a0 = ws.FindAnchor(selected.StartAnchorId);
                    if (a0 != null && a0.InwardDir.LengthSq > 1e-6f)
                    {
                        Vec3 pEnd = new Vec3(a0.Position.X + a0.InwardDir.X * 18f, a0.Position.Y, a0.Position.Z + a0.InwardDir.Z * 18f);
                        overlay.DrawLine(new Color(0.2f, 0.85f, 1f, 0.55f), new Line3.Segment(ToSurfaceF3(entry.Surface, a0.Position, 0.04f), ToSurfaceF3(entry.Surface, pEnd, 0.04f)), Math.Max(0.025f, 0.07f * zs));
                    }
                }
                if (lockTan && (hovC || m_DraggingHandle == 2))
                {
                    JunctionAnchor a1 = ws.FindAnchor(selected.EndAnchorId);
                    if (a1 != null && a1.InwardDir.LengthSq > 1e-6f)
                    {
                        Vec3 pEnd = new Vec3(a1.Position.X + a1.InwardDir.X * 18f, a1.Position.Y, a1.Position.Z + a1.InwardDir.Z * 18f);
                        overlay.DrawLine(new Color(0.2f, 0.85f, 1f, 0.55f), new Line3.Segment(ToSurfaceF3(entry.Surface, a1.Position, 0.04f), ToSurfaceF3(entry.Surface, pEnd, 0.04f)), Math.Max(0.025f, 0.07f * zs));
                    }
                }

                // Control legs A->B and D->C + hollow precision handle rings (never obstruct zoomed-in close-ups!)
                float legW = Math.Max(0.025f, 0.08f * zs);
                overlay.DrawLine(new Color(1f, 0.82f, 0.22f, 0.90f), new Line3.Segment(ToSurfaceF3(entry.Surface, selected.Geometry.A, 0.05f), ToSurfaceF3(entry.Surface, selected.Geometry.B, 0.05f)), legW);
                overlay.DrawLine(new Color(1f, 0.82f, 0.22f, 0.90f), new Line3.Segment(ToSurfaceF3(entry.Surface, selected.Geometry.D, 0.05f), ToSurfaceF3(entry.Surface, selected.Geometry.C, 0.05f)), legW);
                bool actB = hovB || m_DraggingHandle == 1;
                bool actC = hovC || m_DraggingHandle == 2;
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, selected.Geometry.B, 0.06f), (actB ? 0.54f : 0.42f) * zs, actB ? new Color(1f, 0.95f, 0.25f, 1f) : new Color(1f, 0.62f, 0.1f, 0.95f), (actB ? 0.095f : 0.07f) * zs);
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, selected.Geometry.C, 0.06f), (actC ? 0.54f : 0.42f) * zs, actC ? new Color(1f, 0.95f, 0.25f, 1f) : new Color(1f, 0.62f, 0.1f, 0.95f), (actC ? 0.095f : 0.07f) * zs);

                // Selected curve endpoint highlights (clearly distinguish draggable curve endpoints from shared road anchors!)
                bool hovEndA = Vec2.Distance(cursor.XZ, selected.Geometry.A.XZ) < pickR;
                bool hovEndD = Vec2.Distance(cursor.XZ, selected.Geometry.D.XZ) < pickR;
                if (BendDetachEndpoint)
                {
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, selected.Geometry.A, 0.06f), (hovEndA || m_DraggingHandle == 4 ? 0.56f : 0.44f) * zs,
                        hovEndA || m_DraggingHandle == 4 ? new Color(1f, 0.35f, 0.85f, 1f) : new Color(0.95f, 0.42f, 0.85f, 0.90f),
                        (hovEndA || m_DraggingHandle == 4 ? 0.095f : 0.07f) * zs);
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, selected.Geometry.D, 0.06f), (hovEndD || m_DraggingHandle == 5 ? 0.56f : 0.44f) * zs,
                        hovEndD || m_DraggingHandle == 5 ? new Color(1f, 0.35f, 0.85f, 1f) : new Color(0.95f, 0.42f, 0.85f, 0.90f),
                        (hovEndD || m_DraggingHandle == 5 ? 0.095f : 0.07f) * zs);
                }

                // Curve-belly hover ring (shows exact grab / Ctrl+split spot on the curve!)
                if (m_DraggingHandle == 0 && !hovB && !hovC && !hovEndA && !hovEndD)
                {
                    float bestT = selected.Geometry.ClosestT(cursor.XZ, 24);
                    Vec3 pt = selected.Geometry.Evaluate(bestT);
                    if (Vec2.Distance(cursor.XZ, pt.XZ) < handleR)
                        DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, pt, 0.06f), 0.36f * zs, ctrl ? new Color(1f, 0.35f, 0.55f, 1f) : new Color(0.25f, 0.92f, 1f, 0.95f), 0.07f * zs);
                }
            }

            StatusHint = m_DraggingHandle == 4 || m_DraggingHandle == 5
                ? "独立挪动选中曲线端点中…（仅移动这一条线，按住 Shift 沿接缝直线滑动，Ctrl+Z 可撤销）"
                : m_DraggingHandle == 6
                    ? "拖动校准共用锚点位置中…（松开鼠标自动更新相连曲线与边界，Ctrl+Z 可撤销）"
                    : hoveredAnchor != null && m_DraggingHandle == 0
                        ? (BendDetachEndpoint && selected != null && !selected.IsBoundary &&
                           (hoveredAnchor.Id == selected.StartAnchorId || hoveredAnchor.Id == selected.EndAnchorId)
                            ? "按住左键将自动分离并仅挪动当前选中线的这一端（不带动共用此点的其他线；按住 Shift 沿接缝直滑）"
                            : "按住左键直接拖动此锚点手动校准位置（支持任意边界黄/青/绿点与自由点）")
                        : selected == null
                            ? "锚点与曲率微调：先点选某条标线即可独立拖移其两端点；不选线直接拖边界点可整体校准"
                            : ctrl
                                ? "按住 Ctrl 点击曲线任意处即可在此拆分加控制点"
                                : lockTan
                                    ? "切向锁定中：拖橙色手柄沿路缘平滑伸缩，或拖洋红圈独立挪动选中线端点"
                                    : "自由钢笔模式：拖洋红圈可独立分离挪动选中线端点（对齐双黄线），或拖橙色手柄塑形";

            if (click)
            {
                float dAnchor = hoveredAnchor != null ? Vec2.Distance(cursor.XZ, hoveredAnchor.Position.XZ) : float.MaxValue;
                if (selected != null && !selected.IsBoundary)
                {
                    // 1. Selected curve endpoints (A / D): when BendDetachEndpoint is ON, auto-detach shared/boundary endpoints
                    //    so dragging moves ONLY this selected curve's endpoint (ideal for separating two lines onto vanilla double yellow!)
                    float dEndA = Vec2.Distance(cursor.XZ, selected.Geometry.A.XZ);
                    float dEndD = Vec2.Distance(cursor.XZ, selected.Geometry.D.XZ);
                    float minEndDist = Math.Min(dEndA, dEndD);
                    float dB = Vec2.Distance(cursor.XZ, selected.Geometry.B.XZ);
                    float dC = Vec2.Distance(cursor.XZ, selected.Geometry.C.XZ);
                    float bestHandleDist = Math.Min(dB, dC);

                    if (minEndDist < pickR && minEndDist <= bestHandleDist + 0.02f)
                    {
                        bool isStartEnd = dEndA <= dEndD;
                        if (selected.UseFixedGeometry)
                        {
                            PushUndo(entry);
                            m_DraggingHandle = isStartEnd ? 4 : 5;
                            m_DragAnchorId = "";
                            m_DragDetachedFromId = "";
                            m_DragStartCursor = isStartEnd ? selected.Geometry.A.XZ : selected.Geometry.D.XZ;
                            return;
                        }
                        JunctionAnchor endAnc = ws.FindAnchor(isStartEnd ? selected.StartAnchorId : selected.EndAnchorId);
                        if (endAnc != null)
                        {
                            PushUndo(entry);
                            if (BendDetachEndpoint)
                            {
                                JunctionAnchor privateEnd = EnsureIndependentEndpoint(ws, selected, isStartEnd, out string detachedFrom);
                                if (privateEnd != null)
                                {
                                    m_DraggingHandle = isStartEnd ? 4 : 5;
                                    m_DragAnchorId = privateEnd.Id;
                                    m_DragDetachedFromId = detachedFrom;
                                    m_DragStartCursor = privateEnd.Position.XZ;
                                    return;
                                }
                            }
                            else if (endAnc.Kind == AnchorKind.FreePoint || endAnc.Kind == AnchorKind.CurvePoint)
                            {
                                m_DraggingHandle = isStartEnd ? 4 : 5;
                                m_DragAnchorId = endAnc.Id;
                                m_DragDetachedFromId = "";
                                m_DragStartCursor = endAnc.Position.XZ;
                                return;
                            }
                        }
                    }

                    // 2. Handle B / Handle C — ONLY if closer to cursor than any hovered anchor
                    if (bestHandleDist < handleR && bestHandleDist < dAnchor - 0.02f)
                    {
                        PushUndo(entry);
                        selected.IsStraight = false;
                        m_DraggingHandle = dB <= dC ? 1 : 2;
                        m_DragDetachedFromId = "";
                        return;
                    }
                }

                // 3. Any anchor in workspace (FreePoint, CurvePoint, OR boundary yellow/cyan/green/corner/setback anchor for manual calibration!)
                if (hoveredAnchor != null)
                {
                    PushUndo(entry);
                    m_DraggingHandle = 6;
                    m_DragAnchorId = hoveredAnchor.Id;
                    m_DragDetachedFromId = "";
                    m_DragStartCursor = hoveredAnchor.Position.XZ;
                    return;
                }

                // 4. Direct curve-belly pull or Ctrl+click split on selected curve
                if (selected != null && !selected.IsBoundary)
                {
                    float bestT = selected.Geometry.ClosestT(cursor.XZ, 24);
                    if (Vec2.Distance(cursor.XZ, selected.Geometry.EvaluateXZ(bestT)) < 1.45f)
                    {
                        if (ctrl)
                        {
                            SplitSelectedCurve(bestT);
                            return;
                        }
                        PushUndo(entry);
                        selected.IsStraight = false;
                        ws.RebuildCurveGeometries();
                        m_DraggingHandle = 3;
                        m_DragBellyT = CubicBezier.Clamp(bestT, 0.15f, 0.85f);
                        m_DragStartCursor = cursor.XZ;
                        m_DragInitStartOffset = selected.UseFixedGeometry ? selected.Geometry.B.XZ : selected.StartHandleOffset;
                        m_DragInitEndOffset = selected.UseFixedGeometry ? selected.Geometry.C.XZ : selected.EndHandleOffset;
                        return;
                    }
                }

                // 5. Click another user curve to select it
                if (TryFindNearestCurvePoint(ws, cursor.XZ, 1.8f, out MarkingCurve hitCurve, out _) && !hitCurve.IsBoundary)
                {
                    SelectCurve(hitCurve.Id, toggleIfSame: false);
                }
            }

            if (held && m_DraggingHandle != 0)
            {
                if ((m_DraggingHandle == 1 || m_DraggingHandle == 2) && selected != null)
                {
                    if (selected.UseFixedGeometry)
                    {
                        CubicBezier g = selected.Geometry;
                        if (m_DraggingHandle == 1)
                            selected.Geometry = new CubicBezier(g.A, new Vec3(cursor.X, g.B.Y, cursor.Z), g.C, g.D);
                        else
                            selected.Geometry = new CubicBezier(g.A, g.B, new Vec3(cursor.X, g.C.Y, cursor.Z), g.D);
                    }
                    else
                    {
                        Vec2 savedStart = selected.StartHandleOffset, savedEnd = selected.EndHandleOffset;
                        selected.StartHandleOffset = Vec2.Zero;
                        selected.EndHandleOffset = Vec2.Zero;
                        ws.RebuildCurveGeometries();
                        Vec2 baseB = selected.Geometry.B.XZ;
                        Vec2 baseC = selected.Geometry.C.XZ;

                        if (m_DraggingHandle == 1)
                        {
                            Vec2 targetB = cursor.XZ;
                            JunctionAnchor a0 = ws.FindAnchor(selected.StartAnchorId);
                            if (lockTan && a0 != null && a0.InwardDir.LengthSq > 1e-6f)
                            {
                                Vec2 tan = a0.InwardDir.Normalized();
                                float proj = CubicBezier.Clamp(Vec2.Dot(cursor.XZ - a0.Position.XZ, tan), 0.25f, 60f);
                                targetB = a0.Position.XZ + tan * proj;
                            }
                            selected.StartHandleOffset = targetB - baseB;
                            selected.EndHandleOffset = savedEnd;
                        }
                        else
                        {
                            Vec2 targetC = cursor.XZ;
                            JunctionAnchor a1 = ws.FindAnchor(selected.EndAnchorId);
                            if (lockTan && a1 != null && a1.InwardDir.LengthSq > 1e-6f)
                            {
                                Vec2 tan = a1.InwardDir.Normalized();
                                float proj = CubicBezier.Clamp(Vec2.Dot(cursor.XZ - a1.Position.XZ, tan), 0.25f, 60f);
                                targetC = a1.Position.XZ + tan * proj;
                            }
                            selected.StartHandleOffset = savedStart;
                            selected.EndHandleOffset = targetC - baseC;
                        }

                        ws.RebuildCurveGeometries();
                    }
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                }
                else if (m_DraggingHandle == 3 && selected != null)
                {
                    Vec2 delta = cursor.XZ - m_DragStartCursor;
                    JunctionWorkspace.ComputeBellyPullOffsets(
                        m_DragBellyT, delta, m_DragInitStartOffset, m_DragInitEndOffset,
                        out Vec2 newStart, out Vec2 newEnd);
                    if (selected.UseFixedGeometry)
                    {
                        CubicBezier g = selected.Geometry;
                        selected.Geometry = new CubicBezier(
                            g.A,
                            new Vec3(newStart.X, g.B.Y, newStart.Z),
                            new Vec3(newEnd.X, g.C.Y, newEnd.Z),
                            g.D);
                    }
                    else
                    {
                        selected.StartHandleOffset = newStart;
                        selected.EndHandleOffset = newEnd;
                        ws.RebuildCurveGeometries();
                    }
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                }
                else if ((m_DraggingHandle == 4 || m_DraggingHandle == 5) && string.IsNullOrEmpty(m_DragAnchorId) && selected != null && selected.UseFixedGeometry)
                {
                    float y = entry.Surface != null ? entry.Surface.SampleY(cursor.X, cursor.Z, cursor.Y) : cursor.Y;
                    Vec3 dest = new Vec3(cursor.X, y, cursor.Z);
                    CubicBezier g = selected.Geometry;
                    if (m_DraggingHandle == 4)
                    {
                        Vec3 delta = dest - g.A;
                        selected.Geometry = new CubicBezier(dest, g.B + delta, g.C, g.D);
                    }
                    else
                    {
                        Vec3 delta = dest - g.D;
                        selected.Geometry = new CubicBezier(g.A, g.B, g.C + delta, dest);
                    }
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                }
                else if ((m_DraggingHandle == 4 || m_DraggingHandle == 5 || m_DraggingHandle == 6) && !string.IsNullOrEmpty(m_DragAnchorId))
                {
                    JunctionAnchor a = ws.FindAnchor(m_DragAnchorId);
                    if (a != null)
                    {
                        if (a.Kind == AnchorKind.CurvePoint)
                        {
                            MarkingCurve host = ws.FindCurve(a.HostCurveId);
                            if (host != null)
                                a.HostT = CubicBezier.Clamp(host.Geometry.ClosestT(cursor.XZ, 24), 0.02f, 0.98f);
                        }
                        else
                        {
                            Vec2 destXZ = cursor.XZ;
                            if (lockTan)
                            {
                                // Shift (or tangent lock toggle): first try magnetic snap to nearby reference curb/edge or other anchor,
                                // otherwise lock strictly onto the road tangent or perpendicular cross-section straight rail!
                                bool snappedEdge = false;
                                float bestSnap = Math.Max(0.18f, 0.50f * zs);
                                Vec2 originXZ = a.Kind != AnchorKind.FreePoint ? a.DefaultPosition.XZ : m_DragStartCursor;

                                for (int k = 0; k < ws.Anchors.Count; k++)
                                {
                                    JunctionAnchor other = ws.Anchors[k];
                                    if (other == a || other.Id == m_DragDetachedFromId || (other.Kind == AnchorKind.Setback && !ShowSetbackAnchors)) continue;
                                    if (other.Kind == AnchorKind.DoubleLineSub && !IsDoubleLineSubVisible(ws, other)) continue;
                                    float d = Vec2.Distance(cursor.XZ, other.Position.XZ);
                                    if (d < bestSnap) { bestSnap = d; destXZ = other.Position.XZ; snappedEdge = true; }
                                }
                                if (!snappedEdge)
                                {
                                    for (int k = 0; k < ws.Curves.Count; k++)
                                    {
                                        MarkingCurve c = ws.Curves[k];
                                        if (!c.IsBoundary) continue;
                                        float ct = c.Geometry.ClosestT(cursor.XZ, 20);
                                        Vec2 cp = c.Geometry.EvaluateXZ(ct);
                                        float d = Vec2.Distance(cursor.XZ, cp);
                                        if (d < bestSnap) { bestSnap = d; destXZ = cp; snappedEdge = true; }
                                    }
                                }
                                if (!snappedEdge)
                                {
                                    Vec2 axFwd = a.InwardDir.LengthSq > 1e-6f ? a.InwardDir.Normalized() : new Vec2(0f, 1f);
                                    Vec2 axRight = axFwd.Right();
                                    Vec2 rel = cursor.XZ - originXZ;
                                    float pFwd = Vec2.Dot(rel, axFwd);
                                    float pRight = Vec2.Dot(rel, axRight);
                                    Vec2 lockDir = Math.Abs(pFwd) >= Math.Abs(pRight) ? axFwd : axRight;
                                    float lockProj = Math.Abs(pFwd) >= Math.Abs(pRight) ? pFwd : pRight;
                                    destXZ = originXZ + lockDir * lockProj;

                                    Vec3 rail0 = new Vec3(originXZ.X - lockDir.X * 12f, a.Position.Y, originXZ.Z - lockDir.Z * 12f);
                                    Vec3 rail1 = new Vec3(originXZ.X + lockDir.X * 12f, a.Position.Y, originXZ.Z + lockDir.Z * 12f);
                                    overlay.DrawLine(new Color(0.2f, 0.90f, 1f, 0.72f),
                                        new Line3.Segment(ToSurfaceF3(entry.Surface, rail0, 0.05f), ToSurfaceF3(entry.Surface, rail1, 0.05f)),
                                        Math.Max(0.02f, 0.065f * zs));
                                }
                                else
                                {
                                    float sy = entry.Surface != null ? entry.Surface.SampleY(destXZ.X, destXZ.Z, cursor.Y) : cursor.Y;
                                    DrawRingOverlay(overlay, new float3(destXZ.X, sy + 0.14f, destXZ.Z), 0.36f * zs, new Color(0.2f, 0.95f, 1f, 1f), Math.Max(0.018f, 0.06f * zs));
                                }
                            }

                            float y = entry.Surface != null ? entry.Surface.SampleY(destXZ.X, destXZ.Z, cursor.Y) : cursor.Y;
                            a.Position = new Vec3(destXZ.X, y, destXZ.Z);
                            // Persist manual calibration offset for boundary/corner/setback anchors!
                            if (a.Kind != AnchorKind.FreePoint)
                            {
                                Vec2 off = a.Position.XZ - a.DefaultPosition.XZ;
                                if (off.LengthSq > 1e-6f) ws.AnchorOffsets[a.Id] = off;
                                else ws.AnchorOffsets.Remove(a.Id);
                            }
                        }
                        ws.RebuildCurveGeometries();
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                    }
                }
            }

            if ((released || !held) && m_DraggingHandle != 0)
            {
                m_DraggingHandle = 0;
                m_DragAnchorId = "";
                m_DragDetachedFromId = "";
                UiRevision++;
            }
        }

        // -------------------- Mode 3: CAD Trim (Cut & Delete) & Intersection Sub-Segment Styling --------------------

        private bool TryFindNearestTrimSegment(
            JunctionRenderSystem.JunctionEntry entry,
            Vec2 xz,
            float maxDist,
            bool requireVisibleRule,
            out MarkingCurve hitCurve,
            out float hitT,
            out (float T, string OtherCurveId, int HitIndex, Vec2 Point) outS0,
            out (float T, string OtherCurveId, int HitIndex, Vec2 Point) outS1)
        {
            hitCurve = null;
            hitT = 0.5f;
            outS0 = default;
            outS1 = default;
            float bestD = maxDist;
            bool bestIsBoundary = true;
            JunctionWorkspace ws = entry.Workspace;

            for (int ci = 0; ci < ws.Curves.Count; ci++)
            {
                MarkingCurve c = ws.Curves[ci];
                if (c.IsBoundary && requireVisibleRule && c.Rules.Count == 0) continue;

                var splits = PlanarTopology.GetTrimSplits(ws, c, entry.Intersections);
                for (int si = 0; si + 1 < splits.Count; si++)
                {
                    var s0 = splits[si];
                    var s1 = splits[si + 1];
                    if (s1.T - s0.T < 1e-4f) continue;
                    if (requireVisibleRule && !PlanarTopology.HasVisibleRuleOn(c, entry.Intersections, s0.T, s1.T))
                        continue;

                    CubicBezier sub = c.Geometry.SubCurve(s0.T, s1.T);
                    if (!sub.ControlBoundsXZ().Contains(xz, bestD + 0.5f))
                        continue;

                    float localT = sub.ClosestT(xz, 18);
                    float d = Vec2.Distance(xz, sub.EvaluateXZ(localT));
                    // Slightly favor non-boundary user curves over road boundary curves when overlapping
                    bool better = d < bestD - 0.05f || (Math.Abs(d - bestD) <= 0.05f && bestIsBoundary && !c.IsBoundary);
                    if (better)
                    {
                        bestD = d;
                        bestIsBoundary = c.IsBoundary;
                        hitCurve = c;
                        hitT = s0.T + (s1.T - s0.T) * localT;
                        outS0 = s0;
                        outS1 = s1;
                    }
                }
            }
            return hitCurve != null;
        }

        private void UpdateRuleSegment(Vec3 cursor, bool click, bool held, bool released, OverlayRenderSystem.Buffer overlay)
        {
            var entry = ActiveEntry;
            if (entry == null) { Mode = EditMode.PickJunction; return; }
            JunctionWorkspace ws = entry.Workspace;
            DrawWorkspaceGuides(entry, overlay);

            if (released || !held)
            {
                m_TrimDragUndoPushed = false;
                m_TrimClickActive = false;
                m_TrimFenceActive = false;
            }

            float zs = GetOverlayZoomScale(cursor);

            // Show crisp intersection cut-point markers across the visible screen area (distance & viewport culled for mega-corridors)
            if (!HideGuides && entry.Intersections != null)
            {
                Camera cam = Camera.main;
                var cutDotCol = new Color(1f, 0.84f, 0.25f, 0.72f);
                float cutR = 0.26f * zs;
                float cutW = Math.Max(0.018f, 0.065f * zs);
                float maxInterDistSq = entry.Intersections.Count > 60 ? 160f * 160f : 400f * 400f;
                for (int i = 0; i < entry.Intersections.Count; i++)
                {
                    Vec2 p = entry.Intersections[i].Point;
                    if (Vec2.DistanceSq(p, cursor.XZ) > maxInterDistSq) continue;
                    float y = entry.Surface != null ? entry.Surface.SampleY(p.X, p.Z, ws.Center.Y) : ws.Center.Y;
                    if (cam != null)
                    {
                        Vector3 vp = cam.WorldToViewportPoint(new Vector3(p.X, y, p.Z));
                        if (vp.z < 0f || vp.x < -0.05f || vp.x > 1.05f || vp.y < -0.05f || vp.y > 1.05f)
                            continue;
                    }
                    DrawRingOverlay(overlay, new float3(p.X, y + 0.05f, p.Z), cutR, cutDotCol, cutW);
                }
            }

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            // Distinguish a single click (strictly 1 segment deleted) from an intentional Fence Sweep drag:
            // never let frame 2 of a normal mouse click (held == true before release) eat an adjacent curve!
            if (TrimEraseMode && !shift)
            {
                if (click)
                {
                    m_TrimClickActive = true;
                    m_TrimFenceActive = false;
                    m_TrimClickStartXZ = cursor.XZ;
                }
                else if (held && m_TrimClickActive && !m_TrimFenceActive)
                {
                    float fenceActivateDist = Math.Max(0.70f, 1.15f * zs);
                    if (Vec2.Distance(cursor.XZ, m_TrimClickStartXZ) >= fenceActivateDist)
                        m_TrimFenceActive = true;
                }
            }

            float hoverRadius = Math.Max(0.45f, Math.Min(1.8f, 1.6f * zs));
            float fenceRadius = Math.Max(0.28f, Math.Min(0.65f, 0.52f * zs));
            float searchRadius = m_TrimFenceActive ? fenceRadius : hoverRadius;

            if (m_TrimFenceActive)
            {
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, cursor, 0.14f), fenceRadius,
                    new Color(1f, 0.25f, 0.25f, 0.78f), Math.Max(0.02f, 0.06f * zs));
            }

            // While the user is still releasing a single click (before crossing the drag deadzone), pause hover/trim
            // so adjacent curves never flash or get accidentally eaten on frame 2 of the click.
            if (TrimEraseMode && !shift && !click && held && !m_TrimFenceActive)
            {
                StatusHint = "已切断目标标线段（松开左键继续单点，或继续拖动划过连切）";
                return;
            }

            bool found = TryFindNearestTrimSegment(entry, cursor.XZ, searchRadius, TrimEraseMode, out MarkingCurve curve, out float hitT, out var s0, out var s1);

            if (!found)
            {
                StatusHint = TrimEraseMode
                    ? (m_TrimFenceActive
                        ? "划过连切中 (FENCE TRIM)：红圈触碰任意标线段即刻切断，松开左键结束"
                        : "CAD 剪切删除 (TRIM)：悬停任意标线段左键单击切断（按住拖动可划过连切；Shift+左键自由打断）")
                    : "分段换线模式：鼠标指向任意两交点之间的区段，左键应用当前线型";
                return;
            }

            CubicBezier sub = curve.Geometry.SubCurve(s0.T, s1.T);

            if (TrimEraseMode)
            {
                // Vivid red CAD trim preview + amber cut rings at both ends
                DrawBezierOverlay(overlay, entry.Surface, sub, new Color(1f, 0.22f, 0.24f, 0.98f), Math.Max(0.10f, 0.26f * zs));
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, sub.A, 0.06f), 0.38f * zs, new Color(1f, 0.88f, 0.20f, 1f), Math.Max(0.022f, 0.09f * zs));
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, sub.D, 0.06f), 0.38f * zs, new Color(1f, 0.88f, 0.20f, 1f), Math.Max(0.022f, 0.09f * zs));

                if (shift)
                {
                    Vec3 breakPt = curve.Geometry.Evaluate(hitT);
                    DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, breakPt, 0.08f), 0.48f * zs, new Color(0.22f, 0.95f, 1f, 1f), Math.Max(0.025f, 0.11f * zs));
                    StatusHint = "自由打断 (BREAK)：Shift+左键在青圈处切开标线，随后左键点任意一侧即可删除";

                    if (click)
                    {
                        PushUndo(entry);
                        if (PlanarTopology.BreakCurveRuleAt(curve, entry.Intersections, hitT, () => NextId(ws, "r")))
                        {
                            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                            StatusHint = "已在该处打断标线，现在左键单击任意一侧即可切断删除";
                            UiRevision++;
                        }
                    }
                    return;
                }

                StatusHint = $"CAD 剪切删除 [{s0.T:0.00} .. {s1.T:0.00}]：左键单击仅切此红亮段（按住拖动可划过连切；Shift+左键自由打断）";
                if (!click && !m_TrimFenceActive) return;

                if (!m_TrimDragUndoPushed)
                {
                    PushUndo(entry);
                    m_TrimDragUndoPushed = true;
                }

                if (PlanarTopology.TrimCurveSegment(
                    ws, entry.Intersections, curve,
                    s0.T, s0.OtherCurveId, s0.HitIndex,
                    s1.T, s1.OtherCurveId, s1.HitIndex,
                    () => NextId(ws, "r"),
                    out bool removedCurve,
                    out bool keptForFiller))
                {
                    if (removedCurve && (SelectedCurveId == curve.Id || SelectedStrokeCurveIds.Contains(curve.Id)))
                    {
                        SelectedCurveId = "";
                        SelectedRuleId = "";
                        SelectedStrokeCurveIds.Clear();
                        AutoSelectedJustDrawn = false;
                    }
                    JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                    StatusHint = keptForFiller
                        ? "已剪除该段标线（保留隐形辅助边界以维持导流填充区）"
                        : removedCurve
                            ? "已切断并移除整条多余标线"
                            : "已按交点精准切断删除该段标线";
                    UiRevision++;
                }
                return;
            }

            // Segment Restyle mode: highlight sub-segment in cyan and replace only [s0, s1] with ActiveLineStyle
            DrawBezierOverlay(overlay, entry.Surface, sub, new Color(0.2f, 0.9f, 1f, 1f), 0.24f);
            DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, sub.A, 0.05f), 0.45f, new Color(1f, 0.9f, 0.2f, 1f), 0.10f);
            DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, sub.D, 0.05f), 0.45f, new Color(1f, 0.9f, 0.2f, 1f), 0.10f);

            StatusHint = $"交点分段换线 [{s0.T:0.00} .. {s1.T:0.00}]：左键赋予 {LineKindLabel(ActiveLineStyle.Kind)} 样式";

            if (!click) return;

            PushUndo(entry);
            PlanarTopology.SubtractRuleInterval(
                curve, entry.Intersections,
                s0.T, s0.OtherCurveId, s0.HitIndex,
                s1.T, s1.OtherCurveId, s1.HitIndex,
                () => NextId(ws, "r"));

            if (ActiveLineStyle.Kind != LineStyleKind.None)
            {
                var added = new CurveRule
                {
                    Id = NextId(ws, "r"),
                    FromCurveId = s0.OtherCurveId, FromHitIndex = s0.HitIndex, FromT = s0.T,
                    ToCurveId = s1.OtherCurveId, ToHitIndex = s1.HitIndex, ToT = s1.T,
                    Style = ActiveLineStyle.Clone()
                };
                curve.Rules.Add(added);
                SelectedCurveId = curve.Id;
                SelectedRuleId = added.Id;
            }

            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
        }

        // -------------------- Mode 4: One-Click Curved Enclosed Face Filling (Image 1 & Image 2!) --------------------

        private Vec2 SnapFreePolyVertex(JunctionRenderSystem.JunctionEntry entry, Vec2 xz, bool disableSnap, out bool closingLoop, out string snapLabel)
        {
            closingLoop = false;
            snapLabel = "自由点";
            if (m_FreePolyPts.Count >= 3 && Vec2.Distance(xz, m_FreePolyPts[0]) < 0.95f)
            {
                closingLoop = true;
                snapLabel = "闭合起点";
                return m_FreePolyPts[0];
            }
            if (disableSnap) return xz;

            JunctionWorkspace ws = entry.Workspace;
            float bestD = 0.85f;
            Vec2 bestP = xz;
            bool snapped = false;

            // 1. Snap to any workspace anchor (mouth yellow/cyan/green dots, corners, free points)
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind == AnchorKind.Setback && !ShowSetbackAnchors) continue;
                if (a.Kind == AnchorKind.DoubleLineSub && !IsDoubleLineSubVisible(ws, a)) continue;
                float d = Vec2.Distance(xz, a.Position.XZ);
                if (d < bestD)
                {
                    bestD = d;
                    bestP = a.Position.XZ;
                    snapped = true;
                    snapLabel = "吸附锚点";
                }
            }

            // 2. Snap to exact curve-curve intersections
            if (entry.Intersections != null)
            {
                float bestHit = snapped ? bestD : 0.75f;
                for (int i = 0; i < entry.Intersections.Count; i++)
                {
                    float d = Vec2.Distance(xz, entry.Intersections[i].Point);
                    if (d < bestHit)
                    {
                        bestHit = d;
                        bestP = entry.Intersections[i].Point;
                        snapped = true;
                        snapLabel = "吸附交点";
                    }
                }
            }

            // 3. Snap to nearest point on any painted or boundary curve
            if (!snapped && TryFindNearestCurvePoint(ws, xz, 0.65f, out MarkingCurve nearCurve, out float nearT))
            {
                bestP = nearCurve.Geometry.EvaluateXZ(nearT);
                snapLabel = "吸附线边";
            }

            return bestP;
        }

        private void UpdateFillFace(Vec3 cursor, bool click, OverlayRenderSystem.Buffer overlay)
        {
            var entry = ActiveEntry;
            if (entry == null) { Mode = EditMode.PickJunction; return; }
            JunctionWorkspace ws = entry.Workspace;
            DrawWorkspaceGuides(entry, overlay);

            if (FreePolyFillMode)
            {
                bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                Vec2 snapPt = SnapFreePolyVertex(entry, cursor.XZ, alt, out bool closingLoop, out string snapLabel);
                float hy = entry.Surface != null ? entry.Surface.SampleY(snapPt.X, snapPt.Z, cursor.Y) : cursor.Y;
                float3 snap3 = new float3(snapPt.X, hy + 0.14f, snapPt.Z);

                var edgeCol = new Color(0.20f, 1.0f, 0.55f, 0.96f);
                var closeCol = new Color(1.0f, 0.88f, 0.22f, 0.92f);
                for (int i = 0; i < m_FreePolyPts.Count; i++)
                {
                    Vec2 p = m_FreePolyPts[i];
                    float py = entry.Surface != null ? entry.Surface.SampleY(p.X, p.Z, ws.Center.Y) : ws.Center.Y;
                    float3 p3 = new float3(p.X, py + 0.14f, p.Z);
                    DrawRingOverlay(overlay, p3, i == 0 ? 0.48f : 0.34f, i == 0 ? closeCol : edgeCol, 0.09f);
                    if (i + 1 < m_FreePolyPts.Count)
                    {
                        Vec2 q = m_FreePolyPts[i + 1];
                        float qy = entry.Surface != null ? entry.Surface.SampleY(q.X, q.Z, ws.Center.Y) : ws.Center.Y;
                        overlay.DrawLine(edgeCol, new Line3.Segment(p3, new float3(q.X, qy + 0.14f, q.Z)), 0.20f);
                    }
                }

                if (m_FreePolyPts.Count > 0)
                {
                    Vec2 last = m_FreePolyPts[m_FreePolyPts.Count - 1];
                    float ly = entry.Surface != null ? entry.Surface.SampleY(last.X, last.Z, ws.Center.Y) : ws.Center.Y;
                    overlay.DrawLine(closingLoop ? closeCol : edgeCol, new Line3.Segment(new float3(last.X, ly + 0.14f, last.Z), snap3), 0.20f);
                    if (m_FreePolyPts.Count >= 2 && !closingLoop)
                    {
                        Vec2 first = m_FreePolyPts[0];
                        float fy = entry.Surface != null ? entry.Surface.SampleY(first.X, first.Z, ws.Center.Y) : ws.Center.Y;
                        overlay.DrawLine(new Color(0.20f, 0.90f, 1.0f, 0.55f), new Line3.Segment(snap3, new float3(first.X, fy + 0.14f, first.Z)), 0.14f);
                    }
                }

                DrawRingOverlay(overlay, snap3, closingLoop ? 0.62f : 0.42f, closingLoop ? closeCol : new Color(0.22f, 0.95f, 1.0f, 1f), 0.11f);
                StatusHint = closingLoop
                    ? $"自由多边形填充（{m_FreePolyPts.Count} 顶点）：左键或右键立即闭合填充！"
                    : m_FreePolyPts.Count >= 3
                        ? $"自由多边形（{m_FreePolyPts.Count} 顶点 · {snapLabel}）：继续点角、点回黄圈起点，或右键/Enter 完成填充（按住 Alt 取消吸附）"
                        : $"自由多边形（{m_FreePolyPts.Count}/3 顶点 · {snapLabel}）：依次点选三角形/缺口各角（支持跨出路口口沿，按住 Alt 自由取点）";

                if (click)
                {
                    if (closingLoop)
                        CommitFreePolyFiller();
                    else if (m_FreePolyPts.Count == 0 || Vec2.Distance(m_FreePolyPts[m_FreePolyPts.Count - 1], snapPt) > 0.12f)
                    {
                        m_FreePolyPts.Add(snapPt);
                        UiRevision++;
                    }
                }
                return;
            }

            EnclosedFace face = PlanarTopology.PickFaceAt(entry.Faces, cursor.XZ);
            if (face == null)
            {
                StatusHint = "填充模式：将鼠标悬停在任意曲线/路缘围成的闭合区域内（如导流三角、环岛隔离区），左键一键填充";
                return;
            }

            AreaFiller hoveredExisting = ws.Fillers.Find(f => PlanarTopology.CoversFace(f, face));
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            // Shift over an empty neighbour of the selected filler joins it to that filler
            AreaFiller mergeInto = shift && hoveredExisting == null && !string.IsNullOrEmpty(SelectedFillerId)
                ? ws.Fillers.Find(f => f.Id == SelectedFillerId && f.BoundaryArcs.Count > 0)
                : null;
            EnclosedFace region = mergeInto != null ? PlanarTopology.PickFillerFace(mergeInto, entry.Faces, face) : null;
            if (region == null)
            {
                mergeInto = null;
                region = (hoveredExisting != null && hoveredExisting.ExtraSeeds.Count > 0 ? PlanarTopology.PickFillerFace(hoveredExisting, entry.Faces) : null) ?? face;
            }

            // Highlight exact curved polygon outline!
            var col = new Color(0.20f, 1.0f, 0.55f, 0.95f);
            for (int i = 0; i < region.Polygon.Count; i++)
            {
                Vec2 a = region.Polygon[i];
                Vec2 b = region.Polygon[(i + 1) % region.Polygon.Count];
                float ya = entry.Surface != null ? entry.Surface.SampleY(a.X, a.Z, ws.Center.Y) : ws.Center.Y;
                float yb = entry.Surface != null ? entry.Surface.SampleY(b.X, b.Z, ws.Center.Y) : ws.Center.Y;
                overlay.DrawLine(col, new Line3.Segment(new float3(a.X, ya + 0.04f, a.Z), new float3(b.X, yb + 0.04f, b.Z)), 0.18f);
            }

            StatusHint = hoveredExisting != null
                ? $"已有填充区（{FillerKindLabel(hoveredExisting.Kind)} · {hoveredExisting.AngleDeg:0}°）— 左键选中并载入参数（Shift+左键用当前画笔覆盖）"
                : $"检测到闭合弧边区域（面积 {region.Area:0.0} m²，{region.Arcs.Count} 段弧边）— 左键填充 {FillerKindLabel(ActiveFillerKind)}（[ / ] 调角度 {ActiveFillerAngleDeg:0}°）";

            if (!click) return;

            // Clicking an already-filled face selects it and loads its parameters into the panel without overwriting it (Shift+Click to stamp/overwrite)
            if (hoveredExisting != null && !shift)
            {
                SelectFiller(hoveredExisting.Id);
                StatusHint = $"已选中该填充区（{FillerKindLabel(hoveredExisting.Kind)} · {hoveredExisting.AngleDeg:0}°），可在左侧面板微调参数";
                return;
            }

            PushUndo(entry);
            if (mergeInto != null)
            {
                mergeInto.ExtraSeeds.Add(face.Centroid);
                SetFillerOutline(mergeInto, region);
                JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                UiRevision++;
                return;
            }
            AreaFiller filler = hoveredExisting ?? new AreaFiller { Id = NextId(ws, "fill"), SeedPoint = face.Centroid };
            filler.Kind = ActiveFillerKind;
            filler.Color = ActiveFillerColor;
            filler.BorderColor = ActiveFillerBorderColor;
            filler.DrawBorder = ActiveFillerBorder;
            filler.BorderWidth = ActiveFillerBorderWidth;
            filler.StripeWidth = ActiveFillerStripeWidth;
            filler.StripeSpacing = ActiveFillerStripeSpacing;
            filler.AngleDeg = ActiveFillerAngleDeg;
            filler.HeightOffset = ActiveFillerHeightOffset;
            filler.Layer = ActiveFillerKind == FillerKind.Solid && ActiveFillerColor != MarkingColor.White ? 0 : 1;
            if (region == face)
            {
                filler.SeedPoint = face.Centroid;
                filler.ExtraSeeds.Clear();
            }
            SetFillerOutline(filler, region);

            if (hoveredExisting == null) ws.Fillers.Add(filler);
            SelectedFillerId = filler.Id;
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
        }

        private static void SetFillerOutline(AreaFiller filler, EnclosedFace region)
        {
            filler.BoundaryArcs.Clear();
            filler.BoundaryArcs.AddRange(region.Arcs);
            filler.FallbackPolygon.Clear();
            filler.FallbackPolygon.AddRange(region.Polygon);
        }

        // -------------------- Mode 5: Curve-Aligned Arrows & TrueType Text --------------------

        private void UpdatePlaceSymbol(Vec3 cursor, bool click, OverlayRenderSystem.Buffer overlay)
        {
            var entry = ActiveEntry;
            if (entry == null) { Mode = EditMode.PickJunction; return; }
            JunctionWorkspace ws = entry.Workspace;
            DrawWorkspaceGuides(entry, overlay);

            Vec3 pos = cursor;
            float baseYaw = 0f;
            string hostCurveId = null;
            float hostT = 0f;
            bool bendAlong = false;
            string snapDesc = "自由位置";

            int repeatN = ActiveSymbolRepeatCount < 1 ? 1 : (ActiveSymbolRepeatCount > 10 ? 10 : ActiveSymbolRepeatCount);

            // Priority 1 (single-symbol mode only): Snap directly to green LaneCenter anchors with exact lane travel direction!
            JunctionAnchor bestLaneAnchor = null;
            if (repeatN == 1)
            {
                float bestAnchorDist = 1.65f;
                for (int i = 0; i < ws.Anchors.Count; i++)
                {
                    JunctionAnchor a = ws.Anchors[i];
                    if (a.Kind != AnchorKind.LaneCenter) continue;
                    float d = Vec2.Distance(a.Position.XZ, cursor.XZ);
                    if (d < bestAnchorDist)
                    {
                        bestAnchorDist = d;
                        bestLaneAnchor = a;
                    }
                }
            }

            if (bestLaneAnchor != null)
            {
                pos = bestLaneAnchor.Position;
                Vec2 travelDir = bestLaneAnchor.IsIncoming ? bestLaneAnchor.InwardDir : -bestLaneAnchor.InwardDir;
                if (travelDir.LengthSq > 1e-6f)
                    baseYaw = (float)Math.Atan2(travelDir.X, travelDir.Z);
                snapDesc = bestLaneAnchor.IsIncoming ? "已吸附入弯车道中心（顺行车方向）" : "已吸附驶出车道中心（顺行车方向）";
                float sz = GetOverlayZoomScale(pos);
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, pos, 0.05f), 0.48f * sz, new Color(0.25f, 1f, 0.55f, 1f), 0.085f * sz);
            }
            else
            {
                // Priority 2: Snap to real CS2 CarLane trajectories inside junction/roundabout/road segment (exact vehicle driving direction!)
                LanePathHint bestLanePath = null;
                float bestPathDist = repeatN > 1 ? 2.25f : 1.85f;
                float bestPathT = 0f;
                for (int i = 0; i < ws.LanePaths.Count; i++)
                {
                    LanePathHint lp = ws.LanePaths[i];
                    if (!lp.Curve.ControlBoundsXZ().Contains(cursor.XZ, bestPathDist + 1f)) continue;
                    float t = lp.Curve.ClosestT(cursor.XZ, 24);
                    float d = Vec2.Distance(lp.Curve.EvaluateXZ(t), cursor.XZ);
                    if (d < bestPathDist)
                    {
                        bestPathDist = d;
                        bestLanePath = lp;
                        bestPathT = t;
                    }
                }

                // Priority 3: Snap to user-drawn curves (never snap to cross-road mouth_* chords!)
                MarkingCurve bestUserCurve = null;
                float bestCurveT = 0f;
                if (bestLanePath == null)
                {
                    float bestCurveDist = repeatN > 1 ? 2.0f : 1.8f;
                    for (int i = 0; i < ws.Curves.Count; i++)
                    {
                        MarkingCurve c = ws.Curves[i];
                        if (c.IsBoundary) continue;
                        if (!c.Geometry.ControlBoundsXZ().Contains(cursor.XZ, bestCurveDist + 1f)) continue;
                        float t = c.Geometry.ClosestT(cursor.XZ, 24);
                        float d = Vec2.Distance(c.Geometry.EvaluateXZ(t), cursor.XZ);
                        if (d < bestCurveDist)
                        {
                            bestCurveDist = d;
                            bestUserCurve = c;
                            bestCurveT = t;
                        }
                    }
                }

                // Evenly spaced multi-symbol placement along hovered road lane or custom curve!
                if (repeatN > 1 && (bestLanePath != null || bestUserCurve != null))
                {
                    CubicBezier spanCurve = bestLanePath != null ? bestLanePath.Curve : bestUserCurve.Geometry;
                    var placements = SymbolMeshGenerator.ComputeEvenlySpacedAlongCurve(spanCurve, repeatN, ActiveSymbolYawOffsetRad, entry.Surface);
                    if (placements.Count > 0)
                    {
                        DrawBezierOverlay(overlay, entry.Surface, spanCurve, new Color(0.22f, 0.95f, 1f, 0.42f), 0.12f);
                        for (int k = 0; k < placements.Count; k++)
                            DrawSymbolArrowPreview(overlay, entry.Surface, placements[k].Position, placements[k].YawRad);

                        float totalLen = placements[0].TotalLength;
                        float spacing = totalLen / placements.Count;
                        string laneKindDesc = bestLanePath != null ? "沿车道等分" : "沿标线等分";
                        StatusHint = $"{laneKindDesc} {placements.Count} 枚（全长 {totalLen:0.1}m，间距 {spacing:0.1}m）— 左键一键放置（[ / ] 旋转）";

                        if (!click) return;

                        PushUndo(entry);
                        bool attachCurve = bestLanePath == null && bestUserCurve != null;
                        bool bendBatch = attachCurve && Math.Abs(ActiveSymbolYawOffsetRad) < 0.01f;
                        string lastId = "";
                        for (int k = 0; k < placements.Count; k++)
                        {
                            var pl = placements[k];
                            var symItem = new MarkingSymbol
                            {
                                Id = NextId(ws, "sym"),
                                Kind = ActiveSymbolKind,
                                Color = ActiveSymbolColor,
                                Text = ActiveSymbolText,
                                HostCurveId = bendBatch ? bestUserCurve.Id : null,
                                HostT = pl.T,
                                Position = pl.Position,
                                YawRad = pl.YawRad,
                                Width = ActiveSymbolWidth,
                                Length = ActiveSymbolLength,
                                BendAlongCurve = bendBatch,
                                Layer = 1
                            };
                            ws.Symbols.Add(symItem);
                            lastId = symItem.Id;
                        }
                        SelectedSymbolId = lastId;
                        JunctionRenderSystem.Instance.MarkDirty(entry.Key);
                        UiRevision++;
                        return;
                    }
                }

                if (bestLanePath != null)
                {
                    pos = bestLanePath.Curve.Evaluate(bestPathT);
                    Vec2 tan = bestLanePath.Curve.TangentXZ(bestPathT);
                    if (tan.LengthSq > 1e-6f)
                        baseYaw = (float)Math.Atan2(tan.X, tan.Z);
                    snapDesc = "已吸附车流行驶中心线";
                }
                else if (bestUserCurve != null)
                {
                    pos = bestUserCurve.Geometry.Evaluate(bestCurveT);
                    Vec2 tan = bestUserCurve.Geometry.TangentXZ(bestCurveT);
                    if (tan.LengthSq > 1e-6f)
                        baseYaw = (float)Math.Atan2(tan.X, tan.Z);
                    hostCurveId = bestUserCurve.Id;
                    hostT = bestCurveT;
                    bendAlong = Math.Abs(ActiveSymbolYawOffsetRad) < 0.01f;
                    snapDesc = "已吸附自定义标线";
                }
                else if (repeatN > 1)
                {
                    snapDesc = $"移至任意车道或标线可等分 {repeatN} 枚（当前为自由单点）";
                }
            }

            float yaw = baseYaw + ActiveSymbolYawOffsetRad;
            float y = entry.Surface != null ? entry.Surface.SampleY(pos.X, pos.Z, pos.Y) : pos.Y;
            DrawSymbolArrowPreview(overlay, entry.Surface, new Vec3(pos.X, y, pos.Z), yaw);

            StatusHint = $"{snapDesc} — 左键放置（[ / ] 旋转，或用面板按钮调朝向）";

            if (!click) return;

            PushUndo(entry);
            var sym = new MarkingSymbol
            {
                Id = NextId(ws, "sym"),
                Kind = ActiveSymbolKind,
                Color = ActiveSymbolColor,
                Text = ActiveSymbolText,
                HostCurveId = bendAlong ? hostCurveId : null,
                HostT = hostT,
                Position = new Vec3(pos.X, y, pos.Z),
                YawRad = yaw,
                Width = ActiveSymbolWidth,
                Length = ActiveSymbolLength,
                BendAlongCurve = bendAlong,
                Layer = 1
            };
            ws.Symbols.Add(sym);
            SelectedSymbolId = sym.Id;
            JunctionRenderSystem.Instance.MarkDirty(entry.Key);
            UiRevision++;
        }

        private void DrawSymbolArrowPreview(OverlayRenderSystem.Buffer overlay, SurfaceField surface, Vec3 pos, float yaw)
        {
            float y = surface != null ? surface.SampleY(pos.X, pos.Z, pos.Y) : pos.Y;
            var center3 = new float3(pos.X, y + 0.05f, pos.Z);
            var fwd = new float3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
            var right = new float3(Mathf.Cos(yaw), 0f, -Mathf.Sin(yaw));
            float halfLen = Math.Max(1.2f, ActiveSymbolLength * 0.5f);
            float headW = Math.Max(0.65f, ActiveSymbolWidth * 0.52f);
            float3 tailPt = center3 - fwd * halfLen;
            float3 tipPt = center3 + fwd * halfLen;
            float3 wingBase = tipPt - fwd * Math.Min(halfLen * 0.75f, 1.15f);

            var arrowCol = new Color(0.22f, 0.95f, 1f, 0.98f);
            overlay.DrawLine(arrowCol, new Line3.Segment(tailPt, tipPt), 0.22f);
            overlay.DrawLine(arrowCol, new Line3.Segment(tipPt, wingBase - right * headW), 0.22f);
            overlay.DrawLine(arrowCol, new Line3.Segment(tipPt, wingBase + right * headW), 0.22f);
            float cz = GetOverlayZoomScale(pos);
            DrawRingOverlay(overlay, center3, 0.28f * cz, new Color(0.22f, 0.95f, 1f, 0.85f), 0.06f * cz);
        }

        // -------------------- Helpers & Overlay Rendering --------------------

        private static void EnsureOverlayCache(JunctionRenderSystem.JunctionEntry entry)
        {
            if (entry?.Workspace == null) return;
            JunctionWorkspace ws = entry.Workspace;
            if (!entry.OverlayCacheDirty &&
                entry.CachedAnchorPoints != null &&
                entry.CachedAnchorPoints.Length == ws.Anchors.Count)
                return;

            entry.CachedBoundaryLines.Clear();
            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve c = ws.Curves[i];
                if (!c.IsBoundary) continue;
                bool isMouth = c.Id != null && c.Id.StartsWith("mouth_", StringComparison.Ordinal);
                var sampled = c.Geometry.SampleAdaptive(3.5f, 0.10f);
                if (sampled.Count < 2) continue;

                var pts = new float3[sampled.Count];
                float3 bMin = new float3(float.MaxValue);
                float3 bMax = new float3(float.MinValue);
                for (int k = 0; k < sampled.Count; k++)
                {
                    float3 p = ToSurfaceF3(entry.Surface, sampled[k], 0.035f);
                    pts[k] = p;
                    bMin = math.min(bMin, p);
                    bMax = math.max(bMax, p);
                }
                Vector3 center = new Vector3((bMin.x + bMax.x) * 0.5f, (bMin.y + bMax.y) * 0.5f, (bMin.z + bMax.z) * 0.5f);
                Vector3 size = new Vector3(Math.Max(1f, bMax.x - bMin.x + 2f), Math.Max(2f, bMax.y - bMin.y + 4f), Math.Max(1f, bMax.z - bMin.z + 2f));
                entry.CachedBoundaryLines.Add(new JunctionRenderSystem.CachedBoundaryLine
                {
                    Points = pts,
                    IsMouth = isMouth,
                    Aabb = new Bounds(center, size)
                });
            }

            if (entry.CachedAnchorPoints == null || entry.CachedAnchorPoints.Length != ws.Anchors.Count)
                entry.CachedAnchorPoints = new float3[ws.Anchors.Count];
            for (int i = 0; i < ws.Anchors.Count; i++)
                entry.CachedAnchorPoints[i] = ToSurfaceF3(entry.Surface, ws.Anchors[i].Position, 0.035f);

            entry.OverlayCacheDirty = false;
        }

        private void DrawSelectedJunctionContour(JunctionRenderSystem.JunctionEntry entry, OverlayRenderSystem.Buffer overlay)
        {
            EnsureOverlayCache(entry);
            JunctionWorkspace ws = entry.Workspace;
            var outerGlow = new Color(0.18f, 0.88f, 0.98f, 0.95f);
            var mouthCol = new Color(0.20f, 0.88f, 0.70f, 0.85f);

            Camera cam = Camera.main;
            bool hasFrustum = false;
            if (cam != null)
            {
                GeometryUtility.CalculateFrustumPlanes(cam, m_FrustumPlanes);
                hasFrustum = true;
            }

            var lines = entry.CachedBoundaryLines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (hasFrustum && !GeometryUtility.TestPlanesAABB(m_FrustumPlanes, line.Aabb))
                    continue;
                Color col = line.IsMouth ? mouthCol : outerGlow;
                float w = line.IsMouth ? 0.24f : 0.36f;
                float3[] pts = line.Points;
                for (int k = 0; k + 1 < pts.Length; k++)
                    overlay.DrawLine(col, new Line3.Segment(pts[k], pts[k + 1]), w);
            }

            // Highlight central roundabout ring if vanilla roundabout
            if (ws.IsVanillaRoundabout && ws.RoundaboutInnerRadius > 0.5f)
            {
                DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, ws.Center, 0.05f), ws.RoundaboutInnerRadius, outerGlow, 0.36f);
            }
        }

        private static float GetOverlayZoomScale(Vec3 target)
        {
            Camera cam = Camera.main;
            if (cam == null) return 1f;
            Vector3 cp = cam.transform.position;
            float dist = math.distance(new float3(cp.x, cp.y, cp.z), new float3(target.X, target.Y, target.Z));
            return CubicBezier.Clamp(dist / 55f, 0.18f, 1.35f);
        }

        private static void DrawRingOverlay(OverlayRenderSystem.Buffer overlay, float3 center, float radius, Color color, float width)
        {
            // Adaptive tessellation: 12 segments for small anchor dots (3x fewer overlay DrawLines on mega-corridors!), 20-32 for large rings
            int segs = radius < 0.75f ? 12 : (radius < 2.8f ? 20 : 32);
            float step = (math.PI * 2f) / segs;
            float3 prev = center + new float3(radius, 0f, 0f);
            for (int i = 1; i <= segs; i++)
            {
                float a = i * step;
                float3 cur = center + new float3(math.cos(a) * radius, 0f, math.sin(a) * radius);
                overlay.DrawLine(color, new Line3.Segment(prev, cur), width);
                prev = cur;
            }
        }

        private void DrawWorkspaceGuides(JunctionRenderSystem.JunctionEntry entry, OverlayRenderSystem.Buffer overlay)
        {
            if (HideGuides) return;
            EnsureOverlayCache(entry);
            JunctionWorkspace ws = entry.Workspace;
            Camera cam = Camera.main;
            bool hasCam = cam != null;
            Vector3 camPos = hasCam ? cam.transform.position : Vector3.zero;
            if (hasCam)
                GeometryUtility.CalculateFrustumPlanes(cam, m_FrustumPlanes);

            float zs = GetOverlayZoomScale(ws.Center);

            // 1. Pre-sampled, frustum-culled implicit road boundaries (zero per-frame SampleAdaptive or SurfaceField.SampleY!)
            var bndCol = new Color(0.6f, 0.7f, 0.8f, 0.22f);
            float bndW = Math.Max(0.02f, 0.055f * zs);
            var lines = entry.CachedBoundaryLines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (hasCam && !GeometryUtility.TestPlanesAABB(m_FrustumPlanes, line.Aabb))
                    continue;
                float3[] pts = line.Points;
                for (int k = 0; k + 1 < pts.Length; k++)
                    overlay.DrawLine(bndCol, new Line3.Segment(pts[k], pts[k + 1]), bndW);
            }

            if (!string.IsNullOrEmpty(SelectedCurveId) && Mode != EditMode.BendHandle)
            {
                MarkingCurve sel = ws.FindCurve(SelectedCurveId);
                if (sel != null && !sel.IsBoundary)
                {
                    var selCol = new Color(0.16f, 0.92f, 1.0f, 0.92f);
                    if (!string.IsNullOrEmpty(sel.StrokeGroupId))
                    {
                        for (int k = 0; k < ws.Curves.Count; k++)
                        {
                            if (!ws.Curves[k].IsBoundary && ws.Curves[k].StrokeGroupId == sel.StrokeGroupId)
                                DrawCurveSelectionBracket(overlay, entry, ws.Curves[k], selCol, zs);
                        }
                    }
                    else
                    {
                        DrawCurveSelectionBracket(overlay, entry, sel, selCol, zs);
                    }
                }
            }

            // Show crisp cyan selection boundary for active AreaFiller or MarkingSymbol too
            if (Mode == EditMode.FillFace && !string.IsNullOrEmpty(SelectedFillerId))
            {
                AreaFiller sf = ws.Fillers.Find(f => f.Id == SelectedFillerId);
                if (sf != null)
                {
                    List<Vec2> poly = PlanarTopology.ResolveFillerPolygon(sf, ws, entry.Faces);
                    var selCol = new Color(0.16f, 0.92f, 1.0f, 0.92f);
                    float fw = Math.Max(0.06f, 0.16f * zs);
                    if (poly.Count >= 2)
                    {
                        float y0 = entry.Surface != null ? entry.Surface.SampleY(poly[0].X, poly[0].Z, ws.Center.Y) : ws.Center.Y;
                        float3 prevP = new float3(poly[0].X, y0 + 0.08f, poly[0].Z);
                        float3 firstP = prevP;
                        for (int i = 1; i < poly.Count; i++)
                        {
                            float yi = entry.Surface != null ? entry.Surface.SampleY(poly[i].X, poly[i].Z, ws.Center.Y) : ws.Center.Y;
                            float3 curP = new float3(poly[i].X, yi + 0.08f, poly[i].Z);
                            overlay.DrawLine(selCol, new Line3.Segment(prevP, curP), fw);
                            prevP = curP;
                        }
                        overlay.DrawLine(selCol, new Line3.Segment(prevP, firstP), fw);
                    }
                }
            }
            if (Mode == EditMode.PlaceSymbol && !string.IsNullOrEmpty(SelectedSymbolId))
            {
                MarkingSymbol ss = ws.Symbols.Find(s => s.Id == SelectedSymbolId);
                if (ss != null)
                {
                    var selCol = new Color(0.16f, 0.92f, 1.0f, 0.92f);
                    float3 sp = ToSurfaceF3(entry.Surface, ss.Position, 0.085f);
                    float sr = Math.Max(0.70f, Math.Max(ss.Width, ss.Length) * 0.45f);
                    DrawRingOverlay(overlay, sp, sr, selCol, Math.Max(0.05f, 0.13f * zs));
                }
            }

            // Highlight list-hovered curve / filler / symbol in vivid gold on the 3D road (IMT hover-to-identify!)
            if (!string.IsNullOrEmpty(HoveredUiItemId))
            {
                var goldCol = new Color(1.0f, 0.80f, 0.12f, 1.0f);
                if (HoveredUiItemKind == "curve")
                {
                    MarkingCurve hc = ws.FindCurve(HoveredUiItemId);
                    if (hc != null && !hc.IsBoundary)
                    {
                        float hw = Math.Max(0.10f, 0.26f * zs);
                        if (!string.IsNullOrEmpty(hc.StrokeGroupId))
                        {
                            for (int k = 0; k < ws.Curves.Count; k++)
                            {
                                if (!ws.Curves[k].IsBoundary && ws.Curves[k].StrokeGroupId == hc.StrokeGroupId)
                                    DrawCurveRenderedHighlight(overlay, entry, ws.Curves[k], goldCol, hw, direct3D: false);
                            }
                        }
                        else
                        {
                            DrawCurveRenderedHighlight(overlay, entry, hc, goldCol, hw, direct3D: false);
                            DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, hc.Geometry.A, 0.08f), Math.Max(0.16f, 0.42f * zs), goldCol, Math.Max(0.03f, 0.08f * zs));
                            DrawRingOverlay(overlay, ToSurfaceF3(entry.Surface, hc.Geometry.D, 0.08f), Math.Max(0.16f, 0.42f * zs), goldCol, Math.Max(0.03f, 0.08f * zs));
                        }
                    }
                }
                else if (HoveredUiItemKind == "filler")
                {
                    AreaFiller hf = ws.Fillers.Find(f => f.Id == HoveredUiItemId);
                    if (hf != null)
                    {
                        List<Vec2> poly = PlanarTopology.ResolveFillerPolygon(hf, ws, entry.Faces);
                        float fw = Math.Max(0.08f, 0.26f * zs);
                        if (poly.Count >= 2)
                        {
                            float y0 = entry.Surface != null ? entry.Surface.SampleY(poly[0].X, poly[0].Z, ws.Center.Y) : ws.Center.Y;
                            float3 prevP = new float3(poly[0].X, y0 + 0.08f, poly[0].Z);
                            float3 firstP = prevP;
                            for (int i = 1; i < poly.Count; i++)
                            {
                                float yi = entry.Surface != null ? entry.Surface.SampleY(poly[i].X, poly[i].Z, ws.Center.Y) : ws.Center.Y;
                                float3 curP = new float3(poly[i].X, yi + 0.08f, poly[i].Z);
                                overlay.DrawLine(goldCol, new Line3.Segment(prevP, curP), fw);
                                prevP = curP;
                            }
                            overlay.DrawLine(goldCol, new Line3.Segment(prevP, firstP), fw);
                        }
                    }
                }
                else if (HoveredUiItemKind == "symbol")
                {
                    MarkingSymbol hs = ws.Symbols.Find(s => s.Id == HoveredUiItemId);
                    if (hs != null)
                    {
                        float3 sp = ToSurfaceF3(entry.Surface, hs.Position, 0.09f);
                        float sr = Math.Max(0.75f, Math.Max(hs.Width, hs.Length) * 0.45f);
                        DrawRingOverlay(overlay, sp, sr, goldCol, Math.Max(0.06f, 0.16f * zs));
                    }
                }
            }

            // 2. Pre-projected, frustum- and distance-culled zoom-adaptive hollow anchor rings
            float maxAnchorDist = ws.Anchors.Count > 80 ? 220f : 650f;
            float3[] anchorPts = entry.CachedAnchorPoints;
            HashSet<string> revealedDoubleParents = null;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind != AnchorKind.DoubleLineSub || string.IsNullOrEmpty(a.ParentAnchorId)) continue;
                if (IsDoubleLineSubVisible(ws, a, camPos, hasCam))
                {
                    if (revealedDoubleParents == null) revealedDoubleParents = new HashSet<string>(StringComparer.Ordinal);
                    revealedDoubleParents.Add(a.ParentAnchorId);
                }
            }

            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind == AnchorKind.Setback && !ShowSetbackAnchors) continue;
                if (a.Kind == AnchorKind.DoubleLineSub && !IsDoubleLineSubVisible(ws, a, camPos, hasCam)) continue;
                float3 pt = anchorPts[i];
                float az = 1f;
                if (hasCam)
                {
                    float dx = pt.x - camPos.x, dy = pt.y - camPos.y, dz = pt.z - camPos.z;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (dist > maxAnchorDist) continue;
                    Vector3 vp = cam.WorldToViewportPoint(new Vector3(pt.x, pt.y, pt.z));
                    if (vp.z < 0f || vp.x < -0.05f || vp.x > 1.05f || vp.y < -0.05f || vp.y > 1.05f)
                        continue;
                    az = CubicBezier.Clamp(dist / 55f, 0.18f, 1.35f);
                }

                Color col = a.Kind == AnchorKind.LaneDivider ? new Color(0.2f, 0.95f, 1f, 0.92f)
                    : a.Kind == AnchorKind.RoadEdge ? new Color(1f, 0.80f, 0.20f, 0.92f)
                    : a.Kind == AnchorKind.LaneCenter ? new Color(0.35f, 0.95f, 0.45f, 0.78f)
                    : a.Kind == AnchorKind.Setback ? new Color(0.68f, 0.56f, 0.98f, 0.88f)
                    : a.Kind == AnchorKind.Corner ? new Color(1f, 0.55f, 0.26f, 0.92f)
                    : a.Kind == AnchorKind.DoubleLineSub ? new Color(1f, 0.90f, 0.18f, 0.96f)
                    : new Color(1f, 0.45f, 0.85f, 0.95f);
                float baseRad = a.Kind == AnchorKind.LaneCenter ? 0.30f
                    : a.Kind == AnchorKind.Corner ? 0.36f
                    : a.Kind == AnchorKind.Setback ? 0.32f
                    : a.Kind == AnchorKind.DoubleLineSub ? 0.18f
                    : 0.38f;
                float radius = baseRad * az;
                float stroke = Math.Max(0.014f, 0.062f * az);
                if (a.Kind == AnchorKind.DoubleLineSub)
                {
                    radius = Math.Max(0.075f, Math.Min(0.105f, radius));
                    stroke = Math.Max(0.020f, Math.Min(0.032f, 0.045f * az));
                }
                else if (a.Kind == AnchorKind.LaneDivider && revealedDoubleParents != null && revealedDoubleParents.Contains(a.Id))
                {
                    // Gently slim parent center divider ring while left/right sub-anchors are revealed, keeping it clearly readable & clickable
                    radius = Math.Max(0.095f, Math.Min(0.135f, radius));
                    stroke = Math.Max(0.024f, Math.Min(0.038f, 0.052f * az));
                }
                DrawRingOverlay(overlay, pt, radius, col, stroke);
            }

            // Highlight currently selected filler outline in FillFace mode so you instantly see which filler #1/#2/#3 is selected!
            if (Mode == EditMode.FillFace && !string.IsNullOrEmpty(SelectedFillerId))
            {
                AreaFiller selFiller = ws.Fillers.Find(f => f.Id == SelectedFillerId);
                if (selFiller != null)
                {
                    List<Vec2> poly = PlanarTopology.ResolveFillerPolygon(selFiller, ws, entry.Faces);
                    var hiCol = new Color(0.20f, 0.92f, 1f, 0.96f);
                    float fw = Math.Max(0.05f, 0.22f * zs);
                    if (poly.Count >= 2)
                    {
                        float yFirst = entry.Surface != null ? entry.Surface.SampleY(poly[0].X, poly[0].Z, ws.Center.Y) : ws.Center.Y;
                        float3 prevP = new float3(poly[0].X, yFirst + 0.06f, poly[0].Z);
                        float3 firstP = prevP;
                        for (int i = 1; i < poly.Count; i++)
                        {
                            Vec2 b = poly[i];
                            float yb = entry.Surface != null ? entry.Surface.SampleY(b.X, b.Z, ws.Center.Y) : ws.Center.Y;
                            float3 curP = new float3(b.X, yb + 0.06f, b.Z);
                            overlay.DrawLine(hiCol, new Line3.Segment(prevP, curP), fw);
                            prevP = curP;
                        }
                        overlay.DrawLine(hiCol, new Line3.Segment(prevP, firstP), fw);
                    }
                }
            }

            // Draw curve-curve intersections ONLY in RuleSegment mode as crisp hollow rings (viewport & distance culled)
            if (Mode == EditMode.RuleSegment)
            {
                float maxInterDist = entry.Intersections.Count > 60 ? 180f : 500f;
                for (int i = 0; i < entry.Intersections.Count; i++)
                {
                    Vec2 p = entry.Intersections[i].Point;
                    float y = entry.Surface != null ? entry.Surface.SampleY(p.X, p.Z, ws.Center.Y) : ws.Center.Y;
                    float iz = 1f;
                    if (hasCam)
                    {
                        float dx = p.X - camPos.x, dy = y - camPos.y, dz = p.Z - camPos.z;
                        float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (dist > maxInterDist) continue;
                        Vector3 vp = cam.WorldToViewportPoint(new Vector3(p.X, y, p.Z));
                        if (vp.z < 0f || vp.x < -0.05f || vp.x > 1.05f || vp.y < -0.05f || vp.y > 1.05f)
                            continue;
                        iz = CubicBezier.Clamp(dist / 55f, 0.18f, 1.35f);
                    }
                    DrawRingOverlay(overlay, new float3(p.X, y + 0.04f, p.Z), 0.24f * iz, new Color(1f, 0.45f, 0.2f, 0.85f), Math.Max(0.014f, 0.055f * iz));
                }
            }
        }

        private static void DrawBezierOverlay(OverlayRenderSystem.Buffer overlay, SurfaceField surface, CubicBezier b, Color color, float width)
        {
            var pts = b.SampleAdaptive(1.6f, 0.05f);
            if (pts.Count < 2) return;
            float3 prev = ToSurfaceF3(surface, pts[0], 0.035f);
            for (int i = 1; i < pts.Count; i++)
            {
                float3 cur = ToSurfaceF3(surface, pts[i], 0.035f);
                overlay.DrawLine(color, new Line3.Segment(prev, cur), width);
                prev = cur;
            }
        }

        private static void DrawOffsetBezierOverlay(OverlayRenderSystem.Buffer overlay, SurfaceField surface, CubicBezier b, float offset, Color color, float width)
        {
            var pts = LineMeshGenerator.SampleOffsetCurve(b, offset, 1.6f, 0.05f);
            if (pts.Count < 2) return;
            float3 prev = ToSurfaceF3(surface, pts[0], 0.035f);
            for (int i = 1; i < pts.Count; i++)
            {
                float3 cur = ToSurfaceF3(surface, pts[i], 0.035f);
                overlay.DrawLine(color, new Line3.Segment(prev, cur), width);
                prev = cur;
            }
        }

        private static float3 ToSurfaceF3(SurfaceField surface, Vec3 p, float yAdd)
        {
            float y = surface != null ? surface.SampleY(p.X, p.Z, p.Y) : p.Y;
            // Allow at most +6cm above SurfaceField (e.g. minor crown tolerance), NEVER +80cm bridge guardrail heights!
            if (surface != null && p.Y > y && p.Y - y <= 0.06f)
                y = p.Y;
            float lift = Math.Max(yAdd, 0.035f);
            return new float3(p.X, y + lift, p.Z);
        }

        private static bool TryProjectMouseToPlane(float planeY, out Vec3 worldPos)
        {
            worldPos = Vec3.Zero;
            Camera cam = Camera.main;
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(Input.mousePosition);
            if (Mathf.Abs(ray.direction.y) < 1e-4f) return false;
            float t = (planeY - ray.origin.y) / ray.direction.y;
            if (t <= 0f || t > 5000f) return false;
            Vector3 p = ray.origin + ray.direction * t;
            worldPos = new Vec3(p.x, planeY, p.z);
            return true;
        }

        private static float3 ToF3(Vec3 p, float yAdd) => new float3(p.X, p.Y + yAdd, p.Z);

        private bool IsDoubleLineSubVisible(JunctionWorkspace ws, JunctionAnchor a)
        {
            Camera cam = Camera.main;
            return IsDoubleLineSubVisible(ws, a, cam != null ? cam.transform.position : Vector3.zero, cam != null);
        }

        private bool IsDoubleLineSubVisible(JunctionWorkspace ws, JunctionAnchor a, Vector3 camPos, bool hasCam)
        {
            if (a == null || a.Kind != AnchorKind.DoubleLineSub) return false;
            if (ShowDoubleLineAnchors) return true;
            if (!string.IsNullOrEmpty(m_PendingStartAnchorId) && (m_PendingStartAnchorId == a.Id || m_PendingStartAnchorId == a.ParentAnchorId))
                return true;
            if (!string.IsNullOrEmpty(SelectedCurveId) && ws != null)
            {
                MarkingCurve sel = ws.FindCurve(SelectedCurveId);
                if (sel != null && (sel.StartAnchorId == a.Id || sel.EndAnchorId == a.Id ||
                    sel.StartAnchorId == a.ParentAnchorId || sel.EndAnchorId == a.ParentAnchorId))
                    return true;
            }
            if (!hasCam)
                return m_HasLastCursor && Vec2.Distance(m_LastCursorXZ, a.Position.XZ) <= 1.25f;
            float dx = a.Position.X - camPos.x, dy = a.Position.Y - camPos.y, dz = a.Position.Z - camPos.z;
            float d2 = dx * dx + dy * dy + dz * dz;
            if (d2 <= 16f * 16f)
                return true;
            // Hovering reveals them only at close range: from afar the shrunken center ring would be hard to hit
            return d2 <= 40f * 40f && m_HasLastCursor && Vec2.Distance(m_LastCursorXZ, a.Position.XZ) <= 1.25f;
        }

        private bool HasVisibleDoubleLineSub(JunctionWorkspace ws, string parentAnchorId)
        {
            if (ws == null || string.IsNullOrEmpty(parentAnchorId)) return false;
            Camera cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            bool hasCam = cam != null;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind == AnchorKind.DoubleLineSub && a.ParentAnchorId == parentAnchorId && IsDoubleLineSubVisible(ws, a, camPos, hasCam))
                    return true;
            }
            return false;
        }

        private JunctionAnchor FindNearestAnchor(JunctionWorkspace ws, Vec2 pt, float maxDist, bool includeSetback = false)
        {
            Camera cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            bool hasCam = cam != null;
            JunctionAnchor best = null;
            float bestD = maxDist;
            for (int i = 0; i < ws.Anchors.Count; i++)
            {
                JunctionAnchor a = ws.Anchors[i];
                if (a.Kind == AnchorKind.Setback && !includeSetback) continue;
                if (a.Kind == AnchorKind.DoubleLineSub && !IsDoubleLineSubVisible(ws, a, camPos, hasCam)) continue;
                float d = Vec2.Distance(a.Position.XZ, pt);
                if (d < bestD) { bestD = d; best = a; }
            }
            return best;
        }

        private static bool TryFindNearestCurvePoint(JunctionWorkspace ws, Vec2 pt, float maxDist, out MarkingCurve best, out float bestT)
        {
            best = null;
            bestT = 0f;
            float bestD = maxDist;
            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve c = ws.Curves[i];
                if (!c.Geometry.ControlBoundsXZ().Contains(pt, maxDist + 1f)) continue;
                float t = c.Geometry.ClosestT(pt, 24);
                float d = Vec2.Distance(c.Geometry.EvaluateXZ(t), pt);
                // Prefer non-boundary curves slightly over implicit boundary curves when overlapping
                float score = d + (c.IsBoundary ? 0.25f : 0f);
                if (score < bestD)
                {
                    bestD = score;
                    best = c;
                    bestT = t;
                }
            }
            return best != null;
        }

        private static string LineKindLabel(LineStyleKind k)
        {
            switch (k)
            {
                case LineStyleKind.None: return "空白";
                case LineStyleKind.Solid: return "单实线";
                case LineStyleKind.Dashed: return "单虚线";
                case LineStyleKind.DoubleSolid: return "双实线";
                case LineStyleKind.DoubleDashed: return "双虚线";
                case LineStyleKind.SolidDashed: return "实虚线";
                case LineStyleKind.DashedSolid: return "虚实线";
                case LineStyleKind.ThickDashed: return "粗虚线";
                case LineStyleKind.SharkTeeth: return "鲨鱼齿";
                case LineStyleKind.Crosswalk: return "人行横道";
                case LineStyleKind.BikeCrossing: return "非机动横道";
                case LineStyleKind.StopLine: return "停止线";
                case LineStyleKind.RaisedCurb3D: return "3D 矮路缘";
                case LineStyleKind.ShutoBlockLane: return "首都高双边彩块";
                case LineStyleKind.ShutoChevronLane: return "彩底白边 >";
                case LineStyleKind.ColoredLaneBand: return "整车道纯色带";
                case LineStyleKind.ShutoEdgeBlocks: return "单边彩块线";
                case LineStyleKind.SpeedReductionTeeth: return "纵向减速锯齿";
                case LineStyleKind.RumbleStripBars: return "横向震荡条";
                case LineStyleKind.ShutoShoulderHatch: return "斜纹路肩带";
                case LineStyleKind.StopYield: return "停车让行线";
                case LineStyleKind.SlowYield: return "减速让行线";
                default: return "标线";
            }
        }

        private static string FillerKindLabel(FillerKind k)
        {
            switch (k)
            {
                case FillerKind.Solid: return "纯色铺装";
                case FillerKind.Hatch: return "斜纹导流";
                case FillerKind.Chevron: return "V型导流";
                case FillerKind.BoxGrid: return "网格禁停";
                default: return "填充";
            }
        }
    }
}
