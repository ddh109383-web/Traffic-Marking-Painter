using System;
using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using JunctionMarkings.Geo;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace JunctionMarkings
{
    /// <summary>
    /// Creates realistic road-paint materials for all MarkingColor buckets:
    /// - Clones CS2's native opaque shader ("Default" / BH/SG_DefaultShader) so normal maps &amp; decal masks work natively,
    ///   with automatic fallback to HDRP/Lit.
    /// - Procedurally synthesizes a 256x256 asphalt-grain normal map &amp; matte-roughness mask map once at startup.
    /// - By default sets Queue = 2225 (OpaqueDecal), _SupportDecals = 0, _DISABLE_DECALS, and colossal_DecalLayerMask = Vehicles
    ///   so vanilla road/lot decals never paint over our markings!
    /// - With AcceptDecals on, the paint uses the road surface's own decal state instead, so dirt decals weather it like the road.
    ///   Vanilla lane lines are decals on the same layers, so they show through as well unless they are hidden.
    /// </summary>
    internal static class MarkingMaterials
    {
        private const int kRenderQueue = 2225;
        private const int kDecalLayerVehicles = 8;
        private const int kDecalLayerRoads = 2; // Same value the game gives road surfaces (ManagedBatchSystem)

        internal static bool AcceptDecals { get; private set; }
        internal static uint RendererLayerMask => AcceptDecals ? uint.MaxValue : 0xFFFF00FFu | (kDecalLayerVehicles << 8);

        private static readonly Dictionary<MarkingColor, Material> s_Materials = new Dictionary<MarkingColor, Material>();
        private static readonly List<Texture2D> s_OwnedTextures = new List<Texture2D>();
        private static Material s_GameTemplate;
        private static bool s_TemplateLooked;
        private static Texture2D s_GrainNormal;
        private static Texture2D s_PaintMask;
        private static Texture2D s_ConcreteNormal;

        public static Material Get(MarkingColor color)
        {
            if (s_Materials.TryGetValue(color, out Material mat) && mat != null)
                return mat;

            mat = CreateMaterial(color);
            if (mat != null)
                s_Materials[color] = mat;
            return mat;
        }

        /// <summary>Switches every existing and future paint material. Live renderers need RendererLayerMask re-applied.</summary>
        public static void SetAcceptDecals(bool accept)
        {
            AcceptDecals = accept;
            foreach (Material m in s_Materials.Values)
            {
                if (m == null) continue;
                try { FinishMaterial(m); }
                catch (Exception ex) { Mod.Log.Warn("MarkingMaterials: could not switch decal mode: " + ex.Message); }
            }
        }

        public static void DisposeAll()
        {
            foreach (Material m in s_Materials.Values)
            {
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            s_Materials.Clear();

            foreach (Texture2D t in s_OwnedTextures)
            {
                if (t != null) UnityEngine.Object.Destroy(t);
            }
            s_OwnedTextures.Clear();
            s_GrainNormal = null;
            s_PaintMask = null;
            s_ConcreteNormal = null;
            s_GrainHeights = null;
            s_ShadeField = null;
            s_GameTemplate = null;
            s_TemplateLooked = false;
        }

        private static Material CreateMaterial(MarkingColor color)
        {
            Color rgb = ColorOf(color);
            Material template = FindGameTemplate();
            if (template != null)
            {
                try
                {
                    EnsureGrainTextures();
                    var m = new Material(template)
                    {
                        name = "JM_Paint_" + color,
                        hideFlags = HideFlags.DontSave,
                        enableInstancing = true
                    };
                    bool concrete = color == MarkingColor.Concrete;
                    if (concrete) EnsureConcreteNormal();
                    Texture2D baseTex = concrete ? MakeConcreteTexture(rgb) : MakeWeatheredPaintTexture(rgb, 0.22f, "JM_Base_" + color);
                    if (m.HasProperty("_BaseColorMap")) m.SetTexture("_BaseColorMap", baseTex);
                    if (m.HasProperty("_BaseColor")) m.SetVector("_BaseColor", Vector4.one);
                    if (m.HasProperty("_NormalMap")) m.SetTexture("_NormalMap", concrete ? s_ConcreteNormal : s_GrainNormal);
                    if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", s_PaintMask);
                    if (m.HasProperty("_EmissiveColor")) m.SetVector("_EmissiveColor", Vector4.zero);
                    if (m.HasProperty("colossal_LodFade")) m.SetFloat("colossal_LodFade", 1f);
                    FinishMaterial(m);
                    if (m.HasProperty("_EmissiveColor")) m.SetVector("_EmissiveColor", Vector4.zero);
                    return m;
                }
                catch (Exception ex)
                {
                    Mod.Log.Warn($"MarkingMaterials: game shader failed for {color}, falling back to HDRP/Lit: {ex.Message}");
                }
            }

            // Fallback: HDRP/Lit
            Shader lit = Shader.Find("HDRP/Lit");
            if (lit == null) return null;
            var fallback = new Material(lit)
            {
                name = "JM_Lit_" + color,
                hideFlags = HideFlags.DontSave,
                enableInstancing = true
            };
            if (fallback.HasProperty("_BaseColor")) fallback.SetColor("_BaseColor", rgb * 0.90f);
            if (fallback.HasProperty("_Metallic")) fallback.SetFloat("_Metallic", 0f);
            if (fallback.HasProperty("_Smoothness")) fallback.SetFloat("_Smoothness", color == MarkingColor.Concrete ? 0.16f : 0.22f);
            if (fallback.HasProperty("_EmissiveColor")) fallback.SetVector("_EmissiveColor", Vector4.zero);
            FinishMaterial(fallback, tolerateValidateErrors: true);
            return fallback;
        }

        private static void FinishMaterial(Material m, bool tolerateValidateErrors = false)
        {
            if (m.HasProperty("_SupportDecals"))
                m.SetFloat("_SupportDecals", AcceptDecals ? 1f : 0f);
            if (m.HasProperty("colossal_DecalLayerMask"))
            {
                int layer = AcceptDecals ? kDecalLayerRoads : kDecalLayerVehicles;
                m.SetFloat("colossal_DecalLayerMask", BitConverter.ToSingle(BitConverter.GetBytes(layer), 0));
            }
            // A game-shader failure must reach CreateMaterial so it can fall back to HDRP/Lit
            try { HDMaterial.ValidateMaterial(m); }
            catch when (tolerateValidateErrors) { }
            // ValidateMaterial may move the queue and the keyword; both must match the chosen mode
            m.renderQueue = kRenderQueue;
            if (AcceptDecals) m.DisableKeyword("_DISABLE_DECALS");
            else m.EnableKeyword("_DISABLE_DECALS");
            if (m.HasProperty("_EmissiveColor")) m.SetVector("_EmissiveColor", Vector4.zero);
        }

        private static Material FindGameTemplate()
        {
            if (s_TemplateLooked) return s_GameTemplate;
            s_TemplateLooked = true;
            try
            {
                var lib = AssetDatabase.global.resources.materialLibrary;
                Material fallbackByShader = null;
                for (int i = 0; i < 128; i++)
                {
                    Material cand;
                    try { cand = lib.GetMaterial(i); } catch { break; }
                    if (cand == null) break;
                    if (cand.name == "Default")
                    {
                        s_GameTemplate = cand;
                        break;
                    }
                    if (fallbackByShader == null && cand.shader != null && cand.shader.name.Contains("SG_DefaultShader") &&
                        cand.name.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) < 0 &&
                        cand.name.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        fallbackByShader = cand;
                    }
                }
                if (s_GameTemplate == null) s_GameTemplate = fallbackByShader;
            }
            catch (Exception ex)
            {
                Mod.Log.Warn("MarkingMaterials: could not query game material library: " + ex.Message);
            }
            return s_GameTemplate;
        }

        private static float[] s_GrainHeights;
        private static float[] s_ShadeField;

        private static void EnsureGrainTextures()
        {
            if (s_GrainNormal != null && s_PaintMask != null && s_ShadeField != null) return;
            const int size = 256;
            s_GrainHeights = new float[size * size];
            s_ShadeField = new float[size * size];

            // Seamless tileable multi-octave asphalt stone relief + broad road-grime/tire-wear mottling
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float coarse = ValueNoise(x, y, size, 8, 11);
                    float mid = ValueNoise(x, y, size, 24, 37);
                    float stone = ValueNoise(x, y, size, 64, 53);
                    float fine = ValueNoise(x, y, size, 128, 97);

                    float h = 0.25f * mid + 0.45f * stone + 0.30f * fine;
                    s_GrainHeights[y * size + x] = h;

                    // Cavity darkening in asphalt stone valleys + broad grime mottling (0.78 .. 1.00 like vanilla/CDL)
                    float grime = 0.55f * coarse + 0.30f * mid + 0.15f * stone;
                    float cavity = Mathf.Clamp01((h - 0.15f) / 0.70f);
                    float shade = 0.78f + 0.15f * grime + 0.07f * cavity;
                    s_ShadeField[y * size + x] = Mathf.Clamp(shade, 0.76f, 1.0f);
                }
            }

            var normPixels = new Color32[size * size];
            var maskPixels = new Color32[size * size];
            const float strength = 0.42f;

            for (int y = 0; y < size; y++)
            {
                int ym = (y - 1 + size) % size;
                int yp = (y + 1) % size;
                for (int x = 0; x < size; x++)
                {
                    int xm = (x - 1 + size) % size;
                    int xp = (x + 1) % size;
                    float dx = (s_GrainHeights[y * size + xp] - s_GrainHeights[y * size + xm]) * strength;
                    float dy = (s_GrainHeights[yp * size + x] - s_GrainHeights[ym * size + x]) * strength;
                    Vector3 n = new Vector3(-dx, -dy, 1f).normalized;
                    normPixels[y * size + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((n.z * 0.5f + 0.5f) * 255f), 0, 255),
                        255);

                    // BH/SG_DefaultShader MaskMap: R = metallic (0), G = clear coat (0! MUST be 0 for matte road paint), B = 0, A = smoothness (0.19..0.25)
                    float mottle = ValueNoise(x, y, size, 12, 73);
                    byte smooth = (byte)Mathf.Clamp(Mathf.RoundToInt((0.19f + mottle * 0.06f) * 255f), 0, 255);
                    maskPixels[y * size + x] = new Color32(0, 0, 0, smooth);
                }
            }

            s_GrainNormal = MakeTex(size, normPixels, linear: true, "JM_GrainNormal");
            s_PaintMask = MakeTex(size, maskPixels, linear: true, "JM_PaintMask");
        }

        private static Texture2D MakeWeatheredPaintTexture(Color c, float wearContrast, string name)
        {
            const int size = 256;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // Remap shade [0.76..1.0] with requested wearContrast so paint integrates naturally into asphalt
                    float rawShade = s_ShadeField[y * size + x];
                    float shade = 1f - (1f - rawShade) * (wearContrast / 0.22f);
                    float grit = (ValueNoise(x, y, size, 48, 131) - 0.5f) * 0.045f;
                    float f = Mathf.Clamp(shade + grit, 0.72f, 1.0f);
                    float r = Mathf.Clamp01(c.r * f);
                    float g = Mathf.Clamp01(c.g * f);
                    float b = Mathf.Clamp01(c.b * f);
                    pixels[y * size + x] = new Color32(
                        (byte)Mathf.RoundToInt(r * 255f),
                        (byte)Mathf.RoundToInt(g * 255f),
                        (byte)Mathf.RoundToInt(b * 255f),
                        255);
                }
            }
            return MakeTex(size, pixels, linear: false, name);
        }

        /// <summary>Cast concrete like the vanilla curbs: nearly even, soft broad stains and a trace of fine grit, no asphalt grain.</summary>
        private static Texture2D MakeConcreteTexture(Color c)
        {
            const int size = 256;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float stain = 0.6f * ValueNoise(x, y, size, 3, 211) + 0.4f * ValueNoise(x, y, size, 9, 223);
                    float grit = ValueNoise(x, y, size, 96, 227) - 0.5f;
                    float f = 0.91f + 0.09f * stain + 0.02f * grit;
                    pixels[y * size + x] = new Color(c.r * f, c.g * f, c.b * f, 1f);
                }
            }
            return MakeTex(size, pixels, linear: false, "JM_Base_Concrete");
        }

        private static void EnsureConcreteNormal()
        {
            if (s_ConcreteNormal != null) return;
            const int size = 256;
            var height = new float[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    height[y * size + x] = 0.8f * ValueNoise(x, y, size, 20, 307) + 0.2f * ValueNoise(x, y, size, 64, 311);

            var pixels = new Color32[size * size];
            const float strength = 0.35f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (height[y * size + (x + 1) % size] - height[y * size + (x - 1 + size) % size]) * strength;
                    float dy = (height[(y + 1) % size * size + x] - height[(y - 1 + size) % size * size + x]) * strength;
                    Vector3 n = new Vector3(-dx, -dy, 1f).normalized;
                    pixels[y * size + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
                }
            }
            s_ConcreteNormal = MakeTex(size, pixels, linear: true, "JM_ConcreteNormal");
        }

        private static Texture2D MakeTex(int size, Color32[] pixels, bool linear, string name)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, linear)
            {
                name = name,
                hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            s_OwnedTextures.Add(tex);
            return tex;
        }

        private static float ValueNoise(int x, int y, int size, int freq, int seed)
        {
            float fx = (float)x / size * freq;
            float fy = (float)y / size * freq;
            int x0 = ((int)Math.Floor(fx)) % freq;
            int y0 = ((int)Math.Floor(fy)) % freq;
            int x1 = (x0 + 1) % freq;
            int y1 = (y0 + 1) % freq;
            float tx = fx - (float)Math.Floor(fx);
            float ty = fy - (float)Math.Floor(fy);
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);

            float h00 = Hash(x0, y0, seed);
            float h10 = Hash(x1, y0, seed);
            float h01 = Hash(x0, y1, seed);
            float h11 = Hash(x1, y1, seed);
            float a = h00 + (h10 - h00) * tx;
            float b = h01 + (h11 - h01) * tx;
            return a + (b - a) * ty;
        }

        private static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }

        private static Color ColorOf(MarkingColor c)
        {
            // Calibrated to vanilla CS2 / CDL weathered road paint (white capped ~0.72, multiplied by 0.78..1.0 grime -> ~0.64 avg)
            switch (c)
            {
                case MarkingColor.Yellow: return new Color(0.76f, 0.58f, 0.14f, 1f);
                case MarkingColor.Red: return new Color(0.52f, 0.22f, 0.19f, 1f);       // Weathered Dutch cycle-track terracotta
                case MarkingColor.Green: return new Color(0.17f, 0.40f, 0.23f, 1f);     // Weathered bus / eco lane green
                case MarkingColor.Blue: return new Color(0.16f, 0.32f, 0.56f, 1f);
                case MarkingColor.Asphalt: return new Color(0.20f, 0.21f, 0.22f, 1f);
                case MarkingColor.Black: return new Color(0.06f, 0.06f, 0.07f, 1f);
                case MarkingColor.Concrete: return new Color(0.72f, 0.70f, 0.64f, 1f);   // Warm light concrete like vanilla curbs
                case MarkingColor.ShutoSkyBlue: return new Color(0.24f, 0.60f, 0.78f, 1f);
                case MarkingColor.ShutoCoral: return new Color(0.74f, 0.33f, 0.37f, 1f);
                case MarkingColor.ShutoTerracotta: return new Color(0.68f, 0.35f, 0.20f, 1f);
                case MarkingColor.ShutoEmerald: return new Color(0.20f, 0.56f, 0.36f, 1f);
                case MarkingColor.ShutoPurple: return new Color(0.46f, 0.33f, 0.66f, 1f);
                case MarkingColor.ShutoAmber: return new Color(0.76f, 0.49f, 0.14f, 1f);
                default: return new Color(0.73f, 0.73f, 0.71f, 1f);                     // Weathered vanilla traffic off-white
            }
        }
    }
}
