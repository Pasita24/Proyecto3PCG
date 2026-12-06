using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public sealed class CastleConstructionDocument : MonoBehaviour
    {
        [SerializeField] private CWCatalog catalog;
        [SerializeField] private TextAsset[] corpus;
        [SerializeField] private TextAsset example;
        [SerializeField, HideInInspector] private string documentJson;

        public CWCatalog Catalog => catalog;
        public TextAsset[] Corpus => corpus;
        public string Json => string.IsNullOrEmpty(documentJson) ? example?.text : documentJson;
        public CastleDocument Read() => CastleDocumentJson.Load(Json, catalog);
        public void Write(CastleDocument document) => documentJson = CastleDocumentJson.Save(document);

        public void Configure(CWCatalog assets, TextAsset[] examples)
        {
            catalog = assets;
            corpus = examples;
            example = examples.Length == 0 ? null : examples[0];
        }
    }
}

