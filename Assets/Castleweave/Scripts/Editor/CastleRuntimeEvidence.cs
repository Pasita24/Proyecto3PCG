using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using CastlePCG.Documents;
using CastlePCG.Generation;
using CastlePCG.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    [InitializeOnLoad]
    public static class CastleRuntimeEvidence
    {
        private const string Flag = "Castleweave.RuntimeEvidence";
        private static string Folder => Path.Combine(Environment.GetEnvironmentVariable("CW_RUNTIME_EVIDENCE") ??
            throw new InvalidOperationException("Set CW_RUNTIME_EVIDENCE."), "Screenshots");

        static CastleRuntimeEvidence() => EditorApplication.update += StartCapture;

        private static void StartCapture()
        {
            if (!EditorApplication.isPlaying || !SessionState.GetBool(Flag, false)) return;
            var player = Object.FindAnyObjectByType<CastleRuntimeSession>();
            if (!player || player.Document == null) return;
            SessionState.SetBool(Flag, false);
            Debug.Log("CW4G EVIDENCE started.");
            player.StartCoroutine(Guard(Capture(player)));
        }

        public static void Run()
        {
            Directory.CreateDirectory(Folder);
            EditorSceneManager.OpenScene(CastleRuntimeSceneBuilder.ScenePath);
            var gameType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
            var view = EditorWindow.GetWindow(gameType);
            view.maximized = true;
            view.Focus();
            TryFullHd(view, gameType);
            SessionState.SetBool(Flag, true);
            EditorApplication.isPlaying = true;
        }

        private static void TryFullHd(EditorWindow view, Type gameType)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                var sizesType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameViewSizes", true);
                var sizeGroupType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameViewSizeGroupType", true);
                var singleton = sizesType.BaseType.GetProperty("instance", BindingFlags.Public | BindingFlags.Static).GetValue(null);
                var group = sizesType.GetMethod("GetGroup", flags).Invoke(singleton, new[] { Enum.Parse(sizeGroupType, "Standalone") });
                var options = (string[])group.GetType().GetMethod("GetDisplayTexts", flags).Invoke(group, null);
                int index = Array.FindIndex(options, x => x.Contains("1920x1080") || x.Contains("1920 x 1080"));
                if (index >= 0) gameType.GetProperty("selectedSizeIndex", flags)?.SetValue(view, index);
            }
            catch (Exception ex) { Debug.Log("CW4G EVIDENCE Game View uses its current size: " + ex.Message); }
        }

        private static IEnumerator Guard(IEnumerator routine)
        {
            while (true)
            {
                object item;
                try
                {
                    if (!routine.MoveNext()) break;
                    item = routine.Current;
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    EditorApplication.Exit(1);
                    yield break;
                }
                yield return item;
            }
            Debug.Log("CW4G EVIDENCE completed.");
            EditorApplication.Exit(0);
        }

        private static IEnumerator Capture(CastleRuntimeSession player)
        {
            yield return new WaitForSecondsRealtime(.8f);
            yield return Shot("01_Menu");
            player.Begin();
            yield return Shot("02_Full_Interface");
            player.NewMap(7, 7, 3, 11);
            var root = player.GetComponent<UIDocument>().rootVisualElement;
            var camera = player.OrbitCamera.GetComponent<Camera>();
            var cell = new Vector3Int(3, 0, 3);
            var pointer = camera.WorldToScreenPoint(player.Document.Grid.At(cell.x, 0, cell.z));
            var device = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Mouse>();
            UnityEngine.InputSystem.InputSystem.QueueStateEvent(device,
                new UnityEngine.InputSystem.LowLevel.MouseState { position = pointer });
            yield return Shot("03_Catalog_And_Ghost");
            Paint(player, cell - Vector3Int.right * 2, cell + Vector3Int.right * 2);
            Paint(player, cell, cell + new Vector3Int(0, 0, 2));
            yield return Shot("04_Walls_And_Junction");
            player.SetTool(CastleRuntimeTool.Erase);
            Paint(player, cell + Vector3Int.right);
            yield return Shot("05_Adaptation_After_Erase");

            var tower = new Vector3Int(1, 0, 2);
            player.Choose("SM_Tower_Square_Base");
            Paint(player, tower);
            player.Choose("SM_Wall_Arch");
            Paint(player, new Vector3Int(4, 0, 2));
            player.Choose("SM_Building_Base");
            Paint(player, new Vector3Int(5, 0, 2));
            player.SetLevel(1);
            player.Choose("SM_Tower_Square_Middle");
            Paint(player, tower + Vector3Int.up);
            player.Choose("SM_Roof_Gable");
            Paint(player, new Vector3Int(5, 1, 2));
            player.SetLevel(2);
            player.Choose("SM_Tower_Square_Battlement");
            Paint(player, tower + Vector3Int.up * 2);
            yield return Shot("06_Vertical_Construction");
            player.SetLevel(0);
            player.SetTool(CastleRuntimeTool.Select);
            Paint(player, new Vector3Int(0, 0, 1), new Vector3Int(2, 0, 3));
            yield return Shot("07_Region");
            player.ProtectSelection(true);
            yield return Shot("08_Protected_Region");
            var store = new CastleSaveStore(Path.Combine(Path.GetTempPath(), "CastleweaveRuntimeEvidence-" + Guid.NewGuid().ToString("N")));
            store.Write("Torre de prueba", player.Document, false);
            player.NewMap(3, 3, 1, 11);
            player.Import(CastleDocumentJson.Save(store.Read("Torre de prueba", player.Catalog)));
            player.Say("Mapa de construcción recuperado del guardado local.");
            yield return Shot("09_Save_And_Load_Result");
            foreach (var file in Directory.GetFiles(store.DirectoryPath)) File.Delete(file);
            Directory.Delete(store.DirectoryPath);

            player.LoadOptimizationDemo();
            var side = root.Q<ScrollView>("Procedural");
            side.style.display = DisplayStyle.Flex;
            var options = new CastleOptimizationOptions { region = player.Selection, layer = CastleLayer.Architecture };
            foreach (var mode in new[] { PCGAlgorithm.WFC, PCGAlgorithm.Markov, PCGAlgorithm.Hybrid })
            {
                options.algorithm = mode;
                root.Query<EnumField>().ToList().First(f => f.label == "Algoritmo").SetValueWithoutNotify(mode);
                player.Generate(options, 0, false);
                while (player.Busy) yield return null;
                if (!player.HasPreview) throw new InvalidOperationException(player.Status);
                yield return Shot("10_Proposal_" + mode);
                player.Reject();
            }

            player.Generate(options, 0, true);
            while (player.Busy) yield return null;
            if (player.Search?.Recommended == null) throw new InvalidOperationException("No ranked recommendation.");
            var chosen = player.Search.Recommended;
            Debug.Log($"CW4G EVIDENCE {player.Evaluation.Score:F2} → {chosen.Evaluation.Score:F2}, seed {chosen.Seed}, " +
                $"{player.Search.ElapsedMs:F1} ms across {player.Search.Attempts.Count} attempts.");
            player.Preview(chosen);
            yield return null;
            var recommendation = side.Query<Button>().ToList().FirstOrDefault(b => b.text.Contains("Recomendada"));
            if (recommendation != null) side.ScrollTo(recommendation);
            yield return Shot("11_Optimized_Comparison");
            player.Accept();
            player.Undo();
            player.Redo();
            yield return Shot("12_Accepted");
            player.TogglePresentation();
            yield return Shot("13_Presentation");
            player.OrbitCamera.Orbit(new Vector2(100, -35));
            player.OrbitCamera.Zoom(2);
            player.OrbitCamera.Pan(new Vector2(45, -16));
            yield return Shot("14_Camera_Orbit_Zoom");

            player.OrbitCamera.enabled = false;
            var doc = player.Document;
            var center = doc.Origin + new Vector3(doc.Grid.horizontal * doc.Width * .5f, 1.4f,
                doc.Grid.horizontal * doc.Depth * .5f);
            Pose(camera, center, new Vector3(0, 51, -.04f));
            yield return Shot("15_Top");
            Pose(camera, center, new Vector3(0, 9, -35));
            yield return Shot("16_Front");
            foreach (var sample in new[]
            {
                (CastleState.Wall, "17_Wall_Close", new Vector3(5, 3, -8)),
                (CastleState.Tower, "18_Tower_Close", new Vector3(6, 5, -9)),
                (CastleState.Roof, "19_Roof_Close", new Vector3(7, 6, -9)),
                (CastleState.Nature, "20_Vegetation_Close", new Vector3(4, 4, -6))
            })
            {
                var item = doc.Elements.First(e => e.state == sample.Item1);
                Pose(camera, doc.Position(item) + Vector3.up * 1.6f, sample.Item3);
                yield return Shot(sample.Item2);
            }
            Pose(camera, center, new Vector3(19, 22, -29));
            yield return Shot("21_Final_Diorama");
            UnityEngine.InputSystem.InputSystem.RemoveDevice(device);
        }

        private static void Pose(Camera camera, Vector3 target, Vector3 offset) =>
            camera.transform.SetPositionAndRotation(target + offset, Quaternion.LookRotation(-offset, Vector3.up));

        private static void Paint(CastleRuntimeSession player, Vector3Int first, Vector3Int? last = null)
        {
            player.StartPointer(first);
            if (last.HasValue) player.MovePointer(last);
            player.EndPointer();
        }

        private static IEnumerator Shot(string name)
        {
            yield return new WaitForSecondsRealtime(.55f);
            yield return new WaitForEndOfFrame();
            var shot = ScreenCapture.CaptureScreenshotAsTexture();
            try { File.WriteAllBytes(Path.Combine(Folder, name + ".png"), shot.EncodeToPNG()); }
            finally { Object.Destroy(shot); }
        }
    }
}