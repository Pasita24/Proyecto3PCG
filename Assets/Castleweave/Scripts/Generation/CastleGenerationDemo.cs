using System;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    /// <summary>Minimal inspector commands for the phase 4B validation scene.</summary>
    public sealed class CastleGenerationDemo : MonoBehaviour
    {
        [SerializeField] private CWCatalog catalog;
        [SerializeField] private TextAsset[] corpus;
        [SerializeField, TextArea] private string confirmedJson;
        [SerializeField, TextArea] private string initialJson, regionalJson;
        [SerializeField] private int seed=11;
        [SerializeField, Range(0f,1f)] private float hybridIntensity=.65f;
        [SerializeField] private PCGAlgorithm algorithm=PCGAlgorithm.Hybrid;
        [SerializeField] private CastlePasses layers=CastlePasses.All;
        private CastleProposalSession session=new CastleProposalSession();

        public void Configure(CWCatalog assets,TextAsset[] examples,CastleDocument initial,CastleDocument regional,
            int seedValue)
        {
            catalog=assets; corpus=examples; seed=seedValue;
            initialJson=CastleDocumentJson.Save(initial);
            regionalJson=CastleDocumentJson.Save(regional);
            confirmedJson=initialJson;
        }

        [ContextMenu("Reset / Initial architecture")] public void ResetInitial() => ResetTo(initialJson);
        [ContextMenu("Reset / Regional gap")] public void ResetRegional() => ResetTo(regionalJson);
        [ContextMenu("Propose / WFC whole floor")] public void ProposeWfc() => Propose(PCGAlgorithm.WFC,false);
        [ContextMenu("Propose / Markov whole floor")] public void ProposeMarkov() => Propose(PCGAlgorithm.Markov,false);
        [ContextMenu("Propose / WFC region")] public void ProposeWfcRegion() => Propose(PCGAlgorithm.WFC,true);
        [ContextMenu("Propose / Markov region")] public void ProposeMarkovRegion() => Propose(PCGAlgorithm.Markov,true);

        [ContextMenu("Propose / Hybrid whole floor")] public void ProposeHybrid() => Propose(PCGAlgorithm.Hybrid,false);
        [ContextMenu("Propose / Hybrid region")] public void ProposeHybridRegion() => Propose(PCGAlgorithm.Hybrid,true);
        [ContextMenu("Propose / Coordinated from inspector")] public void ProposeLayers() => Submit(algorithm,false,true);
        [ContextMenu("Propose / Coordinated region from inspector")] public void ProposeLayerRegion() => Submit(algorithm,true,true);

        [ContextMenu("Accept proposal")]
        public void Accept()
        {
            try { confirmedJson=CastleDocumentJson.Save(session.Accept(Confirmed())); }
            catch(InvalidOperationException ex){ Debug.LogWarning(ex.Message,this); }
            Rebuild();
        }

        [ContextMenu("Reject proposal")]
        public void Reject() { session.Reject(); Rebuild(); }

        public CastleDocumentProposal Propose(PCGAlgorithm algorithm,bool regional) => Submit(algorithm,regional,false);

        private CastleDocumentProposal Submit(PCGAlgorithm mode,bool regional,bool coordinated)
        {
            var doc=Confirmed();
            var anchor=new Vector3Int(2,0,doc.Depth-1);
            var request=new CastleGenerationRequest(doc,mode,seed,CastleLayer.Architecture,0,
                regional ? new CastleRegion(anchor,anchor) : (CastleRegion?)null,!regional,
                hybridIntensity:hybridIntensity);
            var examples=corpus.Select(t=>CastleDocumentJson.Load(t.text,catalog));
            var result=coordinated ? session.ProposeCoordinated(request,catalog,examples,layers,doc.Levels-1) :
                session.Propose(request,catalog,examples);
            Rebuild();
            Debug.Log($"{mode}: {result.Success}, {result.ChangedCells.Count} changes. " +
                string.Join(" | ",result.Diagnostics),this);
            return result;
        }

        private void ResetTo(string json) { confirmedJson=json; session.Reject(); Rebuild(); }
        private CastleDocument Confirmed() => CastleDocumentJson.Load(confirmedJson,catalog);

        private void Rebuild()
        {
            var old=transform.Find("__GenerationView");
            if (old!=null)
            {
                old.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(old.gameObject); else DestroyImmediate(old.gameObject);
            }
            var root=new GameObject("__GenerationView");
            root.transform.SetParent(transform,false);
            var original=Confirmed();
            CastleDocumentPresentation.Build(original,catalog).Instantiate(root.transform,"Confirmed");
            if(session.Preview is CastleDocument preview)
                CastleDocumentPresentation.Build(preview,catalog).Instantiate(root.transform,"Candidate").transform.localPosition=
                    Vector3.right*(original.Width*original.Grid.horizontal+8);
        }
    }
}
