using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    public sealed class CastleOptimizationOptions
    {
        public int alternatives = 5, maxAttempts = 20, seed = 11, level;
        public float budgetSeconds = 5, intensity = .65f;
        public PCGAlgorithm algorithm = PCGAlgorithm.Hybrid;
        public CastleLayer layer = CastleLayer.Architecture;
        public CastlePasses passes = CastlePasses.All;
        public bool coordinated;
        public CastleRegion? region;
        public CastleProceduralSettings procedural;

        internal CastleOptimizationOptions Copy()
        {
            var copy = (CastleOptimizationOptions)MemberwiseClone();
            copy.procedural = procedural?.Copy();
            return copy;
        }

        internal bool Allows(CastleElement element)
        {
            var c = element.cell;
            if (region is CastleRegion r && (c.x < r.Min.x || c.x > r.Max.x || c.z < r.Min.z || c.z > r.Max.z))
                return false;
            if (!coordinated) return c.y == level && element.layer == layer;
            return element.layer switch
            {
                CastleLayer.Ground => c.y == 0 && passes.HasFlag(CastlePasses.Ground),
                CastleLayer.Architecture => c.y == 0 && passes.HasFlag(CastlePasses.Architecture),
                CastleLayer.Upper => c.y >= 1 && c.y <= (passes.HasFlag(CastlePasses.Crown) ? level - 1 : level)
                    && (procedural == null || c.y <= procedural.maximumUpperLevel) && passes.HasFlag(CastlePasses.Upper),
                CastleLayer.Crown => c.y > 0 && c.y <= level && passes.HasFlag(CastlePasses.Crown),
                CastleLayer.Detail => procedural != null && c.y <= level && passes.HasFlag(CastlePasses.Detail),
                _ => false
            };
        }
    }

    public sealed class CastleRankedCandidate
    {
        internal CastleDocument Document { get; }
        public CastleEvaluationResult Evaluation { get; }
        public IReadOnlyList<Vector3Int> ChangedCells { get; }
        public int ChangedElements { get; }
        public int Seed { get; }
        public int? EffectiveSeed { get; }
        public PCGAlgorithm Algorithm { get; }
        public double GenerationMs { get; }
        public double EvaluationMs { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        internal CastleRankedCandidate(CastleDocument doc, CastleDocumentProposal proposal, CastleEvaluationResult evaluation,
            CastleElement[] edits, double generationMs, double evaluationMs)
        {
            Document = doc;
            Evaluation = evaluation;
            ChangedCells = Array.AsReadOnly(edits.Select(e => e.cell).Distinct().OrderBy(c => c.y)
                .ThenBy(c => c.z).ThenBy(c => c.x).ToArray());
            ChangedElements = edits.Select(e => e.instanceId).Distinct().Count();
            Seed = proposal.Seed;
            EffectiveSeed = proposal.EffectiveSeed;
            Algorithm = proposal.Algorithm;
            GenerationMs = generationMs;
            EvaluationMs = evaluationMs;
            Diagnostics = Array.AsReadOnly(proposal.Diagnostics.ToArray());
        }

        public float? DifferenceFrom(CastleEvaluationResult original) => Evaluation.Score - original.Score;
    }

    public sealed class CastleOptimizationAttempt
    {
        public int Seed { get; }
        public string Status { get; }
        public string Diagnostic { get; }
        public double Milliseconds { get; }

        internal CastleOptimizationAttempt(int seed, string status, string diagnostic, double milliseconds)
        {
            Seed = seed;
            Status = status;
            Diagnostic = diagnostic;
            Milliseconds = milliseconds;
        }
    }

    public sealed class CastleOptimizationService
    {
        private readonly CastleDocument source;
        private readonly CastleOptimizationOptions options;
        private readonly CWCatalog catalog;
        private readonly CastleDocument[] corpus;
        private readonly CastleHeuristicSettings settings;
        private readonly CastleGenerationCache cache;
        private readonly List<CastleOptimizationAttempt> attempts = new List<CastleOptimizationAttempt>();
        private readonly List<CastleRankedCandidate> candidates = new List<CastleRankedCandidate>();
        private readonly HashSet<string> fingerprints = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> inherited;
        private double activeMs;
        private bool cancelled;

        public string SourceRevision { get; }
        public CastleEvaluationResult Original { get; }
        public double OriginalEvaluationMs { get; }
        public IReadOnlyList<CastleOptimizationAttempt> Attempts => attempts.AsReadOnly();
        public IReadOnlyList<CastleRankedCandidate> Ranked => candidates.OrderByDescending(c => c.Evaluation.Score.HasValue)
            .ThenByDescending(c => c.Evaluation.Score).ThenBy(c => c.Seed).ToArray();
        public CastleRankedCandidate Recommended => Ranked.FirstOrDefault(c => c.Evaluation.Score.HasValue);
        public bool FoundImprovement => Recommended?.DifferenceFrom(Original) > .0001f;
        public int InvalidCount => attempts.Count(a => a.Status == "Invalid");
        public int DuplicateCount => attempts.Count(a => a.Status == "Duplicate");
        public double ElapsedMs => activeMs;
        public bool Done => cancelled || candidates.Count >= options.alternatives || attempts.Count >= options.maxAttempts ||
            activeMs >= options.budgetSeconds * 1000;
        public string Completion => cancelled ? "Cancelado" : candidates.Count >= options.alternatives ? "Objetivo alcanzado" :
            attempts.Count >= options.maxAttempts ? "Límite de intentos" :
            activeMs >= options.budgetSeconds * 1000 ? "Presupuesto agotado" : "En curso";

        public CastleOptimizationService(CastleDocument confirmed, CWCatalog catalog, CastleDocument[] corpus,
            CastleHeuristicSettings settings, CastleOptimizationOptions options, CastleGenerationCache cache = null)
        {
            var clock = Stopwatch.StartNew();
            if (options.alternatives < 1 || options.alternatives > 30 || options.maxAttempts < options.alternatives ||
                options.maxAttempts > 120 || !CastleDocument.Finite(options.budgetSeconds) ||
                options.budgetSeconds <= 0 || options.budgetSeconds > 120 ||
                options.level < 0 || options.level >= confirmed.Levels ||
                options.region is CastleRegion region && (!confirmed.Contains(region.Min) || !confirmed.Contains(region.Max)
                    || region.Min.y != options.level || region.Max.y != options.level))
                throw new ArgumentException("Revisa la región, el nivel, el límite de intentos y el presupuesto.");
            var inspection = CastleDocumentValidation.Inspect(confirmed, catalog);
            if (inspection.Any(i => i.IsError)) throw new ArgumentException("El documento confirmado contiene errores.");
            source = confirmed.DeepCopy();
            SourceRevision = CastleDocumentGenerator.RevisionOf(source);
            this.catalog = catalog;
            this.corpus = corpus.Select(d => d.DeepCopy()).ToArray();
            this.settings = settings.Copy();
            this.options = options.Copy();
            this.cache = cache ?? new CastleGenerationCache();
            this.cache.Prepare(catalog, this.corpus);
            inherited = RequiredIssues(inspection);
            fingerprints.Add(ContentKey(source));
            var evaluation = Stopwatch.StartNew();
            Original = CastleHeuristicEvaluator.Evaluate(source, catalog, this.settings, this.corpus);
            OriginalEvaluationMs = evaluation.Elapsed.TotalMilliseconds;
            activeMs = clock.Elapsed.TotalMilliseconds;
        }

        public void Cancel() => cancelled = true;

        public bool Step()
        {
            if (Done) return false;
            var clock = Stopwatch.StartNew();
            int seed = unchecked(options.seed + attempts.Count * 104729);
            var working = source.DeepCopy();
            var bounds = options.region;
            int level = options.coordinated ? 0 : options.level;
            if (bounds is CastleRegion r)
                bounds = new CastleRegion(new Vector3Int(r.Min.x, level, r.Min.z), new Vector3Int(r.Max.x, level, r.Max.z));
            var request = new CastleGenerationRequest(working, options.algorithm, seed, options.layer, level,
                bounds, !bounds.HasValue, hybridIntensity: options.intensity) { DomainCache = cache, RespectVariantPins = true, Procedural = options.procedural };
            var proposal = options.coordinated ? CastleLayerCoordinator.Generate(request, catalog, corpus, options.passes, options.level)
                : CastleDocumentGenerator.Generate(request, catalog, corpus);
            string diagnostic = string.Join(" | ", proposal.Diagnostics);
            double generationMs = clock.Elapsed.TotalMilliseconds;
            if (!proposal.Success)
            {
                Record("Invalid", diagnostic);
                return true;
            }
            var candidate = proposal.Candidate;
            var edits = Edits(source, candidate);
            var errors = Validate(source, candidate, options, catalog, inherited, edits);
            if (proposal.GeometryViolations > 0 || errors.Length != 0)
            {
                Record("Invalid", string.Join(" | ", errors) + " " + diagnostic);
                return true;
            }
            if (!fingerprints.Add(ContentKey(candidate)))
            {
                Record("Duplicate", "Mismo contenido que el original u otra alternativa.");
                return true;
            }
            var timer = Stopwatch.StartNew();
            var evaluation = CastleHeuristicEvaluator.Evaluate(candidate, catalog, settings, corpus);
            candidates.Add(new CastleRankedCandidate(candidate, proposal, evaluation, edits, generationMs,
                timer.Elapsed.TotalMilliseconds));
            Record("Valid", diagnostic);
            return true;

            void Record(string status, string text)
            {
                double ms = clock.Elapsed.TotalMilliseconds;
                activeMs += ms;
                attempts.Add(new CastleOptimizationAttempt(seed, status, text, ms));
            }
        }

        public void Stage(CastleRankedCandidate candidate, CastleDocument confirmed, CastleProposalSession session)
        {
            if (!candidates.Contains(candidate)) throw new ArgumentException("La alternativa no pertenece a esta búsqueda.");
            session.StageRanked(candidate.Document, SourceRevision, confirmed);
        }

        public static IReadOnlyList<string> ConstraintViolations(CastleDocument source, CastleDocument candidate,
            CastleOptimizationOptions scope, CWCatalog catalog) =>
            Validate(source, candidate, scope, catalog, RequiredIssues(CastleDocumentValidation.Inspect(source, catalog)),
                Edits(source, candidate));

        private static CastleElement[] Edits(CastleDocument source, CastleDocument candidate) =>
            source.Elements.Except(candidate.Elements).Concat(candidate.Elements.Except(source.Elements)).ToArray();

        private static Dictionary<string, int> RequiredIssues(IEnumerable<CastleIssue> issues) =>
            issues.Where(i => i.IsError || i.Code is CastleIssueCode.IncompatiblePort or CastleIssueCode.PossibleMissingSupport)
                .GroupBy(i => i.ToString(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        private static string[] Validate(CastleDocument source, CastleDocument candidate, CastleOptimizationOptions scope,
            CWCatalog catalog, Dictionary<string, int> inherited, CastleElement[] edits)
        {
            var errors = new List<string>();
            if (source.Id != candidate.Id || source.Width != candidate.Width || source.Depth != candidate.Depth ||
                source.Levels != candidate.Levels || source.Origin != candidate.Origin || !source.Grid.Equals(candidate.Grid) ||
                source.Seed != candidate.Seed || !new HashSet<Vector3Int>(source.ProtectedCells).SetEquals(candidate.ProtectedCells))
                errors.Add("Cambió la cabecera o la máscara de protección.");
            var blocked = new HashSet<Vector3Int>(source.ProtectedCells);
            var pins = new HashSet<string>(source.Elements.Where(e => e.isProtected || e.variantPinned).Select(e => e.instanceId));
            if (edits.Any(e => blocked.Contains(e.cell) || pins.Contains(e.instanceId) || !scope.Allows(e)))
                errors.Add("Cambió una pieza fijada o una posición fuera del ámbito autorizado.");
            var inspection = CastleDocumentValidation.Inspect(candidate, catalog);
            errors.AddRange(inspection.Where(i => i.IsError).Select(i => i.ToString()));
            foreach (var pair in RequiredIssues(inspection).Where(pair => !inherited.TryGetValue(pair.Key, out int n) || n < pair.Value))
                if (!errors.Contains(pair.Key)) errors.Add(pair.Key);
            return errors.ToArray();
        }

        internal static string ContentKey(CastleDocument doc)
        {
            // IDs and element ordering do not affect the physical or semantic layout.
            var parts = doc.Elements.Select(e =>
            {
                e.instanceId = "";
                return JsonUtility.ToJson(e);
            }).OrderBy(s => s, StringComparer.Ordinal);
            return string.Join("\n", parts);
        }
    }

    public sealed class CastleGenerationCache
    {
        private readonly Dictionary<(CastleLayer layer, bool contextualUpper), CastleGenerationDomain> domains =
            new Dictionary<(CastleLayer, bool), CastleGenerationDomain>();
        private CWCatalog catalog;
        private string fingerprint;
        private CastleLayerPatterns patterns;

        public void Prepare(CWCatalog assets, IEnumerable<CastleDocument> corpus)
        {
            // Include live port metadata because the editor can modify an existing asset in place.
            var signature = string.Join("|", corpus.Select(CastleDocumentGenerator.RevisionOf)) + "|" + JsonUtility.ToJson(assets);
            if (catalog == assets && fingerprint == signature) return;
            catalog = assets;
            fingerprint = signature;
            domains.Clear();
            patterns = null;
        }

        internal CastleLayerPatterns GetPatterns(CWCatalog assets, IEnumerable<CastleDocument> corpus) =>
            patterns ??= new CastleLayerPatterns(corpus, assets);

        internal CastleGenerationDomain Get(CWCatalog assets, IEnumerable<CastleDocument> corpus, CastleLayer layer,
            bool contextualUpper = false)
        {
            var key = (layer, contextualUpper);
            if (!domains.TryGetValue(key, out var domain))
            {
                domain = CastleGenerationDomain.Train(assets, corpus, layer, contextualUpper);
                domains.Add(key, domain);
            }
            return domain;
        }
    }
}
