using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleGenerationExperiment
    {
        private static readonly PCGAlgorithm[] Algorithms={PCGAlgorithm.WFC,PCGAlgorithm.Markov};
        private const string ScenePath="Assets/Castleweave/Scenes/CW_GenerationValidation.unity";

        public static void Run()
        {
            var args=Environment.GetCommandLineArgs();
            int index=Array.IndexOf(args,"-cw-report");
            if(index<0 || index+1>=args.Length) throw new ArgumentException("Missing -cw-report directory.");
            var output=args[index+1];
            Directory.CreateDirectory(output);
            var catalog=CastleGenerationChecks.Catalog;
            var corpus=CastleGenerationChecks.Corpus();
            var initial=CastleGenerationChecks.Scenario(false);
            var regional=CastleGenerationChecks.Scenario(true);
            var results=new List<(int seed,PCGAlgorithm algorithm,CastleDocumentProposal result)>();
            foreach(int seed in CastleGenerationChecks.Seeds)
            foreach(var algorithm in Algorithms)
            {
                var result=CastleDocumentGenerator.Generate(CastleGenerationChecks.Request(initial,algorithm,seed,false),
                    catalog,corpus);
                results.Add((seed,algorithm,result));
                Debug.Log($"CW4B BENCH {algorithm} {seed} OK={result.Success} changed={result.ChangedCells.Count} " +
                    $"attempts={result.Attempts} {string.Join(" | ",result.Diagnostics.TakeLast(4))}");
            }
            var table=new StringBuilder("algorithm,seed,effective_seed,success,ms,editable,changed,contradictions,backtracks,fallbacks,attempts,geometry_violations,unobserved_transitions,inherited_issues,protected_unchanged,distribution,diagnostics\n");
            foreach(var row in results)
            {
                var r=row.result;
                table.AppendLine(string.Join(",",row.algorithm,row.seed,r.EffectiveSeed?.ToString() ?? "",
                    r.Success,r.ElapsedMs.ToString("F3",CultureInfo.InvariantCulture),r.EditableCells,r.ChangedCells.Count,
                    r.Contradictions,r.Backtracks,r.Fallbacks,r.Attempts,r.GeometryViolations,r.UnobservedTransitions,
                    r.InheritedIssues,r.Success ? FixedIntact(initial,r.Candidate).ToString() : "N/A",
                    Quote(r.Distribution==null ? "" : string.Join(" ",r.Distribution.OrderBy(p=>p.Key).Select(p=>$"{p.Key}={p.Value}"))),
                    Quote(string.Join(" | ",r.Diagnostics))));
            }
            File.WriteAllText(Path.Combine(output,"Comparison.csv"),table.ToString());
            ExportTraining(output,catalog,corpus);

            var common=results.GroupBy(r=>r.seed).FirstOrDefault(seed=>seed.All(r=>r.result.Success));
            var repair=CastleDocumentGenerator.Generate(CastleGenerationChecks.Request(regional,PCGAlgorithm.WFC,11,true),catalog,corpus);
            bool regionalFallback=common==null;
            var wfc=regionalFallback ? repair : common.Single(r=>r.algorithm==PCGAlgorithm.WFC).result;
            var markov=regionalFallback ? CastleDocumentGenerator.Generate(CastleGenerationChecks.Request(regional,
                PCGAlgorithm.Markov,11,true),catalog,corpus) : common.Single(r=>r.algorithm==PCGAlgorithm.Markov).result;
            if(!wfc.Success || !markov.Success || !repair.Success)
                throw new InvalidOperationException("No validated pair for the demo. Comparison.csv records attempted results.");
            var baseline=regionalFallback ? regional : initial;
            int commonSeed=common?.Key ?? 11;
            var generated=Path.Combine(output,"Generated");
            Directory.CreateDirectory(generated);
            File.WriteAllText(Path.Combine(generated,"Source.castle.json"),CastleDocumentJson.Save(baseline));
            File.WriteAllText(Path.Combine(generated,"WFC.castle.json"),CastleDocumentJson.Save(wfc.Candidate));
            File.WriteAllText(Path.Combine(generated,"Markov.castle.json"),CastleDocumentJson.Save(markov.Candidate));
            File.WriteAllText(Path.Combine(generated,"RegionalBefore.castle.json"),CastleDocumentJson.Save(regional));
            File.WriteAllText(Path.Combine(generated,"RegionalAfter.castle.json"),CastleDocumentJson.Save(repair.Candidate));
            File.WriteAllText(Path.Combine(output,"PreviewSource.txt"),
                $"Algorithm comparison seed: {commonSeed}. Scenario: {(regionalFallback ? "regional repair" : "initial anchored architecture")}.\n"+
                "Regional image seed: 11. Blue pins are protected towers. Amber marks the one authorized cell.");
            BuildScene(initial,regional,commonSeed,wfc.Candidate,markov.Candidate);
            if(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
            {
                Debug.LogWarning("CW4B no graphics device; scene and metrics are saved, screenshots unavailable.");
                return;
            }
            var previewDir=Path.Combine(output,"Preview");
            Directory.CreateDirectory(previewDir);
            bool asyncCompilation=ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation=false;
                Capture(previewDir,"01_Original",baseline,null,false);
                Capture(previewDir,"02_WFC",wfc.Candidate,null,false);
                Capture(previewDir,"03_Markov",markov.Candidate,null,false);
                Capture(previewDir,"04_Same_Seed",wfc.Candidate,markov.Candidate,false);
                Capture(previewDir,"05_Regional_Repair",regional,repair.Candidate,true);
                Capture(previewDir,"06_Protected_Before_After",baseline,wfc.Candidate,true,false);
            }
            finally { ShaderUtil.allowAsyncCompilation=asyncCompilation; }
            EditorSceneManager.OpenScene(ScenePath);
            Debug.Log($"CW4B DEMO COMPLETE seed {commonSeed}, regionalFallback={regionalFallback}.");
        }

        private static bool FixedIntact(CastleDocument a,CastleDocument b)
        {
            var fixedEntries=a.Elements.Where(e=>e.layer!=CastleLayer.Architecture || e.isProtected || a.IsProtected(e.cell)).ToArray();
            return fixedEntries.All(b.Elements.Contains) && a.ProtectedCells.SequenceEqual(b.ProtectedCells);
        }

        private static void ExportTraining(string output,CWCatalog catalog,CastleDocument[] documents)
        {
            var stateTable=new StringBuilder("layer,index,state,representative,count,probability\n");
            var pairTable=new StringBuilder("layer,direction,from,to,count,conditional,geometry\n");
            foreach(var layer in new[]{CastleLayer.Ground,CastleLayer.Architecture,CastleLayer.Upper})
            {
                var domain=CastleGenerationDomain.Train(catalog,documents,layer);
                var model=domain.Learning;
                for(int i=0;i<domain.States.Count;i++)
                {
                    var state=domain.States[i];
                    stateTable.AppendLine(string.Join(",",layer,i,state.Key,state.Module?.id ?? "",model.Frequencies[i],
                        model.GlobalProbability(i).ToString("R",CultureInfo.InvariantCulture)));
                    for(int d=0;d<4;d++)
                    for(int j=0;j<domain.States.Count;j++)
                        if(model.Counts[d,i,j]>0)
                            pairTable.AppendLine(string.Join(",",layer,(CastleDirection)d,i,j,model.Counts[d,i,j],
                                model.Weights[d,i,j].ToString("R",CultureInfo.InvariantCulture),domain.GeometryAllows(d,i,j)));
                }
            }
            File.WriteAllText(Path.Combine(output,"LearnedStates.csv"),stateTable.ToString());
            File.WriteAllText(Path.Combine(output,"LearnedTransitions.csv"),pairTable.ToString());
        }

        private static string Quote(string value)=>"\""+value.Replace("\"","\"\"")+"\"";

        private static void BuildScene(CastleDocument initial,CastleDocument regional,int seed,CastleDocument wfc,CastleDocument markov)
        {
            if(File.Exists(ScenePath)) return;
            var camera=Stage(true);
            var go=new GameObject("Castleweave Generation Lab");
            var component=go.AddComponent<CastleGenerationDemo>();
            var examples=new[]{"Castillo_Compacto","Castillo_Rectangular","Asentamiento_Amurallado"}
                .Select(n=>AssetDatabase.LoadAssetAtPath<TextAsset>($"{CastleGenerationChecks.Root}/Examples/Documents/{n}.castle.json"))
                .ToArray();
            component.Configure(CastleGenerationChecks.Catalog,examples,initial,regional,seed);
            var baked=new GameObject("__GenerationView");
            baked.transform.SetParent(go.transform,false);
            Place(wfc,"Saved WFC result",new Vector3(-13,0,0),baked.transform,false,false);
            Place(markov,"Saved Markov result",new Vector3(13,0,0),baked.transform,false,false);
            camera.name="Camera · Same seed";
            if(!EditorSceneManager.SaveScene(SceneManager.GetActiveScene(),ScenePath))
                throw new IOException("Could not save the generation validation scene.");
        }

        private static void Capture(string output,string name,CastleDocument first,CastleDocument second,
            bool showPins,bool showRegion=true)
        {
            var camera=Stage(second!=null);
            Place(first,"First document",second==null ? Vector3.zero : new Vector3(-13,0,0),null,showPins,showRegion);
            if(second!=null) Place(second,"Second document",new Vector3(13,0,0),null,showPins,showRegion);
            var target=RenderTexture.GetTemporary(1600,900,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            var previous=RenderTexture.active;
            var image=new Texture2D(1600,900,TextureFormat.RGB24,false);
            try
            {
                camera.aspect=16f/9;
                var request=new RenderPipeline.StandardRequest{destination=target};
                if(!RenderPipeline.SupportsRenderRequest(camera,request)) throw new InvalidOperationException("URP render unsupported.");
                if(name=="01_Original") RenderPipeline.SubmitRenderRequest(camera,request);
                RenderPipeline.SubmitRenderRequest(camera,request);
                RenderTexture.active=target;
                image.ReadPixels(new Rect(0,0,1600,900),0,0);
                image.Apply();
                File.WriteAllBytes(Path.Combine(output,name+".png"),image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(image);
            }
            Debug.Log("CW4B CAPTURE "+name);
        }

        private static Camera Stage(bool pair)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            RenderSettings.ambientMode=AmbientMode.Trilight;
            RenderSettings.ambientSkyColor=new Color(.64f,.69f,.73f);
            RenderSettings.ambientEquatorColor=new Color(.44f,.46f,.43f);
            RenderSettings.ambientGroundColor=new Color(.34f,.31f,.26f);
            var sun=new GameObject("Warm light").AddComponent<Light>();
            sun.type=LightType.Directional; sun.color=new Color(1,.89f,.74f); sun.intensity=1.25f;
            sun.shadows=LightShadows.Soft; sun.transform.rotation=Quaternion.Euler(49,-34,0);
            RenderSettings.sun=sun;
            var camera=new GameObject("Camera").AddComponent<Camera>();
            camera.gameObject.tag="MainCamera"; camera.orthographic=true;
            camera.orthographicSize=pair ? 17.2f : 12.3f;
            camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=new Color(.33f,.37f,.35f);
            var target=Vector3.up*1.6f;
            var offset=pair ? new Vector3(8,28,-37) : new Vector3(14,18,-23);
            camera.transform.SetPositionAndRotation(target+offset,Quaternion.LookRotation(-offset,Vector3.up));
            Slab(null,"Stage",new Vector3(0,-.45f,0),new Vector3(130,.3f,90),MaterialAt("CW_Stage"));
            return camera;
        }

        private static Material MaterialAt(string name)=>AssetDatabase.LoadAssetAtPath<Material>(
            $"Assets/Castleweave/Art/Materials/{name}.mat");

        private static void Place(CastleDocument document,string name,Vector3 offset,Transform parent,bool pins,bool region)
        {
            var root=CastleDocumentPresentation.Build(document,CastleGenerationChecks.Catalog).Instantiate(parent,name);
            root.transform.localPosition=offset;
            Slab(root.transform,"Earth plinth",new Vector3(0,-.32f,0),
                new Vector3(document.Width*4+.8f,.20f,document.Depth*4+.8f),MaterialAt("CW_DioramaEarth"));
            if(!pins) return;
            // Raised rings are placed just outside two protected towers and outside the one-cell repair.
            var marker=new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            marker.SetColor("_BaseColor",new Color(.21f,.71f,1f));
            foreach(var e in document.Elements.Where(e=>e.layer==CastleLayer.Architecture &&
                e.state==CastleState.Tower && e.isProtected && e.cell.z==document.Depth-1))
                Ring(root.transform,document.Position(e)+new Vector3(0,.08f,0),4.28f,marker);
            if(region)
            {
                var accent=new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                accent.SetColor("_BaseColor",new Color(1f,.65f,.19f));
                var a=document.Origin+document.Grid.At(2,0,document.Depth-1)+Vector3.up*.09f;
                Ring(root.transform,a,3.8f,accent);
            }
        }

        private static void Ring(Transform root,Vector3 at,float size,Material material)
        {
            foreach(float sign in new[]{-1f,1f})
            {
                Slab(root,"Diagnostic marker",at+Vector3.right*sign*size/2,new Vector3(.11f,.04f,size),material);
                Slab(root,"Diagnostic marker",at+Vector3.forward*sign*size/2,new Vector3(size,.04f,.11f),material);
            }
        }

        private static void Slab(Transform parent,string name,Vector3 position,Vector3 scale,Material material)
        {
            var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name=name; cube.transform.SetParent(parent,false);
            cube.transform.localPosition=position; cube.transform.localScale=scale;
            cube.GetComponent<MeshRenderer>().sharedMaterial=material;
            Object.DestroyImmediate(cube.GetComponent<BoxCollider>());
        }
    }
}
