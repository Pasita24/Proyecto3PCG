using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CastlePCG;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Castleweave.Editor
{
    public static partial class CWAssetIntegration
    {
        private const string Root = "Assets/Castleweave";
        private const string CatalogPath = Root + "/Data/Catalog/CW_Catalog.asset";
        private static readonly string[] PilotIds =
        {
            "SM_Wall_Straight","SM_Wall_Corner","SM_Wall_Arch","SM_Tower_Round_Base",
            "SM_Tower_Round_Middle","SM_Roof_Cone","SM_Terrain_Grass","SM_Terrain_StonePath"
        };
        private static readonly Dictionary<string,string[]> Palette = new Dictionary<string,string[]>
        {
            ["Stone"] = new[]{"E4D7B7","C6B99C","A89E86","F0E1C2","DBC4A2","D1C2A6"},
            ["Roof"] = new[]{"BF7757","A85540","80483F","D48764","BB6249","C87758"},
            ["Wood"] = new[]{"B38B60","87634A","584B3C","CB9A68"},
            ["Metal"] = new[]{"514541","9A774A","D7AE64"},
            ["Glass"] = new[]{"394A50","789584","BBC89D"},
            ["Grass"] = new[]{"91AC60","789754","829F58","9EB56A"},
            ["Leaves"] = new[]{"91AC60","638F5C","406A4D","AEBA65","779B58"},
            ["Flowers"] = new[]{"F5CF70","F9E7BF","DC8B82","B99CCB"},
            ["Path"] = new[]{"C6B99C","B4A889","D8C8AB","CCB592","E1CFB3"}
        };

        [Serializable] private sealed class CatalogJson
        {
            public float grid_m, floor_m;
            public ModuleJson[] assets;
        }
        [Serializable] private sealed class ModuleJson
        {
            public string id, category, family, fbx;
            public float[] dimensions_m;
            public BoundsJson bounds_blender_m;
            public PivotJson pivot;
            public CWPorts lateral;
            public CWVerticalPorts vertical;
            public int[] rotations_deg;
            public string[] materials,tags;
            public int triangles;
        }
        [Serializable] private sealed class BoundsJson { public float[] min, max; }
        [Serializable] private sealed class PivotJson { public string anchor; public float[] blender_m; }

        private static CatalogJson ReadCatalog() =>
            JsonUtility.FromJson<CatalogJson>(File.ReadAllText(Root + "/Data/Catalog/asset_catalog.json"));

        private static string ModelPath(ModuleJson module) =>
            Root + "/Art/Models/" + module.category + "/" + module.id + ".fbx";
        private static string PrefabPath(ModuleJson module) =>
            Root + "/Art/Prefabs/" + module.category + "/" + module.id + ".prefab";
        private static Vector3 MapAxes(float[] v) => new Vector3(v[0],v[2],v[1]);

        [MenuItem("Tools/Castleweave/Asset Integration/Configure and Validate Pilot Models")]
        public static void ValidatePilot()
        {
            if (!Application.isBatchMode && !EditorUtility.DisplayDialog("Configure pilot importers",
                "Apply the Castleweave metric FBX import settings to the eight pilot assets and validate their geometry?",
                "Configure and validate","Cancel")) return;
            ValidateImports(ReadCatalog().assets.Where(m => PilotIds.Contains(m.id)).ToArray());
            Debug.Log("CW PILOT PASSED: eight modules.");
        }

        private static void ValidateImports(ModuleJson[] modules)
        {
            Require(modules.Length > 0,"Empty model selection.");
            foreach (var module in modules)
            {
                string path = ModelPath(module);
                var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                Require(importer != null,"Missing FBX: " + path);
                if (!importer.bakeAxisConversion || !importer.useFileScale ||
                    importer.globalScale != 1 || importer.importNormals != ModelImporterNormals.Import ||
                    importer.importCameras || importer.importLights || importer.importAnimation ||
                    importer.addCollider || importer.isReadable)
                {
                    importer.bakeAxisConversion = true;
                    importer.useFileScale = true;
                    importer.globalScale = 1;
                    importer.importNormals = ModelImporterNormals.Import;
                    importer.importCameras = false;
                    importer.importLights = false;
                    importer.importAnimation = false;
                    importer.addCollider = false;
                    importer.isReadable = false;
                    importer.SaveAndReimport();
                }

                var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var vertices = Vertices(model).ToArray();
                var bounds = Measure(vertices);
                int triangles = model.GetComponentsInChildren<MeshFilter>(true)
                    .Sum(filter => filter.sharedMesh.triangles.Length/3);
                Require(triangles == module.triangles,$"{module.id}: expected {module.triangles} triangles, got {triangles}.");
                foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter.sharedMesh;
                    Require(mesh.normals.Length == mesh.vertexCount &&
                            mesh.normals.All(n => n.sqrMagnitude > .8f), module.id + ": invalid normals.");
                    Require(mesh.uv.Length == mesh.vertexCount &&
                            mesh.uv.All(v => v.x >= -.001f && v.x <= 1.001f && v.y >= -.001f && v.y <= 1.001f),
                            module.id + ": missing or invalid UV0.");
                }
                var modelSlots = model.GetComponentsInChildren<MeshRenderer>(true)
                    .SelectMany(renderer => renderer.sharedMaterials).Select(m => m != null ? m.name : "").Distinct().ToArray();
                Require(module.materials.All(modelSlots.Contains),
                    module.id + ": material slots: " + string.Join(",",modelSlots));
                Debug.Log($"CW MODEL {module.id} bounds={bounds.min.ToString("F3")}:{bounds.max.ToString("F3")} triangles={triangles} slots={string.Join(",",modelSlots)}");
                if (module.id == "SM_Wall_Corner")
                    Debug.Log("CW CORNER physical ports N,E,S,W = " +
                        string.Join(",",Directions.Select(dir => HasBearing(vertices,dir))));
                Require(Vector3.Distance(bounds.size,MapAxes(module.dimensions_m)) < .02f,
                    module.id + " has incorrect imported scale or axes.");
            }
        }

        private static IEnumerable<Vector3> Vertices(GameObject model)
        {
            foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                Matrix4x4 local = model.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                foreach (Vector3 vertex in filter.sharedMesh.vertices)
                    yield return local.MultiplyPoint3x4(vertex);
            }
        }

        private static Bounds Measure(IEnumerable<Vector3> vertices)
        {
            using var points = vertices.GetEnumerator();
            Require(points.MoveNext(),"Model has no vertices.");
            var bounds = new Bounds(points.Current,Vector3.zero);
            while (points.MoveNext()) bounds.Encapsulate(points.Current);
            return bounds;
        }

        private static readonly Vector3[] Directions =
            {Vector3.forward,Vector3.right,Vector3.back,Vector3.left};
        private static bool HasBearing(IEnumerable<Vector3> vertices,Vector3 direction)
        {
            Vector3 side = Vector3.Cross(Vector3.up,direction);
            var points = vertices.Where(v => Mathf.Abs(Vector3.Dot(v,direction)-2f)<.012f &&
                Mathf.Abs(Mathf.Abs(Vector3.Dot(v,side))-.25f)<.012f).ToArray();
            return points.Any(v => Mathf.Abs(v.y)<.012f) && points.Any(v => Mathf.Abs(v.y-3)<.012f);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
