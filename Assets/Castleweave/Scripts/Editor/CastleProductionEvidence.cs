using System;
using System.IO;
using CastlePCG.Documents;
using CastlePCG.Generation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static partial class CastleProductionEvidence
    {
        private static string Root => Environment.GetEnvironmentVariable("CW_PRODUCTION_ROOT") ??
            throw new InvalidOperationException("Set CW_PRODUCTION_ROOT to the production evidence directory.");

        public static void Baseline()
        {
            EditorSceneManager.OpenScene("Assets/Castleweave/Scenes/CW_ConstructionEditor.unity");
            var owner = Object.FindAnyObjectByType<CastleConstructionDocument>();
            var window = EditorWindow.GetWindow<CastleConstructionWindow>();
            window.Close();
            Capture(owner.Read(), "07_ConstructionEditor", "01_Confirmed_Document");
            var corpus = CastleGenerationChecks.Corpus();
            foreach (var mode in new[] { PCGAlgorithm.WFC, PCGAlgorithm.Markov, PCGAlgorithm.Hybrid })
            {
                var source = CastleGenerationChecks.Scenario(false);
                var result = CastleDocumentGenerator.Generate(CastleGenerationChecks.Request(source, mode, 11, false),
                    owner.Catalog, corpus);
                if (!result.Success) throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
                var stage = mode == PCGAlgorithm.WFC ? "04_WFC" : mode == PCGAlgorithm.Markov ? "05_Markov" : "06_Hybrid";
                Capture(result.Candidate, stage, "Seed11_" + mode);
            }
            var regional = CastleGenerationChecks.Scenario(true);
            var proposal = CastleDocumentGenerator.Generate(
                CastleGenerationChecks.Request(regional, PCGAlgorithm.Hybrid, 11, true), owner.Catalog, corpus);
            if (!proposal.Success) throw new InvalidOperationException(string.Join("\n", proposal.Diagnostics));
            Capture(proposal.Candidate, "07_ConstructionEditor", "02_Regional_Hybrid_Preview",
                proposal.ChangedCells, regional.ProtectedCells);
        }

        private static void Capture(CastleDocument doc, string stage, string filename,
            System.Collections.Generic.IEnumerable<Vector3Int> accent = null,
            System.Collections.Generic.IEnumerable<Vector3Int> locked = null, Color? accentColor = null, Color? lockColor = null)
        {
            var folder = Path.Combine(Root, stage, "Screenshots");
            Directory.CreateDirectory(folder);
            var root = new GameObject("Evidence render");
            var target = RenderTexture.GetTemporary(1920, 1080, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var pixels = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            var marker = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var protection = new Material(marker);
            try
            {
                marker.SetColor("_BaseColor", accentColor ?? new Color(.83f, .32f, .95f));
                protection.SetColor("_BaseColor", lockColor ?? new Color(.22f, .68f, 1f));
                CastleDocumentPresentation.Build(doc, CastleGenerationChecks.Catalog).Instantiate(root.transform, "Document");
                var camera = new GameObject("Evidence camera").AddComponent<Camera>();
                camera.transform.SetParent(root.transform);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.25f, .30f, .31f);
                camera.orthographic = true;
                camera.aspect = 16f / 9;
                camera.orthographicSize = Mathf.Max(doc.Width, doc.Depth) * doc.Grid.horizontal * .65f;
                var at = doc.Origin + new Vector3(doc.Width * doc.Grid.horizontal / 2, 1, doc.Depth * doc.Grid.horizontal / 2);
                var offset = new Vector3(15, 23, -27);
                camera.transform.SetPositionAndRotation(at + offset, Quaternion.LookRotation(-offset));
                void Mark(System.Collections.Generic.IEnumerable<Vector3Int> cells, Material material)
                {
                    if (cells == null) return;
                    foreach (var cell in cells)
                    {
                        var center = doc.Origin + doc.Grid.At(cell.x, cell.y, cell.z) + Vector3.up * .13f;
                        float half = doc.Grid.horizontal * .48f;
                        foreach (var side in new[] { Vector3.right, Vector3.forward, Vector3.left, Vector3.back })
                        {
                            var edge = GameObject.CreatePrimitive(PrimitiveType.Cube);
                            edge.transform.SetParent(root.transform);
                            edge.transform.position = center + side * half;
                            edge.transform.localScale = side.x == 0 ? new Vector3(2 * half, .05f, .11f) :
                                new Vector3(.11f, .05f, 2 * half);
                            edge.GetComponent<Renderer>().sharedMaterial = material;
                        }
                    }
                }
                Mark(accent, marker);
                Mark(locked, protection);
                var request = new RenderPipeline.StandardRequest { destination = target };
                if (!RenderPipeline.SupportsRenderRequest(camera, request)) throw new InvalidOperationException("URP capture unavailable.");
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
                pixels.Apply();
                File.WriteAllBytes(Path.Combine(folder, filename + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(marker);
                Object.DestroyImmediate(protection);
            }
        }
    }
}
