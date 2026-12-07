using System;
using System.Collections;
using System.IO;
using CastlePCG.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    [InitializeOnLoad]
    public static class CastleArtDirectionEvidence
    {
        private const string Flag = "Castleweave.ArtDirection.Evidence";
        static CastleArtDirectionEvidence() => EditorApplication.update += Observe;

        public static void Live()
        {
            EditorSceneManager.OpenScene("Assets/Castleweave/Scenes/CW_Runtime.unity");
            var viewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
            var view = EditorWindow.GetWindow(viewType);
            view.maximized = true;
            view.Focus();
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var assembly = typeof(EditorWindow).Assembly;
                var sizes = assembly.GetType("UnityEditor.GameViewSizes", true);
                var groupType = assembly.GetType("UnityEditor.GameViewSizeGroupType", true);
                var instance = sizes.BaseType.GetProperty("instance").GetValue(null);
                var group = sizes.GetMethod("GetGroup", all).Invoke(instance, new[] { Enum.Parse(groupType, "Standalone") });
                var labels = (string[])group.GetType().GetMethod("GetDisplayTexts", all).Invoke(group, null);
                int full = Array.FindIndex(labels, label => label.Contains("1920x1080") || label.Contains("1920 x 1080"));
                if (full >= 0) viewType.GetProperty("selectedSizeIndex", all)?.SetValue(view, full);
            }
            catch (Exception error) { Debug.Log("CW5A Game View current resolution: " + error.Message); }
            SessionState.SetBool(Flag, true);
            EditorApplication.isPlaying = true;
        }

        private static void Observe()
        {
            if (!EditorApplication.isPlaying || !SessionState.GetBool(Flag, false)) return;
            var player = Object.FindAnyObjectByType<CastleRuntimeSession>();
            if (!player || player.Document == null) return;
            SessionState.SetBool(Flag, false);
            player.StartCoroutine(Capture(player));
        }

        private static IEnumerator Capture(CastleRuntimeSession player)
        {
            var directory = Environment.GetEnvironmentVariable("CW5A_MAPS");
            player.Import(File.ReadAllText(Path.Combine(directory, "Vertical.castle.json")));
            var root = player.GetComponent<UIDocument>().rootVisualElement;
            var side = root.Q<ScrollView>("Procedural");
            if (side != null) side.style.display = DisplayStyle.None;
            yield return new WaitForSecondsRealtime(2f);
            yield return Shot("16_Runtime_With_Interface");
            player.TogglePresentation();
            yield return Shot("17_Runtime_Presentation");
            player.OrbitCamera.Orbit(new Vector2(65,-30));
            player.OrbitCamera.Zoom(1);
            yield return Shot("18_Runtime_Orbit");
            player.TogglePresentation();
            yield return Shot("16_Runtime_With_Interface");
            Debug.Log("CW5A runtime evidence captured for " + player.Document.Elements.Count + " document elements.");
            EditorApplication.Exit(0);
        }

        private static IEnumerator Shot(string name)
        {
            yield return new WaitForSecondsRealtime(.85f);
            yield return new WaitForEndOfFrame();
            var image = ScreenCapture.CaptureScreenshotAsTexture();
            string output = Environment.GetEnvironmentVariable("CW5A_MEDIA");
            try
            {
                var next = image.GetPixel(image.width / 8, image.height / 2);
                if (next.r < .03f && next.g > .95f && next.b > .95f)
                {
                    Debug.LogWarning("CW5A skipped a cyan Game View frame for " + name);
                    yield break;
                }
                File.WriteAllBytes(Path.Combine(output, "Screenshots", name+".png"), image.EncodeToPNG());
                Debug.Log($"CW5A {name} {image.width}x{image.height}");
            }
            finally { Object.Destroy(image); }
        }
    }
}