using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleGenerationChecks
    {
        internal const string Root="Assets/Castleweave/Data";
        internal static readonly int[] Seeds={11,29,47,83,137};
        internal static CWCatalog Catalog => AssetDatabase.LoadAssetAtPath<CWCatalog>(Root+"/Catalog/CW_Catalog.asset");
        internal static CastleDocument[] Corpus() => new[] {"Castillo_Compacto","Castillo_Rectangular","Asentamiento_Amurallado"}
            .Select(name=>CastleDocumentJson.Load(AssetDatabase.LoadAssetAtPath<TextAsset>(
                $"{Root}/Examples/Documents/{name}.castle.json").text,Catalog)).ToArray();

        internal static CastleDocument Scenario(bool regional)
        {
            var doc=Corpus()[0].DeepCopy();
            foreach(var item in doc.Elements.Where(e=>e.layer==CastleLayer.Architecture).ToArray())
            {
                if(item.state!=CastleState.Wall) doc.ProtectElement(item.instanceId,true);
                else if(!regional || item.cell==new Vector3Int(2,0,doc.Depth-1)) doc.Remove(item.instanceId);
            }
            doc.Protect(new CastleRegion(Vector3Int.zero,Vector3Int.zero),true);
            return doc;
        }

        internal static CastleRegion RepairRegion(CastleDocument doc)
        {
            var cell=new Vector3Int(2,0,doc.Depth-1);
            return new CastleRegion(cell,cell);
        }

        internal static CastleGenerationRequest Request(CastleDocument doc,PCGAlgorithm algorithm,int seed,bool regional) =>
            new CastleGenerationRequest(doc,algorithm,seed,CastleLayer.Architecture,0,
                regional ? RepairRegion(doc) : (CastleRegion?)null,!regional);

        public static void Learning()
        {
            var corpus=Corpus();
            var ground=CastleGenerationDomain.Train(Catalog,corpus,CastleLayer.Ground);
            var wall=CastleGenerationDomain.Train(Catalog,corpus,CastleLayer.Architecture);
            var model=wall.Learning;
            Check(model.ExamplesUsed==12 && model.TotalSamples==380 && model.Frequencies[0]==120,"Architecture corpus counts.");
            Check(ground.Learning.TotalSamples==380 && ground.Learning.Frequencies[0]==0,"Ground corpus counts.");
            for(int d=0;d<6;d++)
            for(int a=0;a<model.TileCount;a++)
            {
                int row=0; double weight=0;
                for(int b=0;b<model.TileCount;b++)
                {
                    row+=model.Counts[d,a,b];
                    weight+=model.Weights[d,a,b];
                    Check(model.Counts[d,a,b]==model.Counts[CastleLearningModel.Opposite(d),b,a],"Reciprocal observations.");
                }
                Check(Math.Abs(weight-(row==0 ? 0 : 1))<1e-9,"Conditional normalization.");
            }
            var before=ground.Learning.Frequencies.Sum();
            var list=corpus[0].Elements.First(e=>e.layer==CastleLayer.Ground);
            corpus[0].Remove(list.instanceId);
            var updated=CastleGenerationDomain.Train(Catalog,corpus,CastleLayer.Ground);
            Check(before==updated.Learning.TotalSamples && updated.Learning.Frequencies[0]==4,"Learning must reflect edited examples.");
            Reject<ArgumentException>(()=>CastleGenerationDomain.Train(Catalog,new[]{corpus[0],corpus[0]},CastleLayer.Ground));
        }

        public static void WfcCore()
        {
            var palette=ScriptableObject.CreateInstance<TilePaletteSO>();
            var samples=new List<TrainingExampleSO>();
            try
            {
                for(int i=0;i<4;i++) palette.tiles.Add(new TileDefinition{id=i,tileName="Test "+i});
                int[] east={1,0,2,3}, north={0,2,1,3};
                for(int i=0;i<4;i++)
                {
                    samples.Add(Training(2,1,new[]{i,east[i]}));
                    samples.Add(Training(1,2,new[]{i,north[i]}));
                }
                var model=new CastleLearningModel();
                Check(model.Learn(palette,samples),"Core training.");
                var map=new CastleMapData{width=2,height=1,depth=2,cells=new int[4],protectedCells=new bool[4],
                    selectedRegion=new bool[4]};
                var solved=Enumerable.Range(0,50).Select(seed=>CastleWFCGenerator.Generate(map,model,seed,12))
                    .FirstOrDefault(a=>a.Success && a.Backtracks>0);
                Check(solved!=null && solved.ResultMap.cells.All(x=>x==3) && solved.Contradictions>0,
                    "Propagation/backtracking must reach the only commuting square.");
                var limited=CastleWFCGenerator.Generate(map,model,solved.SeedUsed,0);
                Check(!limited.Success && limited.Contradictions>0,"Backtracking limit.");
                var safe=CastleWFCGenerator.Generate(map,model,solved.SeedUsed,12);
                Check(safe.ResultMap.cells.SequenceEqual(solved.ResultMap.cells),"Core seed repeatability.");
                map.protectedCells[0]=true;
                Check(!CastleWFCGenerator.Generate(map,model,solved.SeedUsed,12).Success,"Fixed unsatisfiable corner.");
            }
            finally
            {
                foreach(var sample in samples) Object.DestroyImmediate(sample);
                Object.DestroyImmediate(palette);
            }
        }

        public static void DocumentAlgorithms()
        {
            var corpus=Corpus();
            foreach(var algorithm in new[]{PCGAlgorithm.WFC,PCGAlgorithm.Markov})
            {
                var source=Scenario(true);
                var before=CastleDocumentJson.Save(source);
                var first=CastleDocumentGenerator.Generate(Request(source,algorithm,11,true),Catalog,corpus);
                var second=CastleDocumentGenerator.Generate(Request(source,algorithm,11,true),Catalog,corpus);
                Check(first.Success && second.Success,string.Join(" | ",first.Diagnostics));
                Check(first.ChangedCells.Count==1 && first.ChangedCells.All(RepairRegion(source).Cells().Contains),
                    "Wrong authorized delta.");
                Check(CastleDocumentJson.Save(first.Candidate)==CastleDocumentJson.Save(second.Candidate) &&
                    CastleDocumentJson.Save(source)==before,"Seed or source preservation.");
                var kept=first.Candidate.Elements.Where(e=>!first.ChangedCells.Contains(e.cell) || e.layer!=CastleLayer.Architecture);
                Check(kept.SequenceEqual(source.Elements),"Exterior, locks, explicit geometry and other layers must survive.");
                Check(CastleDocumentJson.Save(CastleDocumentJson.Load(CastleDocumentJson.Save(first.Candidate),Catalog))==
                    CastleDocumentJson.Save(first.Candidate),"Procedural JSON fidelity.");
                var preview=CastleDocumentPresentation.Build(first.Candidate,Catalog);
                var root=preview.Instantiate(null,"Temporary procedural preview");
                Object.DestroyImmediate(root);
                Check(CastleDocumentJson.Save(source)==before && first.GeometryViolations==0,"View mutated the source.");

                var blank=new CastleDocument("blank",5,5,1,new CWMetricGrid(4,3));
                var fresh=CastleDocumentGenerator.Generate(new CastleGenerationRequest(blank,algorithm,29,CastleLayer.Ground,0,null,true),
                    Catalog,corpus);
                Check(fresh.Success && fresh.Candidate.Elements.Count==25,"Initial terrain failed: "+string.Join(" | ",fresh.Diagnostics));
            }
        }

        public static void MarkovFallback()
        {
            var example=new CastleDocument("single-grass",1,1,1,new CWMetricGrid(4,3));
            example.Add(new CastleElement {instanceId="grass",state=CastleState.Grass,layer=CastleLayer.Ground,
                family="Ground",assetId="SM_Terrain_Grass"},Catalog);
            var source=new CastleDocument("fallback-grid",2,2,1,new CWMetricGrid(4,3));
            var generated=CastleDocumentGenerator.Generate(new CastleGenerationRequest(source,PCGAlgorithm.Markov,5,
                CastleLayer.Ground,0,null,true),Catalog,new[]{example});
            Check(generated.Success && generated.Fallbacks>0 && generated.UnobservedTransitions==4 &&
                generated.GeometryViolations==0,"Markov must relax evidence but enforce geometry.");
            var wfc=CastleDocumentGenerator.Generate(new CastleGenerationRequest(source,PCGAlgorithm.WFC,5,
                CastleLayer.Ground,0,null,true),Catalog,new[]{example});
            Check(!wfc.Success && wfc.Contradictions>0,"WFC must enforce evidence.");
        }

        public static void ProposalsAndLocks()
        {
            var corpus=Corpus();
            var doc=Scenario(true);
            var baseline=CastleDocumentJson.Save(doc);
            var session=new CastleProposalSession();
            Check(session.Propose(Request(doc,PCGAlgorithm.WFC,11,true),Catalog,corpus).Success,"Initial proposal.");
            session.Reject();
            Check(session.Preview==null && CastleDocumentJson.Save(doc)==baseline,"Rejection.");
            session.Propose(Request(doc,PCGAlgorithm.WFC,11,true),Catalog,corpus);
            var accepted=session.Accept(doc);
            Check(session.Preview==null && accepted.Elements.Count==doc.Elements.Count+1,"Acceptance.");
            session.Propose(Request(doc,PCGAlgorithm.WFC,11,true),Catalog,corpus);
            doc.Protect(RepairRegion(doc),true);
            Reject<InvalidOperationException>(()=>session.Accept(doc));
            var invalid=session.Propose(Request(doc,PCGAlgorithm.Markov,11,true),Catalog,corpus);
            Check(!invalid.Success && invalid.EditableCells==0 && session.Preview==null,"Protected region must clear preview.");
            doc.Protect(new CastleRegion(Vector3Int.zero,new Vector3Int(doc.Width-1,0,doc.Depth-1)),true);
            Check(!session.Propose(Request(doc,PCGAlgorithm.Markov,11,false),Catalog,corpus).Success,"Fully locked document.");
            var missing=new CastleGenerationRequest(doc,PCGAlgorithm.WFC,11,CastleLayer.Architecture,0,null);
            Check(!CastleDocumentGenerator.Generate(missing,Catalog,corpus).Success,"Global operation requires explicit consent.");
        }

        public static void LegacyRepair()
        {
            var scene=SceneManager.GetSceneByPath("Assets/Proyecto3.unity");
            bool temporary=!scene.IsValid()||!scene.isLoaded;
            if(temporary) scene=EditorSceneManager.OpenScene("Assets/Proyecto3.unity",OpenSceneMode.Additive);
            try
            {
                var controller=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<CastleMapController>(true)).Single();
                var doc=CastleLegacyMigration.FromLegacy(controller.mapData,Catalog,controller.seed,out _);
                var before=CastleDocumentJson.Save(doc);
                var target=new Vector3Int(4,2,2);
                var region=new CastleRegion(target,target);
                var result=CastleDocumentGenerator.Generate(new CastleGenerationRequest(doc,PCGAlgorithm.WFC,11,CastleLayer.Upper,2,region),
                    Catalog,Corpus());
                Check(result.Success && result.ChangedCells.SequenceEqual(new[]{target}) &&
                    !result.Candidate.At(target,CastleLayer.Upper).Any(),string.Join(" | ",result.Diagnostics));
                CastleDocumentPresentation.Build(result.Candidate,Catalog,null,out var issues);
                Check(issues.Count(x=>x.Code==CastleIssueCode.LegacyWallWithoutPorts)==7 &&
                    CastleDocumentJson.Save(doc)==before,"Repair must preserve seven exterior issues and the original.");
            }
            finally { if(temporary) EditorSceneManager.CloseScene(scene,true); }
        }

        private static TrainingExampleSO Training(int x,int z,int[] data)
        {
            var sample=ScriptableObject.CreateInstance<TrainingExampleSO>();
            sample.width=x; sample.height=1; sample.depth=z; sample.grid=data;
            return sample;
        }

        internal static void Check(bool condition,string message)
        {
            if(!condition) throw new InvalidOperationException("CW4B: "+message);
        }
        private static void Reject<T>(Action action) where T:Exception
        {
            try {action();}
            catch(T){return;}
            throw new InvalidOperationException("CW4B expected "+typeof(T).Name);
        }
    }
}
