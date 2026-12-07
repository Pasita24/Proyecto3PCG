#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using CastlePCG.Runtime;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleRuntimePlayChecks
    {
        private static string Evidence => Environment.GetEnvironmentVariable("CW_RUNTIME_EVIDENCE");

        private static IEnumerator Load()
        {
            var operation = EditorSceneManager.LoadSceneAsyncInPlayMode("Assets/Castleweave/Scenes/CW_Runtime.unity",
                new LoadSceneParameters(LoadSceneMode.Single));
            yield return operation;
            yield return null;
            yield return null;
            Check(Player.Document != null, "Runtime session failed to start.");
        }

        private static CastleRuntimeSession Player => Object.FindAnyObjectByType<CastleRuntimeSession>();

        public static IEnumerator SceneUIAndInput()
        {
            yield return Load();
            var player = Player;
            Check(!player.Started && player.Document.Elements.Count > 0, "Startup menu and example.");
            Check(player.Catalog.modules.All(module => player.Thumbnail(module.id)), "Every catalog module has its thumbnail.");
            yield return Shot("01_Menu");
            var doc = player.GetComponent<UIDocument>().rootVisualElement;
            var begin = doc.Q<Button>("Jugar con el castillo de ejemplo");
            Check(begin != null, "Start button missing.");
            Vector2 ScreenPoint(VisualElement button) => new Vector2(
                button.worldBound.center.x * Screen.width / doc.worldBound.width,
                Screen.height - button.worldBound.center.y * Screen.height / doc.worldBound.height);
            var previousBackground = InputSystem.settings.backgroundBehavior;
            var previousRouting = InputSystem.settings.editorInputBehaviorInPlayMode;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            var mouse = InputSystem.AddDevice<Mouse>();
            try
            {
                Vector2 click = ScreenPoint(begin);
                Check(player.PointerBlocked(click), $"Menu blocks picking at {click}.");
                if (Application.isBatchMode) Submit(begin);
                else
                {
                    yield return InputFrame(mouse, click, 1);
                    yield return InputFrame(mouse, click, 0);
                }
                Check(player.Started, "Input System should activate the UI button.");
                yield return Shot("02_Full_Interface");

                player.NewMap(7, 7, 3, 11);
                var camera = player.OrbitCamera.GetComponent<Camera>();
                var cell = new Vector3Int(3, 0, 3);
                var world = player.transform.TransformPoint(player.Document.Grid.At(cell.x, cell.y, cell.z));
                Vector2 at = camera.WorldToScreenPoint(world);
                Check(player.TryPick(at, out var picked) && picked == cell, $"Projected cell {picked} needs to match {cell}.");
                Check(player.CanStartPointer(at), "Central map position should be outside UI.");
                yield return InputFrame(mouse, at, 0);
                yield return Shot("03_Catalog_And_Ghost");
                var nearby = cell + Vector3Int.right;
                Vector2 next = camera.WorldToScreenPoint(player.Document.Grid.At(nearby.x, 0, nearby.z));
                if (Application.isBatchMode) Paint(player, picked, nearby);
                else
                {
                    yield return InputFrame(mouse, at, 1);
                    yield return InputFrame(mouse, next, 1);
                    yield return InputFrame(mouse, next, 0);
                }
                Check(player.Document.At(cell, CastleLayer.Architecture).Any() &&
                    player.Document.At(nearby, CastleLayer.Architecture).Any(), "Pointer drag placement failed.");
                yield return Shot("04_Walls_From_Pointer");
                player.Undo();
                Check(!player.Document.At(cell, CastleLayer.Architecture).Any() &&
                    !player.Document.At(nearby, CastleLayer.Architecture).Any(), "One undo must remove the drag.");
                player.Redo();
                var edit = doc.Q<Button>("Borrar");
                var ui = ScreenPoint(edit);
                int count = player.Document.Elements.Count;
                Check(player.PointerBlocked(ui), "Toolbar covers the pointer.");
                if (Application.isBatchMode) Submit(edit);
                else
                {
                    yield return InputFrame(mouse, ui, 1);
                    yield return InputFrame(mouse, ui, 0);
                }
                Check(player.Tool == CastleRuntimeTool.Erase && player.Document.Elements.Count == count,
                    "Toolbar activated without building.");

                var before = player.OrbitCamera.transform.position;
                if (Application.isBatchMode) player.OrbitCamera.Orbit(new Vector2(38, -12));
                else
                {
                    yield return InputFrame(mouse, at, 2);
                    yield return InputFrame(mouse, at + new Vector2(38, -12), 2, new Vector2(38, -12));
                    yield return InputFrame(mouse, at, 0);
                }
                for (int i = 0; i < 15; i++) yield return null;
                Check(Vector3.Distance(before, player.OrbitCamera.transform.position) > .005f,
                    "Pointer orbit updates camera.");
                Check(player.Document.Elements.Count == count, "Navigation must not edit.");
                player.TogglePresentation();
                yield return null;
                Check(player.Presenting && !player.CanStartPointer(at) &&
                    doc.resolvedStyle.display == DisplayStyle.None, "Presentation hides UI and painting.");
                yield return Shot("05_Presentation_Camera");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = previousBackground;
                InputSystem.settings.editorInputBehaviorInPlayMode = previousRouting;
            }
        }

        private static void Submit(Button button)
        {
            using var input = NavigationSubmitEvent.GetPooled();
            input.target = button;
            button.SendEvent(input);
        }

        private static IEnumerator InputFrame(Mouse mouse, Vector2 pos, ushort buttons, Vector2 delta = default)
        {
            InputSystem.QueueStateEvent(mouse, new MouseState { position = pos, buttons = buttons, delta = delta });
            yield return null;
            yield return null;
        }

        public static IEnumerator ConstructionAndPersistence()
        {
            yield return Load();
            var player = Player;
            player.NewMap(7, 7, 3, 11);
            var center = new Vector3Int(3, 0, 3);
            Paint(player, center, center + Vector3Int.left);
            Paint(player, center + Vector3Int.right);
            Paint(player, center + new Vector3Int(0, 0, 1));
            Check(player.Document.At(center, CastleLayer.Architecture).Single().assetId == "SM_Wall_TJunction", "T junction.");
            player.SetTool(CastleRuntimeTool.Erase);
            Paint(player, center + Vector3Int.right);
            Check(player.Document.At(center, CastleLayer.Architecture).Single().assetId == "SM_Wall_Corner", "Erase adapts corner.");
            yield return Shot("06_Adaptation_Corner");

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
            Check(player.Document.At(tower + Vector3Int.up, CastleLayer.Upper).Any(), "Compatible upper structure.");
            Paint(player, new Vector3Int(5, 1, 5));
            Check(!player.Document.At(new Vector3Int(5, 1, 5), CastleLayer.Upper).Any(), "Reject unsupported upper.");
            player.SetLevel(2);
            player.Choose("SM_Tower_Square_Battlement");
            Paint(player, tower + Vector3Int.up * 2);
            Check(player.Document.At(tower + Vector3Int.up * 2, CastleLayer.Crown).Any(), "Compatible crown.");
            player.SetHideUpper(true);
            player.SetLevel(0);
            yield return Shot("07_Upper_Hidden");
            player.SetHideUpper(false);
            yield return Shot("08_Tower_And_Crown");

            player.SetTool(CastleRuntimeTool.Select);
            Paint(player, new Vector3Int(0, 0, 1), new Vector3Int(2, 0, 3));
            Check(player.Selection?.Cells().Count() == 9, "Selection rectangle.");
            yield return Shot("09_Selection");
            player.ProtectSelection(true);
            Check(player.Document.ProtectedCells.Count == 9, "Empty and occupied cells protected.");
            yield return Shot("10_Protection");
            player.SetLayer(CastleLayer.Architecture);
            player.SetTool(CastleRuntimeTool.Erase);
            Paint(player, tower);
            Check(player.Document.At(tower, CastleLayer.Architecture).Any(), "Reject editing protected cell.");
            player.ProtectSelection(false);
            Check(player.Document.ProtectedCells.Count == 0, "Explicit unlock.");
            player.Undo();
            Check(player.Document.ProtectedCells.Count == 9, "Undo unlock.");
            player.Redo();
            Check(player.Document.ProtectedCells.Count == 0, "Redo unlock.");
            player.SetLayer(CastleLayer.Architecture);
            player.RotatePlaced(new Vector3Int(4, 0, 2));
            Check(player.Document.At(new Vector3Int(4, 0, 2), CastleLayer.Architecture).Single().rotation != 0, "Rotate placed entrance.");
            player.Undo();
            Check(player.CanRedo, "Redo available after rotating.");
            player.SelectRegion(new CastleRegion(tower, tower));
            player.ProtectSelection(true);
            Check(!player.CanRedo, "New edit invalidates redo.");

            string dir = Path.Combine(Path.GetTempPath(), "Castleweave-4G-" + Guid.NewGuid().ToString("N"));
            var store = new CastleSaveStore(dir);
            try
            {
                var before = CastleDocumentJson.Save(player.Document);
                store.Write("Prueba local", player.Document, false);
                Check(store.Names().Single() == "Prueba local", "List local saves.");
                bool overwriteDenied = false;
                try { store.Write("Prueba local", player.Document, false); }
                catch (IOException) { overwriteDenied = true; }
                Check(overwriteDenied, "Overwrite requires opt-in.");
                store.Write("Prueba local", player.Document, true);
                player.NewMap(3, 3, 1, 12);
                player.Import(CastleDocumentJson.Save(store.Read("Prueba local", player.Catalog)));
                Check(CastleDocumentJson.Save(player.Document) == before, "Local JSON load restores protections and layers.");
                player.Run(() => player.Import("{broken"));
                Check(CastleDocumentJson.Save(player.Document) == before, "Corrupt import preserves current document.");
            }
            finally
            {
                foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
            yield return Shot("11_Manual_Final");
        }

        public static IEnumerator GenerationAndOptimization()
        {
            yield return Load();
            var player = Player;
            player.LoadOptimizationDemo();
            var before = CastleDocumentJson.Save(player.Document);
            var options = new CastleOptimizationOptions { region = player.Selection, layer = CastleLayer.Architecture };
            foreach (var mode in new[] { PCGAlgorithm.WFC, PCGAlgorithm.Markov, PCGAlgorithm.Hybrid })
            {
                options.algorithm = mode;
                player.Generate(options, 0, false);
                yield return UntilDone(player);
                Check(player.HasPreview && CastleDocumentJson.Save(player.Document) == before, $"Preview {mode}: {player.Status}");
                var scope = options.region.Value;
                Check(player.Changed.All(c => scope.Cells().Contains(c)), "Procedural region escapes the authorized scope.");
                Debug.Log($"CW4G {mode} {player.Status}");
                yield return Shot("12_Preview_" + mode);
                player.Reject();
                Check(!player.HasPreview && CastleDocumentJson.Save(player.Document) == before, "Reject restores original.");
            }

            player.Generate(options, 0, false);
            player.Reject();
            yield return null;
            yield return null;
            Check(!player.Busy && !player.HasPreview && before == CastleDocumentJson.Save(player.Document), "Cancel scheduled generation.");
            player.Generate(options, 0, true);
            bool refused = false;
            try { player.Generate(options, 0, false); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "Overlap request should fail.");
            yield return UntilDone(player);
            var search = player.Search;
            Debug.Log($"CW4G ranking {search?.Original.Score:F2} → {search?.Recommended?.Evaluation.Score:F2}, " +
                $"{search?.ElapsedMs:F1} ms, {search?.Attempts.Count} intentos.");
            Check(search?.Ranked.Count >= 2 && search.FoundImprovement, "Heuristic ranking needs real alternatives.");
            Check(CastleDocumentJson.Save(player.Document) == before, "Ranked alternatives preserve confirmed.");
            player.Preview(search.Recommended);
            Check(player.HasPreview, "Preview the best ranked result.");
            yield return Shot("13_Optimized_Preview");
            var pins = player.Document.Elements.Where(e => e.isProtected).ToArray();
            player.Accept();
            Check(pins.SequenceEqual(player.Document.Elements.Where(e => e.isProtected)) &&
                CastleDocumentJson.Save(player.Document) != before, "Accept edits, keep protected pieces.");
            player.Undo();
            Check(before == CastleDocumentJson.Save(player.Document), "Undo ranked acceptance.");
            player.Redo();
            Check(before != CastleDocumentJson.Save(player.Document), "Redo ranked acceptance.");
            options.region = null;
            options.layer = CastleLayer.Detail;
            player.Generate(options, 0, false);
            yield return UntilDone(player);
            Check(!player.HasPreview && player.Status.Contains("Sin solución"), "Unsupported pass diagnoses failure.");
            player.TogglePresentation();
            yield return Shot("14_Final_Three_Quarter");
        }

        public static IEnumerator Procedural4H()
        {
            yield return Load();
            var player = Player;
            var original = Castle4HChecks.Base(Castle4HChecks.Corpus().First(e => e.Id.StartsWith("H03")), true);
            string confirmed = CastleDocumentJson.Save(original);
            player.Import(confirmed);
            var options = new CastleOptimizationOptions
            {
                level = original.Levels - 1, seed = 11, coordinated = true,
                passes = CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail,
                procedural = CastleProceduralSettings.For(CastleStyle.GrandFortress)
            };
            player.Generate(options, 0, false);
            yield return UntilDone(player);
            Check(player.HasPreview && CastleDocumentJson.Save(player.Document) == confirmed, "4H preview and confirmed.");
            Check(player.Active.Elements.Any(e => e.layer == CastleLayer.Upper) &&
                player.Active.Elements.Any(e => e.layer == CastleLayer.Detail && e.derived), "Runtime preview includes Upper and Detail.");
            player.Accept();
            var accepted = CastleDocumentJson.Save(player.Document);
            Check(accepted != confirmed, "4H acceptance.");
            player.Undo();
            Check(CastleDocumentJson.Save(player.Document) == confirmed, "4H undo.");
            player.Redo();
            Check(CastleDocumentJson.Save(player.Document) == accepted, "4H redo.");
            Castle4HChecks.UpperPhysical(player.Document);
            Castle4HChecks.DetailPhysical(player.Document);
        }

        private static void Paint(CastleRuntimeSession player, Vector3Int first, Vector3Int? last = null)
        {
            Check(player.StartPointer(first), "Could not start gesture.");
            if (last.HasValue) player.MovePointer(last.Value);
            player.EndPointer();
        }

        private static IEnumerator UntilDone(CastleRuntimeSession player)
        {
            for (int i = 0; player.Busy && i < 240; i++) yield return null;
            Check(!player.Busy, "Generation did not finish.");
        }

        private static IEnumerator Shot(string name)
        {
            if (string.IsNullOrEmpty(Evidence) || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                yield break;
            yield return null;
            yield return null;
            ScreenCapture.CaptureScreenshot(Path.Combine(Evidence, "Screenshots", name + ".png"));
            yield return null;
        }

        private static void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
        }
    }
}
#endif
