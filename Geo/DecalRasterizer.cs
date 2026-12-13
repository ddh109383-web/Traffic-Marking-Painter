using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Pure C# top-down XZ tile rasterizer (no UnityEngine dependency) that bakes
    /// JunctionMeshSet vector paint triangles into anti-aliased (2x2 SSAA) RGBA32
    /// decal tile bitmaps for Unity HDRP DecalProjector projection onto CS2's Roads layer.
    ///
    /// Key properties:
    /// - Reuses 100% of JunctionMesher output (lines, dashes, chevrons, Shuto lanes, fillers, arrows, TrueType text).
    /// - Skips MarkingColor.Concrete (3D raised curbs stay real 3D MeshRenderers).
    /// - Partitions long corridors into tight non-overlapping XZ tiles (<= 24m) with per-tile tight [MinY..MaxY]
    ///   so multi-level overpasses never bleed onto lower road decks.
    /// - Resolves overlapping layers (e.g. white chevrons on terracotta bands, arrows on crosswalks) using
    ///   exact per-subpixel draped Y height + paint priority tiebreak.
    /// - Applies seamless world-space weathered asphalt grime mottling and 1-pass alpha-edge color dilation
    ///   to eliminate dark bilinear/mipmap fringes.
    /// </summary>
    public static class DecalRasterizer
    {
        public const float DefaultMaxTileMeters = 24f;
        public const float DefaultPixelsPerMeter = 36f;
        public const float OuterPadMeters = 0.28f;
        public const int MinTexDim = 128;
        public const int MaxTexDim = 1024;

        public sealed class TileBitmap
        {
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
            public float MinY;
            public float MaxY;
            public int Width;
            public int Height;
            /// <summary>Bottom-to-top RGBA32 pixels matching Unity Texture2D.LoadRawTextureData / SetPixels32 layout.</summary>
            public byte[] RgbaBytes;
            public int CoveredPixels;

            public float SpanX => MaxX - MinX;
            public float SpanZ => MaxZ - MinZ;
            public float CenterX => 0.5f * (MinX + MaxX);
            public float CenterZ => 0.5f * (MinZ + MaxZ);
            public float CenterY => 0.5f * (MinY + MaxY);
            /// <summary>Tight vertical projection box depth covering bridge crown/warp without hitting lower decks.</summary>
            public float ProjectionDepth => Math.Max(1.6f, (MaxY - MinY) + 1.4f);
        }

        private struct Tri2D
        {
            public float X0, Y0, Z0;
            public float X1, Y1, Z1;
            public float X2, Y2, Z2;
            public float MinX, MaxX, MinZ, MaxZ;
            public float MinY, MaxY;
            public byte ColorId;   // 1 + (int)MarkingColor
            public byte Priority;  // Tiebreak when |yA - yB| < 0.5mm
        }

        /// <summary>
        /// Rasterizes all flat painted colors in <paramref name="meshes"/> into occupied XZ decal tiles.
        /// MarkingColor.Concrete is intentionally skipped so raised 3D curbs keep real 3D meshes.
        /// </summary>
        public static List<TileBitmap> BakeTiles(
            JunctionMeshSet meshes,
            float maxTileMeters = DefaultMaxTileMeters,
            float pixelsPerMeter = DefaultPixelsPerMeter)
        {
            var result = new List<TileBitmap>();
            if (meshes == null || meshes.ByColor.Count == 0)
                return result;

            if (maxTileMeters < 4f) maxTileMeters = 4f;
            if (pixelsPerMeter < 8f) pixelsPerMeter = 8f;

            // 1. Collect all flat upward painted triangles (skip Concrete 3D curbs & vertical side walls)
            var tris = new List<Tri2D>(meshes.TotalTriangles);
            float gMinX = float.MaxValue, gMaxX = float.MinValue;
            float gMinZ = float.MaxValue, gMaxZ = float.MinValue;

            foreach (var kv in meshes.ByColor)
            {
                if (kv.Key == MarkingColor.Concrete)
                    continue;
                MeshData md = kv.Value;
                if (md == null || md.Indices.Count < 3)
                    continue;

                byte colorId = (byte)((int)kv.Key + 1);
                byte prio = ColorPriority(kv.Key);
                var pos = md.Positions;
                var nrm = md.Normals;
                var idx = md.Indices;

                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    int ia = idx[i], ib = idx[i + 1], ic = idx[i + 2];
                    if (ia < 0 || ib < 0 || ic < 0 || ia >= pos.Count || ib >= pos.Count || ic >= pos.Count)
                        continue;

                    // Skip vertical side walls if any exist
                    if (ia < nrm.Count && ib < nrm.Count && ic < nrm.Count)
                    {
                        float avgNy = (nrm[ia].Y + nrm[ib].Y + nrm[ic].Y) * (1f / 3f);
                        if (Math.Abs(avgNy) < 0.25f)
                            continue;
                    }

                    Vec3 a = pos[ia], b = pos[ib], c = pos[ic];
                    // Skip degenerate XZ triangles
                    float area2 = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
                    if (Math.Abs(area2) < 1e-8f)
                        continue;

                    // Ensure consistent CCW winding in XZ (area2 > 0) for edge tests
                    if (area2 < 0f)
                    {
                        Vec3 tmp = b;
                        b = c;
                        c = tmp;
                    }

                    float minX = Math.Min(a.X, Math.Min(b.X, c.X));
                    float maxX = Math.Max(a.X, Math.Max(b.X, c.X));
                    float minZ = Math.Min(a.Z, Math.Min(b.Z, c.Z));
                    float maxZ = Math.Max(a.Z, Math.Max(b.Z, c.Z));
                    float minY = Math.Min(a.Y, Math.Min(b.Y, c.Y));
                    float maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));

                    tris.Add(new Tri2D
                    {
                        X0 = a.X, Y0 = a.Y, Z0 = a.Z,
                        X1 = b.X, Y1 = b.Y, Z1 = b.Z,
                        X2 = c.X, Y2 = c.Y, Z2 = c.Z,
                        MinX = minX, MaxX = maxX,
                        MinZ = minZ, MaxZ = maxZ,
                        MinY = minY, MaxY = maxY,
                        ColorId = colorId,
                        Priority = prio
                    });

                    if (minX < gMinX) gMinX = minX;
                    if (maxX > gMaxX) gMaxX = maxX;
                    if (minZ < gMinZ) gMinZ = minZ;
                    if (maxZ > gMaxZ) gMaxZ = maxZ;
                }
            }

            if (tris.Count == 0)
                return result;

            // Pad global outer bounds so clamp-to-edge always hits transparent margin on outer edges
            gMinX -= OuterPadMeters;
            gMaxX += OuterPadMeters;
            gMinZ -= OuterPadMeters;
            gMaxZ += OuterPadMeters;

            float totalSpanX = Math.Max(0.5f, gMaxX - gMinX);
            float totalSpanZ = Math.Max(0.5f, gMaxZ - gMinZ);

            int tilesX = Math.Max(1, (int)Math.Ceiling(totalSpanX / maxTileMeters));
            int tilesZ = Math.Max(1, (int)Math.Ceiling(totalSpanZ / maxTileMeters));
            float cellW = totalSpanX / tilesX;
            float cellH = totalSpanZ / tilesZ;

            // 2. Bucket triangle indices into occupied grid cells
            var buckets = new Dictionary<int, List<int>>();
            for (int ti = 0; ti < tris.Count; ti++)
            {
                Tri2D t = tris[ti];
                int cx0 = ClampInt((int)Math.Floor((t.MinX - gMinX) / cellW), 0, tilesX - 1);
                int cx1 = ClampInt((int)Math.Floor((t.MaxX - gMinX) / cellW), 0, tilesX - 1);
                int cz0 = ClampInt((int)Math.Floor((t.MinZ - gMinZ) / cellH), 0, tilesZ - 1);
                int cz1 = ClampInt((int)Math.Floor((t.MaxZ - gMinZ) / cellH), 0, tilesZ - 1);

                for (int cz = cz0; cz <= cz1; cz++)
                {
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        int key = cz * tilesX + cx;
                        if (!buckets.TryGetValue(key, out List<int> list))
                        {
                            list = new List<int>(32);
                            buckets[key] = list;
                        }
                        list.Add(ti);
                    }
                }
            }

            // 3. Rasterize each occupied cell
            foreach (var kv in buckets)
            {
                int key = kv.Key;
                int cx = key % tilesX;
                int cz = key / tilesX;
                List<int> cellTris = kv.Value;
                if (cellTris.Count == 0) continue;

                float cellMinX = gMinX + cx * cellW;
                float cellMaxX = (cx == tilesX - 1) ? gMaxX : (gMinX + (cx + 1) * cellW);
                float cellMinZ = gMinZ + cz * cellH;
                float cellMaxZ = (cz == tilesZ - 1) ? gMaxZ : (gMinZ + (cz + 1) * cellH);

                // Tighten outer bounds where there is no neighbor cell, while keeping exact shared edges
                // where adjacent tiles meet so there is zero double-projection seam and zero gap!
                float tMinX = float.MaxValue, tMaxX = float.MinValue;
                float tMinZ = float.MaxValue, tMaxZ = float.MinValue;
                float tMinY = float.MaxValue, tMaxY = float.MinValue;
                for (int i = 0; i < cellTris.Count; i++)
                {
                    Tri2D t = tris[cellTris[i]];
                    if (t.MinX < tMinX) tMinX = t.MinX;
                    if (t.MaxX > tMaxX) tMaxX = t.MaxX;
                    if (t.MinZ < tMinZ) tMinZ = t.MinZ;
                    if (t.MaxZ > tMaxZ) tMaxZ = t.MaxZ;
                    if (t.MinY < tMinY) tMinY = t.MinY;
                    if (t.MaxY > tMaxY) tMaxY = t.MaxY;
                }

                bool hasLeft = cx > 0 && buckets.ContainsKey(cz * tilesX + (cx - 1));
                bool hasRight = cx < tilesX - 1 && buckets.ContainsKey(cz * tilesX + (cx + 1));
                bool hasDown = cz > 0 && buckets.ContainsKey((cz - 1) * tilesX + cx);
                bool hasUp = cz < tilesZ - 1 && buckets.ContainsKey((cz + 1) * tilesX + cx);

                float bMinX = hasLeft ? cellMinX : Math.Max(cellMinX, tMinX - OuterPadMeters);
                float bMaxX = hasRight ? cellMaxX : Math.Min(cellMaxX, tMaxX + OuterPadMeters);
                float bMinZ = hasDown ? cellMinZ : Math.Max(cellMinZ, tMinZ - OuterPadMeters);
                float bMaxZ = hasUp ? cellMaxZ : Math.Min(cellMaxZ, tMaxZ + OuterPadMeters);

                if (bMaxX - bMinX < 0.25f)
                {
                    float m = 0.5f * (bMinX + bMaxX);
                    bMinX = m - 0.25f;
                    bMaxX = m + 0.25f;
                }
                if (bMaxZ - bMinZ < 0.25f)
                {
                    float m = 0.5f * (bMinZ + bMaxZ);
                    bMinZ = m - 0.25f;
                    bMaxZ = m + 0.25f;
                }

                int texW = ChoosePow2((int)Math.Ceiling((bMaxX - bMinX) * pixelsPerMeter));
                int texH = ChoosePow2((int)Math.Ceiling((bMaxZ - bMinZ) * pixelsPerMeter));

                TileBitmap tile = RasterizeCell(tris, cellTris, bMinX, bMaxX, bMinZ, bMaxZ, tMinY, tMaxY, texW, texH);
                if (tile != null && tile.CoveredPixels > 0)
                    result.Add(tile);
            }

            return result;
        }

        private static TileBitmap RasterizeCell(
            List<Tri2D> allTris,
            List<int> cellTriIndices,
            float minX, float maxX,
            float minZ, float maxZ,
            float minY, float maxY,
            int width, int height)
        {
            float spanX = maxX - minX;
            float spanZ = maxZ - minZ;
            int subW = width * 2;
            int subH = height * 2;
            float invSpanX = subW / spanX;
            float invSpanZ = subH / spanZ;
            float stepX = spanX / subW;
            float stepZ = spanZ / subH;

            byte[] rgba = new byte[width * height * 4];
            int coveredPixels = 0;

            // Process in horizontal pixel strips of 64 rows so SSAA depth/color scratch stays tiny in L2 cache (~1.2 MB max)
            const int stripPixelRows = 64;
            int stripSubRows = stripPixelRows * 2;
            float[] subDepth = new float[subW * stripSubRows];
            byte[] subColor = new byte[subW * stripSubRows];
            byte[] subPrio = new byte[subW * stripSubRows];

            for (int pyStart = 0; pyStart < height; pyStart += stripPixelRows)
            {
                int pyEnd = Math.Min(height, pyStart + stripPixelRows);
                int syStart = pyStart * 2;
                int syEnd = pyEnd * 2;
                int activeSubRows = syEnd - syStart;
                int activeCount = subW * activeSubRows;

                Array.Clear(subColor, 0, activeCount);
                Array.Clear(subPrio, 0, activeCount);
                for (int k = 0; k < activeCount; k++)
                    subDepth[k] = float.NegativeInfinity;

                float stripMinZ = minZ + syStart * stepZ;
                float stripMaxZ = minZ + syEnd * stepZ;

                // Rasterize all triangles intersecting this horizontal strip
                for (int i = 0; i < cellTriIndices.Count; i++)
                {
                    Tri2D t = allTris[cellTriIndices[i]];
                    if (t.MaxZ < stripMinZ || t.MinZ > stripMaxZ || t.MaxX < minX || t.MinX > maxX)
                        continue;

                    int sx0 = ClampInt((int)Math.Floor((t.MinX - minX) * invSpanX), 0, subW - 1);
                    int sx1 = ClampInt((int)Math.Ceiling((t.MaxX - minX) * invSpanX), 0, subW - 1);
                    int sy0 = ClampInt((int)Math.Floor((t.MinZ - minZ) * invSpanZ), syStart, syEnd - 1);
                    int sy1 = ClampInt((int)Math.Ceiling((t.MaxZ - minZ) * invSpanZ), syStart, syEnd - 1);
                    if (sx0 > sx1 || sy0 > sy1)
                        continue;

                    // Precompute edge functions in world XZ space (CCW winding => area2 > 0)
                    float e12x = t.X2 - t.X1, e12z = t.Z2 - t.Z1;
                    float e20x = t.X0 - t.X2, e20z = t.Z0 - t.Z2;
                    float e01x = t.X1 - t.X0, e01z = t.Z1 - t.Z0;
                    float invArea = 1f / ((t.X1 - t.X0) * (t.Z2 - t.Z0) - (t.X2 - t.X0) * (t.Z1 - t.Z0));

                    float dW0dx = -e12z * stepX;
                    float dW1dx = -e20z * stepX;
                    float dW2dx = -e01z * stepX;

                    float startWx = minX + (sx0 + 0.5f) * stepX;

                    for (int sy = sy0; sy <= sy1; sy++)
                    {
                        float wz = minZ + (sy + 0.5f) * stepZ;
                        float w0 = (startWx - t.X1) * (-e12z) + (wz - t.Z1) * e12x;
                        float w1 = (startWx - t.X2) * (-e20z) + (wz - t.Z2) * e20x;
                        float w2 = (startWx - t.X0) * (-e01z) + (wz - t.Z0) * e01x;

                        int rowBase = (sy - syStart) * subW;
                        for (int sx = sx0; sx <= sx1; sx++)
                        {
                            if (w0 >= -1e-6f && w1 >= -1e-6f && w2 >= -1e-6f)
                            {
                                float y = (w0 * t.Y0 + w1 * t.Y1 + w2 * t.Y2) * invArea;
                                int sIdx = rowBase + sx;
                                float curY = subDepth[sIdx];
                                // Higher lifted paint layer always wins; if within 0.6mm, higher color priority wins (White/Yellow > Colored > Asphalt)
                                if (subColor[sIdx] == 0 || y > curY + 0.0006f || (y >= curY - 0.0006f && t.Priority >= subPrio[sIdx]))
                                {
                                    subDepth[sIdx] = y;
                                    subColor[sIdx] = t.ColorId;
                                    subPrio[sIdx] = t.Priority;
                                }
                            }
                            w0 += dW0dx;
                            w1 += dW1dx;
                            w2 += dW2dx;
                        }
                    }
                }

                // Resolve 2x2 subpixels -> RGBA32 pixels with weathered world-space asphalt grain mottling
                for (int py = pyStart; py < pyEnd; py++)
                {
                    int r0 = (py - pyStart) * 2 * subW;
                    int r1 = r0 + subW;
                    float wz = minZ + (py + 0.5f) * (spanZ / height);
                    int dstRow = py * width * 4;

                    for (int px = 0; px < width; px++)
                    {
                        int s00 = subColor[r0 + px * 2];
                        int s10 = subColor[r0 + px * 2 + 1];
                        int s01 = subColor[r1 + px * 2];
                        int s11 = subColor[r1 + px * 2 + 1];

                        int cov = (s00 != 0 ? 1 : 0) + (s10 != 0 ? 1 : 0) + (s01 != 0 ? 1 : 0) + (s11 != 0 ? 1 : 0);
                        if (cov == 0)
                            continue;

                        coveredPixels++;
                        float rAcc = 0f, gAcc = 0f, bAcc = 0f;
                        if (s00 != 0) AddPaintRgb(s00, ref rAcc, ref gAcc, ref bAcc);
                        if (s10 != 0) AddPaintRgb(s10, ref rAcc, ref gAcc, ref bAcc);
                        if (s01 != 0) AddPaintRgb(s01, ref rAcc, ref gAcc, ref bAcc);
                        if (s11 != 0) AddPaintRgb(s11, ref rAcc, ref gAcc, ref bAcc);

                        float invCov = 1f / cov;
                        float wx = minX + (px + 0.5f) * (spanX / width);
                        float grime = SampleWeatheredGrime(wx, wz);

                        int o = dstRow + px * 4;
                        rgba[o]     = ClampByte(rAcc * invCov * grime * 255f);
                        rgba[o + 1] = ClampByte(gAcc * invCov * grime * 255f);
                        rgba[o + 2] = ClampByte(bAcc * invCov * grime * 255f);
                        rgba[o + 3] = (byte)(cov == 4 ? 255 : (cov * 64));
                    }
                }
            }

            if (coveredPixels == 0)
                return null;

            // 1-pass color dilation into adjacent alpha==0 pixels to prevent dark bilinear/mipmap halos
            DilateTransparentEdgeRgb(rgba, width, height);

            return new TileBitmap
            {
                MinX = minX,
                MaxX = maxX,
                MinZ = minZ,
                MaxZ = maxZ,
                MinY = minY,
                MaxY = maxY,
                Width = width,
                Height = height,
                RgbaBytes = rgba,
                CoveredPixels = coveredPixels
            };
        }

        private static void DilateTransparentEdgeRgb(byte[] rgba, int w, int h)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int o = row + x * 4;
                    if (rgba[o + 3] != 0)
                        continue;

                    int r = 0, g = 0, b = 0, n = 0;
                    if (x > 0 && rgba[o - 1] != 0) { r += rgba[o - 4]; g += rgba[o - 3]; b += rgba[o - 2]; n++; }
                    if (x + 1 < w && rgba[o + 7] != 0) { r += rgba[o + 4]; g += rgba[o + 5]; b += rgba[o + 6]; n++; }
                    if (y > 0)
                    {
                        int u = o - w * 4;
                        if (rgba[u + 3] != 0) { r += rgba[u]; g += rgba[u + 1]; b += rgba[u + 2]; n++; }
                    }
                    if (y + 1 < h)
                    {
                        int d = o + w * 4;
                        if (rgba[d + 3] != 0) { r += rgba[d]; g += rgba[d + 1]; b += rgba[d + 2]; n++; }
                    }
                    if (n > 0)
                    {
                        rgba[o] = (byte)(r / n);
                        rgba[o + 1] = (byte)(g / n);
                        rgba[o + 2] = (byte)(b / n);
                        // Keep alpha strictly 0!
                    }
                }
            }
        }

        /// <summary>Matches MarkingMaterials.ColorOf weathered road-paint palette.</summary>
        public static void GetColorRgb(MarkingColor c, out float r, out float g, out float b)
        {
            switch (c)
            {
                case MarkingColor.Yellow:          r = 0.76f; g = 0.58f; b = 0.14f; return;
                case MarkingColor.Red:             r = 0.52f; g = 0.22f; b = 0.19f; return;
                case MarkingColor.Green:           r = 0.17f; g = 0.40f; b = 0.23f; return;
                case MarkingColor.Blue:            r = 0.16f; g = 0.32f; b = 0.56f; return;
                case MarkingColor.Asphalt:         r = 0.20f; g = 0.21f; b = 0.22f; return;
                case MarkingColor.Black:           r = 0.06f; g = 0.06f; b = 0.07f; return;
                case MarkingColor.Concrete:        r = 0.64f; g = 0.64f; b = 0.62f; return;
                case MarkingColor.ShutoSkyBlue:    r = 0.24f; g = 0.60f; b = 0.78f; return;
                case MarkingColor.ShutoCoral:      r = 0.74f; g = 0.33f; b = 0.37f; return;
                case MarkingColor.ShutoTerracotta: r = 0.68f; g = 0.35f; b = 0.20f; return;
                case MarkingColor.ShutoEmerald:    r = 0.20f; g = 0.56f; b = 0.36f; return;
                case MarkingColor.ShutoPurple:     r = 0.46f; g = 0.33f; b = 0.66f; return;
                case MarkingColor.ShutoAmber:      r = 0.76f; g = 0.49f; b = 0.14f; return;
                default:                           r = 0.73f; g = 0.73f; b = 0.71f; return;
            }
        }

        private static void AddPaintRgb(int colorId, ref float rAcc, ref float gAcc, ref float bAcc)
        {
            GetColorRgb((MarkingColor)(colorId - 1), out float r, out float g, out float b);
            rAcc += r;
            gAcc += g;
            bAcc += b;
        }

        private static byte ColorPriority(MarkingColor c)
        {
            switch (c)
            {
                case MarkingColor.Asphalt:
                case MarkingColor.Black:
                    return 0;
                case MarkingColor.Yellow:
                    return 2;
                case MarkingColor.White:
                    return 3;
                default:
                    return 1; // Colored pavement/lane bases (Red, Green, Blue, Shuto*)
            }
        }

        /// <summary>
        /// World-space seamless road-grime modulation [0.84..1.00] so decal paint integrates naturally
        /// with CS2's weathered asphalt while letting the road's own normal map show through.
        /// </summary>
        private static float SampleWeatheredGrime(float wx, float wz)
        {
            float coarse = ValueNoise2D(wx * 0.45f, wz * 0.45f, 11);
            float fine = ValueNoise2D(wx * 3.2f, wz * 3.2f, 53);
            float f = 0.85f + 0.10f * coarse + 0.05f * fine;
            return f < 0.82f ? 0.82f : (f > 1f ? 1f : f);
        }

        private static float ValueNoise2D(float x, float y, int seed)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            float tx = x - x0;
            float ty = y - y0;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);

            float h00 = Hash2D(x0, y0, seed);
            float h10 = Hash2D(x0 + 1, y0, seed);
            float h01 = Hash2D(x0, y0 + 1, seed);
            float h11 = Hash2D(x0 + 1, y0 + 1, seed);
            float a = h00 + (h10 - h00) * tx;
            float b = h01 + (h11 - h01) * tx;
            return a + (b - a) * ty;
        }

        private static float Hash2D(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }

        private static int ChoosePow2(int desired)
        {
            if (desired <= MinTexDim) return MinTexDim;
            if (desired >= MaxTexDim) return MaxTexDim;
            int p = MinTexDim;
            while (p < desired && p < MaxTexDim)
                p <<= 1;
            return p;
        }

        private static int ClampInt(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        private static byte ClampByte(float v)
        {
            int iv = (int)Math.Round(v);
            return (byte)(iv < 0 ? 0 : (iv > 255 ? 255 : iv));
        }
    }
}
