using System;
using System.Collections.Generic;
using System.Globalization;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// External save-data DTOs and geometric junction signature matching.
    /// Saved to ModsData/JunctionMarkings/Saves/&lt;cityGuid&gt;/&lt;saveGuid&gt;.json without touching CS2's save file.
    /// Matching uses world position + arm heading fingerprint so markings reliably rebind after reloads or unrelated road edits!
    /// </summary>
    public sealed class SaveBundleDto
    {
        public int FormatVersion = 1;
        public string CityId = "";
        public string SaveId = "";
        public long SavedUtcTicks;
        public List<SavedJunctionDto> Junctions = new List<SavedJunctionDto>();
    }

    public sealed class SavedJunctionDto
    {
        public string Key = "";
        public string CustomName = "";
        public float CenterX, CenterY, CenterZ;
        public float Radius;
        public bool IsVanillaRoundabout;
        public bool IsMultiNodeCluster;
        public bool IsRoadSegment;
        public bool IsHybridCluster;
        public bool HideVanillaLines = false;
        public bool HideVanillaArrows = false;
        public List<float> ArmAnglesDeg = new List<float>();
        public List<float> NodeCentersXYZ = new List<float>();
        public List<float> EdgeCentersXYZ = new List<float>();

        public List<SavedAnchorDto> CustomAnchors = new List<SavedAnchorDto>();
        public List<SavedAnchorOffsetDto> AnchorOffsets = new List<SavedAnchorOffsetDto>();
        public List<SavedCurveDto> Curves = new List<SavedCurveDto>();
        public List<SavedFillerDto> Fillers = new List<SavedFillerDto>();
        public List<SavedSymbolDto> Symbols = new List<SavedSymbolDto>();
    }

    public sealed class SavedAnchorDto
    {
        public string Id;
        public int Kind;
        public float X, Y, Z;
        public float DirX, DirZ;
        public string HostCurveId;
        public float HostT;
        public string ParentAnchorId;
        public int DoubleLineSide;
    }

    public sealed class SavedAnchorOffsetDto
    {
        public string Id;
        public float Dx, Dz;
    }

    public sealed class SavedCurveDto
    {
        public string Id;
        public string StartAnchorId;
        public string EndAnchorId;
        public bool IsStraight;
        public bool UseFixedGeometry;
        public string StrokeGroupId;
        public float[] FixedPts; // 12 floats: A.xyz, B.xyz, C.xyz, D.xyz when UseFixedGeometry == true
        public float StartHandleScale = 1f;
        public float EndHandleScale = 1f;
        public float StartOffX, StartOffZ;
        public float EndOffX, EndOffZ;
        public List<SavedRuleDto> Rules = new List<SavedRuleDto>();
    }

    public sealed class SavedRuleDto
    {
        public string Id;
        public string FromCurveId;
        public int FromHitIndex;
        public float FromT;
        public string ToCurveId;
        public int ToHitIndex;
        public float ToT = 1f;
        public LineStyle Style = new LineStyle();
    }

    public sealed class SavedFillerDto
    {
        public string Id;
        public int Kind;
        public int Color;
        public int BorderColor;
        public bool DrawBorder = true;
        public float BorderWidth = 0.18f;
        public float StripeWidth = 0.40f;
        public float StripeSpacing = 1.00f;
        public float AngleDeg = 45f;
        public float Phase;
        public float Inset;
        public float HeightOffset;
        public int Layer;
        public float SeedX, SeedZ;
        public List<float> ExtraSeedsXZ; // x, z pairs of merged regions; null for a single region
        public List<BoundaryArcRef> BoundaryArcs = new List<BoundaryArcRef>();
        public List<float> FallbackXY = new List<float>();
    }

    public sealed class SavedSymbolDto
    {
        public string Id;
        public int Kind;
        public int Color;
        public string Text;
        public string HostCurveId;
        public float HostT;
        public float LateralOffset;
        public float X, Y, Z;
        public float YawRad;
        public float Width;
        public float Length;
        public bool BendAlongCurve = true;
        public int Layer = 1;
    }

    public static class JunctionStoreCodec
    {
        public const float MaxMatchDistance = 6.0f;

        /// <summary>Deterministic key based on rounded 0.25m centroid + arm/edge count.</summary>
        public static string BuildKey(Vec3 center, int armCount, bool isCluster, bool isRoadSegment = false, bool isHybrid = false)
        {
            int qx = (int)Math.Round(center.X * 4f);
            int qz = (int)Math.Round(center.Z * 4f);
            string prefix = isHybrid ? "H" : (isRoadSegment ? "E" : (isCluster ? "C" : "N"));
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}", prefix, qx, qz, armCount);
        }

        public static SavedJunctionDto Export(JunctionWorkspace ws)
        {
            var dto = new SavedJunctionDto
            {
                Key = ws.Key,
                CustomName = ws.CustomName ?? "",
                CenterX = ws.Center.X,
                CenterY = ws.Center.Y,
                CenterZ = ws.Center.Z,
                Radius = ws.Radius,
                IsVanillaRoundabout = ws.IsVanillaRoundabout,
                IsMultiNodeCluster = ws.IsMultiNodeCluster,
                IsRoadSegment = ws.IsRoadSegment,
                IsHybridCluster = ws.IsHybridCluster,
                HideVanillaLines = ws.HideVanillaLines,
                HideVanillaArrows = ws.HideVanillaArrows
            };

            foreach (ArmInfo arm in ws.Arms)
                dto.ArmAnglesDeg.Add((float)(Math.Atan2(arm.InwardDir.Z, arm.InwardDir.X) * 180.0 / Math.PI));
            dto.ArmAnglesDeg.Sort();

            foreach (Vec3 nc in ws.NodeCenters)
            {
                dto.NodeCentersXYZ.Add(nc.X);
                dto.NodeCentersXYZ.Add(nc.Y);
                dto.NodeCentersXYZ.Add(nc.Z);
            }

            foreach (Vec3 sc in ws.SegmentCenters)
            {
                dto.EdgeCentersXYZ.Add(sc.X);
                dto.EdgeCentersXYZ.Add(sc.Y);
                dto.EdgeCentersXYZ.Add(sc.Z);
            }

            foreach (JunctionAnchor a in ws.Anchors)
            {
                if (a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint)
                {
                    dto.CustomAnchors.Add(new SavedAnchorDto
                    {
                        Id = a.Id, Kind = (int)a.Kind,
                        X = a.Position.X, Y = a.Position.Y, Z = a.Position.Z,
                        DirX = a.InwardDir.X, DirZ = a.InwardDir.Z,
                        HostCurveId = a.HostCurveId, HostT = a.HostT,
                        ParentAnchorId = a.ParentAnchorId, DoubleLineSide = a.DoubleLineSide
                    });
                }
            }

            foreach (var kv in ws.AnchorOffsets)
            {
                if (kv.Value.LengthSq > 1e-6f)
                    dto.AnchorOffsets.Add(new SavedAnchorOffsetDto { Id = kv.Key, Dx = kv.Value.X, Dz = kv.Value.Z });
            }

            foreach (MarkingCurve c in ws.Curves)
            {
                if (c.IsBoundary && c.Rules.Count == 0) continue;
                var sc = new SavedCurveDto
                {
                    Id = c.Id,
                    StartAnchorId = c.StartAnchorId,
                    EndAnchorId = c.EndAnchorId,
                    IsStraight = c.IsStraight,
                    UseFixedGeometry = c.UseFixedGeometry,
                    StrokeGroupId = c.StrokeGroupId,
                    FixedPts = c.UseFixedGeometry
                        ? new[]
                        {
                            c.Geometry.A.X, c.Geometry.A.Y, c.Geometry.A.Z,
                            c.Geometry.B.X, c.Geometry.B.Y, c.Geometry.B.Z,
                            c.Geometry.C.X, c.Geometry.C.Y, c.Geometry.C.Z,
                            c.Geometry.D.X, c.Geometry.D.Y, c.Geometry.D.Z
                        }
                        : null,
                    StartHandleScale = c.StartHandleScale,
                    EndHandleScale = c.EndHandleScale,
                    StartOffX = c.StartHandleOffset.X,
                    StartOffZ = c.StartHandleOffset.Z,
                    EndOffX = c.EndHandleOffset.X,
                    EndOffZ = c.EndHandleOffset.Z
                };
                foreach (CurveRule r in c.Rules)
                {
                    sc.Rules.Add(new SavedRuleDto
                    {
                        Id = r.Id,
                        FromCurveId = r.FromCurveId, FromHitIndex = r.FromHitIndex, FromT = r.FromT,
                        ToCurveId = r.ToCurveId, ToHitIndex = r.ToHitIndex, ToT = r.ToT,
                        Style = r.Style.Clone()
                    });
                }
                dto.Curves.Add(sc);
            }

            foreach (AreaFiller f in ws.Fillers)
            {
                var sf = new SavedFillerDto
                {
                    Id = f.Id, Kind = (int)f.Kind, Color = (int)f.Color, BorderColor = (int)f.BorderColor,
                    DrawBorder = f.DrawBorder, BorderWidth = f.BorderWidth,
                    StripeWidth = f.StripeWidth, StripeSpacing = f.StripeSpacing,
                    AngleDeg = f.AngleDeg, Phase = f.Phase, Inset = f.Inset, HeightOffset = f.HeightOffset, Layer = f.Layer,
                    SeedX = f.SeedPoint.X, SeedZ = f.SeedPoint.Z
                };
                if (f.ExtraSeeds.Count > 0)
                {
                    sf.ExtraSeedsXZ = new List<float>();
                    foreach (Vec2 p in f.ExtraSeeds) { sf.ExtraSeedsXZ.Add(p.X); sf.ExtraSeedsXZ.Add(p.Z); }
                }
                sf.BoundaryArcs.AddRange(f.BoundaryArcs);
                foreach (Vec2 p in f.FallbackPolygon) { sf.FallbackXY.Add(p.X); sf.FallbackXY.Add(p.Z); }
                dto.Fillers.Add(sf);
            }

            foreach (MarkingSymbol s in ws.Symbols)
            {
                dto.Symbols.Add(new SavedSymbolDto
                {
                    Id = s.Id, Kind = (int)s.Kind, Color = (int)s.Color, Text = s.Text,
                    HostCurveId = s.HostCurveId, HostT = s.HostT, LateralOffset = s.LateralOffset,
                    X = s.Position.X, Y = s.Position.Y, Z = s.Position.Z,
                    YawRad = s.YawRad, Width = s.Width, Length = s.Length,
                    BendAlongCurve = s.BendAlongCurve, Layer = s.Layer
                });
            }

            return dto;
        }

        /// <summary>Applies a saved DTO onto a freshly extracted live JunctionWorkspace (preserving live boundary anchors &amp; curves).</summary>
        public static void ApplyToWorkspace(SavedJunctionDto dto, JunctionWorkspace live)
        {
            if (dto == null || live == null) return;
            live.CustomName = dto.CustomName ?? "";
            live.HideVanillaLines = dto.HideVanillaLines;
            live.HideVanillaArrows = dto.HideVanillaArrows;

            live.Anchors.RemoveAll(a => a.Kind == AnchorKind.FreePoint || a.Kind == AnchorKind.CurvePoint);
            live.ResetAnchorOffsets();
            if (dto.AnchorOffsets != null)
            {
                foreach (SavedAnchorOffsetDto ao in dto.AnchorOffsets)
                {
                    JunctionAnchor a = live.FindAnchor(ao.Id);
                    if (a != null)
                    {
                        var off = new Vec2(ao.Dx, ao.Dz);
                        a.Position = new Vec3(a.DefaultPosition.X + off.X, a.DefaultPosition.Y, a.DefaultPosition.Z + off.Z);
                        live.AnchorOffsets[a.Id] = off;
                    }
                }
            }
            live.Curves.RemoveAll(c => !c.IsBoundary);
            foreach (MarkingCurve bc in live.Curves) bc.Rules.Clear();
            live.Fillers.Clear();
            live.Symbols.Clear();

            foreach (SavedAnchorDto sa in dto.CustomAnchors)
            {
                live.Anchors.Add(new JunctionAnchor
                {
                    Id = sa.Id, Kind = (AnchorKind)sa.Kind, ArmIndex = -1,
                    Position = new Vec3(sa.X, sa.Y, sa.Z),
                    InwardDir = new Vec2(sa.DirX, sa.DirZ),
                    HostCurveId = sa.HostCurveId, HostT = sa.HostT,
                    ParentAnchorId = sa.ParentAnchorId, DoubleLineSide = (sbyte)sa.DoubleLineSide
                });
            }

            foreach (SavedCurveDto sc in dto.Curves)
            {
                MarkingCurve existing = live.FindCurve(sc.Id);
                if (existing != null && existing.IsBoundary)
                {
                    foreach (SavedRuleDto sr in sc.Rules) existing.Rules.Add(ToRule(sr));
                    continue;
                }
                var c = new MarkingCurve
                {
                    Id = sc.Id,
                    StartAnchorId = sc.StartAnchorId,
                    EndAnchorId = sc.EndAnchorId,
                    IsStraight = sc.IsStraight,
                    UseFixedGeometry = sc.UseFixedGeometry,
                    StrokeGroupId = sc.StrokeGroupId,
                    StartHandleScale = sc.StartHandleScale,
                    EndHandleScale = sc.EndHandleScale,
                    StartHandleOffset = new Vec2(sc.StartOffX, sc.StartOffZ),
                    EndHandleOffset = new Vec2(sc.EndOffX, sc.EndOffZ)
                };
                if (sc.UseFixedGeometry && sc.FixedPts != null && sc.FixedPts.Length == 12)
                {
                    c.Geometry = new CubicBezier(
                        new Vec3(sc.FixedPts[0], sc.FixedPts[1], sc.FixedPts[2]),
                        new Vec3(sc.FixedPts[3], sc.FixedPts[4], sc.FixedPts[5]),
                        new Vec3(sc.FixedPts[6], sc.FixedPts[7], sc.FixedPts[8]),
                        new Vec3(sc.FixedPts[9], sc.FixedPts[10], sc.FixedPts[11]));
                }
                foreach (SavedRuleDto sr in sc.Rules) c.Rules.Add(ToRule(sr));
                live.Curves.Add(c);
            }

            foreach (SavedFillerDto sf in dto.Fillers)
            {
                var f = new AreaFiller
                {
                    Id = sf.Id, Kind = (FillerKind)sf.Kind, Color = (MarkingColor)sf.Color, BorderColor = (MarkingColor)sf.BorderColor,
                    DrawBorder = sf.DrawBorder, BorderWidth = sf.BorderWidth,
                    StripeWidth = sf.StripeWidth, StripeSpacing = sf.StripeSpacing,
                    AngleDeg = sf.AngleDeg, Phase = sf.Phase, Inset = sf.Inset, HeightOffset = sf.HeightOffset, Layer = sf.Layer,
                    SeedPoint = new Vec2(sf.SeedX, sf.SeedZ)
                };
                if (sf.ExtraSeedsXZ != null)
                    for (int i = 0; i + 1 < sf.ExtraSeedsXZ.Count; i += 2)
                        f.ExtraSeeds.Add(new Vec2(sf.ExtraSeedsXZ[i], sf.ExtraSeedsXZ[i + 1]));
                f.BoundaryArcs.AddRange(sf.BoundaryArcs);
                for (int i = 0; i + 1 < sf.FallbackXY.Count; i += 2)
                    f.FallbackPolygon.Add(new Vec2(sf.FallbackXY[i], sf.FallbackXY[i + 1]));
                live.Fillers.Add(f);
            }

            foreach (SavedSymbolDto ss in dto.Symbols)
            {
                live.Symbols.Add(new MarkingSymbol
                {
                    Id = ss.Id, Kind = (SymbolKind)ss.Kind, Color = (MarkingColor)ss.Color, Text = ss.Text,
                    HostCurveId = ss.HostCurveId, HostT = ss.HostT, LateralOffset = ss.LateralOffset,
                    Position = new Vec3(ss.X, ss.Y, ss.Z),
                    YawRad = ss.YawRad, Width = ss.Width, Length = ss.Length,
                    BendAlongCurve = ss.BendAlongCurve, Layer = ss.Layer
                });
            }

            live.RepairDuplicateIds();
            live.RebuildCurveGeometries();
        }

        /// <summary>Scores geometric compatibility [0..1] between a saved junction and a live candidate position/arms.</summary>
        public static float MatchScore(SavedJunctionDto saved, Vec3 liveCenter, IList<float> liveArmAnglesDeg)
        {
            float dist = Vec3.DistanceXZ(new Vec3(saved.CenterX, saved.CenterY, saved.CenterZ), liveCenter);
            if (dist > MaxMatchDistance) return 0f;
            float posScore = 1f - dist / MaxMatchDistance;
            if (saved.ArmAnglesDeg.Count == 0 || liveArmAnglesDeg == null || liveArmAnglesDeg.Count == 0)
                return posScore * 0.7f;

            int matched = 0;
            for (int i = 0; i < saved.ArmAnglesDeg.Count; i++)
            {
                float a = saved.ArmAnglesDeg[i];
                bool ok = false;
                for (int j = 0; j < liveArmAnglesDeg.Count; j++)
                {
                    float diff = Math.Abs(a - liveArmAnglesDeg[j]) % 360f;
                    if (diff > 180f) diff = 360f - diff;
                    if (diff <= 15f) { ok = true; break; }
                }
                if (ok) matched++;
            }
            float armScore = matched / (float)Math.Max(saved.ArmAnglesDeg.Count, liveArmAnglesDeg.Count);
            return posScore * 0.5f + armScore * 0.5f;
        }

        private static int s_FallbackRuleSeq;

        private static CurveRule ToRule(SavedRuleDto sr) => new CurveRule
        {
            Id = !string.IsNullOrEmpty(sr.Id) ? sr.Id : $"r_ld_{++s_FallbackRuleSeq}",
            FromCurveId = sr.FromCurveId, FromHitIndex = sr.FromHitIndex, FromT = sr.FromT,
            ToCurveId = sr.ToCurveId, ToHitIndex = sr.ToHitIndex, ToT = sr.ToT,
            Style = sr.Style != null ? sr.Style.Clone() : new LineStyle()
        };
    }

    /// <summary>
    /// Pure deterministic ordering rules for the saved junction/road list in the UI and external save file.
    /// </summary>
    public static class JunctionListOrder
    {
        /// <summary>
        /// UI display order: active/selected junction pinned at #1, then remaining entries sorted by
        /// TouchOrder descending (most recently edited/created first), with Key as deterministic tie-breaker.
        /// </summary>
        public static int CompareForDisplay(string keyA, long touchOrderA, string keyB, long touchOrderB, string activeKey)
        {
            bool aActive = !string.IsNullOrEmpty(activeKey) && string.Equals(keyA, activeKey, StringComparison.Ordinal);
            bool bActive = !string.IsNullOrEmpty(activeKey) && string.Equals(keyB, activeKey, StringComparison.Ordinal);
            if (aActive != bActive) return aActive ? -1 : 1;

            int byTouch = touchOrderB.CompareTo(touchOrderA);
            if (byTouch != 0) return byTouch;

            return string.CompareOrdinal(keyA ?? "", keyB ?? "");
        }

        /// <summary>
        /// Save order: ascending by TouchOrder (oldest first, most recently edited last) so reloading
        /// the external JSON restores exact recency ordering without changing the save schema.
        /// </summary>
        public static int CompareForSave(string keyA, long touchOrderA, string keyB, long touchOrderB)
        {
            int byTouch = touchOrderA.CompareTo(touchOrderB);
            if (byTouch != 0) return byTouch;

            return string.CompareOrdinal(keyA ?? "", keyB ?? "");
        }
    }

    public enum SaveOverwriteDecision
    {
        WritePrimaryAndLatest = 0,
        WritePrimaryOnly = 1,
        WriteRecoveryOnly = 2,
        SkipPreserveExisting = 3
    }

    /// <summary>
    /// Pure save-safety rules preventing silent marking loss when roads change or a save file fails to load.
    /// </summary>
    public static class JunctionSaveGuard
    {
        public static bool HasAnyMarkings(SavedJunctionDto dto)
        {
            if (dto == null) return false;
            return (dto.Curves != null && dto.Curves.Count > 0) ||
                   (dto.Fillers != null && dto.Fillers.Count > 0) ||
                   (dto.Symbols != null && dto.Symbols.Count > 0) ||
                   dto.HideVanillaLines ||
                   dto.HideVanillaArrows;
        }

        public static SaveOverwriteDecision DecideSaveTarget(
            bool loadPending,
            bool loadFailed,
            int mergedJunctionCount,
            bool primaryHasExistingData,
            bool latestHasExistingData,
            bool userModifiedSinceLoad)
        {
            if (loadPending)
                return SaveOverwriteDecision.SkipPreserveExisting;

            if (loadFailed)
                return mergedJunctionCount > 0
                    ? SaveOverwriteDecision.WriteRecoveryOnly
                    : SaveOverwriteDecision.SkipPreserveExisting;

            if (mergedJunctionCount == 0)
            {
                if (!userModifiedSinceLoad && (primaryHasExistingData || latestHasExistingData))
                    return SaveOverwriteDecision.SkipPreserveExisting;
                if (latestHasExistingData)
                    return SaveOverwriteDecision.WritePrimaryOnly;
            }

            return SaveOverwriteDecision.WritePrimaryAndLatest;
        }

        /// <summary>
        /// Merges unmatched saved junctions with live junctions without duplicating any live key
        /// or centroid, keeping live junctions at the end so their recency order stays intact.
        /// </summary>
        public static List<SavedJunctionDto> MergeLiveAndUnmatched(
            IReadOnlyList<SavedJunctionDto> liveJunctions,
            IReadOnlyList<SavedJunctionDto> unmatchedJunctions)
        {
            int cap = (liveJunctions?.Count ?? 0) + (unmatchedJunctions?.Count ?? 0);
            var merged = new List<SavedJunctionDto>(cap);

            var liveKeys = new HashSet<string>(StringComparer.Ordinal);
            if (liveJunctions != null)
            {
                for (int i = 0; i < liveJunctions.Count; i++)
                {
                    if (!string.IsNullOrEmpty(liveJunctions[i]?.Key))
                        liveKeys.Add(liveJunctions[i].Key);
                }
            }

            if (unmatchedJunctions != null)
            {
                var seenUnmatchedKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < unmatchedJunctions.Count; i++)
                {
                    SavedJunctionDto u = unmatchedJunctions[i];
                    if (!HasAnyMarkings(u)) continue;
                    if (!string.IsNullOrEmpty(u.Key))
                    {
                        if (liveKeys.Contains(u.Key) || !seenUnmatchedKeys.Add(u.Key))
                            continue;
                    }
                    else if (liveJunctions != null)
                    {
                        bool dupPos = false;
                        for (int k = 0; k < liveJunctions.Count; k++)
                        {
                            SavedJunctionDto lv = liveJunctions[k];
                            if (lv == null) continue;
                            float dx = lv.CenterX - u.CenterX, dz = lv.CenterZ - u.CenterZ;
                            if (dx * dx + dz * dz < 1.0f && lv.IsRoadSegment == u.IsRoadSegment)
                            {
                                dupPos = true;
                                break;
                            }
                        }
                        if (dupPos) continue;
                    }
                    merged.Add(u);
                }
            }

            if (liveJunctions != null)
            {
                for (int i = 0; i < liveJunctions.Count; i++)
                {
                    if (liveJunctions[i] != null)
                        merged.Add(liveJunctions[i]);
                }
            }

            return merged;
        }
    }
}
