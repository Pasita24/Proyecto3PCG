using System;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Runtime;
using Castleweave;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleRuntimeSceneBuilder
    {
        public const string ScenePath = "Assets/Castleweave/Scenes/CW_Runtime.unity";
        private const string Ui = "Assets/Castleweave/Data/Runtime";
        private const string Icons = Ui + "/Thumbnails";

        public static void Create()
        {
            var catalog = CastleGenerationChecks.Catalog;
            RenderIcons(catalog);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            catalog = CastleGenerationChecks.Catalog;
            var icons = catalog.modules.Select(m => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Icons}/{m.id}.png")).ToArray();
            var theme = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(Ui + "/CastleRuntimeTheme.tss");
            if (!theme) throw new InvalidOperationException("Runtime theme missing.");
            string panelPath = Ui + "/CastleRuntimePanel.asset";
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);
            if (!panel)
            {
                panel = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panel, panelPath);
            }
            panel.themeStyleSheet = theme;
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(1600, 900);
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = .5f;
            EditorUtility.SetDirty(panel);

            var camera = new GameObject("Diorama camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.37f, .47f, .43f);
            camera.fieldOfView = 37;
            camera.nearClipPlane = .15f;
            camera.farClipPlane = 900;
            camera.gameObject.AddComponent<AudioListener>();
            var orbit = camera.gameObject.AddComponent<CastleOrbit>();
            Light sun = MakeLight();
            sun.shadows = LightShadows.Soft;
            RenderSettings.sun = sun;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.64f, .72f, .68f);
            RenderSettings.ambientEquatorColor = new Color(.45f, .50f, .43f);
            RenderSettings.ambientGroundColor = new Color(.30f, .30f, .24f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = camera.backgroundColor;
            RenderSettings.fogStartDistance = 80;
            RenderSettings.fogEndDistance = 185;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Diorama background";
            ground.transform.position = new Vector3(12, -.26f, 12);
            ground.transform.localScale = new Vector3(36, 1, 36);
            ground.GetComponent<Renderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/Castleweave/Art/Materials/CW_Stage.mat");
            Object.DestroyImmediate(ground.GetComponent<Collider>());

            var input = new GameObject("Input System", typeof(EventSystem));
            input.AddComponent<InputSystemUIInputModule>();
            var host = new GameObject("Castleweave runtime");
            var source = host.AddComponent<CastleConstructionDocument>();
            string dir = CastleGenerationChecks.Root + "/Examples/Documents/";
            source.Configure(catalog, new[] { "Castillo_Compacto", "Castillo_Rectangular", "Asentamiento_Amurallado" }
                .Select(name => AssetDatabase.LoadAssetAtPath<TextAsset>(dir + name + ".castle.json")).ToArray());
            host.AddComponent<UIDocument>().panelSettings = panel;
            host.AddComponent<CastleRuntimeSession>().Configure(source, orbit,
                AssetDatabase.LoadAssetAtPath<TextAsset>(Ui + "/OptimizationDemo.castle.json"), icons);
            orbit.Frame(source.Read(), host.transform, true);
            if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new IOException("Failed to save CW_Runtime.");
            AssetDatabase.SaveAssets();
        }

        private static Light MakeLight()
        {
            var sun = new GameObject("Warm sunlight").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.35f;
            sun.color = new Color(1f, .89f, .72f);
            sun.transform.rotation = Quaternion.Euler(46, -35, 0);
            return sun;
        }

        internal static Texture2D[] RenderIcons(CWCatalog catalog, bool force = false)
        {
            Directory.CreateDirectory(Icons);
            if (!force && catalog.modules.All(m => File.Exists($"{Icons}/{m.id}.png")))
            {
                AssetDatabase.Refresh();
                return catalog.modules.Select(m => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Icons}/{m.id}.png")).ToArray();
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            MakeLight();
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.66f, .67f, .61f);
            var camera = new GameObject("Catalog camera").AddComponent<Camera>();
            camera.orthographic = true;
            camera.aspect = 4f / 3;
            camera.backgroundColor = new Color(.84f, .86f, .75f);
            camera.clearFlags = CameraClearFlags.SolidColor;
            var target = RenderTexture.GetTemporary(160, 120, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var image = new Texture2D(160, 120, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                foreach (var module in catalog.modules)
                {
                    var instance = Object.Instantiate(module.prefab);
                    try
                    {
                        var offset = new Vector3(1.1f, .82f, -1.55f);
                        var at = (module.boundsMin + module.boundsMax) * .5f;
                        camera.transform.SetPositionAndRotation(at + offset.normalized * 18, Quaternion.LookRotation(-offset));
                        camera.orthographicSize = Mathf.Max(.4f, module.dimensions.magnitude * .46f);
                        var request = new RenderPipeline.StandardRequest { destination = target };
                        if (!RenderPipeline.SupportsRenderRequest(camera, request)) throw new InvalidOperationException("URP thumbnails unsupported.");
                        RenderPipeline.SubmitRenderRequest(camera, request);
                        RenderPipeline.SubmitRenderRequest(camera, request);
                        RenderTexture.active = target;
                        image.ReadPixels(new Rect(0, 0, 160, 120), 0, 0);
                        image.Apply();
                        File.WriteAllBytes($"{Icons}/{module.id}.png", image.EncodeToPNG());
                    }
                    finally { Object.DestroyImmediate(instance); }
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(image);
            }
            AssetDatabase.Refresh();
            return catalog.modules.Select(m => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Icons}/{m.id}.png")).ToArray();
        }
    }
}
