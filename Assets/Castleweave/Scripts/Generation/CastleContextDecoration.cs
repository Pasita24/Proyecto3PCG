using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    public readonly struct CastleDecorationSite
    {
        public readonly Vector3Int Cell;
        public readonly CastleElement Host;
        public readonly string Key, Context;
        public readonly Vector3 Position;
        public readonly int Rotation;
        public CastleDecorationSite(Vector3Int cell, CastleElement host, string key, string context, Vector3 position, int rotation)
        {
            Cell = cell; Host = host; Key = key; Context = context; Position = position; Rotation = rotation;
        }
    }

    public static class CastleContextDecoration
    {
        private static readonly CastleDirection[] Directions = { CastleDirection.North, CastleDirection.East,
            CastleDirection.South, CastleDirection.West };

        public static IEnumerable<CastleDecorationSite> Sites(CastleDocument doc, CWCatalog catalog, int maxLevel)
        {
            var cells = doc.Elements.ToLookup(e => e.cell);
            bool Solid(Vector3Int cell) => cells[cell].Any(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown);
            foreach (var ground in doc.Elements.Where(e => e.layer == CastleLayer.Ground && e.cell.y == 0 &&
                e.state == CastleState.Grass).OrderBy(e => e.cell.z).ThenBy(e => e.cell.x))
            {
                var cell = ground.cell;
                if (Solid(cell)) continue;
                var neighbors = Directions.Select(d => (Cell: cell + CastleConnectivity.Offset(d), Dir: d)).ToArray();
                if (neighbors.Any(n => cells[n.Cell].Any(e => e.state == CastleState.Gate &&
                    (catalog.Find(e.assetId) is not CWModule gate ||
                    CastleConnectivity.Port(gate, CastleConnectivity.Opposite(n.Dir), e.rotation) != "WALL"))))
                    continue;
                string context = neighbors.Any(n => cells[n.Cell].Any(e => e.state == CastleState.Path)) ? "grass:path" :
                    neighbors.Any(n => Solid(n.Cell)) ? "grass:edge" : "grass:open";
                var p = doc.Position(ground);
                yield return new CastleDecorationSite(cell, default, "ground:0", context, p, 0);
                yield return new CastleDecorationSite(cell, default, "ground:1", "grass:small:" + context, p + new Vector3(1.24f, 0, .95f), 0);
            }

            foreach (var host in doc.Elements.Where(e => e.cell.y <= maxLevel &&
                e.layer is CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown)
                .OrderBy(e => e.cell.y).ThenBy(e => e.cell.z).ThenBy(e => e.cell.x))
            {
                if (catalog.Find(host.assetId) is not CWModule module) continue;
                var native = doc.Position(host);
                var bounds = CastleContextGeometry.BoundsOf(doc, host, module);
                if (host.assetId == "SM_Roof_Gable")
                {
                    yield return new CastleDecorationSite(host.cell, host, "roof:chimney", "roof:gable",
                        new Vector3(native.x, bounds.max.y - .48f, native.z), host.rotation);
                    continue;
                }
                if (host.state is not (CastleState.Building or CastleState.Tower or CastleState.Gate or CastleState.Wall)) continue;
                for (int n = 0; n < Directions.Length; n++)
                {
                    var direction = Directions[n];
                    var offset = CastleConnectivity.Offset(direction);
                    var neighbor = host.cell + offset;
                    if (Solid(neighbor)) continue;
                    int turn = (180 - n * 90 + 360) % 360;
                    var p = bounds.center + Vector3.Scale(offset, bounds.extents) + (Vector3)offset * .045f;
                    if (host.state == CastleState.Gate)
                    {
                        if (CastleConnectivity.Port(module, direction, host.rotation) == "WALL") continue;
                        p += Vector3.Cross(Vector3.up, offset) * 1.38f;
                    }
                    string role = host.state == CastleState.Building ? (host.cell.y > 0 ? "building:upper" : "building:base") :
                        host.state.ToString().ToLowerInvariant();
                    float height = host.state == CastleState.Gate ? 1.45f : host.cell.y > 0 ? .7f : 1.12f;
                    p.y = native.y + height;
                    yield return new CastleDecorationSite(host.cell, host, "face:" + n, "facade:" + role, p, turn);
                    if (host.state == CastleState.Building && host.cell.y == 0)
                    {
                        p.y = native.y;
                        yield return new CastleDecorationSite(host.cell, host, "door:" + n, "facade:door", p, turn);
                    }
                }
            }
        }

        public static bool TryPlace(CastleDocument doc, CWCatalog catalog, CastleDecorationSite site, CWModule module,
            bool derived = false)
        {
            if (!Allowed(site, module) || doc.IsProtected(site.Cell) || module.prefab == null ||
                !module.rotations.Contains(site.Rotation)) return false;
            var center = doc.Origin + doc.Grid.At(site.Cell.x, site.Cell.y, site.Cell.z);
            var item = new CastleElement
            {
                instanceId = CastleContextGeometry.IdFor(doc, $"detail-{site.Cell.x}-{site.Cell.y}-{site.Cell.z}-{site.Key}"),
                cell = site.Cell, state = CastleConnectivity.StateFor(module), family = module.family, assetId = module.id,
                layer = CastleLayer.Detail, rotation = site.Rotation, visualHeight = site.Position.y - doc.Origin.y,
                offset = new Vector2(site.Position.x - center.x, site.Position.z - center.z),
                hostId = site.Host.instanceId, anchor = site.Key, derived = derived
            };
            var bounds = CastleContextGeometry.BoundsOf(doc, item, module);
            if (item.state == CastleState.Nature)
            {
                float endX = doc.Origin.x + doc.Width * doc.Grid.horizontal;
                float endZ = doc.Origin.z + doc.Depth * doc.Grid.horizontal;
                if (bounds.min.x < doc.Origin.x || bounds.max.x > endX ||
                    bounds.min.z < doc.Origin.z || bounds.max.z > endZ) return false;
            }
            foreach (var e in doc.Elements)
            {
                if (e.instanceId == site.Host.instanceId || Math.Abs(e.cell.x - site.Cell.x) > 2 ||
                    Math.Abs(e.cell.z - site.Cell.z) > 2 || catalog.Find(e.assetId) is not CWModule obstacle) continue;
                if (e.layer == CastleLayer.Detail && e.cell == site.Cell && e.anchor == site.Key) return false;
                if (e.layer == CastleLayer.Ground)
                {
                    if (e.state != CastleState.Path || item.state != CastleState.Nature) continue;
                    var walkway = CastleContextGeometry.BoundsOf(doc, e, obstacle);
                    walkway.Expand(new Vector3(0, 3f, 0));
                    if (CastleContextGeometry.Intersects(bounds, walkway)) return false;
                    continue;
                }
                if (CastleContextGeometry.Intersects(bounds, CastleContextGeometry.BoundsOf(doc, e, obstacle))) return false;
            }
            doc.Add(item, catalog);
            return true;
        }

        private static bool Allowed(CastleDecorationSite site, CWModule module)
        {
            if (module == null) return false;
            if (site.Key == "ground:0") return module.family == "Nature";
            if (site.Key == "ground:1") return module.id == "SM_Nature_FlowersGrass";
            if (site.Key == "roof:chimney") return module.id == "SM_Prop_Chimney";
            if (site.Key.StartsWith("door:", StringComparison.Ordinal)) return module.id == "SM_Prop_WoodDoor";
            if (module.id is "SM_Prop_Banner" or "SM_Prop_Lantern") return true;
            if (module.id == "SM_Prop_RoundWindow") return site.Host.state == CastleState.Tower;
            if (module.id == "SM_Prop_ArchWindow") return site.Host.state == CastleState.Building;
            return module.id == "SM_Prop_Balcony" && site.Host.state == CastleState.Building && site.Host.layer == CastleLayer.Upper;
        }

        internal static void Generate(CastleDocument doc, CWCatalog catalog, CastleLayerPatterns patterns,
            CastleGenerationRequest request, int minLevel, int maxLevel)
        {
            bool Editable(Vector3Int c) => c.y >= minLevel && c.y <= maxLevel && !doc.IsProtected(c) &&
                (request.Region is not CastleRegion r || c.x >= r.Min.x && c.x <= r.Max.x && c.z >= r.Min.z && c.z <= r.Max.z);
            foreach (var item in doc.Elements.Where(e => e.layer == CastleLayer.Detail && e.derived &&
                Editable(e.cell) && !CastleContextGeometry.IsLocked(doc, e, request.RespectVariantPins)).ToArray())
                doc.Remove(item.instanceId);
            var modules = catalog.modules.Where(m => m.family is "Nature" or "Decoration")
                .OrderBy(m => m.id, StringComparer.Ordinal).ToArray();
            var random = new System.Random(unchecked(request.Seed * 7919 + 571));
            foreach (var site in Sites(doc, catalog, maxLevel).ToArray())
            {
                if (!Editable(site.Cell) || random.NextDouble() >= Math.Min(1, patterns.DetailRate(site.Context) *
                    request.Procedural.decorationDensity)) continue;
                var candidates = modules.Where(m => Allowed(site, m) && patterns.Count("Detail", site.Context, m.id) > 0)
                    .ToList();
                while (candidates.Count > 0)
                {
                    int index = WeightedIndex(candidates.Select(m => patterns.Count("Detail", site.Context, m.id)).ToArray(), random);
                    if (TryPlace(doc, catalog, site, candidates[index], true)) break;
                    candidates.RemoveAt(index);
                }
            }
        }

        internal static int WeightedIndex(int[] weights, System.Random random)
        {
            int total = weights.Sum();
            if (total == 0) return random.Next(weights.Length);
            int rank = random.Next(total);
            for (int i = 0; i < weights.Length; i++)
            {
                if (rank < weights[i]) return i;
                rank -= weights[i];
            }
            return weights.Length - 1;
        }
    }
}
