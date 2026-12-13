using System;
using System.Collections.Generic;
using System.IO;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Minimal pure-C# TrueType (.ttf / .ttc) outline reader supporting cmap (format 4 &amp; 12), loca (16/32-bit),
    /// simple &amp; compound glyf contours (with quadratic Bezier flattening), and hmtx advances.
    /// Zero external dependencies: works identically in Unity/CS2 and offline .NET 8 tests!
    /// </summary>
    public sealed class TrueTypeFont
    {
        public sealed class GlyphData
        {
            public readonly List<List<Vec2>> Contours = new List<List<Vec2>>();
            public float MinX, MaxX, MinY, MaxY, Advance;
        }

        private readonly byte[] m_Data;
        private readonly Dictionary<string, (int Offset, int Length)> m_Tables = new Dictionary<string, (int, int)>();
        private readonly Dictionary<int, GlyphData> m_Cache = new Dictionary<int, GlyphData>();
        private int m_IndexToLocFormat;
        private int m_NumGlyphs;
        private int m_NumHMetrics;
        private int m_CmapSubOffset = -1;
        private int m_CmapFormat;

        public float UnitsPerEm { get; private set; } = 1000f;
        public bool IsValid { get; private set; }

        public TrueTypeFont(byte[] fontBytes, int ttcFaceIndex = 0)
        {
            m_Data = fontBytes;
            if (m_Data == null || m_Data.Length < 64) return;
            try
            {
                int sfntOffset = 0;
                uint tag = ReadU32(0);
                if (tag == 0x74746366u) // 'ttcf' TrueType Collection (.ttc like msyhbd.ttc)
                {
                    uint count = ReadU32(8);
                    int idx = Math.Max(0, Math.Min((int)count - 1, ttcFaceIndex));
                    sfntOffset = (int)ReadU32(12 + idx * 4);
                }

                int numTables = ReadU16(sfntOffset + 4);
                for (int i = 0; i < numTables; i++)
                {
                    int rec = sfntOffset + 12 + i * 16;
                    if (rec + 16 > m_Data.Length) break;
                    string name = new string(new[] { (char)m_Data[rec], (char)m_Data[rec + 1], (char)m_Data[rec + 2], (char)m_Data[rec + 3] });
                    m_Tables[name] = ((int)ReadU32(rec + 8), (int)ReadU32(rec + 12));
                }

                if (!m_Tables.ContainsKey("head") || !m_Tables.ContainsKey("maxp") || !m_Tables.ContainsKey("cmap") ||
                    !m_Tables.ContainsKey("loca") || !m_Tables.ContainsKey("glyf"))
                    return;

                int head = m_Tables["head"].Offset;
                UnitsPerEm = ReadU16(head + 18);
                m_IndexToLocFormat = ReadI16(head + 50);

                int maxp = m_Tables["maxp"].Offset;
                m_NumGlyphs = ReadU16(maxp + 4);

                if (m_Tables.TryGetValue("hhea", out var hhea))
                    m_NumHMetrics = ReadU16(hhea.Offset + 34);

                LocateCmap();
                IsValid = UnitsPerEm > 0 && m_NumGlyphs > 0 && m_CmapSubOffset >= 0;
            }
            catch
            {
                IsValid = false;
            }
        }

        public static TrueTypeFont TryLoadSystemFont(bool preferCjk)
        {
            string fontsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            string[] candidates = preferCjk
                ? new[] { "simhei.ttf", "msyhbd.ttc", "msyh.ttc", "arialbd.ttf", "segoeuib.ttf" }
                : new[] { "arialbd.ttf", "segoeuib.ttf", "bahnschrift.ttf", "arial.ttf", "simhei.ttf" };

            foreach (string name in candidates)
            {
                string path = Path.Combine(fontsDir, name);
                if (!File.Exists(path)) continue;
                try
                {
                    var font = new TrueTypeFont(File.ReadAllBytes(path), 0);
                    if (font.IsValid) return font;
                }
                catch { }
            }
            return null;
        }

        public bool TryGetGlyph(int codepoint, out GlyphData glyph)
        {
            glyph = null;
            if (!IsValid) return false;
            lock (m_Cache)
            {
                if (m_Cache.TryGetValue(codepoint, out glyph))
                    return glyph != null;
            }

            int glyphIndex = MapCodepoint(codepoint);
            GlyphData parsed = glyphIndex > 0 ? ReadGlyph(glyphIndex, 0) : null;
            if (parsed != null && parsed.Contours.Count > 0)
            {
                parsed.Advance = ReadAdvance(glyphIndex);
                ComputeBounds(parsed);
            }
            else
            {
                parsed = null;
            }

            lock (m_Cache) m_Cache[codepoint] = parsed;
            glyph = parsed;
            return glyph != null;
        }

        private void LocateCmap()
        {
            int cmap = m_Tables["cmap"].Offset;
            int num = ReadU16(cmap + 2);
            int bestFmt4 = -1, bestFmt12 = -1;
            for (int i = 0; i < num; i++)
            {
                int rec = cmap + 4 + i * 8;
                int plat = ReadU16(rec);
                int enc = ReadU16(rec + 2);
                int sub = cmap + (int)ReadU32(rec + 4);
                int fmt = ReadU16(sub);
                if (fmt == 12 && (plat == 3 && enc == 10 || plat == 0))
                    bestFmt12 = sub;
                else if (fmt == 4 && (plat == 3 && enc == 1 || plat == 0))
                    bestFmt4 = sub;
            }
            if (bestFmt12 >= 0) { m_CmapSubOffset = bestFmt12; m_CmapFormat = 12; }
            else if (bestFmt4 >= 0) { m_CmapSubOffset = bestFmt4; m_CmapFormat = 4; }
        }

        private int MapCodepoint(int cp)
        {
            if (m_CmapFormat == 12)
            {
                int nGroups = (int)ReadU32(m_CmapSubOffset + 12);
                int lo = 0, hi = nGroups - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) >> 1;
                    int rec = m_CmapSubOffset + 16 + mid * 12;
                    uint start = ReadU32(rec);
                    uint end = ReadU32(rec + 4);
                    if (cp < start) hi = mid - 1;
                    else if (cp > end) lo = mid + 1;
                    else return (int)(ReadU32(rec + 8) + ((uint)cp - start));
                }
                return 0;
            }

            if (m_CmapFormat == 4 && cp <= 0xFFFF)
            {
                int segCount = ReadU16(m_CmapSubOffset + 6) / 2;
                int endOff = m_CmapSubOffset + 14;
                int startOff = endOff + segCount * 2 + 2;
                int deltaOff = startOff + segCount * 2;
                int rangeOff = deltaOff + segCount * 2;
                for (int i = 0; i < segCount; i++)
                {
                    int end = ReadU16(endOff + i * 2);
                    if (cp > end) continue;
                    int start = ReadU16(startOff + i * 2);
                    if (cp < start) return 0;
                    int delta = ReadI16(deltaOff + i * 2);
                    int rOffPos = rangeOff + i * 2;
                    int rOff = ReadU16(rOffPos);
                    if (rOff == 0)
                        return (cp + delta) & 0xFFFF;
                    int gIdxAddr = rOffPos + rOff + (cp - start) * 2;
                    int gIdx = ReadU16(gIdxAddr);
                    return gIdx == 0 ? 0 : (gIdx + delta) & 0xFFFF;
                }
            }
            return 0;
        }

        private float ReadAdvance(int glyphIndex)
        {
            if (!m_Tables.TryGetValue("hmtx", out var hmtx) || m_NumHMetrics <= 0)
                return UnitsPerEm;
            int idx = Math.Min(glyphIndex, m_NumHMetrics - 1);
            return ReadU16(hmtx.Offset + idx * 4);
        }

        private int GlyphOffset(int glyphIndex, out int length)
        {
            length = 0;
            if (glyphIndex < 0 || glyphIndex >= m_NumGlyphs) return -1;
            int loca = m_Tables["loca"].Offset;
            int glyf = m_Tables["glyf"].Offset;
            int a, b;
            if (m_IndexToLocFormat == 0)
            {
                a = ReadU16(loca + glyphIndex * 2) * 2;
                b = ReadU16(loca + (glyphIndex + 1) * 2) * 2;
            }
            else
            {
                a = (int)ReadU32(loca + glyphIndex * 4);
                b = (int)ReadU32(loca + (glyphIndex + 1) * 4);
            }
            length = b - a;
            return length > 0 ? glyf + a : -1;
        }

        private GlyphData ReadGlyph(int glyphIndex, int depth)
        {
            if (depth > 4) return null;
            int off = GlyphOffset(glyphIndex, out int len);
            if (off < 0 || len < 10) return null;

            int numContours = ReadI16(off);
            var glyph = new GlyphData();
            if (numContours > 0)
            {
                ReadSimpleGlyph(off, numContours, glyph);
                return glyph;
            }
            if (numContours < 0)
            {
                ReadCompoundGlyph(off + 10, depth, glyph);
                return glyph;
            }
            return null;
        }

        private void ReadSimpleGlyph(int off, int numContours, GlyphData glyph)
        {
            int p = off + 10;
            var endPts = new int[numContours];
            for (int i = 0; i < numContours; i++) { endPts[i] = ReadU16(p); p += 2; }
            int numPts = endPts[numContours - 1] + 1;
            int instLen = ReadU16(p);
            p += 2 + instLen;

            var flags = new byte[numPts];
            for (int i = 0; i < numPts; i++)
            {
                byte f = m_Data[p++];
                flags[i] = f;
                if ((f & 8) != 0)
                {
                    int rep = m_Data[p++];
                    for (int r = 0; r < rep && i + 1 < numPts; r++)
                        flags[++i] = f;
                }
            }

            var xs = new int[numPts];
            int x = 0;
            for (int i = 0; i < numPts; i++)
            {
                byte f = flags[i];
                if ((f & 2) != 0) x += ((f & 16) != 0 ? m_Data[p++] : -m_Data[p++]);
                else if ((f & 16) == 0) { x += ReadI16(p); p += 2; }
                xs[i] = x;
            }

            var ys = new int[numPts];
            int y = 0;
            for (int i = 0; i < numPts; i++)
            {
                byte f = flags[i];
                if ((f & 4) != 0) y += ((f & 32) != 0 ? m_Data[p++] : -m_Data[p++]);
                else if ((f & 32) == 0) { y += ReadI16(p); p += 2; }
                ys[i] = y;
            }

            int start = 0;
            for (int c = 0; c < numContours; c++)
            {
                int end = endPts[c];
                int count = end - start + 1;
                if (count >= 2)
                {
                    var poly = FlattenContour(xs, ys, flags, start, count);
                    if (poly.Count >= 3)
                        glyph.Contours.Add(poly);
                }
                start = end + 1;
            }
        }

        private static List<Vec2> FlattenContour(int[] xs, int[] ys, byte[] flags, int start, int count)
        {
            var pts = new List<(Vec2 P, bool On)>(count);
            for (int i = 0; i < count; i++)
                pts.Add((new Vec2(xs[start + i], ys[start + i]), (flags[start + i] & 1) != 0));

            // Expand implicit on-curve midpoints between consecutive off-curve points
            var expanded = new List<(Vec2 P, bool On)>(count * 2);
            int firstOn = -1;
            for (int i = 0; i < pts.Count; i++)
                if (pts[i].On) { firstOn = i; break; }

            if (firstOn < 0)
            {
                // All off-curve: start at midpoint of last and first
                Vec2 mid = Vec2.Lerp(pts[pts.Count - 1].P, pts[0].P, 0.5f);
                expanded.Add((mid, true));
                for (int i = 0; i < pts.Count; i++)
                {
                    expanded.Add(pts[i]);
                    expanded.Add((Vec2.Lerp(pts[i].P, pts[(i + 1) % pts.Count].P, 0.5f), true));
                }
            }
            else
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    var cur = pts[(firstOn + i) % pts.Count];
                    var next = pts[(firstOn + i + 1) % pts.Count];
                    expanded.Add(cur);
                    if (!cur.On && !next.On)
                        expanded.Add((Vec2.Lerp(cur.P, next.P, 0.5f), true));
                }
            }

            var outPoly = new List<Vec2>(expanded.Count * 2);
            int n = expanded.Count;
            for (int i = 0; i < n; )
            {
                Vec2 p0 = expanded[i].P;
                int nextIdx = (i + 1) % n;
                if (expanded[nextIdx].On)
                {
                    AddIfDistinct(outPoly, p0);
                    i++;
                }
                else
                {
                    Vec2 ctrl = expanded[nextIdx].P;
                    Vec2 p2 = expanded[(i + 2) % n].P;
                    const int steps = 5;
                    for (int s = 0; s < steps; s++)
                    {
                        float t = s / (float)steps;
                        float u = 1f - t;
                        Vec2 pt = p0 * (u * u) + ctrl * (2f * u * t) + p2 * (t * t);
                        AddIfDistinct(outPoly, pt);
                    }
                    i += 2;
                }
            }
            if (outPoly.Count > 2 && Vec2.Distance(outPoly[0], outPoly[outPoly.Count - 1]) < 0.5f)
                outPoly.RemoveAt(outPoly.Count - 1);
            return outPoly;
        }

        private static void AddIfDistinct(List<Vec2> list, Vec2 p)
        {
            if (list.Count == 0 || Vec2.Distance(list[list.Count - 1], p) > 0.5f)
                list.Add(p);
        }

        private void ReadCompoundGlyph(int p, int depth, GlyphData glyph)
        {
            while (p + 4 <= m_Data.Length)
            {
                int flags = ReadU16(p); p += 2;
                int compIndex = ReadU16(p); p += 2;
                float dx = 0, dy = 0;
                if ((flags & 1) != 0) // ARG_1_AND_2_ARE_WORDS
                {
                    dx = (flags & 2) != 0 ? ReadI16(p) : 0;
                    dy = (flags & 2) != 0 ? ReadI16(p + 2) : 0;
                    p += 4;
                }
                else
                {
                    dx = (flags & 2) != 0 ? (sbyte)m_Data[p] : 0;
                    dy = (flags & 2) != 0 ? (sbyte)m_Data[p + 1] : 0;
                    p += 2;
                }

                float a = 1f, b = 0f, c = 0f, d = 1f;
                if ((flags & 8) != 0) { a = d = ReadI16(p) / 16384f; p += 2; }
                else if ((flags & 64) != 0) { a = ReadI16(p) / 16384f; d = ReadI16(p + 2) / 16384f; p += 4; }
                else if ((flags & 128) != 0) { a = ReadI16(p) / 16384f; b = ReadI16(p + 2) / 16384f; c = ReadI16(p + 4) / 16384f; d = ReadI16(p + 6) / 16384f; p += 8; }

                GlyphData sub = ReadGlyph(compIndex, depth + 1);
                if (sub != null)
                {
                    foreach (var contour in sub.Contours)
                    {
                        var moved = new List<Vec2>(contour.Count);
                        for (int i = 0; i < contour.Count; i++)
                        {
                            Vec2 v = contour[i];
                            moved.Add(new Vec2(a * v.X + c * v.Z + dx, b * v.X + d * v.Z + dy));
                        }
                        glyph.Contours.Add(moved);
                    }
                }

                if ((flags & 32) == 0) break; // MORE_COMPONENTS
            }
        }

        private static void ComputeBounds(GlyphData g)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var c in g.Contours)
            {
                foreach (var p in c)
                {
                    if (p.X < x0) x0 = p.X;
                    if (p.Z < y0) y0 = p.Z;
                    if (p.X > x1) x1 = p.X;
                    if (p.Z > y1) y1 = p.Z;
                }
            }
            g.MinX = x0; g.MaxX = x1; g.MinY = y0; g.MaxY = y1;
        }

        private ushort ReadU16(int o) => (ushort)((m_Data[o] << 8) | m_Data[o + 1]);
        private short ReadI16(int o) => (short)((m_Data[o] << 8) | m_Data[o + 1]);
        private uint ReadU32(int o) => ((uint)m_Data[o] << 24) | ((uint)m_Data[o + 1] << 16) | ((uint)m_Data[o + 2] << 8) | m_Data[o + 3];
    }
}
