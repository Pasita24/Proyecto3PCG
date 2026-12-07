using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    public enum CastleStyle { CompactCastle, GrandFortress, MedievalSettlement, CourtyardCastle, TowerKeep, Freeform }

    [Serializable]
    public sealed class CastleProceduralSettings
    {
        public CastleStyle style;
        [Range(0, 2)] public float heightPreference = 1;
        [Range(0, 2)] public float decorationDensity = 1;
        [Range(.1f, 2)] public float architectureDensity = 1;
        public int maximumUpperLevel = 4;

        public CastleProceduralSettings Copy() => (CastleProceduralSettings)MemberwiseClone();

        public static CastleProceduralSettings For(CastleStyle value) => value switch
        {
            CastleStyle.GrandFortress => new CastleProceduralSettings { style = value, heightPreference = 1.65f, architectureDensity = 1.25f, maximumUpperLevel = 5 },
            CastleStyle.MedievalSettlement => new CastleProceduralSettings { style = value, heightPreference = .58f, architectureDensity = 1.2f, decorationDensity = 1.25f, maximumUpperLevel = 2 },
            CastleStyle.CourtyardCastle => new CastleProceduralSettings { style = value, heightPreference = .85f, architectureDensity = .8f, decorationDensity = 1.5f, maximumUpperLevel = 3 },
            CastleStyle.TowerKeep => new CastleProceduralSettings { style = value, heightPreference = 1.9f, architectureDensity = .75f, decorationDensity = .65f, maximumUpperLevel = 5 },
            CastleStyle.Freeform => new CastleProceduralSettings { style = value, decorationDensity = .8f, maximumUpperLevel = 5 },
            _ => new CastleProceduralSettings { style = value, heightPreference = .78f, decorationDensity = .85f, maximumUpperLevel = 3 }
        };

        public float InitialHybrid => style switch
        {
            CastleStyle.GrandFortress => .8f, CastleStyle.CourtyardCastle => .55f,
            CastleStyle.TowerKeep => .75f, CastleStyle.Freeform => .35f, _ => .65f
        };

        public CastleProfile EvaluationProfile => style switch
        {
            CastleStyle.MedievalSettlement => CastleProfile.WalledSettlement,
            CastleStyle.CourtyardCastle => CastleProfile.Courtyard,
            CastleStyle.Freeform => CastleProfile.Free,
            _ => CastleProfile.Compact
        };
    }

    public static class CastleTrainingLibrary
    {
        public static CastleDocument[] Read(IEnumerable<TextAsset> historical, CWCatalog catalog, bool includeLocal = true)
        {
            var result = historical.Concat(Resources.LoadAll<TextAsset>("Castleweave/Corpus").OrderBy(t => t.name, StringComparer.Ordinal))
                .Where(t => t != null).Select(t => CastleDocumentJson.Load(t.text, catalog)).ToList();
            if (includeLocal && Directory.Exists(LocalPath))
                foreach (var file in Directory.GetFiles(LocalPath, "*.castle.json").OrderBy(p => p, StringComparer.Ordinal))
                    try { result.Add(CastleDocumentJson.Load(File.ReadAllText(file), catalog)); }
                    catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
                    { Debug.LogWarning("Ejemplo local omitido: " + Path.GetFileName(file) + " · " + ex.Message); }
            return result.GroupBy(d => d.Id, StringComparer.Ordinal).Select(g => g.First()).ToArray();
        }

        private static string LocalPath => Path.Combine(Application.persistentDataPath, "CastleweaveTraining");

        public static string SaveExample(CastleDocument source, CWCatalog catalog)
        {
            if (CastleDocumentValidation.Inspect(source, catalog).Any(i => i.IsError || i.Code is
                CastleIssueCode.IncompatiblePort or CastleIssueCode.PossibleMissingSupport) ||
                source.Elements.Any(e => string.IsNullOrEmpty(e.assetId) || (e.layer is CastleLayer.Upper or CastleLayer.Crown &&
                    !source.At(e.cell + Vector3Int.down).Any(b => CastleContextGeometry.Supports(b, e, catalog)))))
                throw new InvalidOperationException("Corrige la geometría y los soportes antes de añadir el mapa al corpus.");
            var key = Guid.NewGuid().ToString("N");
            var example = new CastleDocument("Local-" + key.Substring(0, 8), source.Width, source.Depth,
                source.Levels, source.Grid, source.Seed, source.Origin);
            foreach (var item in source.Elements)
            {
                var copy = item;
                copy.isProtected = false;
                example.Add(copy, catalog);
            }
            Directory.CreateDirectory(LocalPath);
            var temp = Path.Combine(LocalPath, key + ".tmp");
            File.WriteAllText(temp, CastleDocumentJson.Save(example));
            File.Move(temp, Path.Combine(LocalPath, key + ".castle.json"));
            return example.Id;
        }
    }

    internal sealed class CastleLayerPatterns
    {
        private readonly Dictionary<(string kind, string context), Dictionary<string, int>> counts =
            new Dictionary<(string kind, string context), Dictionary<string, int>>();

        public CastleLayerPatterns(IEnumerable<CastleDocument> corpus, CWCatalog catalog)
        {
            foreach (var doc in corpus)
            {
                var cells = doc.Elements.ToLookup(e => e.cell);
                foreach (var e in doc.Elements.Where(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper))
                {
                    var above = e.cell + Vector3Int.up;
                    if (!doc.Contains(above) || string.IsNullOrEmpty(e.assetId)) continue;
                    var top = cells[above].FirstOrDefault(t => t.layer is CastleLayer.Upper or CastleLayer.Crown);
                    Add("Upper", e.assetId, top.layer == CastleLayer.Upper && !string.IsNullOrEmpty(top.assetId) ? top.assetId : "");
                    if (top.layer == CastleLayer.Crown && !string.IsNullOrEmpty(top.assetId)) Add("Crown", e.assetId, top.assetId);
                }

                foreach (var site in CastleContextDecoration.Sites(doc, catalog, doc.Levels - 1))
                {
                    var hit = cells[site.Cell].FirstOrDefault(e => e.layer == CastleLayer.Detail && e.anchor == site.Key &&
                        (e.hostId ?? "") == (site.Host.instanceId ?? ""));
                    Add("Detail", site.Context, hit.assetId ?? "");
                }
            }
        }

        private void Add(string kind, string context, string value)
        {
            if (!counts.TryGetValue((kind, context), out var row))
                counts[(kind, context)] = row = new Dictionary<string, int>(StringComparer.Ordinal);
            row[value] = row.TryGetValue(value, out int n) ? n + 1 : 1;
        }

        public int Count(string kind, string context, string key) =>
            counts.TryGetValue((kind, context), out var row) && row.TryGetValue(key, out int n) ? n : 0;

        public double DetailRate(string context)
        {
            if (!counts.TryGetValue(("Detail", context), out var row)) return 0;
            int observed = row.Values.Sum();
            return 1 - Count("Detail", context, "") / (double)observed;
        }
    }
}
