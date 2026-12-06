using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CastlePCG.Documents;
using CastlePCG.Generation;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CastlePCG.Editor
{
    public static partial class CastleProductionEvidence
    {
        public static void Optimization()
        {
            EditorSceneManager.OpenScene("Assets/Castleweave/Scenes/CW_ConstructionEditor.unity");
            const string stage = "08_Heuristics";
            var destination = Path.Combine(Root, stage, "Documents");
            Directory.CreateDirectory(destination);
            var report = new StringBuilder();
            var corpus = CastleGenerationChecks.Corpus();
            foreach (var reference in corpus)
                report.AppendLine($"Corpus | {reference.Id} | {CastleHeuristicEvaluator.DistributionOf(reference).ToString("F4")}");

            var source = CastleGenerationChecks.Scenario(false);
            var pin = source.Elements.First(e => e.state == CastleState.Tower && e.layer == CastleLayer.Architecture);
            source = CastleConstruction.SetProtection(source, new CastleRegion(pin.cell, pin.cell), true);
            var repair = CastleGenerationChecks.RepairRegion(source);
            var scope = new CastleRegion(new Vector3Int(0, 0, 1), new Vector3Int(source.Width - 1, 0, source.Depth - 1));
            // Place a small decorative piece through the same edit API used by the window.
            source = CastleConstruction.Edit(source, CastleGenerationChecks.Catalog, new Vector3Int(3, 0, 0),
                CastleLayer.Detail, CastleGenerationChecks.Catalog.Require("SM_Nature_FlowersGrass"));
            File.WriteAllText(Path.Combine(destination, "Optimization_Demo_Start.castle.json"), CastleDocumentJson.Save(source));
            Capture(source, stage, "01_Original", null, source.ProtectedCells);
            var session = new CastleProposalSession();
            var original = source;
            foreach (var mode in new[] { PCGAlgorithm.WFC, PCGAlgorithm.Markov, PCGAlgorithm.Hybrid })
            {
                var search = CastleOptimizationChecks.Search(original, 11, scope, mode: mode);
                Log(report, mode + " ciclo 1", search);
                if (mode != PCGAlgorithm.Hybrid || search.Recommended == null) continue;
                search.Stage(search.Recommended, original, session);
                Capture(session.Preview, stage, "02_Recommended_Hybrid", search.Recommended.ChangedCells, original.ProtectedCells);
                var a = search.Recommended.Evaluation.Heuristics[(int)CastleHeuristicKind.Accessibility];
                var c = search.Recommended.Evaluation.Heuristics[(int)CastleHeuristicKind.Continuity];
                Capture(session.Preview, stage, "03_Accessibility", a.ProblemCells, a.PositiveCells,
                    new Color(.95f, .22f, .22f), new Color(.18f, .88f, .62f));
                Capture(session.Preview, stage, "04_Continuity", c.ProblemCells, c.PositiveCells,
                    new Color(1f, .5f, .18f), new Color(.22f, .68f, 1f));
                if (search.Ranked.Count > 1)
                {
                    search.Stage(search.Ranked.Last(), original, session);
                    Capture(session.Preview, stage, "05_Alternative_Preview", search.Ranked.Last().ChangedCells, original.ProtectedCells);
                    session.Reject();
                }
                search.Stage(search.Recommended, original, session);
                source = session.Accept(original);
                AssertPin(source, pin);

            }

            var second = CastleOptimizationChecks.Search(source, 29, scope);
            Log(report, "Hybrid ciclo 2", second);
            if (second.Recommended != null)
            {
                second.Stage(second.Recommended, source, session);
                Capture(session.Preview, stage, "07_Preview_Cycle2", second.Recommended.ChangedCells, source.ProtectedCells);
                report.AppendLine(second.FoundImprovement ? "Cycle 2 | Accepted improvement" :
                    "Cycle 2 | Original retained; no positive delta");
                if (second.FoundImprovement) source = session.Accept(source);
                else session.Reject();
            }
            AssertPin(source, pin);
            Capture(source, stage, "08_Confirmed_After_Two_Cycles", null, source.ProtectedCells);
            File.WriteAllText(Path.Combine(destination, "Optimization_Demo_Final.castle.json"), CastleDocumentJson.Save(source));

            foreach (bool open in new[] { false, true })
            {
                var fixture = CastleOptimizationChecks.Fixture(open, !open);
                string name = open ? "Fixture_Courtyard_Open" : "Fixture_Courtyard_Closed";
                File.WriteAllText(Path.Combine(destination, name + ".castle.json"), CastleDocumentJson.Save(fixture));
                var evaluation = CastleHeuristicEvaluator.Evaluate(fixture, CastleGenerationChecks.Catalog,
                    new CastleHeuristicSettings(), corpus);
                var access = evaluation.Heuristics[(int)CastleHeuristicKind.Accessibility];
                Capture(fixture, stage, name, access.ProblemCells, access.PositiveCells,
                    new Color(.95f, .22f, .22f), new Color(.18f, .88f, .62f));
            }

            foreach (var fixture in new[]
            {
                CastleOptimizationChecks.WallFixture("Fixture_Walls_Connected", true),
                CastleOptimizationChecks.WallFixture("Fixture_Walls_Isolated", false),
                CastleOptimizationChecks.WallFixture("Fixture_Walls_Varied", true, true),
                new CastleDocument("Fixture_Distribution_Empty", 5, 5, 1, source.Grid)
            })
                File.WriteAllText(Path.Combine(destination, fixture.Id + ".castle.json"), CastleDocumentJson.Save(fixture));

            var controlled = CastleOptimizationChecks.Search(CastleGenerationChecks.Scenario(true), 11, repair, count: 2);
            Log(report, "Hybrid reparación regional adicional (una celda)", controlled);
            File.WriteAllText(Path.Combine(destination, "Optimization_Run.txt"), report.ToString());
            Castleweave.Editor.CWAssetIntegration.CaptureLegacyEvidence(Root);
        }

        private static void AssertPin(CastleDocument document, CastleElement pin)
        {
            if (!document.Elements.Contains(pin) || !document.IsProtected(pin.cell))
                throw new InvalidOperationException("The protected tower changed during the demonstration.");
        }

        private static void Log(StringBuilder report, string name, CastleOptimizationService search)
        {
            string Score(float? score) => score?.ToString("F4", CultureInfo.InvariantCulture) ?? "N/A";
            string Ms(double ms) => ms.ToString("F3", CultureInfo.InvariantCulture);
            string Metrics(CastleEvaluationResult result) => string.Join(" | ", result.Heuristics.Select(h => Score(h.Score)));
            report.AppendLine($"\n{name} | {search.Completion} | {search.Attempts.Count} intentos | {search.Ranked.Count} válidas | " +
                $"{search.InvalidCount} inválidas | {search.DuplicateCount} duplicadas | {Ms(search.ElapsedMs)} ms");
            report.AppendLine($"Original | {Score(search.Original.Score)} | {Metrics(search.Original)} | {Ms(search.OriginalEvaluationMs)} ms");
            foreach (var candidate in search.Ranked)
                report.AppendLine($"{(candidate == search.Recommended ? "Recommended" : "Candidate")} | {candidate.Seed} | " +
                    $"{Score(candidate.Evaluation.Score)} | {Score(candidate.DifferenceFrom(search.Original))} | {Metrics(candidate.Evaluation)} | " +
                    $"{candidate.ChangedElements} cambios | {Ms(candidate.GenerationMs)} ms gen | {Ms(candidate.EvaluationMs)} ms eval");
            foreach (var attempt in search.Attempts.Where(a => a.Status != "Valid"))
                report.AppendLine($"{attempt.Status} | {attempt.Seed} | {Ms(attempt.Milliseconds)} ms | {attempt.Diagnostic}");
        }
    }
}

namespace Castleweave.Editor
{
    public static partial class CWAssetIntegration
    {
        internal static void CaptureLegacyEvidence(string output)
        {
            CreateStage();
            var original = EditorSceneManager.OpenScene("Assets/Proyecto3.unity", OpenSceneMode.Additive);
            var source = original.GetRootGameObjects().SelectMany(go =>
                go.GetComponentsInChildren<CastlePCG.CastleMapController>(true)).Single();
            var layout = OriginalLayout(source);
            EditorSceneManager.CloseScene(original, true);
            Place(layout, "Original cube palette", Vector3.zero);
            var directory = Path.Combine(output, "01_LegacyPrototype", "Screenshots");
            Directory.CreateDirectory(directory);
            var center = new Vector3(4.5f, 1.6f, 4.5f);
            var offsets = new[] { new Vector3(12, 16, -24), new Vector3(-19, 12, -14), new Vector3(1, 30, -.5f) };
            for (int i = 0; i < offsets.Length; i++)
            {
                View(center, offsets[i], 7.4f);
                using var warmup = new TemporaryTexture(Render(960, 540));
                using var image = new TemporaryTexture(Render(1920, 1080));
                File.WriteAllBytes(Path.Combine(directory, $"Legacy_Original_View_{i + 1}.png"), image.value.EncodeToPNG());
            }
        }
    }
}