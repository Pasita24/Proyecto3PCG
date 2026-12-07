using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using CastlePCG.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    [InitializeOnLoad]
    public static class Castle4HEvidence
    {
        private const string LiveFlag = "Castleweave.4H.Live";
        private static string Output => Environment.GetEnvironmentVariable("CW4H_MEDIA") ??
            throw new InvalidOperationException("Set CW4H_MEDIA before recording evidence.");
        private static string N(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
        private static string D(string name) => Path.Combine(Output, "Documents", name);

        static Castle4HEvidence() => EditorApplication.update += StartLive;

        public static void Live()
        {
            EditorSceneManager.OpenScene("Assets/Castleweave/Scenes/CW_Runtime.unity");
            var type = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
            var view = EditorWindow.GetWindow(type);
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
                int full = Array.FindIndex(labels, item => item.Contains("1920x1080") || item.Contains("1920 x 1080"));
                if (full >= 0) type.GetProperty("selectedSizeIndex", all)?.SetValue(view, full);
            }
            catch (Exception ex) { Debug.Log("CW4H Game View uses its current resolution: " + ex.Message); }
            SessionState.SetBool(LiveFlag, true);
            EditorApplication.isPlaying = true;
        }

        private static void StartLive()
        {
            if (!EditorApplication.isPlaying || !SessionState.GetBool(LiveFlag, false)) return;
            var player = Object.FindAnyObjectByType<CastleRuntimeSession>();
            if (!player || player.Document == null) return;
            SessionState.SetBool(LiveFlag, false);
            player.StartCoroutine(LiveSteps(player));
        }

        private static IEnumerator LiveSteps(CastleRuntimeSession player)
        {
            var doc = Castle4HChecks.Base(Castle4HChecks.Corpus().First(e => e.Id.StartsWith("H03")), true);
            player.Import(CastleDocumentJson.Save(doc));
            var root = player.GetComponent<UIDocument>().rootVisualElement;
            var side = root.Q<ScrollView>("Procedural");
            side.style.display = DisplayStyle.Flex;
            player.SetLevel(doc.Levels - 1);
            side.Query<EnumField>().ToList().First(f => f.label == "Estilo procedural").value = CastleStyle.CourtyardCastle;
            side.Query<IntegerField>().ToList().First(f => f.label == "Semilla").value = 11;
            side.Query<Slider>().ToList().First(f => f.label == "Intensidad Hybrid").value = .65f;
            var controls = side.Query<Toggle>().ToList();
            controls.First(t => t.label == "Pasadas coordinadas").value = true;
            controls.First(t => t.label == "Ground").value = false;
            controls.First(t => t.label == "Architecture").value = false;
            yield return ScreenShot("23_GameView_Preflight");
            Submit(side.Q<Button>("Proponer mapa"));
            while (player.Busy) yield return null;
            if (!player.HasPreview)
            {
                Debug.LogError("CW4H GAME VIEW " + player.Status);
                EditorApplication.Exit(1);
                yield break;
            }
            yield return ScreenShot("24_GameView_Preview");
            Submit(side.Q<Button>("Aceptar"));
            Submit(root.Q<Button>("Deshacer"));
            Submit(root.Q<Button>("Rehacer"));
            Debug.Log($"CW4H GAME VIEW Upper {Castle4HChecks.Upper(player.Document)}, " +
                $"Detail {player.Document.Elements.Count(e => e.layer == CastleLayer.Detail)}.");
            player.SetLevel(0);
            var editTimer = Stopwatch.StartNew();
            var accepted = player.Document;
            player.StartPointer(Vector3Int.zero);
            player.EndPointer();
            editTimer.Stop();
            if (!ReferenceEquals(player.Document, accepted)) player.Undo();
            player.TogglePresentation();
            using (var batches = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Batches Count"))
            using (var calls = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Draw Calls Count"))
            {
                var frames = new List<float>();
                for (var i = 0; i < 50; i++)
                {
                    yield return null;
                    if (i >= 10) frames.Add(Time.unscaledDeltaTime * 1000);
                }
                frames.Sort();
                File.WriteAllLines(D("GameViewPerf.txt"), new[]
                {
                    $"Map {player.Document.Width}×{player.Document.Depth}, {player.Document.Elements.Count} elements in Game View.",
                    $"Pointer command and presentation {N(editTimer.Elapsed.TotalMilliseconds)} ms.",
                    $"40-frame median {N(frames[frames.Count / 2])} ms, max {N(frames.Max())} ms.",
                    $"Batches last frame: {(batches.Valid ? batches.LastValue.ToString() : "unavailable")}.",
                    $"Draw calls last frame: {(calls.Valid ? calls.LastValue.ToString() : "unavailable")}."
                });
            }
            yield return ScreenShot("25_GameView_Presentation");
            if (File.Exists(D("Scale24.castle.json")))
            {
                player.Import(File.ReadAllText(D("Scale24.castle.json")));
                yield return ScreenShot("26_GameView_Large");
                player.OrbitCamera.Orbit(new Vector2(92, -30));
                player.OrbitCamera.Zoom(2);
                yield return ScreenShot("27_GameView_Large_Orbit");
            }
            EditorApplication.Exit(0);
        }

        private static void Submit(Button target)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = target;
            target.SendEvent(submit);
        }

        private static IEnumerator ScreenShot(string name)
        {
            yield return new WaitForSecondsRealtime(.6f);
            yield return new WaitForEndOfFrame();
            var image = ScreenCapture.CaptureScreenshotAsTexture();
            try { File.WriteAllBytes(Path.Combine(Output, "Screenshots", name + ".png"), image.EncodeToPNG()); }
            finally { Object.Destroy(image); }
        }

        public static void Run()
        {
            Directory.CreateDirectory(Path.Combine(Output, "Documents"));
            Directory.CreateDirectory(Path.Combine(Output, "Screenshots"));
            var corpus = Castle4HChecks.Corpus();
            var catalog = Castle4HChecks.Catalog;
            var historical = corpus.Take(3).ToArray();
            var settings = CastleProceduralSettings.For(CastleStyle.GrandFortress);
            var cache = new CastleGenerationCache();
            cache.Prepare(catalog, corpus);
            var heuristic = new CastleHeuristicSettings { verticalVariety = true, detailVariety = true };
            var comparisonSource = Castle4HChecks.Base(corpus.First(d => d.Id.StartsWith("H03")), true);
            var rows = new List<string>
            {
                "scenario,mode,seed,intensity,width,depth,levels,success,ms,contradictions,backtracks,fallbacks," +
                "walls,towers,buildings,upper,crown,detail,heightVariants,geometryWarnings,score,heapDelta,visualMs,stageMs"
            };
            var training = new List<string> { "sample,layer,rotatedSlices,observations,empty,states,observedStates,pairs,ms" };
            foreach (var (name, examples, enhanced) in new[] { ("historical", historical, false), ("expanded", corpus, true) })
            foreach (var layer in new[] { CastleLayer.Ground, CastleLayer.Architecture, CastleLayer.Upper })
            {
                var timer = Stopwatch.StartNew();
                var domain = CastleGenerationDomain.Train(catalog, examples, layer, enhanced && layer == CastleLayer.Upper);
                var learning = domain.Learning;
                int transitions = 0;
                for (int i = 0; i < 4; i++)
                for (int a = 0; a < learning.TileCount; a++)
                for (int b = 0; b < learning.TileCount; b++)
                    if (learning.Counts[i,a,b] > 0) transitions++;
                training.Add($"{name},{layer},{learning.ExamplesUsed},{learning.TotalSamples},{learning.Frequencies[0]}," +
                    $"{learning.TileCount},{learning.Frequencies.Count(x => x > 0)},{transitions},{N(timer.Elapsed.TotalMilliseconds)}");
            }
            File.WriteAllLines(D("Training.csv"), training);

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            catalog = Castle4HChecks.Catalog;
            SetupLighting();
            var sources = new Dictionary<string, CastleDocument>();
            var winnerModes = new Dictionary<PCGAlgorithm, CastleDocument>();
            var scores = new List<string>();
            foreach (var seed in new[] { 11, 29, 47, 83, 137 })
            foreach (var combination in new[] { (PCGAlgorithm.WFC, 0f), (PCGAlgorithm.Markov, 0f),
                (PCGAlgorithm.Hybrid, 0f), (PCGAlgorithm.Hybrid, .5f), (PCGAlgorithm.Hybrid, 1f) })
            {
                var (mode, blend) = combination;
                foreach (bool coordinated in new[] { false, true })
                {
                    var request = Castle4HChecks.Request(comparisonSource, mode, CastleLayer.Architecture, 0, seed, blend,
                        settings: settings);
                    request.DomainCache = cache;
                    long memory = GC.GetTotalMemory(false);
                    var proposal = coordinated ? CastleLayerCoordinator.Generate(request, catalog, corpus, CastlePasses.All,
                        comparisonSource.Levels - 1) : CastleDocumentGenerator.Generate(request, catalog, corpus);
                    Record(rows, scores, coordinated ? "All" : "Architecture", comparisonSource, proposal, blend, memory,
                        -1, heuristic, corpus);
                    if (coordinated && proposal.Success && (mode != PCGAlgorithm.Hybrid || blend == .5f) &&
                        !winnerModes.ContainsKey(mode)) winnerModes.Add(mode, proposal.Candidate);
                }
            }

            Capture(comparisonSource, "01_Upper_Before");
            var vertical = Perform("Vertical", comparisonSource, 11, settings,
                CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail, .65f, cache, rows, scores, heuristic, corpus);
            if (vertical != null)
            {
                Capture(vertical, "02_Upper_After");
                Capture(vertical, "03_Crown_And_Varying_Towers", targetState: CastleState.Tower);
                Capture(vertical, "04_Building_And_Facades", targetState: CastleState.Building);
                Capture(vertical, "05_Detail_Garden", targetState: CastleState.Nature);
                Capture(vertical, "06_Upper_Top", top: true);
                sources["Vertical"] = vertical;
            }
            foreach (var pair in winnerModes)
                Capture(pair.Value, "07_Comparison_" + pair.Key);

            var demos = new[]
            {
                ("Compact", corpus[0], CastleStyle.CompactCastle, 29),
                ("Fortress", corpus.First(e => e.Id.StartsWith("H02")), CastleStyle.GrandFortress, 47),
                ("Courtyard", corpus.First(e => e.Id.StartsWith("H03")), CastleStyle.CourtyardCastle, 11),
                ("Settlement", corpus.First(e => e.Id.StartsWith("H04")), CastleStyle.MedievalSettlement, 83),
                ("Garden", corpus.First(e => e.Id.StartsWith("H06")), CastleStyle.CourtyardCastle, 137)
            };
            foreach (var (label, donor, profile, seed) in demos)
            {
                var basis = FlatBasis(donor, donor.Width, donor.Depth, donor.Levels);
                var result = Perform(label, basis, seed, CastleProceduralSettings.For(profile), CastlePasses.All,
                    .65f, cache, rows, scores, heuristic, corpus);
                if (result == null)
                    result = Perform(label + "_VerticalOnly", basis, seed, CastleProceduralSettings.For(profile),
                        CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail, .65f, cache, rows, scores, heuristic, corpus);
                if (result != null)
                {
                    Capture(result, "08_Profile_" + label);
                    sources[label] = result;
                }
            }

            foreach (int size in new[] { 5, 10, 16, 24 })
            {
                var donor = size >= 10 ? corpus.First(d => d.Id.StartsWith("H03")) : corpus[0];
                var basis = FlatBasis(donor, size, size, size > 10 ? 6 : 4);
                var result = Perform("Scale" + size, basis, 11, settings, CastlePasses.All, .65f,
                    cache, rows, scores, heuristic, corpus, measureView: true);
                if (result == null)
                    result = Perform("Scale" + size + "_VerticalOnly", basis, 11, settings,
                        CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail, .65f,
                        cache, rows, scores, heuristic, corpus, measureView: true);
                if (result != null)
                {
                    Capture(result, "09_Scale_" + size);
                    sources["Scale" + size] = result;
                }
            }

            var region = new CastleRegion(new Vector3Int(1, 0, 1),
                new Vector3Int(comparisonSource.Width / 2, 0, comparisonSource.Depth - 2));
            var pin = comparisonSource.Elements.First(e => e.state == CastleState.Tower).cell + Vector3Int.up;
            comparisonSource.Protect(new CastleRegion(pin, pin), true);
            var partial = Perform("Partial", comparisonSource, 29, settings,
                CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail, .65f, cache, rows, scores, heuristic, corpus, region);
            if (partial != null)
            {
                Capture(partial, "10_Regional_Upper_Crown_Detail", region: region);
                sources["Partial"] = partial;
            }
            if (vertical != null)
            {
                Capture(vertical, "20_Final_No_Interface");
                Capture(vertical, "21_Close_Wall", targetState: CastleState.Wall);
                Capture(vertical, "22_Close_Roof", targetState: CastleState.Roof);
            }
            foreach (var pair in sources)
                File.WriteAllText(D(pair.Key + ".castle.json"), CastleDocumentJson.Save(pair.Value));
            File.WriteAllLines(D("Benchmark.csv"), rows);
            File.WriteAllLines(D("Diagnostics.txt"), scores);
            Debug.Log("CW4H EVIDENCE rows " + (rows.Count - 1));
        }

        private static CastleDocument FlatBasis(CastleDocument donor, int width, int depth, int levels)
        {
            var doc = new CastleDocument("benchmark-" + donor.Id + "-" + width, width, depth, levels, donor.Grid);
            var catalog = Castle4HChecks.Catalog;
            var grass = catalog.Require("SM_Terrain_Grass");
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
                doc.Add(new CastleElement { instanceId = $"ground-{x}-{z}", cell = new Vector3Int(x, 0, z),
                    layer = CastleLayer.Ground, state = CastleState.Grass, family = grass.family, assetId = grass.id }, catalog);
            foreach (var source in donor.Elements.Where(e => e.layer == CastleLayer.Architecture))
            {
                var item = source;
                item.cell += new Vector3Int((width - donor.Width) / 2, 0, (depth - donor.Depth) / 2);
                if (!doc.Contains(item.cell)) continue;
                item.isProtected = item.state is CastleState.Tower or CastleState.Building or CastleState.Gate;
                doc.Add(item, catalog);
            }
            return doc;
        }

        private static CastleDocument Perform(string label, CastleDocument source, int seed, CastleProceduralSettings settings,
            CastlePasses passes, float intensity, CastleGenerationCache cache, List<string> rows, List<string> diagnostics,
            CastleHeuristicSettings heuristic, CastleDocument[] corpus, CastleRegion? region = null, bool measureView = false)
        {
            var catalog = Castle4HChecks.Catalog;
            var request = Castle4HChecks.Request(source, PCGAlgorithm.Hybrid, CastleLayer.Architecture, 0, seed, intensity, region, settings);
            request.DomainCache = cache;
            long memory = GC.GetTotalMemory(false);
            var proposal = CastleLayerCoordinator.Generate(request, catalog, corpus, passes, source.Levels - 1);
            double view = -1;
            if (measureView && proposal.Success)
            {
                var timer = Stopwatch.StartNew();
                var instance = CastleDocumentPresentation.Build(proposal.Candidate, catalog).Instantiate(null, "Timed presentation");
                view = timer.Elapsed.TotalMilliseconds;
                Object.DestroyImmediate(instance);
            }
            Record(rows, diagnostics, label, source, proposal, intensity, memory, view, heuristic, corpus);
            return proposal.Candidate;
        }

        private static void Record(List<string> rows, List<string> diagnostics, string label, CastleDocument source,
            CastleDocumentProposal result, float intensity, long memory, double view, CastleHeuristicSettings heuristic,
            CastleDocument[] corpus)
        {
            var doc = result.Candidate;
            var issues = doc == null ? 0 : CastleDocumentValidation.Inspect(doc, Castle4HChecks.Catalog)
                .Count(i => i.IsError || i.Code is CastleIssueCode.IncompatiblePort or CastleIssueCode.PossibleMissingSupport);
            int State(CastleState s) => doc?.Elements.Count(e => e.state == s) ?? 0;
            int Layer(CastleLayer l) => doc?.Elements.Count(e => e.layer == l) ?? 0;
            var score = doc == null ? null : CastleHeuristicEvaluator.Evaluate(doc, Castle4HChecks.Catalog, heuristic, corpus).Score;
            var heights = doc == null ? 0 : doc.Elements.Where(e => e.layer == CastleLayer.Crown).Select(e => e.cell.y).Distinct().Count();
            var breakdown = string.Join(" / ", result.Diagnostics.Where(x => x.Contains(" ms.")));
            rows.Add($"{label},{result.Algorithm},{result.Seed},{N(intensity)},{source.Width},{source.Depth},{source.Levels}," +
                $"{result.Success},{N(result.ElapsedMs)},{result.Contradictions},{result.Backtracks},{result.Fallbacks}," +
                $"{State(CastleState.Wall)},{State(CastleState.Tower)},{State(CastleState.Building)}," +
                $"{Layer(CastleLayer.Upper)},{Layer(CastleLayer.Crown)},{Layer(CastleLayer.Detail)},{heights},{issues}," +
                $"{(score.HasValue ? N(score.Value) : "")},{GC.GetTotalMemory(false) - memory},{N(view)},\"{breakdown.Replace("\"", "'")}\"");
            diagnostics.Add($"{label} {result.Algorithm} {result.Seed} {N(intensity)} | " + string.Join(" | ", result.Diagnostics));
        }

        private static void SetupLighting()
        {
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.65f, .70f, .67f);
            RenderSettings.ambientEquatorColor = new Color(.44f, .46f, .40f);
            RenderSettings.ambientGroundColor = new Color(.31f, .29f, .24f);
            var light = new GameObject("Warm key").AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            light.color = new Color(1f, .91f, .76f);
            light.intensity = 1.2f;
            light.transform.rotation = Quaternion.Euler(47, -42, 0);
            RenderSettings.sun = light;
        }

        private static void Capture(CastleDocument doc, string name, bool top = false, CastleState? targetState = null,
            CastleRegion? region = null)
        {
            var catalog = Castle4HChecks.Catalog;
            var root = CastleDocumentPresentation.Build(doc, catalog).Instantiate(null, name);
            var camera = new GameObject("4H evidence camera").AddComponent<Camera>();
            camera.transform.SetParent(root.transform);
            camera.orthographic = true;
            float size = Mathf.Max(doc.Width, doc.Depth) * doc.Grid.horizontal;
            camera.orthographicSize = size * .64f;
            camera.farClipPlane = 400;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.27f, .34f, .30f);
            var at = doc.Origin + new Vector3(doc.Width * doc.Grid.horizontal / 2, 2, doc.Depth * doc.Grid.horizontal / 2);
            if (targetState.HasValue)
            {
                var pieces = doc.Elements.Where(e => e.state == targetState.Value).ToArray();
                if (pieces.Length > 0)
                {
                    var chosen = targetState == CastleState.Building
                        ? pieces.OrderByDescending(e => e.cell.y).ThenBy(e => e.cell.z).First() : pieces[pieces.Length / 2];
                    at = doc.Position(chosen) + Vector3.up * 1.5f;
                    camera.orthographicSize = 7.2f;
                }
            }
            var offset = top ? new Vector3(0, size * 1.4f, -.12f) : new Vector3(16, 24, -29) * Mathf.Max(1, size / 30);
            camera.transform.SetPositionAndRotation(at + offset, Quaternion.LookRotation(-offset));
            Material marks = null;
            if (region.HasValue)
            {
                marks = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                marks.SetColor("_BaseColor", new Color(.76f, .53f, .9f));
                foreach (var c in region.Value.Cells().Where(c => c.x == region.Value.Min.x || c.x == region.Value.Max.x ||
                    c.z == region.Value.Min.z || c.z == region.Value.Max.z))
                {
                    var mark = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    mark.transform.SetParent(root.transform);
                    mark.transform.position = doc.Origin + doc.Grid.At(c.x, 0, c.z) + Vector3.up * .15f;
                    mark.transform.localScale = new Vector3(.6f, .07f, .6f);
                    mark.GetComponent<Renderer>().sharedMaterial = marks;
                }
            }
            var render = RenderTexture.GetTemporary(1920, 1080, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var image = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            try
            {
                camera.aspect = 16f / 9;
                var request = new RenderPipeline.StandardRequest { destination = render };
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active = render;
                image.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
                image.Apply();
                File.WriteAllBytes(Path.Combine(Output, "Screenshots", name + ".png"), image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(render);
                Object.DestroyImmediate(image);
                Object.DestroyImmediate(root);
                if (marks) Object.DestroyImmediate(marks);
            }
        }
    }
}
