using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    public sealed class CastleGenerationRequest
    {
        public CastleDocument Source { get; }
        public string Revision { get; }
        public PCGAlgorithm Algorithm { get; }
        public int Seed { get; }
        public CastleLayer Layer { get; }
        public int Level { get; }
        public CastleRegion? Region { get; }
        public bool WholeLayer { get; }
        public int MaxBacktracks { get; }
        public int MaxChecks { get; }
        public int MarkovAttempts { get; }
        public float HybridIntensity { get; }
        public CastleProceduralSettings Procedural { get; set; }
        internal CastleLayerPatterns Patterns { get; set; }
        internal bool CoordinatedContext { get; set; }
        public CastleGenerationCache DomainCache { get; set; }
        public bool RespectVariantPins { get; set; }

        public CastleGenerationRequest(CastleDocument source,PCGAlgorithm algorithm,int seed,CastleLayer layer,
            int level,CastleRegion? region,bool wholeLayer=false,int maxBacktracks=256,int maxChecks=2000000,
            int markovAttempts=16,float hybridIntensity=.65f)
        {
            Source=source ?? throw new ArgumentNullException(nameof(source));
            Revision=CastleDocumentGenerator.RevisionOf(source);
            Algorithm=algorithm; Seed=seed; Layer=layer; Level=level; Region=region; WholeLayer=wholeLayer;
            MaxBacktracks=maxBacktracks; MaxChecks=maxChecks; MarkovAttempts=markovAttempts;
            HybridIntensity=hybridIntensity;
        }
    }

    public sealed class CastleDocumentProposal
    {
        public CastleDocument Candidate { get; internal set; }
        public bool Success => Candidate != null;
        public PCGAlgorithm Algorithm { get; internal set; }
        public int Seed { get; internal set; }
        public int? EffectiveSeed { get; internal set; }
        public string SourceRevision { get; internal set; }
        public double ElapsedMs { get; internal set; }
        public int EditableCells { get; internal set; }
        public int Contradictions { get; internal set; }
        public int Backtracks { get; internal set; }
        public int Fallbacks { get; internal set; }
        public int Attempts { get; internal set; }
        public int InheritedIssues { get; internal set; }
        public int GeometryViolations { get; internal set; }
        public int UnobservedTransitions { get; internal set; }
        public IReadOnlyList<Vector3Int> ChangedCells => changedCells.AsReadOnly();
        public IReadOnlyList<string> Diagnostics => diagnostics.AsReadOnly();
        public IReadOnlyDictionary<string,int> Distribution { get; internal set; }
        internal readonly List<Vector3Int> changedCells = new List<Vector3Int>();
        internal readonly List<string> diagnostics = new List<string>();
    }

    public sealed class CastleProposalSession
    {
        private CastleDocument candidate;
        private string revision;
        public CastleDocument Preview => candidate?.DeepCopy();

        public CastleDocumentProposal Propose(CastleGenerationRequest request,CWCatalog catalog,
            IEnumerable<CastleDocument> corpus)
        {
            Reject();
            return Remember(CastleDocumentGenerator.Generate(request,catalog,corpus));
        }

        public CastleDocumentProposal ProposeCoordinated(CastleGenerationRequest request,CWCatalog catalog,
            IEnumerable<CastleDocument> corpus, CastlePasses passes, int lastLevel)
        {
            Reject();
            return Remember(CastleLayerCoordinator.Generate(request,catalog,corpus,passes,lastLevel));
        }

        private CastleDocumentProposal Remember(CastleDocumentProposal result)
        {
            if (result.Success)
            {
                candidate=result.Candidate.DeepCopy();
                revision=result.SourceRevision;
            }
            return result;
        }

        public void Reject() { candidate=null; revision=null; }

        internal void StageRanked(CastleDocument document, string sourceRevision, CastleDocument confirmed)
        {
            Reject();
            if (sourceRevision != CastleDocumentGenerator.RevisionOf(confirmed))
                throw new InvalidOperationException("El documento confirmado cambió desde la búsqueda.");
            candidate = document.DeepCopy();
            revision = sourceRevision;
        }

        public CastleDocument Accept(CastleDocument confirmed)
        {
            if (candidate == null) throw new InvalidOperationException("No pending proposal.");
            if (revision != CastleDocumentGenerator.RevisionOf(confirmed))
            {
                Reject();
                throw new InvalidOperationException("The confirmed document changed after generation.");
            }
            var accepted=candidate.DeepCopy();
            Reject();
            return accepted;
        }
    }

    public static class CastleDocumentGenerator
    {
        public static string RevisionOf(CastleDocument document)
        {
            using var hash=SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(CastleDocumentJson.Save(document))));
        }

        public static CastleDocumentProposal Generate(CastleGenerationRequest request,CWCatalog catalog,
            IEnumerable<CastleDocument> corpus)
        {
            var clock=Stopwatch.StartNew();
            var result=new CastleDocumentProposal
                { Algorithm=request.Algorithm, Seed=request.Seed, SourceRevision=request.Revision };
            try
            {
                ValidateRequest(request,catalog);
                var source=request.Source.DeepCopy();
                if (request.Procedural != null && request.Layer is CastleLayer.Crown or CastleLayer.Detail)
                {
                    if (request.Layer == CastleLayer.Crown && request.Level == 0)
                        throw new ArgumentException("Crown requires a supported floor above ground.");
                    var patterns = request.Patterns ?? request.DomainCache?.GetPatterns(catalog, corpus) ??
                        new CastleLayerPatterns(corpus, catalog);
                    if (request.Layer == CastleLayer.Crown)
                        CastleContextCrown.Generate(source, catalog, patterns, request, request.Level, request.Level);
                    else CastleContextDecoration.Generate(source, catalog, patterns, request, request.Level, request.Level);
                    result.Candidate = source;
                    result.EffectiveSeed = request.Seed;
                    RecordChanges(request.Source, source, result);
                    return result;
                }
                bool contextualUpper = request.Layer == CastleLayer.Upper && request.Procedural != null;
                var domain=request.DomainCache?.Get(catalog,corpus,request.Layer,contextualUpper) ??
                    CastleGenerationDomain.Train(catalog,corpus,request.Layer,contextualUpper);
                var projection=new CastleGenerationProjection(source,request,catalog,domain,result);
                if (contextualUpper && request.Level == 0) throw new ArgumentException("Upper requires a floor above ground.");
                var rules=new CastleSolverRules
                {
                    Geometry=projection.Geometry, CellAllows=projection.Allows,
                    RemainingChecks=request.MaxChecks,
                    RequireObservedPairs = !contextualUpper,
                    IncludeUnobservedTiles = contextualUpper
                };
                if (contextualUpper)
                {
                    var patterns = request.Patterns ?? request.DomainCache?.GetPatterns(catalog, corpus) ??
                        new CastleLayerPatterns(corpus, catalog);
                    var supports = source.Elements.Where(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper)
                        .ToDictionary(e => e.cell, e => e.assetId ?? "");
                    rules.WeightPolicy = (position, ids, neighbors, model, global) =>
                    {
                        var cell = new Vector3Int(position.x, request.Level - 1, position.z);
                        supports.TryGetValue(cell, out var below);
                        double intensity = request.Algorithm == PCGAlgorithm.Markov ? 1 :
                            request.Algorithm == PCGAlgorithm.Hybrid ? request.HybridIntensity : 0;
                        var horizontal = intensity > 0 && request.Algorithm != PCGAlgorithm.Markov
                            ? CastleHybridWeights.Blend(ids, neighbors, model, global, (float)intensity) : global;
                        var weights = new double[global.Length];
                        double horizontalMass = ids.Sum(id => horizontal[id]);
                        int observed = below == null ? 0 : ids.Sum(id => patterns.Count("Upper", below, domain.States[id].Module?.id ?? ""));
                        foreach (int id in ids)
                        {
                            double prior = horizontalMass > 0 ? horizontal[id] / horizontalMass : 1d / ids.Count;
                            int count = below == null ? 0 : patterns.Count("Upper", below, domain.States[id].Module?.id ?? "");
                            double support = observed == 0 ? prior : count / (double)observed;
                            // Strengthen the support-conditioned prior without removing zero-weight alternatives.
                            double vertical = observed == 0 ? prior : .85 * support + .15 * prior;
                            weights[id] = (id == 0 ? 1 : request.Procedural.heightPreference) *
                                ((1 - intensity * .25) * vertical + intensity * .25 * prior);
                        }
                        return weights;
                    };
                }
                else if (request.Procedural != null && request.Layer == CastleLayer.Architecture)
                    rules.WeightPolicy = (_, ids, neighbors, model, global) =>
                    {
                        var baseWeights = request.Algorithm == PCGAlgorithm.Hybrid && request.HybridIntensity > 0 ?
                            CastleHybridWeights.Blend(ids, neighbors, model, global, request.HybridIntensity) : global;
                        var weights = new double[global.Length];
                        foreach (int id in ids)
                            weights[id] = baseWeights[id] * (id == 0 ? 1 : request.Procedural.architectureDensity);
                        return weights;
                    };
                else if (request.Algorithm==PCGAlgorithm.Hybrid && request.HybridIntensity>0)
                    rules.WeightPolicy = (_,domain,neighbors,model,global) =>
                        CastleHybridWeights.Blend(domain,neighbors,model,global,request.HybridIntensity);
                int attempts=request.Algorithm==PCGAlgorithm.Markov ? request.MarkovAttempts : 1;
                for (int i=0;i<attempts;i++)
                {
                    result.Attempts++;
                    int seed=unchecked(request.Seed+i*7919);
                    var solved=request.Algorithm!=PCGAlgorithm.Markov
                        ? CastleWFCGenerator.Generate(projection.Work,domain.Learning,seed,request.MaxBacktracks,rules)
                        : CastleMarkovGenerator.Generate(projection.Work,domain.Learning,seed,rules);
                    result.Backtracks+=solved.Backtracks;
                    result.Fallbacks+=solved.Fallbacks;
                    result.Contradictions+=solved.Contradictions;
                    if (!solved.Success)
                    {
                        result.diagnostics.Add($"Attempt {i+1} seed {seed}: {solved.Message}");
                        continue;
                    }
                    if (!projection.Validate(solved.ResultMap,request.Algorithm,result)) continue;
                    var candidate=projection.Materialize(solved.ResultMap,result);
                    var errors=CastleDocumentValidation.Inspect(candidate,catalog).Where(x=>x.IsError).ToArray();
                    if (errors.Length>0)
                        throw new InvalidOperationException("Candidate data validation failed: " + string.Join("; ",errors.Select(e=>e.ToString())));
                    result.Candidate=candidate;
                    if (request.Procedural != null) RecordChanges(request.Source, candidate, result);
                    result.EffectiveSeed=seed;
                    result.diagnostics.Add($"Accepted for preview after {i+1} attempt(s); effective seed {seed}.");
                    break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException)
            {
                result.diagnostics.Add(ex.Message);
                if (ex is CastleSearchLimitException) result.Contradictions++;
            }
            finally { result.ElapsedMs=clock.Elapsed.TotalMilliseconds; }
            return result;
        }

        internal static void RecordChanges(CastleDocument source, CastleDocument candidate, CastleDocumentProposal result)
        {
            var before = source.Elements.ToDictionary(e => e.instanceId, StringComparer.Ordinal);
            var after = candidate.Elements.ToDictionary(e => e.instanceId, StringComparer.Ordinal);
            var cells = new HashSet<Vector3Int>();
            foreach (CastleLayer layer in Enum.GetValues(typeof(CastleLayer)))
            {
                var oldLayer = before.Values.Where(e => e.layer == layer).ToArray();
                var newLayer = after.Values.Where(e => e.layer == layer).ToArray();
                int removed = 0, added = 0, modified = 0, preserved = 0;
                foreach (var e in oldLayer)
                {
                    if (!after.TryGetValue(e.instanceId, out var now) || now.layer != layer) { removed++; cells.Add(e.cell); }
                    else if (!now.Equals(e)) { modified++; cells.Add(e.cell); cells.Add(now.cell); }
                    else preserved++;
                }
                foreach (var e in newLayer)
                    if (!before.TryGetValue(e.instanceId, out var old) || old.layer != layer) { added++; cells.Add(e.cell); }
                result.diagnostics.Add($"{layer}: +{added}, ~{modified}, -{removed}, ={preserved}.");
            }
            result.changedCells.Clear();
            result.changedCells.AddRange(cells.OrderBy(c => c.y).ThenBy(c => c.z).ThenBy(c => c.x));
            result.Distribution = candidate.Elements.GroupBy(e => e.state.ToString()).ToDictionary(g => g.Key, g => g.Count());
        }

        internal static void ValidateRequest(CastleGenerationRequest request,CWCatalog catalog)
        {
            var source=request.Source;
            if (request.Revision!=RevisionOf(source)) throw new InvalidOperationException("Generation request is stale.");
            if (!Enum.IsDefined(typeof(PCGAlgorithm),request.Algorithm) ||
                float.IsNaN(request.HybridIntensity) || request.HybridIntensity<0 || request.HybridIntensity>1 ||
                request.Level<0 || request.Level>=source.Levels ||
                request.MaxBacktracks<0 || request.MaxBacktracks>4096 ||
                request.MaxChecks<1 || request.MaxChecks>8000000 || request.MarkovAttempts<1 || request.MarkovAttempts>64 ||
                (long)source.Width*source.Depth>1024)
                throw new ArgumentException("Invalid algorithm, floor, dimensions or search budget.");
            if (request.Procedural is CastleProceduralSettings settings &&
                (!(settings.heightPreference >= 0 && settings.heightPreference <= 2) ||
                 !(settings.decorationDensity >= 0 && settings.decorationDensity <= 2) ||
                 !(settings.architectureDensity >= .1f && settings.architectureDensity <= 2) ||
                 settings.maximumUpperLevel < 0 || settings.maximumUpperLevel > 24))
                throw new ArgumentException("Invalid procedural height, density or floor limit.");
            if (request.WholeLayer==request.Region.HasValue)
                throw new ArgumentException("Choose an explicit whole-layer pass or one region.");
            if (request.Region is CastleRegion region &&
                (!source.Contains(region.Min)||!source.Contains(region.Max)||region.Min.y!=request.Level||region.Max.y!=request.Level))
                throw new ArgumentException("Region must lie in the authorized floor.");
            if (CastleDocumentValidation.Inspect(source,catalog).Any(i=>i.IsError))
                throw new ArgumentException("The source document contains invalid data.");
        }
    }
}
