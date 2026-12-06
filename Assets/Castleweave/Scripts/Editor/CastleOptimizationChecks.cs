using System;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleOptimizationChecks
    {
        private static CWCatalog Catalog => CastleGenerationChecks.Catalog;
        private static CastleHeuristicScore Metric(CastleEvaluationResult r, CastleHeuristicKind kind) => r.Heuristics[(int)kind];
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        internal static CastleDocument Fixture(bool gate, bool split = false)
        {
            var doc = new CastleDocument("manual-courtyard", 7, 7, 1, new CWMetricGrid(4, 3));
            foreach (var cell in new CastleRegion(Vector3Int.zero, new Vector3Int(6, 0, 6)).Cells())
                Add(doc, cell, "SM_Terrain_Grass", CastleLayer.Ground);
            for (int i = 1; i <= 5; i++)
            {
                // Deliberately simple physical fixture. The accessibility assertions concern blockage.
                foreach (var cell in new[] { new Vector3Int(i, 0, 1), new Vector3Int(i, 0, 5),
                    new Vector3Int(1, 0, i), new Vector3Int(5, 0, i) }.Distinct())
                {
                    if (doc.At(cell, CastleLayer.Architecture).Any()) continue;
                    bool door = gate && cell == new Vector3Int(3, 0, 1);
                    Add(doc, cell, door ? "SM_Wall_Arch" : "SM_Wall_Straight", CastleLayer.Architecture,
                        !door && (cell.x == 1 || cell.x == 5) ? 90 : 0);
                }
            }
            if (split)
                for (int x = 2; x <= 4; x++)
                    Add(doc, new Vector3Int(x, 0, 3), "SM_Wall_Straight", CastleLayer.Architecture);
            return doc;
        }

        internal static CastleDocument WallFixture(string id, bool connected, bool varied = false)
        {
            var doc = new CastleDocument(id, 7, 7, 1, new CWMetricGrid(4, 3));
            foreach (var cell in new CastleRegion(Vector3Int.zero, new Vector3Int(6, 0, 6)).Cells())
                Add(doc, cell, "SM_Terrain_Grass", CastleLayer.Ground);
            for (int i = 0; i < 4; i++)
            {
                var cell = new Vector3Int(1 + i, 0, connected ? 3 : (i % 2 == 0 ? 2 : 4));
                string module = varied && i == 1 ? "SM_Wall_Arch" :
                    varied && i == 2 ? "SM_Wall_Window" :
                    i is 0 or 3 ? "SM_Wall_End" : "SM_Wall_Straight";
                Add(doc, cell, module, CastleLayer.Architecture, i == 0 ? 180 : 0);
            }
            return doc;
        }

        private static void Add(CastleDocument doc, Vector3Int c, string id, CastleLayer layer, int rotation = 0)
        {
            var module = Catalog.Require(id);
            doc.Add(new CastleElement { instanceId = layer + c.ToString(), cell = c, assetId = id,
                layer = layer, rotation = rotation, family = module.family, state = CastleConnectivity.StateFor(module),
                visualHeight = c.y * doc.Grid.floor }, Catalog);
        }

        public static void AccessAndConnectivity()
        {
            var settings = new CastleHeuristicSettings();
            CastleHeuristicScore Access(CastleDocument doc) =>
                Metric(CastleHeuristicEvaluator.Evaluate(doc, Catalog, settings), CastleHeuristicKind.Accessibility);
            var open = Fixture(true);
            var before = CastleDocumentJson.Save(open);
            var access = Access(open);
            Check(access.Score == 100 && access.Metrics["Entradas"] == 1 && access.Metrics["Transitables"] == 10 &&
                access.ProblemCells.Count == 0, "Known enclosed courtyard.");
            Check(CastleDocumentJson.Save(open) == before, "Evaluator mutated source.");
            var closed = Access(Fixture(false));
            Check(closed.Score == 0 && closed.Metrics["Entradas"] == 0 && closed.ProblemCells.Count == 9, "No entry.");
            var split = Access(Fixture(true, true));
            Check(split.Metrics["Componentes"] == 2 && split.Metrics["Inaccesibles"] == 3 && split.Score < 100,
                "Internal blocking wall.");
            var gate = open.Elements.Single(e => e.state == CastleState.Gate);
            gate.rotation = 90;
            open.Replace(gate.instanceId, gate, Catalog);
            Check(Access(open).Metrics["Entradas"] == 0, "Gate through blocked axis.");

            var chain = new CastleDocument("chain", 5, 5, 1, new CWMetricGrid(4, 3));
            Add(chain, new Vector3Int(1, 0, 2), "SM_Wall_End", CastleLayer.Architecture, 180);
            var disconnected = chain.DeepCopy();
            Add(disconnected, new Vector3Int(3, 0, 2), "SM_Wall_End", CastleLayer.Architecture, 0);
            Add(chain, new Vector3Int(2, 0, 2), "SM_Wall_End", CastleLayer.Architecture, 0);
            CastleHeuristicScore Continuity(CastleDocument d) =>
                Metric(CastleHeuristicEvaluator.Evaluate(d, Catalog, settings), CastleHeuristicKind.Continuity);
            Check(Continuity(chain).Metrics["Componente principal"] == 2 &&
                Continuity(disconnected).Metrics["Aislados"] == 2 &&
                Continuity(chain).Score > Continuity(disconnected).Score, "Physical wall endpoints connect.");
        }

        public static void CompositionWeightsAndDeterminism()
        {
            var reference = Fixture(false);
            var open = Fixture(true, true);
            var settings = new CastleHeuristicSettings { customDistribution = true,
                target = CastleHeuristicEvaluator.DistributionOf(reference), variety = 0, continuity = 0 };
            CastleEvaluationResult Eval(CastleDocument doc) => CastleHeuristicEvaluator.Evaluate(doc, Catalog, settings);
            var before = Eval(reference);
            Check(Metric(before, CastleHeuristicKind.Distribution).Score == 100, "Exact distribution target.");
            Check(Metric(Eval(open), CastleHeuristicKind.Variety).Score >
                Metric(before, CastleHeuristicKind.Variety).Score, "Vary wall semantic types.");
            Check(Eval(open).Score > before.Score, "Access-weighted recommendation.");
            settings.accessibility = 0;
            Check(Eval(open).Score < Eval(reference).Score, "Distribution-only recommendation reverses.");
            settings.distribution = 0;
            Check(Eval(reference).Score == null, "All weights zero.");
            var empty = new CastleDocument("empty", 5, 5, 1, new CWMetricGrid(4, 3));
            var standard = new CastleHeuristicSettings();
            var e = CastleHeuristicEvaluator.Evaluate(empty, Catalog, standard);
            Check(e.Score == 0 && e.Weights[CastleHeuristicKind.Distribution] == 1 &&
                e.Heuristics.Count(h => h.Score == null) == 3, "Empty document and normalized weights.");
            var a = CastleHeuristicEvaluator.Evaluate(open, Catalog, standard);
            var b = CastleHeuristicEvaluator.Evaluate(open.DeepCopy(), Catalog, standard);
            Check(a.Score == b.Score && Mathf.Abs(a.Weights.Values.Sum() - 1) < .00001f, "Deterministic normalized score.");
        }

        internal static CastleOptimizationService Search(CastleDocument doc, int seed, CastleRegion? region,
            CastleHeuristicSettings settings = null, int count = 5, PCGAlgorithm mode = PCGAlgorithm.Hybrid)
        {
            var search = new CastleOptimizationService(doc, Catalog, CastleGenerationChecks.Corpus(),
                settings ?? new CastleHeuristicSettings(), new CastleOptimizationOptions
                {
                    alternatives = count, maxAttempts = 16, budgetSeconds = 30,
                    seed = seed, region = region, algorithm = mode
                });
            while (search.Step()) { }
            return search;
        }

        public static void AlternativesScopeAndTransactions()
        {
            var original = CastleGenerationChecks.Scenario(false);
            var before = CastleDocumentJson.Save(original);
            var scope = new CastleRegion(Vector3Int.zero, new Vector3Int(original.Width - 1, 0, original.Depth - 1));
            var settings = new CastleHeuristicSettings { accessibility = 0, continuity = 0, distribution = 0, variety = 0 };
            var noScore = Search(original, 11, scope, settings, 1);
            Check(noScore.Ranked.Count == 1 && noScore.Recommended == null && !noScore.FoundImprovement,
                "No recommendation with all weights disabled.");
            var search = Search(original, 11, scope);
            Check(search.Ranked.Count >= 2 && search.Recommended == search.Ranked[0],
                "Need multiple successful alternatives. " + string.Join(" | ", search.Attempts.Select(a => a.Diagnostic)));
            var scores = search.Ranked.Select(r => r.Evaluation.Score).ToArray();
            Check(scores.SequenceEqual(scores.OrderByDescending(s => s)), "Ranking order.");
            var reloaded = CastleDocumentJson.Load(before, Catalog);
            var repeat = Search(reloaded, 11, scope);
            Check(search.Ranked.Select(c => (c.Seed, c.Evaluation.Score, c.ChangedElements)).SequenceEqual(
                repeat.Ranked.Select(c => (c.Seed, c.Evaluation.Score, c.ChangedElements))),
                "Same JSON, seed, scope and settings reproduce ranking.");
            var selected = search.Ranked.Last();
            var session = new CastleProposalSession();
            search.Stage(selected, original, session);
            Check(CastleDocumentJson.Save(original) == before && session.Preview != null, "Preview only.");
            session.Reject();
            Check(CastleDocumentJson.Save(original) == before && session.Preview == null, "Reject.");
            search.Stage(selected, original, session);
            var accepted = session.Accept(original);
            Check(!CastleOptimizationService.ConstraintViolations(original, accepted,
                new CastleOptimizationOptions { region = scope }, Catalog).Any(), "Accepted candidate scope.");
            Check(accepted.Elements.Where(e => e.isProtected).SequenceEqual(original.Elements.Where(e => e.isProtected)),
                "Protected architecture.");
            Check(selected.DifferenceFrom(search.Original) == selected.Evaluation.Score - search.Original.Score,
                "Comparison against original.");
            var originalChanged = original.DeepCopy();
            originalChanged.Protect(new CastleRegion(Vector3Int.one, Vector3Int.one), true);
            search.Stage(selected, original, session);
            bool stale = false;
            try { session.Accept(originalChanged); }
            catch (InvalidOperationException) { stale = true; }
            Check(stale && session.Preview == null, "Stale alternative survived a document change.");

            var ownerObject = new GameObject("Optimization Undo");
            var owner = ownerObject.AddComponent<CastleConstructionDocument>();
            try
            {
                owner.Configure(Catalog, Array.Empty<TextAsset>());
                owner.Write(original);
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(owner, "Accept optimized alternative");
                owner.Write(accepted);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Check(owner.Json == before, "Undo accepts one transaction.");
                Undo.PerformRedo();
                Check(owner.Json == CastleDocumentJson.Save(accepted), "Redo.");
            }
            finally
            {
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(ownerObject);
            }

            var empty = new CastleDocument("empty-ground", 3, 3, 1, new CWMetricGrid(4, 3));
            var grass = empty.DeepCopy();
            foreach (var cell in new CastleRegion(Vector3Int.zero, new Vector3Int(2, 0, 2)).Cells())
                Add(grass, cell, "SM_Terrain_Grass", CastleLayer.Ground);
            var repeated = new CastleOptimizationService(empty, Catalog, new[] { grass }, new CastleHeuristicSettings(),
                new CastleOptimizationOptions { layer = CastleLayer.Ground, alternatives = 2, maxAttempts = 3 });
            while (repeated.Step()) { }
            Check(repeated.Ranked.Count == 1 && repeated.DuplicateCount == 2, "Duplicate deterministic grass fills.");

            var repaired = CastleGenerationChecks.Scenario(true);
            var invalid = repaired.DeepCopy();
            invalid.Protect(new CastleRegion(Vector3Int.one, Vector3Int.one), true);
            Check(CastleOptimizationService.ConstraintViolations(repaired, invalid,
                new CastleOptimizationOptions { region = CastleGenerationChecks.RepairRegion(repaired) }, Catalog).Count > 0,
                "Invalid protection change.");
            var scopeBlocked = repaired.DeepCopy();
            var repairRegion = CastleGenerationChecks.RepairRegion(repaired);
            scopeBlocked.Protect(repairRegion, true);
            var rejected = Search(scopeBlocked, 11, repairRegion, count: 1);
            Check(rejected.Ranked.Count == 0 && rejected.InvalidCount == 16 && !rejected.FoundImprovement, "Invalid search exclusion.");

            var pinned = CastleConstruction.Edit(repaired, Catalog, repairRegion.Min, CastleLayer.Architecture,
                Catalog.Require("SM_Wall_Straight"), 0);
            var pinSearch = Search(pinned, 11, repairRegion, count: 1);
            Check(pinSearch.Ranked.Count == 0 && pinSearch.InvalidCount > 0, "Manual pin must keep the only cell fixed.");
        }
    }
}
