using System;
using System.Collections.Generic;

namespace JunctionMarkings.Geo
{
    /// <summary>
    /// Top-level pure C# meshing pipeline for one JunctionWorkspace + SurfaceField:
    /// 1. Rebuilds all curve geometries &amp; solves all curve-curve intersections.
    /// 2. Extracts live minimal enclosed curved faces (for AreaFiller resolution).
    /// 3. Emits all AreaFillers (layer 0/1), CurveRules (with intersection clipping), and Symbols.
    /// 4. Applies continuous world-space UVs and smooth road-surface normal fitting to every color bucket.
    /// </summary>
    public static class JunctionMesher
    {
        public sealed class BuildOutput
        {
            public JunctionMeshSet Meshes = new JunctionMeshSet();
            public List<CurveIntersection> Intersections = new List<CurveIntersection>();
            public List<EnclosedFace> Faces = new List<EnclosedFace>();
        }

        public static BuildOutput Build(JunctionWorkspace ws, SurfaceField surface)
        {
            var output = new BuildOutput();
            if (ws == null) return output;

            ws.RebuildCurveGeometries();
            output.Intersections = PlanarTopology.FindAllIntersections(ws.Curves);
            output.Faces = PlanarTopology.ExtractEnclosedFaces(ws.Curves, output.Intersections);

            // 1. Area Fillers (curved gores, islands, red bike lanes, box grids)
            for (int i = 0; i < ws.Fillers.Count; i++)
            {
                AreaFiller filler = ws.Fillers[i];
                List<Vec2> poly = PlanarTopology.ResolveFillerPolygon(filler, ws, output.Faces);
                if (poly.Count >= 3)
                    FillerMeshGenerator.EmitFiller(filler, poly, ws.Center.Y, surface, output.Meshes);
            }

            // 2. Curve Rules (intersection-trimmed lines, shark-teeth, zebra crosswalks, curbs)
            // Accumulate continuous arc-length phase per StrokeGroupId so multi-segment viaduct hatches,
            // dashes, blocks, and '>' chevrons flow seamlessly with zero rhythm hitches or seam gaps!
            var strokePhase = new Dictionary<string, float>();
            for (int i = 0; i < ws.Curves.Count; i++)
            {
                MarkingCurve curve = ws.Curves[i];
                float phaseAcc = 0f;
                bool hasGroup = !string.IsNullOrEmpty(curve.StrokeGroupId);
                if (hasGroup)
                    strokePhase.TryGetValue(curve.StrokeGroupId, out phaseAcc);

                float emittedSpan = 0f;
                for (int r = 0; r < curve.Rules.Count; r++)
                {
                    CurveRule rule = curve.Rules[r];
                    PlanarTopology.ResolveRuleBounds(curve, rule, output.Intersections, out float t0, out float t1);
                    LineMeshGenerator.EmitRule(curve.Geometry, t0, t1, rule.Style, surface, output.Meshes, phaseAcc);
                    if (hasGroup && r == 0 && t1 > t0 + 1e-4f)
                        emittedSpan = curve.Geometry.SubCurve(t0, t1).EstimateLengthXZ(32);
                }
                if (hasGroup && emittedSpan > 0.01f)
                    strokePhase[curve.StrokeGroupId] = phaseAcc + emittedSpan;
            }

            // 3. Symbols (arrows, yield triangles, TrueType pavement words)
            for (int i = 0; i < ws.Symbols.Count; i++)
            {
                SymbolMeshGenerator.EmitSymbol(ws.Symbols[i], ws, surface, output.Meshes);
            }

            // 4. Finalize UVs & road-slope normals per color bucket
            foreach (var kv in output.Meshes.ByColor)
            {
                MeshData mesh = kv.Value;
                if (mesh.VertexCount == 0) continue;
                mesh.FitSurfaceNormals();
                mesh.ApplyWorldPlanarUv(2.0f);
            }

            return output;
        }
    }
}
