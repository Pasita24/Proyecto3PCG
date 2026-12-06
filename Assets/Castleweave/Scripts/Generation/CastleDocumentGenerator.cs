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
        internal bool CoordinatedContext { get; set; }
        internal CastleGenerationCache DomainCache { get; set; }
        internal bool RespectVariantPins { get; set; }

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
                var domain=request.DomainCache?.Get(catalog,corpus,request.Layer) ?? CastleGenerationDomain.Train(catalog,corpus,request.Layer);
                var projection=new CastleGenerationProjection(source,request,catalog,domain,result);
                var rules=new CastleSolverRules
                {
                    Geometry=domain.GeometryAllows, CellAllows=projection.Allows,
                    RemainingChecks=request.MaxChecks
                };
                if (request.Algorithm==PCGAlgorithm.Hybrid && request.HybridIntensity>0)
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
