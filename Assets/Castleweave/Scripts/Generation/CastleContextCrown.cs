using System;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    internal static class CastleContextCrown
    {
        public static void Generate(CastleDocument doc, CWCatalog catalog, CastleLayerPatterns patterns,
            CastleGenerationRequest request, int minLevel, int maxLevel)
        {
            bool Editable(Vector3Int c) => c.y >= minLevel && c.y <= maxLevel && !doc.IsProtected(c) &&
                (request.Region is not CastleRegion r || c.x >= r.Min.x && c.x <= r.Max.x && c.z >= r.Min.z && c.z <= r.Max.z);
            var occupied = doc.Elements.Where(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown)
                .GroupBy(e => (e.cell.x, e.cell.z));
            var random = new System.Random(unchecked(request.Seed * 1879 + 415));
            foreach (var column in occupied.OrderBy(c => c.Key.z).ThenBy(c => c.Key.x).ToArray())
            {
                var stack = column.OrderByDescending(e => e.cell.y).ToArray();
                var top = stack[0];
                CastleElement? existing = null;
                if (top.layer == CastleLayer.Crown)
                {
                    if (!top.derived || !Editable(top.cell) || CastleContextGeometry.IsLocked(doc, top, request.RespectVariantPins) ||
                        doc.At(top.cell, CastleLayer.Detail).Any(e => e.hostId == top.instanceId) ||
                        stack.Length == 1 || stack[1].cell.y + 1 != top.cell.y) continue;
                    existing = top;
                    top = stack[1];
                }
                var cell = top.cell + Vector3Int.up;
                if (!doc.Contains(cell) || !Editable(cell) ||
                    (top.state is not (CastleState.Tower or CastleState.Building))) continue;
                var choices = catalog.modules.Where(m => m.prefab != null &&
                    (CastleConnectivity.StateFor(m) is CastleState.Roof or CastleState.Battlement) &&
                    CastleContextGeometry.Supports(top, m, CastleConnectivity.StateFor(m), catalog))
                    .OrderBy(m => m.id, StringComparer.Ordinal).ToList();
                while (choices.Count > 0)
                {
                    int index = CastleContextDecoration.WeightedIndex(choices.Select(m =>
                        patterns.Count("Crown", top.assetId, m.id)).ToArray(), random);
                    var module = choices[index];
                    choices.RemoveAt(index);
                    var crown = At(doc, cell, top.rotation, module);
                    var bounds = CastleContextGeometry.BoundsOf(doc, crown, module);
                    if (doc.Elements.Any(e => e.layer != CastleLayer.Ground && e.cell != top.cell && e.instanceId != existing?.instanceId &&
                        Math.Abs(e.cell.x - cell.x) <= 2 && Math.Abs(e.cell.z - cell.z) <= 2 &&
                        catalog.Find(e.assetId) is CWModule neighbor &&
                        CastleContextGeometry.Intersects(bounds, CastleContextGeometry.BoundsOf(doc, e, neighbor))))
                        continue;
                    if (existing is CastleElement previous)
                    {
                        crown.instanceId = previous.instanceId;
                        doc.Replace(previous.instanceId, crown, catalog);
                    }
                    else doc.Add(crown, catalog);
                    break;
                }
            }
        }

        public static CastleElement At(CastleDocument doc, Vector3Int cell, int rotation, CWModule module) => new CastleElement
        {
            instanceId = CastleContextGeometry.IdFor(doc, $"pcg-Crown-{cell.x}-{cell.y}-{cell.z}"),
            cell = cell, layer = CastleLayer.Crown, state = CastleConnectivity.StateFor(module), assetId = module.id,
            family = module.family, visualHeight = cell.y * doc.Grid.floor, derived = true,
            rotation = module.rotations.Contains(rotation) ? rotation : module.rotations[0]
        };
    }
}
