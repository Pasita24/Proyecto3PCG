using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    [Flags]
    public enum CastlePasses
    {
        Ground=1, Architecture=2, Upper=4, Crown=8, Detail=16,
        All=Ground|Architecture|Upper|Crown|Detail
    }

    public static class CastleLayerCoordinator
    {
        public static CastleDocumentProposal Generate(CastleGenerationRequest request,CWCatalog catalog,
            IEnumerable<CastleDocument> corpus, CastlePasses passes,int lastLevel)
        {
            var clock=Stopwatch.StartNew();
            var result=new CastleDocumentProposal
                { Algorithm=request.Algorithm, Seed=request.Seed, SourceRevision=request.Revision };
            try
            {
                CastleDocumentGenerator.ValidateRequest(request,catalog);
                if (request.Level!=0 || lastLevel<0 || lastLevel>=request.Source.Levels || passes==0 ||
                    (passes & ~CastlePasses.All)!=0)
                    throw new ArgumentException("Coordinated bounds must start at ground and end in an existing level.");
                var examples=corpus.ToArray();
                var working=request.Source.DeepCopy();
                var patterns = request.Procedural == null ? null : request.DomainCache?.GetPatterns(catalog, examples) ??
                    new CastleLayerPatterns(examples, catalog);
                bool Execute(CastleLayer layer,int level,bool required)
                {
                    CastleRegion? region=null;
                    if(request.Region is CastleRegion bounds)
                        region=new CastleRegion(new Vector3Int(bounds.Min.x,level,bounds.Min.z),
                            new Vector3Int(bounds.Max.x,level,bounds.Max.z));
                    var stage=new CastleGenerationRequest(working,request.Algorithm,request.Seed,layer,level,
                        region,request.WholeLayer,request.MaxBacktracks,request.MaxChecks,request.MarkovAttempts,
                        request.HybridIntensity) { CoordinatedContext=true, DomainCache=request.DomainCache, RespectVariantPins=request.RespectVariantPins, Procedural=request.Procedural, Patterns=patterns };
                    var output=CastleDocumentGenerator.Generate(stage,catalog,examples);
                    result.Attempts+=output.Attempts;
                    result.Backtracks+=output.Backtracks;
                    result.Fallbacks+=output.Fallbacks;
                    result.Contradictions+=output.Contradictions;
                    result.InheritedIssues+=output.InheritedIssues;
                    if (output.Success)
                    {
                        working=output.Candidate;
                        result.EditableCells+=output.EditableCells;
                        result.UnobservedTransitions+=output.UnobservedTransitions;
                        Include(result,output.ChangedCells);
                        result.diagnostics.Add($"{layer} L{level}: {output.ChangedCells.Count} changes, seed {output.EffectiveSeed}, {output.ElapsedMs:F2} ms.");
                        return true;
                    }
                    result.diagnostics.Add($"{layer} L{level}: {(required ? "transaction aborted" : "existing content retained")} — " +
                        string.Join(" | ",output.Diagnostics));
                    if(required)
                    {
                        result.GeometryViolations=output.GeometryViolations;
                        result.changedCells.Clear();
                    }
                    return !required;
                }

                if((passes & CastlePasses.Ground)!=0 && !Execute(CastleLayer.Ground,0,true)) return result;
                if((passes & CastlePasses.Architecture)!=0 && !Execute(CastleLayer.Architecture,0,true)) return result;
                int upperLimit=(passes & CastlePasses.Crown)!=0 ? lastLevel-1 : lastLevel;
                if (request.Procedural != null) upperLimit = Math.Min(upperLimit, request.Procedural.maximumUpperLevel);
                if((passes & CastlePasses.Upper)!=0)
                    for(int level=1;level<=upperLimit;level++)
                        Execute(CastleLayer.Upper,level,false);
                if((passes & CastlePasses.Crown)!=0)
                {
                    var stageTimer = Stopwatch.StartNew();
                    if (patterns == null) AddCrowns(working,catalog,request.Region,lastLevel,result);
                    else CastleContextCrown.Generate(working, catalog, patterns, request, 1, lastLevel);
                    result.diagnostics.Add($"Crown: {stageTimer.Elapsed.TotalMilliseconds:F2} ms.");
                }
                if((passes & CastlePasses.Detail)!=0)
                {
                    var stageTimer = Stopwatch.StartNew();
                    if (patterns == null)
                        result.diagnostics.Add("Detail: existing items retained; no trained footprint/attachment model.");
                    else CastleContextDecoration.Generate(working, catalog, patterns, request, 0, lastLevel);
                    result.diagnostics.Add($"Detail: {stageTimer.Elapsed.TotalMilliseconds:F2} ms.");
                }
                if (patterns != null) CastleDocumentGenerator.RecordChanges(request.Source, working, result);
                result.Candidate=working;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                result.changedCells.Clear();
                result.diagnostics.Add(ex.Message);
            }
            finally { result.ElapsedMs=clock.Elapsed.TotalMilliseconds; }
            return result;
        }

        private static void Include(CastleDocumentProposal result,IEnumerable<Vector3Int> positions)
        {
            foreach(var cell in positions)
                if(!result.changedCells.Contains(cell)) result.changedCells.Add(cell);
        }

        private static void AddCrowns(CastleDocument doc,CWCatalog catalog,CastleRegion? region,
            int lastLevel,CastleDocumentProposal result)
        {
            int count=0;
            var ids=new HashSet<string>(doc.Elements.Select(e=>e.instanceId),StringComparer.Ordinal);
            var candidates=catalog.modules.Where(m=>m.prefab!=null && m.rotations.Contains(0) &&
                CastleConnectivity.StateFor(m) is CastleState.Roof or CastleState.Battlement)
                .OrderBy(m=>m.id,StringComparer.Ordinal).ToArray();
            var columns=doc.Elements.GroupBy(e=>(e.cell.x,e.cell.z)).Select(g=>g.ToArray()).ToArray();
            foreach(var column in columns)
            {
                var structures=column.Where(e=>e.layer is CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown)
                    .OrderByDescending(e=>e.cell.y).ToArray();
                if(structures.Length==0) continue;
                var top=structures[0];
                var cell=top.cell+Vector3Int.up;
                if(cell.y>lastLevel || !doc.Contains(cell) || doc.IsProtected(cell) ||
                    (region is CastleRegion r && (cell.x<r.Min.x || cell.x>r.Max.x || cell.z<r.Min.z || cell.z>r.Max.z)) ||
                    column.Any(e=>e.layer==CastleLayer.Detail && e.visualHeight>=cell.y*doc.Grid.floor)) continue;
                if(top.state is not (CastleState.Tower or CastleState.Building) || string.IsNullOrEmpty(top.assetId)) continue;
                string socket=catalog.Require(top.assetId).vertical.up;
                if(socket=="OPEN") continue;
                var module=candidates.FirstOrDefault(m=>m.vertical.down==socket);
                if(module==null)
                {
                    result.diagnostics.Add($"Crown {cell}: no prefab for {socket}; left empty.");
                    continue;
                }
                string id=$"pcg-Crown-{cell.x}-{cell.y}-{cell.z}";
                while(!ids.Add(id)) id+="-";
                doc.Add(new CastleElement
                {
                    instanceId=id,cell=cell,layer=CastleLayer.Crown,state=CastleConnectivity.StateFor(module),
                    assetId=module.id,family=module.family,visualHeight=cell.y*doc.Grid.floor
                },catalog);
                Include(result,new[]{cell});
                count++;
            }
            result.diagnostics.Add($"Crown: {count} new remates by exact STACK token (deterministic fallback).");
        }
    }
}
