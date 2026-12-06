using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Castleweave.Editor
{
    public static partial class CWAssetIntegration
    {
        private static readonly string[] Examples =
            { "Castillo_Compacto","Castillo_Rectangular","Asentamiento_Amurallado" };

        private static Dictionary<string,CWPresentation> ReadExamples(CWCatalog catalog)
        {
            var examples = new Dictionary<string,CWPresentation>();
            string[] layers = {"Ground","Architecture","Upper","Crown","Detail"};
            int[,] counts = {{25,18,4,6,12},{28,20,5,6,11},{42,27,7,9,11}};
            for (int i = 0; i < Examples.Length; i++)
            {
                string name = Examples[i];
                var asset = AssetDatabase.LoadAssetAtPath<TextAsset>($"{Root}/Data/Examples/{name}.json");
                var example = CWComposition.Read(asset.text,catalog);
                var actual = layers.Select(layer => example.pieces.Count(piece => piece.layer == layer)).ToArray();
                Require(actual.Select((count,index) => count==counts[i,index]).All(b => b) &&
                    actual.Sum() == example.pieces.Count,name + ": unexpected layer counts.");
                Require(example.pieces.Any(p => p.layer == "Detail" &&
                    Mathf.Abs(p.position.y-1.37f)<.001f),name + ": fractional heights were lost.");
                Require(example.pieces.Any(p => p.layer == "Ground" && example.pieces.Any(other =>
                    other.layer == "Architecture" && other.position == p.position)),
                    name + ": overlapping layers were lost.");
                examples.Add(name,example);
                Debug.Log($"CW EXAMPLE {name} {string.Join("/",actual)}: {example.pieces.Count} instances, " +
                    $"{example.pieces.Sum(piece => catalog.Require(piece.id).triangles)} triangles.");
            }
            return examples;
        }

        private static int ValidatePrefabs(CWCatalog catalog)
        {
            Require(catalog.modules.Length == 32 && catalog.horizontalCellSize == 4f && catalog.floorHeight == 3f,
                "Catalog metrics or module count incorrect.");
            var grid = new CWMetricGrid(catalog.horizontalCellSize,catalog.floorHeight);
            Require(grid.At(1,1,1)-grid.At(0,0,0) == new Vector3(4,3,4),"Incorrect grid pitch.");
            foreach (var module in catalog.modules)
            {
                var prefab = module.prefab;
                Require(prefab != null && prefab.transform.localScale == Vector3.one &&
                        prefab.transform.localPosition == Vector3.zero && prefab.transform.localRotation == Quaternion.identity,
                    module.id + ": invalid prefab root.");
                Require(prefab.transform.Find("Visual") != null && prefab.transform.Find("Collision") != null,
                    module.id + ": missing prefab hierarchy.");
                var points = Vertices(prefab).ToArray();
                var bounds = Measure(points);
                Require(Vector3.Distance(bounds.min,module.boundsMin)<.02f &&
                        Vector3.Distance(bounds.max,module.boundsMax)<.02f,module.id + ": pivot/bounds mismatch.");
                foreach (var renderer in prefab.GetComponentsInChildren<MeshRenderer>(true))
                    Require(renderer.sharedMaterials.All(m => m != null &&
                        m.shader.name == "Universal Render Pipeline/Lit"),module.id + ": unsupported material.");
                if (module.family == "Wall" || module.id.EndsWith("_Base",StringComparison.Ordinal) && module.family == "Tower")
                    foreach (int degrees in module.rotations)
                    {
                        var rotation = Quaternion.Euler(0,-degrees,0);
                        int expected = CastleLegacyVisualAdapter.RotateWallMask(module.WallMask,degrees);
                        var turned = Geometry(prefab,rotation).ToArray();
                        int measured = 0;
                        for (int d = 0; d < Directions.Length; d++)
                            if (HasSurfaceBearing(turned,Directions[d])) measured |= 1 << d;
                        Require(expected == measured,$"{module.id} {degrees}°: actual ports {measured}, expected {expected}.");
                    }
            }
            foreach (string kind in new[]{"Round","Square"})
            {
                string tower = "SM_Tower_" + kind;
                var basis = catalog.Require(tower + "_Base");
                var middle = catalog.Require(tower + "_Middle");
                var crown = catalog.Require(tower + "_Battlement");
                var roof = catalog.Require(kind == "Round" ? "SM_Roof_Cone" : "SM_Roof_Pyramid");
                Require(basis.vertical.up == middle.vertical.down && middle.vertical.up == crown.vertical.down &&
                        middle.vertical.up == roof.vertical.down && Mathf.Abs(basis.boundsMax.y-3f)<.001f &&
                        Mathf.Abs(middle.boundsMax.y-3f)<.001f &&
                        Mathf.Abs(middle.boundsMin.y)+Mathf.Abs(roof.boundsMin.y)+Mathf.Abs(crown.boundsMin.y)<.001f,
                    "Tower section heights or STACK tokens do not mate: " + tower);
            }
            Require(catalog.Require("SM_Building_Upper").vertical.up ==
                catalog.Require("SM_Roof_Gable").vertical.down,"Building and gable STACK mismatch.");
            ValidateArch(catalog.Require("SM_Wall_Arch"));
            Debug.Log("CW PHYSICAL PASSED: metric pitch, all rotated wall/tower bearings, prefab bounds, URP slots, STACK fits, arch aperture.");
            return catalog.modules.Sum(m => m.triangles);
        }

        private static void ValidateArch(CWModule arch)
        {
            var triangles = Geometry(arch.prefab,Quaternion.identity).ToArray();
            var gate = Object.Instantiate(arch.prefab);
            try
            {
                Physics.SyncTransforms();
                var colliders = gate.GetComponentsInChildren<BoxCollider>(true);
                bool Hits(float x,float height) => colliders.Any(shape => shape.Raycast(
                    new Ray(new Vector3(x,height,-2),Vector3.forward),out _,4));
                foreach (float x in new[]{-.28f,0,.28f})
                foreach (float y in new[]{.08f,1.4f,2f})
                {
                    Require(!Hits(x,y),"Gate collider blocks the opening.");
                    Require(float.IsPositiveInfinity(FirstHit(triangles,
                        new Vector3(x,y,-2),Vector3.forward,4)),"Imported arch mesh blocks the opening.");
                }
                Require(Hits(1.3f,1) && Hits(0,2.65f),"Gate support/lintel collider missing.");
            }
            finally { Object.DestroyImmediate(gate); }
        }

        private readonly struct Face
        {
            public readonly Vector3 a, b, c;
            public Face(Vector3 a,Vector3 b,Vector3 c) { this.a=a; this.b=b; this.c=c; }
        }

        private static IEnumerable<Face> Geometry(GameObject root,Quaternion pose)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var matrix = root.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var vertices = filter.sharedMesh.vertices.Select(v => pose*matrix.MultiplyPoint3x4(v)).ToArray();
                var indices = filter.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i+=3)
                    yield return new Face(vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]);
            }
        }

        private static bool HasSurfaceBearing(Face[] faces,Vector3 direction)
        {
            var side = Vector3.Cross(Vector3.up,direction);
            foreach (float width in new[]{-.249f,0,.249f})
            foreach (float height in new[]{.025f,.59f,1.45f,2.45f,2.975f})
            {
                var start = direction*2.02f + side*width + Vector3.up*height;
                if (Mathf.Abs(FirstHit(faces,start,-direction,.05f)-.02f) > .002f) return false;
            }
            return true;
        }

        private static float FirstHit(Face[] faces,Vector3 origin,Vector3 direction,float reach)
        {
            float distance = float.PositiveInfinity;
            foreach (var face in faces)
            {
                var edge1 = face.b-face.a;
                var edge2 = face.c-face.a;
                var p = Vector3.Cross(direction,edge2);
                float det = Vector3.Dot(edge1,p);
                if (Mathf.Abs(det)<1e-8f) continue;
                var delta = origin-face.a;
                float u = Vector3.Dot(delta,p)/det;
                if (u < -.00001f || u > 1.00001f) continue;
                var q = Vector3.Cross(delta,edge1);
                float v = Vector3.Dot(direction,q)/det;
                if (v < -.00001f || u+v > 1.00001f) continue;
                float depth = Vector3.Dot(edge2,q)/det;
                if (depth >= 0 && depth <= reach && depth < distance) distance = depth;
            }
            return distance;
        }

        private static void VerifyLegacy(CastleMapController source,CastleLegacyVisualAdapter adapter,
            out CWPresentation saved)
        {
            var original = source.mapData.Clone();
            var preview = source.previewData != null && source.previewData.IsValid ? source.previewData.Clone() : null;
            int originalSeed = source.seed;
            saved = adapter.Build(source.mapData);
            if (preview != null && preview.IsValid) adapter.Build(source.previewData);
            AssertSameMap(original,source.mapData,"confirmed");
            if (preview != null && preview.IsValid) AssertSameMap(preview,source.previewData,"preview");
            Require(source.seed == originalSeed,"Adapter changed the legacy seed.");

            var model = new CastleLearningModel();
            Require(model.Learn(source.palette,source.trainingExamples),model.StatusMessage);
            var wfc = CastleWFCGenerator.Generate(original,model,originalSeed,source.maxWfcBacktracks);
            var markov = CastleMarkovGenerator.Generate(original,model,originalSeed);
            foreach (var result in new[]{wfc,markov})
            {
                if (result.Success)
                {
                    for (int i = 0; i < original.TotalCells; i++)
                        if (original.protectedCells[i])
                            Require(result.ResultMap.cells[i] == original.cells[i],result.Algorithm + ": modified a lock.");
                    Require(result.ResultMap.protectedCells.SequenceEqual(original.protectedCells) &&
                            result.ResultMap.selectedRegion.SequenceEqual(original.selectedRegion),
                        result.Algorithm + ": modified a mask.");
                }
                Debug.Log($"CW LEGACY GENERATOR {result.Algorithm} success={result.Success}: {result.Message}");
            }
            AssertSameMap(original,source.mapData,"confirmed after generator smoke");
            Debug.Log($"CW LEGACY ADAPTER preserved {original.TotalCells} IDs and both masks per input; " +
                $"seed unchanged. Diagnostics ({saved.diagnostics.Count}): " + string.Join(" | ",saved.diagnostics));
        }

        private static void AssertSameMap(CastleMapData before,CastleMapData after,string label)
        {
            Require(before.width == after.width && before.depth == after.depth && before.height == after.height &&
                before.cells.SequenceEqual(after.cells) && before.protectedCells.SequenceEqual(after.protectedCells) &&
                before.selectedRegion.SequenceEqual(after.selectedRegion),label + ": map mutated.");
        }
    }
}
