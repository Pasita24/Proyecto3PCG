using System;
using System.Collections.Generic;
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
        private static Camera camera;
        private static string captureDirectory;

        public static void CaptureValidationOverview()
        {
            var parameters = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(parameters,"-cw-preview");
            if (index < 0 || index+1 >= parameters.Length)
                throw new ArgumentException("Supply -cw-preview followed by the destination folder.");
            captureDirectory = parameters[index+1];
            var scene = EditorSceneManager.OpenScene(Root + "/Scenes/CW_AssetValidation.unity");
            camera = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<Camera>()).Single();
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var warmup = new TemporaryTexture(Render(800,450));
                Capture("01_Kit_Modular");
            }
            finally { ShaderUtil.allowAsyncCompilation = asyncCompilation; }
        }

        private static void BuildScenes(CWCatalog catalog,Dictionary<string,CWPresentation> examples)
        {
            var parameters = Environment.GetCommandLineArgs();
            int flag = Array.IndexOf(parameters,"-cw-preview");
            captureDirectory = flag >= 0 && flag+1 < parameters.Length ? parameters[flag+1] : null;

            CreateStage();
            var sectionParents = new Dictionary<string,Transform>();
            for (int i = 0; i < catalog.modules.Length; i++)
            {
                var module = catalog.modules[i];
                if (!sectionParents.TryGetValue(module.category,out var parent))
                {
                    parent = new GameObject(module.category).transform;
                    sectionParents.Add(module.category,parent);
                }
                Put(new CWPlacement(module,module.category,new Vector3((i%8-3.5f)*6f,0,(1.5f-i/8)*6f),0),parent);
            }
            var connections = new GameObject("Four quarter turns and gate").transform;
            connections.position = new Vector3(57,0,0);
            for (int q = 0; q < 4; q++)
            {
                Vector3 origin = new Vector3((q%2-.5f)*14f,0,(.5f-q/2)*13f);
                var corner = catalog.Require("SM_Wall_Corner");
                Put(new CWPlacement(corner,"Connections",origin,q*90),connections);
                var turn = Quaternion.Euler(0,-q*90,0);
                Put(new CWPlacement(catalog.Require("SM_Wall_Straight"),"Connections",
                    origin+turn*Vector3.forward*4,(q*90+90)%360),connections);
                Put(new CWPlacement(catalog.Require("SM_Wall_Straight"),"Connections",
                    origin+turn*Vector3.right*4,q*90),connections);
            }
            Put(new CWPlacement(catalog.Require("SM_Wall_Arch"),"Connections",new Vector3(0,0,0),0),connections);
            Put(new CWPlacement(catalog.Require("SM_Terrain_StonePath"),"Connections",new Vector3(0,0,0),0),connections);
            var towers = new GameObject("Vertical fit tests").transform;
            towers.position = new Vector3(-57,0,0);
            AddStack(catalog,towers,-7,"SM_Tower_Round_Base","SM_Tower_Round_Middle","SM_Roof_Cone");
            AddStack(catalog,towers,0,"SM_Tower_Square_Base","SM_Tower_Square_Middle","SM_Tower_Square_Battlement");
            AddStack(catalog,towers,7,"SM_Building_Base","SM_Building_Upper","SM_Roof_Gable");
            View(new Vector3(0,1,0),new Vector3(12,36,-52),17f);
            SaveMissing("CW_AssetValidation");
            Capture("01_Kit_Modular");
            View(new Vector3(-57,3.8f,0),new Vector3(12,10,-25),8f);
            Capture("06_Torres");
            View(new Vector3(57,1.2f,0),new Vector3(8,24,-27),13f);
            Capture("07_Conexiones");

            CreateStage();
            var original = EditorSceneManager.OpenScene("Assets/Proyecto3.unity",OpenSceneMode.Additive);
            var source = original.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<CastleMapController>(true)).Single();
            var converter = new CastleLegacyVisualAdapter(catalog,
                new CWMetricGrid(catalog.horizontalCellSize,catalog.floorHeight),
                AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Foso.prefab"));
            VerifyLegacy(source,converter,out var legacy);
            var originalLayout = OriginalLayout(source);
            EditorSceneManager.CloseScene(original,true);

            var compact = examples[Examples[0]];
            var compactRoot = Place(compact,"Castillo compacto · matriz JSON",Vector3.zero);
            Plinth(compactRoot.transform,22,22);
            var modularLegacyRoot = Place(legacy,"Legacy · adaptador modular confirmado",new Vector3(32,0,-20));
            Plinth(modularLegacyRoot.transform,42,42,new Vector3(20,0,20));
            Place(originalLayout,"Legacy · cubos confirmados",new Vector3(-56,0,0));
            View(new Vector3(0,1.5f,0),new Vector3(14,18,-23),13.5f);
            SaveMissing("CW_ModularShowcase");
            Capture("02_Castillo_Compacto");

            if (captureDirectory != null && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                View(new Vector3(-51,1.6f,5),new Vector3(12,16,-24),6.4f);
                using var originalImage = new TemporaryTexture(Render(800,900));
                View(new Vector3(52,5,0),new Vector3(22,23,-36),25f);
                using var modularImage = new TemporaryTexture(Render(800,900));
                using var comparison = new TemporaryTexture(new Texture2D(1600,900,TextureFormat.RGB24,false));
                comparison.value.SetPixels(0,0,800,900,originalImage.value.GetPixels());
                comparison.value.SetPixels(800,0,800,900,modularImage.value.GetPixels());
                comparison.value.Apply();
                SaveCapture(comparison.value,"05_Comparacion_Legacy");
            }

            for (int i = 1; i < Examples.Length; i++)
            {
                CreateStage();
                var root = Place(examples[Examples[i]],Examples[i] + " · matriz JSON",Vector3.zero);
                Plinth(root.transform,30,i==1 ? 18 : 26);
                View(new Vector3(0,1.8f,0),new Vector3(15,20,-25),i==1 ? 14f : 16f);
                Capture(i==1 ? "03_Castillo_Rectangular" : "04_Asentamiento_Amurallado");
            }
            EditorSceneManager.OpenScene(Root + "/Scenes/CW_ModularShowcase.unity",OpenSceneMode.Single);
        }

        private static CWPresentation OriginalLayout(CastleMapController source)
        {
            var layout = new CWPresentation();
            var map = source.mapData;
            for (int z = 0; z < map.depth; z++)
            for (int y = 0; y < map.height; y++)
            for (int x = 0; x < map.width; x++)
            {
                var tile = source.palette.GetTileById(map.GetCell(x,y,z));
                if (tile == null || tile.prefab == null || tile.isEmpty) continue;
                layout.pieces.Add(new CWPlacement(tile.tileName,"Legacy",tile.prefab,
                    source.GridToLocalPosition(x,y,z),tile.prefab.transform.localRotation));
            }
            return layout;
        }

        private static void AddStack(CWCatalog catalog,Transform parent,float x,params string[] ids)
        {
            for (int i = 0; i < ids.Length; i++)
                Put(new CWPlacement(catalog.Require(ids[i]),"Stack",new Vector3(x,i*3,0),0),parent);
        }

        private static GameObject Place(CWPresentation data,string name,Vector3 position)
        {
            var root = new GameObject(name);
            root.transform.position = position;
            var layers = new Dictionary<string,Transform>();
            foreach (var piece in data.pieces)
            {
                if (!layers.TryGetValue(piece.layer,out var parent))
                {
                    parent = new GameObject(piece.layer).transform;
                    parent.SetParent(root.transform,false);
                    layers.Add(piece.layer,parent);
                }
                Put(piece,parent);
            }
            return root;
        }

        private static void Put(CWPlacement placement,Transform parent)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(placement.prefab,parent);
            placement.Apply(instance);
        }

        private static void CreateStage()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.64f,.69f,.73f);
            RenderSettings.ambientEquatorColor = new Color(.44f,.46f,.43f);
            RenderSettings.ambientGroundColor = new Color(.34f,.31f,.26f);
            RenderSettings.ambientIntensity = 1f;
            var sun = new GameObject("Warm directional light").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1f,.89f,.74f);
            sun.intensity = 1.25f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = .82f;
            sun.transform.rotation = Quaternion.Euler(49,-34,0);
            RenderSettings.sun = sun;
            camera = new GameObject("Diorama Camera").AddComponent<Camera>();
            camera.gameObject.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.31f,.35f,.32f);
            camera.orthographic = true;
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 180f;
            var floor = Slab("Stage",null,new Vector3(0,-.66f,0),new Vector3(260,.12f,160),
                CreateMaterial("CW_Stage",new Color(.43f,.47f,.41f),0,.12f,Color.black));
            floor.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void Plinth(Transform parent,float width,float depth,Vector3 offset = default)
        {
            Slab("Earth plinth",parent,offset+new Vector3(0,-.412f,0),new Vector3(width,.37f,depth),
                CreateMaterial("CW_DioramaEarth",new Color(.54f,.46f,.34f),0,.1f,Color.black));
            Slab("Grass edging",parent,offset+new Vector3(0,-.218f,0),new Vector3(width-.12f,.035f,depth-.12f),
                MaterialFor("M_Grass_01"));
        }

        private static GameObject Slab(string name,Transform parent,Vector3 position,Vector3 size,Material material)
        {
            var slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            slab.name = name;
            slab.transform.SetParent(parent,false);
            slab.transform.localPosition = position;
            slab.transform.localScale = size;
            slab.GetComponent<MeshRenderer>().sharedMaterial = material;
            Object.DestroyImmediate(slab.GetComponent<BoxCollider>());
            return slab;
        }

        private static void View(Vector3 target,Vector3 offset,float size)
        {
            camera.transform.position = target+offset;
            camera.transform.rotation = Quaternion.LookRotation(-offset,Vector3.up);
            camera.orthographicSize = size;
        }

        private static void SaveMissing(string sceneName)
        {
            string path = Root + "/Scenes/" + sceneName + ".unity";
            if (!File.Exists(path))
                Require(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(),path),"Could not save " + path);
            else Debug.Log("CW kept existing scene: " + path);
        }

        private static void Capture(string name)
        {
            if (captureDirectory == null) return;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Debug.LogWarning("CW capture unavailable without a graphics device: " + name);
                return;
            }
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var texture = new TemporaryTexture(Render(1600,900));
                SaveCapture(texture.value,name);
            }
            finally { ShaderUtil.allowAsyncCompilation = asyncCompilation; }
        }

        private static Texture2D Render(int width,int height)
        {
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width,height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            float aspect = camera.aspect;
            try
            {
                camera.aspect = (float)width/height;
                var request = new RenderPipeline.StandardRequest { destination = target };
                Require(RenderPipeline.SupportsRenderRequest(camera,request),"URP camera render requests unavailable.");
                RenderPipeline.SubmitRenderRequest(camera,request);
                RenderTexture.active = target;
                var result = new Texture2D(width,height,TextureFormat.RGB24,false,false);
                result.ReadPixels(new Rect(0,0,width,height),0,0);
                result.Apply();
                return result;
            }
            finally
            {
                camera.aspect = aspect;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void SaveCapture(Texture2D texture,string name)
        {
            Directory.CreateDirectory(captureDirectory);
            string file = Path.Combine(captureDirectory,name+".png");
            if (File.Exists(file))
            {
                Debug.Log("CW kept existing capture: " + file);
                return;
            }
            File.WriteAllBytes(file,texture.EncodeToPNG());
            Debug.Log("CW CAPTURE " + file);
        }

        private sealed class TemporaryTexture : IDisposable
        {
            public readonly Texture2D value;
            public TemporaryTexture(Texture2D value) { this.value = value; }
            public void Dispose() => Object.DestroyImmediate(value);
        }
    }
}
