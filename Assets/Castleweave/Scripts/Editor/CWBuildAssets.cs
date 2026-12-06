using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Castleweave.Editor
{
    public static partial class CWAssetIntegration
    {
        private static string materialRoot => Root + "/Art/Materials/";

        [MenuItem("Tools/Castleweave/Asset Integration/Build Missing Assets and Scenes")]
        public static void BuildAll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Leave Play Mode before integrating Castleweave assets.");
            if (!Application.isBatchMode &&
                (!EditorUtility.DisplayDialog("Castleweave Asset Integration",
                    "Apply the metric FBX import settings and build missing prefabs/scenes under Assets/Castleweave? Existing prefabs, materials and scenes are reused.",
                    "Build","Cancel") || !UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()))
                return;

            var source = ReadCatalog();
            Require(source.assets.Length == 32 && source.assets.Select(m => m.id).Distinct().Count() == 32,
                "Expected 32 unique assets.");
            ValidateImports(source.assets);
            var catalog = BuildCatalog(source);
            var impact = ValidatePrefabs(catalog);
            var compositions = ReadExamples(catalog);
            BuildScenes(catalog,compositions);
            AssetDatabase.SaveAssets();
            Debug.Log($"CW COMPLETE: {catalog.modules.Length} modules, {impact} source triangles.");
        }

        private static CWCatalog BuildCatalog(CatalogJson source)
        {
            var existing = AssetDatabase.LoadAssetAtPath<CWCatalog>(CatalogPath);
            if (existing != null) return existing;
            var catalog = ScriptableObject.CreateInstance<CWCatalog>();
            catalog.horizontalCellSize = source.grid_m;
            catalog.floorHeight = source.floor_m;
            catalog.modules = source.assets.Select(data =>
            {
                var module = new CWModule
                {
                    id = data.id, category = data.category, family = data.family, fbx = ModelPath(data),
                    dimensions = MapAxes(data.dimensions_m),
                    boundsMin = MapAxes(data.bounds_blender_m.min),
                    boundsMax = MapAxes(data.bounds_blender_m.max),
                    pivot = MapAxes(data.pivot.blender_m), pivotAnchor = data.pivot.anchor,
                    lateral = data.lateral, vertical = data.vertical,
                    rotations = data.rotations_deg, materials = data.materials, tags = data.tags,
                    triangles = data.triangles
                };
                module.prefab = BuildPrefab(data,module);
                if (module.family == "Wall") module.uncrownedMeshes = BuildWallVariants(module);
                return module;
            }).ToArray();
            AssetDatabase.CreateAsset(catalog,CatalogPath);
            return catalog;
        }

        private static Mesh[] BuildWallVariants(CWModule module)
        {
            string folder = Root + "/Art/Models/Architecture/Derived";
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            var filters = module.prefab.GetComponentsInChildren<MeshFilter>(true);
            var output = new Mesh[filters.Length];
            for (int i = 0; i < filters.Length; i++)
            {
                string path = $"{folder}/{module.id}_Uncrowned_{i}.asset";
                var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (existing != null) { output[i] = existing; continue; }
                var filter = filters[i];
                var variant = Object.Instantiate(filter.sharedMesh);
                variant.name = $"{module.id}_Uncrowned";
                var transform = module.prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var heights = variant.vertices.Select(v => transform.MultiplyPoint3x4(v).y).ToArray();
                for (int j = 0; j < variant.subMeshCount; j++)
                {
                    var triangles = variant.GetTriangles(j);
                    var clipped = new List<int>();
                    for (int k = 0; k < triangles.Length; k += 3)
                        if (heights[triangles[k]] <= 3.001f && heights[triangles[k+1]] <= 3.001f &&
                            heights[triangles[k+2]] <= 3.001f)
                        {
                            clipped.Add(triangles[k]);
                            clipped.Add(triangles[k+1]);
                            clipped.Add(triangles[k+2]);
                        }
                    variant.SetTriangles(clipped,j,false);
                }
                AssetDatabase.CreateAsset(variant,path);
                output[i] = variant;
            }
            return output;
        }

        private static GameObject BuildPrefab(ModuleJson data, CWModule module)
        {
            string path = PrefabPath(data);
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (existing != null) return existing;
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath(data));
            var root = new GameObject(module.id);
            try
            {
                var visual = new GameObject("Visual");
                visual.transform.SetParent(root.transform,false);
                var shape = (GameObject)PrefabUtility.InstantiatePrefab(model,visual.transform);
                foreach (var renderer in shape.GetComponentsInChildren<MeshRenderer>(true))
                    renderer.sharedMaterials = renderer.sharedMaterials.Select(m => MaterialFor(m.name)).ToArray();
                var collision = new GameObject("Collision");
                collision.transform.SetParent(root.transform,false);
                Collisions(module,collision.transform);
                return PrefabUtility.SaveAsPrefabAsset(root,path);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static Material MaterialFor(string name)
        {
            string path = materialRoot + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;
            string[] parts = name.Split('_');
            Require(parts.Length >= 2 && Palette.ContainsKey(parts[1]),"Unknown FBX material: " + name);
            string family = parts[1];
            int variant = parts.Length == 3 ? int.Parse(parts[2],CultureInfo.InvariantCulture) : 0;
            Require(ColorUtility.TryParseHtmlString("#" + Palette[family][variant],out var color),
                "Malformed palette color: " + name);
            return CreateMaterial(name,color, family == "Metal" ? .31f : 0f,
                family == "Glass" ? .26f : family == "Metal" ? .30f : .13f,
                name == "M_Glass_02" ? color * .28f : Color.black);
        }

        private static Material CreateMaterial(string name,Color color,float metal,float smooth,Color emission)
        {
            string path = materialRoot + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            Require(shader != null,"The URP Lit shader is unavailable.");
            var material = new Material(shader) { name = name, enableInstancing = true };
            material.SetColor("_BaseColor",color);
            material.SetFloat("_Metallic",metal);
            material.SetFloat("_Smoothness",smooth);
            if (emission.maxColorComponent > 0)
            {
                material.SetColor("_EmissionColor",emission);
                material.EnableKeyword("_EMISSION");
            }
            AssetDatabase.CreateAsset(material,path);
            return material;
        }

        private static void Box(Transform parent,string name,Vector3 center,Vector3 size)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent,false);
            var shape = child.AddComponent<BoxCollider>();
            shape.center = center;
            shape.size = size;
        }

        private static void Collisions(CWModule module,Transform parent)
        {
            if (module.id == "SM_Wall_Arch" || module.id == "SM_Wall_Window")
            {
                bool gate = module.id == "SM_Wall_Arch";
                float opening = gate ? .86f : .40f;
                float spring = gate ? 1.43f : 1.94f;
                Box(parent,"Left support",new Vector3(-(2+opening)*.5f,1.5f,0),new Vector3(2-opening,3,.5f));
                Box(parent,"Right support",new Vector3((2+opening)*.5f,1.5f,0),new Vector3(2-opening,3,.5f));
                if (!gate)
                    Box(parent,"Sill",new Vector3(0,.56f,0),new Vector3(2*opening,1.12f,.5f));
                float[] edges = { -opening,-opening*.72f,-opening*.37f,opening*.37f,opening*.72f,opening };
                for (int k = 0; k < edges.Length-1; k++)
                {
                    float a = edges[k], b = edges[k+1];
                    float worst = Mathf.Max(Mathf.Abs(a),Mathf.Abs(b));
                    float bottom = spring + Mathf.Sqrt(Mathf.Max(0,opening*opening-worst*worst));
                    Box(parent,"Lintel "+k,new Vector3((a+b)/2,(3+bottom)/2,0),new Vector3(b-a,3-bottom,.5f));
                }
                return;
            }
            if (module.family == "Wall")
            {
                Box(parent,"Junction",new Vector3(0,1.5f,0),new Vector3(.5f,3,.5f));
                for (int d = 0; d < 4; d++)
                {
                    if ((module.WallMask & (1 << d)) == 0) continue;
                    var size = d%2 == 0 ? new Vector3(.5f,3,1.75f) : new Vector3(1.75f,3,.5f);
                    Box(parent,"Arm "+d,Directions[d]*1.125f + Vector3.up*1.5f,size);
                }
                return;
            }
            if (module.family == "Tower")
            {
                float h = module.id.EndsWith("Battlement",StringComparison.Ordinal) ? .6f : 3f;
                if (module.id.Contains("_Round_"))
                {
                    Box(parent,"Drum core",Vector3.up*h/2,new Vector3(2.80f,h,2.80f));
                    Box(parent,"Drum east-west",Vector3.up*h/2,new Vector3(3.8f,h,1.24f));
                    Box(parent,"Drum north-south",Vector3.up*h/2,new Vector3(1.24f,h,3.8f));
                }
                else Box(parent,"Tower body",Vector3.up*h/2,new Vector3(3.86f,h,3.86f));
                return;
            }
            if (module.category == "Terrain")
                Box(parent,"Ground slab",new Vector3(0,-.11f,0),new Vector3(4,.22f,4));
            else if (module.family == "Building")
                Box(parent,"Building envelope",new Vector3(0,1.5f,0),new Vector3(3.40f,3,3.40f));
            else if (module.id == "SM_Nature_TreeBroad" || module.id == "SM_Nature_TreeTall")
                Box(parent,"Trunk",Vector3.up,new Vector3(.32f,2,.32f));
        }
    }
}
