using System;
using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using JunctionMarkings.Geo;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace JunctionMarkings
{
    /// <summary>
    /// Renders flat road markings using Unity HDRP native DecalProjectors restricted strictly
    /// to CS2's Roads decal layer (DecalLayerEnum.DecalLayer1 == Game.Rendering.DecalLayers.Roads == 2).
    ///
    /// Because HDRP projects decals onto the real rendered road GBuffer/depth buffer:
    /// - Zero bridge-deck sinking or floating on curved/elevated sea-bridge Y-forks, regardless of mesh tessellation.
    /// - Zero paint bleeding onto buses/cars/pedestrians/terrain/buildings (DecalLayer1 = Roads ONLY).
    /// - Underlying road asphalt normal/bump/wetness shows through naturally (_AffectNormal = 0).
    /// </summary>
    internal static class DecalBakeRenderer
    {
        /// <summary>Exact match for Game.Rendering.DecalLayers.Roads (2).</summary>
        private const DecalLayerEnum kRoadsOnlyLayer = DecalLayerEnum.DecalLayer1;
        private const int kDecalDrawOrder = 50;

        private static Shader s_DecalShader;
        private static Material s_DecalTemplate;
        private static bool s_ShaderLooked;

        public static string ResolvedShaderName { get; private set; } = "";
        public static bool IsSupported => EnsureShader();

        public static void DisposeCache()
        {
            s_DecalShader = null;
            s_DecalTemplate = null;
            s_ShaderLooked = false;
            ResolvedShaderName = "";
        }

        private static bool EnsureShader()
        {
            if (s_ShaderLooked)
                return s_DecalShader != null || s_DecalTemplate != null;
            s_ShaderLooked = true;

            try
            {
                Shader hdrpDecal = Shader.Find("HDRP/Decal");
                if (hdrpDecal != null)
                {
                    s_DecalShader = hdrpDecal;
                    ResolvedShaderName = hdrpDecal.name;
                    Mod.Log.Info($"DecalBakeRenderer: resolved shader '{ResolvedShaderName}' (layer=Roads/DecalLayer1)");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Mod.Log.Warn($"DecalBakeRenderer: Shader.Find('HDRP/Decal') failed: {ex.Message}");
            }

            // Fallback: scan CS2's built-in material library for a projector-compatible decal material
            try
            {
                var lib = AssetDatabase.global.resources.materialLibrary;
                for (int i = 0; i < 128; i++)
                {
                    Material cand;
                    try { cand = lib.GetMaterial(i); } catch { break; }
                    if (cand == null) break;
                    if (cand.FindPass("DBufferProjector") >= 0)
                    {
                        s_DecalTemplate = cand;
                        ResolvedShaderName = cand.shader != null ? cand.shader.name : cand.name;
                        Mod.Log.Info($"DecalBakeRenderer: resolved fallback material '{cand.name}' shader='{ResolvedShaderName}'");
                        LogTemplateProperties(cand);
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Mod.Log.Warn($"DecalBakeRenderer: materialLibrary scan failed: {ex.Message}");
            }

            Mod.Log.Warn("DecalBakeRenderer: no HDRP/Decal or DBufferProjector shader found; falling back to 3D MeshRenderer.");
            return false;
        }

        /// <summary>
        /// Bakes all non-Concrete painted meshes in <paramref name="meshes"/> into tiled HDRP DecalProjectors.
        /// Created GameObjects, Materials, and Texture2Ds are appended to the output lists for zero-leak disposal.
        /// Returns the number of DecalProjector tiles created (or -1 if HDRP Decal is unsupported).
        /// </summary>
        public static int BuildDecalProjectors(
            JunctionMeshSet meshes,
            Transform parent,
            string entryKey,
            List<GameObject> outObjects,
            List<Material> outMaterials,
            List<Texture2D> outTextures)
        {
            if (!EnsureShader())
                return -1;

            List<DecalRasterizer.TileBitmap> tiles = DecalRasterizer.BakeTiles(meshes);
            if (tiles.Count == 0)
                return 0;

            int created = 0;
            for (int i = 0; i < tiles.Count; i++)
            {
                DecalRasterizer.TileBitmap tile = tiles[i];
                Texture2D tex = CreateDecalTexture(tile, $"JM_DecalTex_{entryKey}_{i}");
                if (tex == null)
                    continue;

                Material mat = CreateDecalMaterial(tex, tile, $"JM_DecalMat_{entryKey}_{i}");
                if (mat == null)
                {
                    UnityEngine.Object.Destroy(tex);
                    continue;
                }

                var go = new GameObject($"JM_Decal_{entryKey}_{i}") { hideFlags = HideFlags.DontSave };
                // Configure completely while inactive so DecalProjector.OnEnable() registers final bounds/material/mask once!
                go.SetActive(false);
                go.transform.SetParent(parent, false);
                go.transform.position = new Vector3(tile.CenterX, tile.CenterY, tile.CenterZ);
                // Euler(90, 0, 0): local +X -> world +X (U), local +Y -> world +Z (V), local +Z -> world -Y (project straight down)
                go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                go.transform.localScale = Vector3.one;

                var proj = go.AddComponent<DecalProjector>();
                proj.material = mat;
                proj.size = new Vector3(tile.SpanX, tile.SpanZ, tile.ProjectionDepth);
                proj.pivot = Vector3.zero;
                proj.scaleMode = DecalScaleMode.ScaleInvariant;
                proj.decalLayerMask = kRoadsOnlyLayer;
                proj.drawDistance = 1500f;
                proj.fadeScale = 0.95f;
                proj.startAngleFade = 180f;
                proj.endAngleFade = 180f;
                proj.fadeFactor = 1f;
                proj.uvScale = Vector2.one;
                proj.uvBias = Vector2.zero;
                proj.affectsTransparency = false;

                go.SetActive(true);

                outTextures.Add(tex);
                outMaterials.Add(mat);
                outObjects.Add(go);
                created++;
            }

            return created;
        }

        private static Texture2D CreateDecalTexture(DecalRasterizer.TileBitmap tile, string name)
        {
            var tex = new Texture2D(tile.Width, tile.Height, TextureFormat.RGBA32, true, false)
            {
                name = name,
                hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            // Upload mip 0 only (LoadRawTextureData rejects mip0-only byte[] when mipChain=true!)
            tex.SetPixelData(tile.RgbaBytes, 0, 0);
            tex.Apply(true, false);
            try
            {
                // Fast DXT5 compression cuts VRAM & Decal bandwidth by 4x (e.g. 1024x1024 -> ~1.3 MB)
                tex.Compress(false);
            }
            catch { }
            // Release CPU-side shadow copy immediately after GPU upload (mipmaps were already built before Compress!)
            tex.Apply(false, true);
            return tex;
        }

        private static Material CreateDecalMaterial(Texture2D baseMap, DecalRasterizer.TileBitmap tile, string name)
        {
            Material mat = s_DecalShader != null
                ? new Material(s_DecalShader)
                : (s_DecalTemplate != null ? new Material(s_DecalTemplate) : null);
            if (mat == null)
                return null;

            mat.name = name;
            mat.hideFlags = HideFlags.DontSave;

            if (mat.HasProperty("_BaseColorMap")) mat.SetTexture("_BaseColorMap", baseMap);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_AffectAlbedo")) mat.SetFloat("_AffectAlbedo", 1f);
            // Leave road asphalt's real normal, metallic, AO, and wetness smoothness untouched!
            if (mat.HasProperty("_AffectNormal")) mat.SetFloat("_AffectNormal", 0f);
            if (mat.HasProperty("_AffectMetal")) mat.SetFloat("_AffectMetal", 0f);
            if (mat.HasProperty("_AffectAO")) mat.SetFloat("_AffectAO", 0f);
            if (mat.HasProperty("_AffectSmoothness")) mat.SetFloat("_AffectSmoothness", 0f);
            if (mat.HasProperty("_AffectEmission")) mat.SetFloat("_AffectEmission", 0f);
            if (mat.HasProperty("_NormalOpacity")) mat.SetFloat("_NormalOpacity", 0f);
            if (mat.HasProperty("_MaskMapOpacity")) mat.SetFloat("_MaskMapOpacity", 0f);
            if (mat.HasProperty("_MetallicOpacity")) mat.SetFloat("_MetallicOpacity", 0f);
            if (mat.HasProperty("_SmoothnessOpacity")) mat.SetFloat("_SmoothnessOpacity", 0f);
            if (mat.HasProperty("_DecalBlend")) mat.SetFloat("_DecalBlend", 1f);
            if (mat.HasProperty("_AlbedoBlend")) mat.SetFloat("_AlbedoBlend", 1f);
            if (mat.HasProperty("_DrawOrder")) mat.SetFloat("_DrawOrder", kDecalDrawOrder);
            if (mat.HasProperty("colossal_LodFade")) mat.SetFloat("colossal_LodFade", 1f);
            if (mat.HasProperty("colossal_TextureArea")) mat.SetVector("colossal_TextureArea", new Vector4(0f, 0f, 1f, 1f));
            if (mat.HasProperty("colossal_MeshSize")) mat.SetVector("colossal_MeshSize", new Vector4(tile.SpanX, tile.ProjectionDepth, tile.SpanZ, 1f));
            if (mat.HasProperty("colossal_DecalLayerMask"))
            {
                float roadsBits = BitConverter.ToSingle(BitConverter.GetBytes((int)kRoadsOnlyLayer), 0);
                mat.SetFloat("colossal_DecalLayerMask", roadsBits);
            }

            try
            {
                HDMaterial.ValidateMaterial(mat);
            }
            catch (Exception ex)
            {
                Mod.Log.Warn($"DecalBakeRenderer: HDMaterial.ValidateMaterial failed: {ex.Message}");
            }

            return mat;
        }

        private static void LogTemplateProperties(Material template)
        {
            try
            {
                Shader sh = template?.shader;
                if (sh == null) return;
                int n = sh.GetPropertyCount();
                var names = new List<string>(n);
                for (int i = 0; i < n; i++)
                    names.Add(sh.GetPropertyName(i));
                Mod.Log.Info($"DecalBakeRenderer: template shader properties ({n}): {string.Join(", ", names)}");
            }
            catch { }
        }
    }
}
