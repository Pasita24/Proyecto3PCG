using System;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Editor
{
    public static class Castle4HChecks
    {
        internal static CWCatalog Catalog => CastleGenerationChecks.Catalog;
        internal static CastleDocument[] Corpus() => CastleTrainingLibrary.Read(
            new[] { "Castillo_Compacto", "Castillo_Rectangular", "Asentamiento_Amurallado" }
                .Select(name => UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(
                    $"{CastleGenerationChecks.Root}/Examples/Documents/{name}.castle.json")), Catalog, false);
        internal static CastleDocument Base(CastleDocument donor, bool pins = false)
        {
            var doc = donor.DeepCopy();
            foreach (var e in doc.Elements.ToArray())
            {
                if (e.layer is CastleLayer.Upper or CastleLayer.Crown or CastleLayer.Detail) doc.Remove(e.instanceId);
                else if (pins && e.layer == CastleLayer.Architecture && e.state is CastleState.Tower or CastleState.Gate or CastleState.Building)
                    doc.ProtectElement(e.instanceId, true);
            }
            return doc;
        }

        internal static CastleGenerationRequest Request(CastleDocument doc, PCGAlgorithm mode, CastleLayer layer, int level,
            int seed = 11, float intensity = .65f, CastleRegion? region = null, CastleProceduralSettings settings = null)
        {
            return new CastleGenerationRequest(doc, mode, seed, layer, level, region, !region.HasValue,
                maxChecks: 3000000, markovAttempts: 4, hybridIntensity: intensity)
            {
                Procedural = settings ?? CastleProceduralSettings.For(CastleStyle.GrandFortress), RespectVariantPins = true
            };
        }

        internal static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        internal static CastleDocument Require(CastleDocumentProposal proposal)
        {
            Check(proposal.Success, string.Join(" | ", proposal.Diagnostics));
            return proposal.Candidate;
        }

        public static void DesignedCorpus()
        {
            var corpus = Corpus();
            Check(corpus.Length >= 10, "Expected three historical and seven designed examples.");
            foreach (var doc in corpus.Where(d => d.Id.StartsWith("H", StringComparison.Ordinal)))
            {
                Check(doc.Elements.Select(e => e.layer).Distinct().Count() == 5, "Missing layers in " + doc.Id);
                Check(!CastleDocumentValidation.Inspect(doc, Catalog).Any(e => e.IsError || e.Code == CastleIssueCode.IncompatiblePort),
                    "Incompatible authored piece in " + doc.Id);
                UpperPhysical(doc);
                DetailPhysical(doc);
            }
            var historical = CastleGenerationDomain.Train(Catalog, corpus.Take(3), CastleLayer.Upper);
            var expanded = CastleGenerationDomain.Train(Catalog, corpus, CastleLayer.Upper, true);
            Check(expanded.Learning.ExamplesUsed > historical.Learning.ExamplesUsed &&
                expanded.Learning.Frequencies[0] > historical.Learning.Frequencies[0], "New stop/empty slices must be learned.");
            Check(corpus.Skip(3).SelectMany(d => d.Elements).Any(e => !string.IsNullOrEmpty(e.hostId)) &&
                corpus.Skip(3).SelectMany(d => d.Elements).Any(e => e.anchor == "ground:1"), "Learnable attachment and second-slot samples.");
        }

        public static void UpperModesAndPreferences()
        {
            var corpus = Corpus();
            var doc = Base(corpus.First(e => e.Id.StartsWith("H02")));
            CastleDocument Make(PCGAlgorithm mode, float intensity = .65f) =>
                Require(CastleDocumentGenerator.Generate(Request(doc, mode, CastleLayer.Upper, 1, intensity: intensity), Catalog, corpus));
            foreach (var mode in new[] { PCGAlgorithm.WFC, PCGAlgorithm.Markov, PCGAlgorithm.Hybrid })
            {
                var result = Make(mode);
                UpperPhysical(result);
                Check(Upper(result) > 0, mode + " failed to grow any upper structure.");
            }
            Check(CastleDocumentJson.Save(Make(PCGAlgorithm.WFC)) == CastleDocumentJson.Save(Make(PCGAlgorithm.Hybrid, 0)),
                "Upper Hybrid intensity 0 must match WFC.");
            var lower = CastleProceduralSettings.For(CastleStyle.MedievalSettlement);
            lower.heightPreference = 0;
            var noGrowth = Require(CastleDocumentGenerator.Generate(Request(doc, PCGAlgorithm.WFC, CastleLayer.Upper, 1, settings: lower),
                Catalog, corpus));
            Check(Upper(noGrowth) == 0, "Zero preference should sample void on this unrestricted site.");
            var coordinated = Require(CastleLayerCoordinator.Generate(Request(doc, PCGAlgorithm.Hybrid, CastleLayer.Architecture, 0),
                Catalog, corpus, CastlePasses.Upper | CastlePasses.Crown, doc.Levels - 1));
            Check(coordinated.Elements.Where(e => e.layer == CastleLayer.Crown).Select(e => e.cell.y).Distinct().Count() > 1,
                "Expected more than one tower/building height.");
            UpperPhysical(coordinated);
        }

        public static void CrownEditing()
        {
            var corpus = Corpus();
            var doc = Base(corpus.First(e => e.Id.StartsWith("H01")));
            var crown = Require(CastleDocumentGenerator.Generate(Request(doc, PCGAlgorithm.Hybrid, CastleLayer.Crown, 1),
                Catalog, corpus));
            var cap = crown.Elements.First(e => e.layer == CastleLayer.Crown && e.derived && catalogTower(e));
            bool catalogTower(CastleElement e) => Catalog.Require(e.assetId).vertical.down is "STACK_SQUARE" or "STACK_ROUND";
            var upper = Catalog.Require(Catalog.Require(cap.assetId).vertical.down == "STACK_SQUARE" ?
                "SM_Tower_Square_Middle" : "SM_Tower_Round_Middle");
            var raised = CastleConstruction.Edit(crown, Catalog, cap.cell, CastleLayer.Upper, upper, requireVerticalPorts: true);
            Check(raised.Elements.Single(e => e.instanceId == cap.instanceId).cell.y == 2, "Derived crown follows upper edit.");
            var lowered = CastleConstruction.Edit(raised, Catalog, cap.cell, CastleLayer.Upper, null, requireVerticalPorts: true);
            Check(lowered.Elements.Single(e => e.instanceId == cap.instanceId).cell == cap.cell, "Crown follows removal.");
            var fixedCap = crown.DeepCopy();
            fixedCap.ProtectElement(cap.instanceId, true);
            ExpectInvalid(() => CastleConstruction.Edit(fixedCap, Catalog, cap.cell, CastleLayer.Upper, upper, requireVerticalPorts: true));
            ExpectInvalid(() => CastleConstruction.Edit(crown, Catalog, cap.cell + Vector3Int.down,
                CastleLayer.Architecture, null, requireVerticalPorts: true));
        }

        public static void DetailAndAnchors()
        {
            var corpus = Corpus();
            var donor = corpus.First(e => e.Id.StartsWith("H06"));
            var doc = donor.DeepCopy();
            foreach (var item in doc.Elements.Where(e => e.layer == CastleLayer.Detail).ToArray()) doc.Remove(item.instanceId);
            var design = CastleProceduralSettings.For(CastleStyle.CourtyardCastle);
            design.decorationDensity = 2;
            var result = Require(CastleLayerCoordinator.Generate(Request(doc, PCGAlgorithm.Hybrid, CastleLayer.Detail, 0,
                settings: design), Catalog, corpus, CastlePasses.Detail, doc.Levels - 1));
            Check(result.Elements.Any(e => e.layer == CastleLayer.Detail && e.state == CastleState.Nature) &&
                result.Elements.Any(e => e.layer == CastleLayer.Detail && !string.IsNullOrEmpty(e.hostId)),
                "No contextual ground and façade details.");
            Check(result.Elements.Where(e => e.layer == CastleLayer.Detail).GroupBy(e => e.cell).Any(g => g.Count() > 1),
                "Multiple non-overlapping details are expected in an authored or generated cell.");
            DetailPhysical(result);
            var attached = result.Elements.First(e => !string.IsNullOrEmpty(e.hostId));
            var host = result.Elements.Single(e => e.instanceId == attached.hostId);
            ExpectInvalid(() => CastleConstruction.Edit(result, Catalog, host.cell, host.layer, null));
            var restored = CastleDocumentJson.Load(CastleDocumentJson.Save(result), Catalog);
            Check(restored.Elements.Any(e => e.instanceId == attached.instanceId && e.hostId == host.instanceId),
                "Anchor survives JSON v1 round-trip.");
        }

        public static void CoordinatedScope()
        {
            var corpus = Corpus();
            var donor = corpus.First(e => e.Id.StartsWith("H03"));
            var basis = Base(donor, true);
            var tower = basis.Elements.First(e => e.state == CastleState.Tower);
            var spot = tower.cell + Vector3Int.up;
            basis.Protect(new CastleRegion(spot, spot), true);
            var scope = new CastleRegion(new Vector3Int(0, 0, 0), new Vector3Int(basis.Width - 2, 0, basis.Depth - 1));
            var request = Request(basis, PCGAlgorithm.Hybrid, CastleLayer.Architecture, 0, region: scope);
            var session = new CastleProposalSession();
            var proposal = session.ProposeCoordinated(request, Catalog, corpus,
                CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail, basis.Levels - 1);
            var result = Require(proposal);
            var original = basis.Elements.ToDictionary(e => e.instanceId);
            Check(Upper(result) > 0 && result.Elements.Any(e => e.derived && e.layer == CastleLayer.Detail), "Both new passes changed content.");
            Check(result.Elements.Where(e => e.cell.x > scope.Max.x).SequenceEqual(basis.Elements.Where(e => e.cell.x > scope.Max.x)),
                "Exterior changed.");
            Check(!result.At(spot).Any() && result.Elements.Contains(tower), "Protected empty and occupied cells.");
            Check(result.Elements.Where(e => e.layer is CastleLayer.Ground or CastleLayer.Architecture)
                .All(e => original.TryGetValue(e.instanceId, out var other) && e.Equals(other)), "Unauthorized layers changed.");
            UpperPhysical(result);
            DetailPhysical(result);
            var edited = basis.DeepCopy();
            edited.Protect(new CastleRegion(new Vector3Int(1, 0, 1), new Vector3Int(1, 0, 1)), true);
            ExpectInvalid(() => session.Accept(edited));
        }

        public static void EnhancedRanking()
        {
            var corpus = Corpus();
            var source = Base(corpus.First(e => e.Id.StartsWith("H02")), true);
            string before = CastleDocumentJson.Save(source);
            var options = new CastleOptimizationOptions
            {
                alternatives = 3, maxAttempts = 6, budgetSeconds = 15, level = source.Levels - 1,
                coordinated = true, passes = CastlePasses.Upper | CastlePasses.Crown | CastlePasses.Detail,
                region = new CastleRegion(new Vector3Int(0, source.Levels - 1, 0),
                    new Vector3Int(source.Width - 2, source.Levels - 1, source.Depth - 1)),
                procedural = CastleProceduralSettings.For(CastleStyle.GrandFortress)
            };
            var evaluation = new CastleHeuristicSettings { verticalVariety = true, detailVariety = true };
            var search = new CastleOptimizationService(source, Catalog, corpus, evaluation, options);
            while (search.Step()) { }
            Check(search.Ranked.Count > 0 && search.Original.Score.HasValue && search.Recommended != null,
                string.Join(" | ", search.Attempts.Select(a => a.Diagnostic)));
            Check(CastleDocumentJson.Save(source) == before, "Ranking mutated its source.");
            var session = new CastleProposalSession();
            search.Stage(search.Recommended, source, session);
            var accepted = session.Accept(source);
            Check(Upper(accepted) > 0 && accepted.Elements.Any(e => e.layer == CastleLayer.Detail && e.derived),
                "Accepted rank has no new layers.");
            Check(!CastleOptimizationService.ConstraintViolations(source, accepted, options, Catalog).Any(),
                "Ranked candidate changed an unauthorized record.");
        }

        internal static int Upper(CastleDocument d) => d.Elements.Count(e => e.layer == CastleLayer.Upper);

        internal static void UpperPhysical(CastleDocument doc)
        {
            foreach (var e in doc.Elements.Where(e => e.layer is CastleLayer.Upper or CastleLayer.Crown))
                Check(e.cell.y > 0 && doc.At(e.cell + Vector3Int.down).Any(b => CastleContextGeometry.Supports(b, e, Catalog)),
                    "Unsupported or wrong family " + e.instanceId);
        }

        internal static void DetailPhysical(CastleDocument doc)
        {
            foreach (var item in doc.Elements.Where(e => e.layer == CastleLayer.Detail))
            {
                if (!string.IsNullOrEmpty(item.hostId))
                {
                    Check(doc.At(item.cell).Any(e => e.instanceId == item.hostId && e.layer != CastleLayer.Detail),
                        "Lost host.");
                    continue;
                }
                if (item.state != CastleState.Nature) continue;
                Check(!doc.At(item.cell).Any(e => e.state == CastleState.Path || e.state == CastleState.Gate ||
                    e.layer == CastleLayer.Architecture), "Nature occupies a path, entrance or structure.");
                var bounds = CastleContextGeometry.BoundsOf(doc, item, Catalog.Require(item.assetId));
                Check(!doc.Elements.Where(e => e.layer == CastleLayer.Architecture)
                    .Any(e => CastleContextGeometry.Intersects(bounds, CastleContextGeometry.BoundsOf(doc, e, Catalog.Require(e.assetId)))),
                    "Nature intersects a building or wall.");
            }
        }

        private static void ExpectInvalid(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Expected a protected/dependency conflict.");
        }
    }
}
