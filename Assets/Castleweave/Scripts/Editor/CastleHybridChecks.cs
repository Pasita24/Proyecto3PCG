using System;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEngine;
using Object=UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleHybridChecks
    {
        public static void ContextualWeights()
        {
            var domain=CastleGenerationDomain.Train(CastleGenerationChecks.Catalog,CastleGenerationChecks.Corpus(),CastleLayer.Architecture);
            var model=domain.Learning;
            int[] candidates=Enumerable.Range(0,model.TileCount).Where(i=>model.Frequencies[i]>0).Take(3).ToArray();
            var global=Enumerable.Range(0,model.TileCount).Select(model.GlobalProbability).ToArray();
            var baseline=CastleHybridWeights.Blend(candidates,Array.Empty<(int,int)>(),model,global,0);
            var context=(from direction in Enumerable.Range(0,4)
                from state in Enumerable.Range(0,model.TileCount)
                select new[]{(direction,state)}).First(neighbors=>
                    CastleHybridWeights.Blend(candidates,neighbors,model,global,1)
                        .Zip(baseline,(a,b)=>Math.Abs(a-b)).Sum()>.01);
            var weighted=CastleHybridWeights.Blend(candidates,context,model,global,1);
            var mid=CastleHybridWeights.Blend(candidates,context,model,global,.5f);
            Check(Math.Abs(weighted.Sum()-1)<1e-9 && weighted.Select((w,i)=>candidates.Contains(i)||w==0).All(x=>x),
                "Weights escaped the permitted domain.");
            Check(mid.Select((w,i)=>Math.Abs(w-(weighted[i]+baseline[i])*.5)).Sum()<1e-9,
                "Intensity must mix both normalized distributions.");
            var fallback=CastleHybridWeights.Blend(candidates,new[]{(4,candidates[0])},model,new double[model.TileCount],1);
            Check(candidates.All(i=>Math.Abs(fallback[i]-1.0/candidates.Length)<1e-9),"Zero mass must use uniform.");
        }

        public static void ThreeSeedComparison()
        {
            var catalog=CastleGenerationChecks.Catalog;
            var corpus=CastleGenerationChecks.Corpus();
            var source=CastleGenerationChecks.Scenario(false);
            foreach(int seed in new[]{11,29,47})
            {
                CastleDocumentProposal Solve(PCGAlgorithm mode,float intensity=.65f) =>
                    CastleDocumentGenerator.Generate(new CastleGenerationRequest(source,mode,seed,
                        CastleLayer.Architecture,0,null,true,hybridIntensity:intensity),catalog,corpus);
                var wfc=Solve(PCGAlgorithm.WFC);
                var markov=Solve(PCGAlgorithm.Markov);
                var hybrid=Solve(PCGAlgorithm.Hybrid);
                var zero=Solve(PCGAlgorithm.Hybrid,0);
                foreach(var r in new[]{wfc,markov,hybrid})
                {
                    string distribution=r.Distribution==null ? "-" : string.Join(",",r.Distribution.OrderBy(k=>k.Key).Select(k=>$"{k.Key}:{k.Value}"));
                    string revision=r.Success ? CastleDocumentGenerator.RevisionOf(r.Candidate).Substring(0,11) : "-";
                    Debug.Log($"CW4C | {seed} | {r.Algorithm} | {r.Success} | {r.Contradictions} | " +
                        $"{r.GeometryViolations} | {r.ChangedCells.Count} | {distribution} | {revision}");
                    Check(r.Success && r.GeometryViolations==0,string.Join(" | ",r.Diagnostics));
                }
                Check(hybrid.UnobservedTransitions==0,"Hybrid relaxed WFC constraints.");
                Check(zero.Success && CastleDocumentJson.Save(wfc.Candidate)==CastleDocumentJson.Save(zero.Candidate),
                    "Zero intensity must leave WFC sampling and ordering unchanged.");
                Check(CastleDocumentJson.Save(hybrid.Candidate)==CastleDocumentJson.Save(Solve(PCGAlgorithm.Hybrid).Candidate),
                    "Hybrid is not reproducible.");
            }
        }

        public static void CoordinatedDependencies()
        {
            var catalog=CastleGenerationChecks.Catalog;
            var corpus=CastleGenerationChecks.Corpus();
            // Use the observed 5x5 footprint; fixed grass on two edges bounds the path search.
            var doc=CastleGenerationChecks.Scenario(false);
            foreach (var grass in doc.Elements.Where(e=>e.layer==CastleLayer.Ground && e.state==CastleState.Grass &&
                         (e.cell.x==0 || e.cell.z==doc.Depth-1)).ToArray())
                doc.ProtectElement(grass.instanceId,true);
            var removedCrown=doc.Elements.First(e=>e.layer==CastleLayer.Crown && e.cell.y==doc.Levels-1);
            doc.Remove(removedCrown.instanceId);
            var request=new CastleGenerationRequest(doc,PCGAlgorithm.Hybrid,11,CastleLayer.Ground,0,null,true);
            var result=CastleLayerCoordinator.Generate(request,catalog,corpus,CastlePasses.All,2);
            Check(result.Success,string.Join(" | ",result.Diagnostics));
            var built=result.Candidate;
            Check(built.Elements.Count(e=>e.layer==CastleLayer.Ground)==25,"Required ground pass missing.");
            foreach(var upper in built.Elements.Where(e=>e.layer==CastleLayer.Upper))
                Check(built.At(upper.cell+Vector3Int.down).Any(e=>e.layer!=CastleLayer.Ground && e.layer!=CastleLayer.Detail &&
                    catalog.Require(e.assetId).vertical.up==catalog.Require(upper.assetId).vertical.down),"Unsupported upper floor.");
            var crowns=built.Elements.Where(e=>e.layer==CastleLayer.Crown).ToArray();
            Check(crowns.Any(e=>e.cell==removedCrown.cell),"Missing replacement crown.");
            foreach(var crown in crowns)
                Check(built.At(crown.cell+Vector3Int.down).Any(e=>!string.IsNullOrEmpty(e.assetId) &&
                    catalog.Require(e.assetId).vertical.up==catalog.Require(crown.assetId).vertical.down),"Wrong crown STACK token.");
            Check(built.Elements.Where(e=>e.layer==CastleLayer.Detail)
                .SequenceEqual(doc.Elements.Where(e=>e.layer==CastleLayer.Detail)),"Detail fallback changed a record.");
            var before=CastleDocumentJson.Save(built);
            var view=CastleDocumentPresentation.Build(built,catalog).Instantiate(null,"Hybrid coordinated validation");
            Object.DestroyImmediate(view);
            Check(before==CastleDocumentJson.Save(built),"Presentation changed the proposal.");
            foreach(var message in result.Diagnostics) Debug.Log("CW4C PASS | "+message);
        }

        public static void ProtectedRegionalRepair()
        {
            var catalog=CastleGenerationChecks.Catalog;
            var original=CastleGenerationChecks.Scenario(true);
            var region=CastleGenerationChecks.RepairRegion(original);
            var request=new CastleGenerationRequest(original,PCGAlgorithm.Hybrid,11,CastleLayer.Architecture,0,region);
            var session=new CastleProposalSession();
            var result=session.ProposeCoordinated(request,catalog,CastleGenerationChecks.Corpus(),CastlePasses.Architecture,0);
            Check(result.Success && result.ChangedCells.SequenceEqual(region.Cells()),string.Join(" | ",result.Diagnostics));
            Check(result.Candidate.Elements.Where(e=>e.cell!=region.Min||e.layer!=CastleLayer.Architecture)
                .SequenceEqual(original.Elements),"Protected elements, outside cells or other layers changed.");
            Check(result.Candidate.ProtectedCells.SequenceEqual(original.ProtectedCells),"Locks changed.");
            original.Protect(new CastleRegion(region.Min,region.Min),true);
            try
            {
                session.Accept(original);
                throw new Exception("Stale proposal accepted.");
            }
            catch(InvalidOperationException) { Check(session.Preview==null,"Stale preview survived."); }
        }

        public static void RequiredFailureRollsBack()
        {
            var catalog=CastleGenerationChecks.Catalog;
            var doc=new CastleDocument("empty",3,3,1,new CWMetricGrid(4,3),11);
            var groundOnly=new CastleDocument("grass-only",3,3,1,doc.Grid);
            foreach(var cell in new CastleRegion(Vector3Int.zero,new Vector3Int(2,0,2)).Cells())
                groundOnly.Add(Element("g-"+cell,"SM_Terrain_Grass",cell,CastleLayer.Ground,catalog),catalog);
            var before=CastleDocumentJson.Save(doc);
            var request=new CastleGenerationRequest(doc,PCGAlgorithm.Hybrid,11,CastleLayer.Ground,0,null,true);
            var session=new CastleProposalSession();
            var ground=session.ProposeCoordinated(request,catalog,new[]{groundOnly},CastlePasses.Ground,0);
            Check(ground.Success && session.Preview!=null,"Ground-only control failed.");
            var failure=session.ProposeCoordinated(request,catalog,new[]{groundOnly},CastlePasses.Ground|CastlePasses.Architecture,0);
            Check(!failure.Success && session.Preview==null && failure.ChangedCells.Count==0 &&
                failure.Diagnostics.Any(s=>s.StartsWith("Ground L0: 9 changes",StringComparison.Ordinal)) &&
                CastleDocumentJson.Save(doc)==before,"Failed required stage leaked ground edits or a preview.");
        }

        private static CastleElement Element(string id,string assetId,Vector3Int cell,CastleLayer layer,CWCatalog catalog)
        {
            var module=catalog.Require(assetId);
            return new CastleElement {instanceId=id,assetId=assetId,family=module.family,
                state=CastleConnectivity.StateFor(module),cell=cell,layer=layer};
        }

        private static void Check(bool condition,string message) => CastleGenerationChecks.Check(condition,"CW4C: "+message);
    }
}
