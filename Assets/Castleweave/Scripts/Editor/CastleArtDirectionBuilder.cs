using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleArtDirectionBuilder
    {
        private const string Base = "Assets/Castleweave/";
        private const string Art = Base + "Art/";
        private const string Scene = Base + "Scenes/CW_ArtDirection.unity";
        private const string Materials = Art + "Materials/";
        private const string Original = Materials + "Original/";
        private const string Profiles = Art + "Profiles/";
        private const string Details = Art + "VisualDetails/";
        private static string Media => Environment.GetEnvironmentVariable("CW5A_MEDIA");
        private static string Maps => Environment.GetEnvironmentVariable("CW5A_MAPS");
        private static Shader Painted => Shader.Find("Castleweave/CW_Painted");
        private static readonly string[] Themes = { "HearthAndIvy", "Moonveil", "Elderwood" };
        private static readonly string[] Motifs = { "Hearthstar", "Twinleaf", "Wayseed", "TurningMoon", "CrownOrbit" };
        private static readonly string[][] Palette =
        {
            new[] { "E5D4B3", "B96E51", "EFE0C2", "94704F", "F5D68C", "91AA66", "7F9963", "514B48", "668583" },
            new[] { "BBBDB9", "5C6D8A", "D7D6CC", "766155", "9ADBD0", "81A28B", "708D7D", "4D515B", "607F91" },
            new[] { "C9BAA0", "527F73", "DCD5B2", "685040", "EBD593", "74965B", "668655", "514941", "607C68" }
        };
        private static readonly string[] OptionalTileColors = { "B96E51", "864C4C", "527F80", "566785", "8B6651" };
        private static Dictionary<string, Material>[] styles;

        [MenuItem("Tools/Castleweave/Art Direction/Open Study")]
        private static void OpenStudy()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(Scene);
        }

        [MenuItem("Tools/Castleweave/Art Direction/View Hearth and Ivy")]
        private static void Hearth() => Show("Art study · authored arrangement");

        [MenuItem("Tools/Castleweave/Art Direction/View Moonveil")]
        private static void Moon() => Show("Moonveil · alternate view");

        [MenuItem("Tools/Castleweave/Art Direction/View Elderwood")]
        private static void Elder() => Show("Elderwood · alternate view");

        [MenuItem("Tools/Castleweave/Art Direction/View Original")]
        private static void Previous() => Show("Original · alternate view");

        private static void Show(string display)
        {
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != Scene) return;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root.name.Contains("alternate view") && !root.name.StartsWith("Art study", StringComparison.Ordinal) &&
                    !root.name.StartsWith("Generated demonstration", StringComparison.Ordinal)) continue;
                Undo.RecordObject(root, "Select art direction");
                root.SetActive(root.name == display);
            }
        }
        public static void Pilot() => Run(true);
        public static void Integrate() => Run(false);

        private static void Run(bool pilot)
        {
            if (!Painted || !Painted.isSupported) throw new InvalidOperationException("CW_Painted shader is unavailable.");
            Directory.CreateDirectory(Original);
            Directory.CreateDirectory(Profiles);
            Directory.CreateDirectory(Details);
            AssetDatabase.Refresh();
            var source = Directory.GetFiles(Materials, "*.mat")
                .Select(AssetDatabase.LoadAssetAtPath<Material>).Where(m => m && Family(m.name) >= 0)
                .OrderBy(m => m.name, StringComparer.Ordinal).ToArray();
            foreach (var material in source)
            {
                string path = Original + material.name + ".mat";
                if (!AssetDatabase.LoadAssetAtPath<Material>(path))
                    AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(material), path);
            }
            styles = new Dictionary<string, Material>[Themes.Length];
            for (var theme = 0; theme < Themes.Length; theme++)
            {
                var folder = Profiles + Themes[theme] + "/";
                Directory.CreateDirectory(folder);
                AssetDatabase.Refresh();
                styles[theme] = new Dictionary<string, Material>();
                foreach (var material in source)
                {
                    string name = material.name;
                    var original = AssetDatabase.LoadAssetAtPath<Material>(Original + name + ".mat");
                    var target = theme == 0 && !pilot ? material : Asset(folder, name, Painted);
                    Configure(target, original, Family(name), theme);
                    styles[theme].Add(name, target);
                }
                var plaster = Asset(folder, "CW_Plaster_Building", Painted);
                Configure(plaster, styles[theme]["M_Stone_03"], 2, theme);
                styles[theme].Add("CW_Plaster_Building", plaster);
                foreach (var name in source.Where(s => s.name.StartsWith("M_Roof", StringComparison.Ordinal)).Select(s => s.name))
                {
                    var cone = Asset(folder, "CW_Cone_" + name, Painted);
                    Configure(cone, AssetDatabase.LoadAssetAtPath<Material>(Original + name + ".mat"), 1, theme);
                    var pattern = cone.GetVector("_Pattern");
                    pattern.z = 1;
                    cone.SetVector("_Pattern", pattern);
                    styles[theme].Add(cone.name, cone);
                }
            }

            if (!pilot)
            {
                UpdatePrefab("SM_Building_Base");
                UpdatePrefab("SM_Building_Upper");
                UpdatePrefab("SM_Roof_Cone");
                for (int i = 0; i < OptionalTileColors.Length; i++)
                {
                    var option = Asset(Materials, "CW_Tile_" + new[] {"Terracotta","Oxide","Teal","Slate","Umber"}[i], Painted);
                    Configure(option, styles[0]["M_Roof"], 1, 0);
                    option.SetColor("_BaseColor", ColorOf(OptionalTileColors[i]));
                }
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SetupLight();
            var camera = CameraAt(new Vector3(1, .65f, 2.25f), 10.1f, new Vector3(13, 11, -21));
            var root = PilotObjects();
            Paint(root, -1);
            Capture(camera, "01_Pilot_Original");
            Paint(root, 0);
            Capture(camera, "02_Pilot_HearthAndIvy");

            if (pilot)
            {
                AssetDatabase.SaveAssets();
                return;
            }

            SceneViews(root, camera);
            var doc = ReadMap("Vertical");
            var generated = CastleDocumentPresentation.Build(doc, Castle4HChecks.Catalog).Instantiate(null, "Generated demonstration · Hybrid 11");
            generated.SetActive(false);
            root.name = "Art study · authored arrangement";
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), Scene);
            AssetDatabase.SaveAssets();
            Bench();
            CastleRuntimeSceneBuilder.RenderIcons(Castle4HChecks.Catalog, force: true);
            Debug.Log("CW5A shader compiler messages: " + string.Join(" / ", ShaderUtil.GetShaderMessages(Painted).Select(m => m.message)));
            if (ShaderUtil.ShaderHasError(Painted)) throw new InvalidOperationException("CW_Painted has shader errors.");
        }

        private static int Family(string name)
        {
            if (name.StartsWith("M_Stone") || name.StartsWith("M_Path")) return 0;
            if (name.StartsWith("M_Roof")) return 1;
            if (name.StartsWith("M_Wood")) return 3;
            if (name == "M_Glass_02") return 4;
            if (name.StartsWith("M_Leaves") || name.StartsWith("M_Flowers")) return 5;
            if (name.StartsWith("M_Grass") || name == "CW_Stage" || name == "CW_DioramaEarth") return 6;
            if (name.StartsWith("M_Metal")) return 7;
            if (name.StartsWith("M_Glass")) return 8;
            return -1;
        }

        private static void Configure(Material mat, Material original, int family, int theme)
        {
            mat.shader = Painted;
            mat.shaderKeywords = Array.Empty<string>();
            mat.renderQueue = -1;
            mat.enableInstancing = true;
            mat.SetFloat("_Family", family);
            var localName = original.name;
            var primary = ColorOf(Palette[theme][family]);
            var originalColor = original.GetColor("_BaseColor");
            if (family == 0)
                primary = Color.Lerp(primary, originalColor, theme == 0 ? .42f : .21f);
            if (family == 0 && localName.StartsWith("M_Path"))
                primary = Color.Lerp(ColorOf("A9987A"), originalColor, .48f);
            if (family == 3 || family == 5)
                primary = Color.Lerp(primary, originalColor, .32f);
            if (localName.StartsWith("M_Flowers"))
                primary = Color.Lerp(ColorOf(theme == 1 ? "B7A1D5" : "E2BA83"), originalColor, .22f);
            if (localName == "CW_DioramaEarth") primary = ColorOf("74624D");
            if (family == 1)
            {
                var small = new[] { -.12f,-.04f,.045f,.105f,.16f,-.07f };
                int index = localName.Length > 0 && char.IsDigit(localName[localName.Length-1]) ? localName[localName.Length-1]-'0' : 0;
                var tint = small[Mathf.Clamp(index,0,small.Length-1)];
                primary = tint > 0 ? Color.Lerp(primary, ColorOf("D5AE8B"), tint) : Color.Lerp(primary, ColorOf("503837"), -tint);
            }

            mat.SetColor("_BaseColor", primary);
            mat.SetColor("_Accent", family == 5 && !localName.StartsWith("M_Flowers") ? ColorOf(theme == 1 ? "3F6359" : "3E6046") :
                Color.Lerp(primary, ColorOf(family == 6 ? "917857" : "716F60"), family == 2 ? .40f : .36f));
            mat.SetColor("_Mortar", Color.Lerp(primary, ColorOf(family == 1 ? "523B38" : "636658"), .68f));
            mat.SetColor("_MossColor", ColorOf(theme == 1 ? "607F63" : theme == 2 ? "677F43" : "728849"));
            mat.SetFloat("_Moss", family == 0 ? (localName.StartsWith("M_Path") ? .16f : theme == 2 ? .68f : .52f) : .26f);
            mat.SetFloat("_MossHeight", 2.4f);
            mat.SetFloat("_Height", family == 4 ? .48f : family == 5 ? 2.6f : 3);
            mat.SetFloat("_Roughness", family >= 7 || family == 4 ? .48f : .85f);
            mat.SetFloat("_Grout", family == 1 ? .055f : .068f);
            mat.SetFloat("_Variation", family == 1 ? .26f : .22f);
            mat.SetFloat("_Wear", family == 2 ? .57f : .38f);
            mat.SetColor("_Emission", primary);
            mat.SetFloat("_Glow", family == 4 ? .65f : 0);
            mat.SetFloat("_Pulse", 0);
            mat.SetFloat("_Motif", 0);
            mat.SetVector("_Pattern", family == 1 ? new Vector4(.46f,.21f,0,.9f) :
                localName.StartsWith("M_Path") ? new Vector4(.51f,.39f,0,0) : new Vector4(.82f,.37f,0,0));
            EditorUtility.SetDirty(mat);
        }

        private static Material Asset(string folder, string name, Shader shader)
        {
            string path = folder + name + ".mat";
            var result = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (result) return result;
            result = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(result, path);
            return result;
        }

        private static string PrefabPath(string id)
        {
            var asset = AssetDatabase.FindAssets(id + " t:Prefab", new[] { Art + "Prefabs" })
                .Select(AssetDatabase.GUIDToAssetPath).Single(p => Path.GetFileNameWithoutExtension(p) == id);
            return asset;
        }

        private static void UpdatePrefab(string id)
        {
            string path = PrefabPath(id);
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var mats = renderer.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                        if (mats[i] && Slot(id, mats[i].name) != mats[i].name)
                            mats[i] = styles[0][Slot(id, mats[i].name)];
                    renderer.sharedMaterials = mats;
                }
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        private static string Slot(string id, string material)
        {
            if (id.StartsWith("SM_Building") && material == "M_Stone_03") return "CW_Plaster_Building";
            if (id.StartsWith("SM_Roof_Cone") && material.StartsWith("M_Roof")) return "CW_Cone_" + material;
            return material;
        }

        private static string OriginalKey(string name) => name == "CW_Plaster_Building" ? "M_Stone_03" :
            name.StartsWith("CW_Cone_") ? name.Substring("CW_Cone_".Length) : name;

        private static void Paint(GameObject root, int theme)
        {
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = renderer.sharedMaterials;
                string id = PrefabUtility.GetOutermostPrefabInstanceRoot(renderer.gameObject)?.name ?? renderer.transform.root.name;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i]) continue;
                    string key = OriginalKey(mats[i].name);
                    if (theme < 0)
                    {
                        var original = AssetDatabase.LoadAssetAtPath<Material>(Original + key + ".mat");
                        if (original) mats[i] = original;
                    }
                    else if (styles[theme].TryGetValue(Slot(id, key), out var variant)) mats[i] = variant;
                    else if (styles[theme].TryGetValue(key, out variant)) mats[i] = variant;
                }
                renderer.sharedMaterials = mats;
            }
        }

        private static void SetupLight()
        {
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = ColorOf("B6C7CF") * .63f;
            RenderSettings.ambientEquatorColor = ColorOf("A3B39B") * .51f;
            RenderSettings.ambientGroundColor = ColorOf("8C7768") * .40f;
            RenderSettings.fog = false;
            var sun = new GameObject("Warm key · fixed for all comparisons").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = ColorOf("FFE1B8");
            sun.intensity = 1.23f;
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(42, -39, 0);
            RenderSettings.sun = sun;
        }

        private static Camera CameraAt(Vector3 target, float size, Vector3 offset)
        {
            var camera = new GameObject("Diorama Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = ColorOf("63746B");
            camera.orthographic = true;
            Aim(camera, target, size, offset);
            camera.farClipPlane = 380;
            return camera;
        }

        private static void Aim(Camera camera, Vector3 target, float size, Vector3 offset)
        {
            camera.orthographicSize = size;
            camera.transform.SetPositionAndRotation(target + offset, Quaternion.LookRotation(-offset));
        }

        private static GameObject Add(GameObject group, string id, Vector3 at, float yaw = 0)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath(id));
            var item = (GameObject)PrefabUtility.InstantiatePrefab(prefab, group.transform);
            item.transform.SetLocalPositionAndRotation(at, Quaternion.Euler(0,yaw,0));
            return item;
        }

        private static GameObject PilotObjects()
        {
            var root = new GameObject("Pilot");
            for (int x = -2; x <= 2; x++)
                for (int z = -1; z <= 2; z++)
                    Add(root, x == -1 && z <= 0 ? "SM_Terrain_StonePath" : "SM_Terrain_Grass", new Vector3(x*4,0,z*4));
            Add(root,"SM_Wall_Arch",new Vector3(-4,0,0));
            Add(root,"SM_Tower_Round_Base",new Vector3(-8,0,0));
            Add(root,"SM_Tower_Round_Middle",new Vector3(-8,3,0));
            Add(root,"SM_Roof_Cone",new Vector3(-8,6,0));
            Add(root,"SM_Wall_Straight",Vector3.zero);
            Add(root,"SM_Wall_End",new Vector3(4,0,0));
            Add(root,"SM_Wall_Window",new Vector3(-8,0,4),90);
            Add(root,"SM_Building_Base",new Vector3(4,0,4));
            Add(root,"SM_Building_Upper",new Vector3(4,3,4));
            Add(root,"SM_Roof_Gable",new Vector3(4,6,4));
            Add(root,"SM_Tower_Square_Base",new Vector3(-4,0,8));
            Add(root,"SM_Roof_Pyramid",new Vector3(-4,3,8));
            Add(root,"SM_Nature_TreeBroad",new Vector3(8,0,4));
            Add(root,"SM_Nature_TreeTall",new Vector3(-8,0,8));
            Add(root,"SM_Nature_Bush",new Vector3(4,0,-2));
            Add(root,"SM_Nature_FlowersGrass",new Vector3(-6.3f,0,-1.5f));
            Add(root,"SM_Nature_FlowersGrass",new Vector3(6,0,1.2f));
            Add(root,"SM_Prop_Lantern",new Vector3(-2.25f,1.8f,-.66f));
            return root;
        }

        private static void SceneViews(GameObject root, Camera camera)
        {
            var defaultOffset = new Vector3(13,11,-21);
            TryCreateVines(root, 0);
            var extras = root.transform.Find("Authored ivy and flowers");
            var stoneOffset = new Vector3(6,3.1f,-9);
            for (int theme = 0; theme < 3; theme++)
            {
                Paint(root, theme);
                if (extras) extras.gameObject.SetActive(true);
                Capture(camera, "03_Profile_" + Themes[theme]);
            }

            Paint(root, 0);
            var closeups = new (string, Vector3, float, Vector3)[]
            {
                ("04_Stone_And_Moss",new Vector3(-.1f,1.22f,-.5f),2.15f,stoneOffset),
                ("05_Round_Tower",new Vector3(-7.65f,3.55f,-.25f),4.9f,stoneOffset),
                ("06_Roof_Tiles",new Vector3(1,6.75f,2.6f),4.35f,new Vector3(4,6,-10)),
                ("07_Timber_And_Plaster",new Vector3(4.1f,3.16f,2),3.27f,stoneOffset),
                ("08_Enchanted_Lantern",new Vector3(-2.34f,2.1f,-.7f),1.12f,new Vector3(-3,1,-8)),
                ("09_Ivy_And_Flowers",new Vector3(2.1f,1.3f,-.87f),2.4f,stoneOffset),
                ("10_Stone_Path",new Vector3(-4,.2f,-1.8f),3.25f,new Vector3(4,9,-7)),
            };
            foreach (var (label, at, size, offset) in closeups)
            {
                Aim(camera, at, size, offset);
                Capture(camera, label);
            }
            MotifPlate(camera);
            Aim(camera, new Vector3(1,.65f,2.25f),10.1f,defaultOffset);
            if (extras) extras.gameObject.SetActive(true);

            for (int choice = -1; choice <= 2; choice++)
            {
                if (choice == 0) continue;
                var comparison = PilotObjects();
                Paint(comparison, choice);
                comparison.name = choice < 0 ? "Original · alternate view" : Themes[choice] + " · alternate view";
                if (choice >= 0) TryCreateVines(comparison, choice);
                comparison.SetActive(false);
            }
        }

        private static void TryCreateVines(GameObject root, int theme)
        {
            var asset = Details + "CW_IvyPatch.asset";
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(asset);
            if (!mesh)
            {
                mesh = MakeIvy();
                AssetDatabase.CreateAsset(mesh, asset);
            }
            var group = new GameObject("Authored ivy and flowers");
            group.transform.SetParent(root.transform,false);
            foreach (var (at,scale) in new[] { (new Vector3(1.55f,.018f,-.64f),1f), (new Vector3(2.64f,.024f,2.35f),.72f) })
            {
                var ivy = new GameObject("Ivy · face accent", typeof(MeshFilter), typeof(MeshRenderer));
                ivy.transform.SetParent(group.transform,false);
                ivy.transform.localPosition = at;
                ivy.transform.localScale = Vector3.one * scale;
                ivy.GetComponent<MeshFilter>().sharedMesh = mesh;
                ivy.GetComponent<MeshRenderer>().sharedMaterials = new[] { styles[theme]["M_Leaves_01"], styles[theme]["M_Leaves_04"] };
            }
        }

        private static Mesh MakeIvy()
        {
            var vertices = new List<Vector3>();
            var foliage = new List<int>();
            var vine = new List<int>();
            var random = new System.Random(72);
            for (int i = 0; i < 24; i++)
            {
                float y = i*.084f;
                float x = Mathf.Sin(y*3.2f)*.19f - y*.105f;
                float direction = i%2 == 0 ? -1 : 1;
                float length = .13f+(float)random.NextDouble()*.12f;
                var start = new Vector3(x,y,0);
                var middle = start + new Vector3(direction*length*.52f,.075f,-.03f);
                var point = start + new Vector3(direction*length,.13f,-.073f);
                int first = vertices.Count;
                vertices.AddRange(new[] {start, middle+new Vector3(-.025f,.085f,-.016f), point,
                    middle+new Vector3(.025f,-.045f,-.025f), middle});
                foreach (var triangle in new[] {0,1,4,1,2,4,2,3,4,3,0,4})
                    foliage.Add(first+triangle);
                for (int j = 0; j < 4; j++)
                {
                    int index = foliage.Count - 12 + j*3;
                    if (Vector3.Cross(vertices[foliage[index+1]]-vertices[foliage[index]],
                        vertices[foliage[index+2]]-vertices[foliage[index]]).z > 0)
                        (foliage[index+1], foliage[index+2]) = (foliage[index+2], foliage[index+1]);
                }
                if (i == 23) continue;
                float next = y+.084f;
                float bx = Mathf.Sin(next*3.2f)*.19f-next*.105f;
                first = vertices.Count;
                vertices.AddRange(new[] { start+Vector3.left*.012f, start+Vector3.right*.012f,
                    new Vector3(bx-.012f,next,0), new Vector3(bx+.012f,next,0) });
                vine.AddRange(new[] {first,first+2,first+1,first+1,first+2,first+3});
            }
            var mesh = new Mesh { name = "CW_IvyPatch", subMeshCount = 2 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(foliage,0);
            mesh.SetTriangles(vine,1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void MotifPlate(Camera camera)
        {
            var plate = new GameObject("Motif swatches");
            plate.transform.position = new Vector3(60,2,0);
            for (int i = 0; i < Motifs.Length; i++)
            {
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(Art+"Textures/CW_"+Motifs[i]+".png");
                if (!texture) continue;
                var mat = Asset(Details, "CW_Sigil_" + Motifs[i], Painted);
                Configure(mat, styles[0]["M_Glass_02"], 4, 0);
                mat.SetColor("_BaseColor",ColorOf("5C6256"));
                mat.SetTexture("_Mark",texture);
                mat.SetFloat("_Motif",1);
                mat.SetFloat("_Glow",.85f);
                var swatch = GameObject.CreatePrimitive(PrimitiveType.Quad);
                swatch.name = Motifs[i];
                swatch.transform.SetParent(plate.transform,false);
                swatch.transform.localPosition = new Vector3((i-2)*1.13f,0,0);
                swatch.GetComponent<MeshRenderer>().sharedMaterial = mat;
                Object.DestroyImmediate(swatch.GetComponent<Collider>());
            }
            Aim(camera,plate.transform.position,1.85f,new Vector3(0,.05f,-9));
            Capture(camera,"11_Original_Motifs");
            plate.SetActive(false);
        }

        private static CastleDocument ReadMap(string file) => CastleDocumentJson.Load(
            File.ReadAllText(Path.Combine(Maps,file+".castle.json")), Castle4HChecks.Catalog);

        private static void Bench()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SetupLight();
            var rows = new List<string> { "map,appearance,triangles,renderers,sharedMaterials,buildMs,frameSyncMedianMs,heapBytesDelta,draws,batches" };
            foreach (var name in new[] {"Scale5","Scale10","Scale24","Vertical"})
            {
                var doc = ReadMap(name);
                var target = doc.Origin + new Vector3(doc.Width*2,1.7f,doc.Depth*2);
                var camera = CameraAt(target, Mathf.Max(doc.Width,doc.Depth)*2.68f,
                    new Vector3(23,24,-32)*Mathf.Max(1,doc.Width/11f));
                foreach (bool artistic in new[] {false,true})
                {
                    long mem = GC.GetTotalMemory(false);
                    var watch = Stopwatch.StartNew();
                    var root = CastleDocumentPresentation.Build(doc,Castle4HChecks.Catalog).Instantiate(null,name);
                    if (!artistic) Paint(root,-1);
                    watch.Stop();
                    var renderers = root.GetComponentsInChildren<MeshRenderer>();
                    var meshes = root.GetComponentsInChildren<MeshFilter>().Select(f=>f.sharedMesh).Where(m=>m);
                    long tris = meshes.Sum(m=>Enumerable.Range(0,m.subMeshCount).Sum(i=>(long)m.GetIndexCount(i)/3));
                    int mats = renderers.SelectMany(r=>r.sharedMaterials).Distinct().Count();
                    var timing = Times(camera);
                    rows.Add(string.Join(",", name, artistic?"Painted":"Original", tris, renderers.Length, mats,
                        Number(watch.Elapsed.TotalMilliseconds), Number(timing), GC.GetTotalMemory(false)-mem,
                        "unavailable","unavailable"));
                    if (name == "Vertical") Capture(camera, artistic ? "13_Castle_HearthAndIvy" : "12_Castle_Original");
                    if (name == "Scale24") Capture(camera, artistic ? "15_Large_HearthAndIvy" : "14_Large_Original");
                    Object.DestroyImmediate(root);
                }
                Object.DestroyImmediate(camera.gameObject);
            }
            File.WriteAllLines(Path.Combine(Media,"Documents","Performance.csv"),rows);
        }

        private static double Times(Camera camera)
        {
            var values = new List<double>();
            var rt = RenderTexture.GetTemporary(960,540,24);
            var image = new Texture2D(960,540,TextureFormat.RGB24,false);
            var previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < 13; i++)
                {
                    var watch = Stopwatch.StartNew();
                    RenderPipeline.SubmitRenderRequest(camera,new RenderPipeline.StandardRequest { destination=rt });
                    RenderTexture.active = rt;
                    image.ReadPixels(new Rect(0,0,960,540),0,0,false);
                    if (i >= 4) values.Add(watch.Elapsed.TotalMilliseconds);
                }
                values.Sort();
                return values[values.Count/2];
            }
            finally { RenderTexture.active=previous; RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(image); }
        }

        private static void Capture(Camera camera, string label)
        {
            var rt = RenderTexture.GetTemporary(1920,1080,24);
            var image = new Texture2D(1920,1080,TextureFormat.RGB24,false);
            var previous = RenderTexture.active;
            try
            {
                camera.aspect = 16f/9;
                var request = new RenderPipeline.StandardRequest { destination=rt };
                RenderPipeline.SubmitRenderRequest(camera,request);
                RenderPipeline.SubmitRenderRequest(camera,request);
                RenderTexture.active = rt;
                image.ReadPixels(new Rect(0,0,1920,1080),0,0,false);
                File.WriteAllBytes(Path.Combine(Media,"Screenshots",label+".png"),image.EncodeToPNG());
            }
            finally { RenderTexture.active=previous; RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(image); }
        }

        private static Color ColorOf(string hex) => ColorUtility.TryParseHtmlString("#"+hex,out var value) ? value : Color.magenta;
        private static string Number(double number) => number.ToString("F3",CultureInfo.InvariantCulture);
    }
}