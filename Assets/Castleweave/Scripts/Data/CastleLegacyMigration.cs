using System;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public static class CastleLegacyMigration
    {
        public static CastleDocument FromLegacy(CastleMapData source, CWCatalog catalog, int seed,
            out CastleSelection selection, string id = "legacy")
        {
            if (source == null || !source.IsValid)
                throw new ArgumentException("A valid legacy map is required.", nameof(source));
            var grid = new CWMetricGrid(catalog.horizontalCellSize, catalog.floorHeight);
            var doc = new CastleDocument(id, source.width, source.depth, source.height, grid, seed);
            selection = new CastleSelection();
            var all = new CastleRegion(Vector3Int.zero, new Vector3Int(source.width-1, source.height-1, source.depth-1));
            foreach (var cell in all.Cells())
            {
                int tile = source.GetCell(cell.x, cell.y, cell.z);
                var region = new CastleRegion(cell, cell);
                if (tile != 0)
                    doc.Add(new CastleElement
                    {
                        instanceId = $"legacy-{cell.x}-{cell.y}-{cell.z}",
                        cell = cell, state = StateFor(tile), layer = LayerFor(tile, cell.y),
                        family = StateFor(tile).ToString(), visualHeight = cell.y * grid.floor,
                        fromLegacy = true, legacyId = tile
                    }, catalog);
                if (source.IsProtected(cell.x, cell.y, cell.z)) doc.Protect(region, true);
                if (source.IsSelected(cell.x, cell.y, cell.z)) selection.Set(doc, region, true);
            }
            return doc;
        }

        public static CastleMapData ToLegacy(CastleDocument doc, CastleSelection selection, out int seed)
        {
            if (doc == null || !doc.HasValidHeader()) throw new ArgumentException("Invalid castle document.");
            if (doc.Origin != Vector3.zero) throw new InvalidOperationException("Legacy maps cannot encode a translated origin.");
            var map = Empty(doc);
            foreach (var item in doc.Elements)
            {
                if (!item.fromLegacy || item.legacyId == 0 || StateFor(item.legacyId) != item.state ||
                    LayerFor(item.legacyId, item.cell.y) != item.layer || !string.IsNullOrEmpty(item.assetId) ||
                    item.rotation != 0 || item.offset != Vector2.zero || item.isProtected ||
                    item.family != item.state.ToString() ||
                    item.visualHeight != item.cell.y * doc.Grid.floor || !doc.Contains(item.cell))
                    throw new InvalidOperationException("Legacy cannot represent element " + item.instanceId);
                var c = item.cell;
                if (map.GetCell(c.x, c.y, c.z) != 0)
                    throw new InvalidOperationException("Legacy permits one element per voxel: " + c);
                map.SetCell(c.x, c.y, c.z, item.legacyId);
            }
            foreach (var c in doc.ProtectedCells) map.SetProtected(c.x, c.y, c.z, true);
            if (selection != null)
                foreach (var c in selection.Cells)
                {
                    if (!doc.Contains(c)) throw new InvalidOperationException("Selection is outside the document.");
                    map.SetSelected(c.x, c.y, c.z, true);
                }
            seed = doc.Seed;
            return map;
        }

        internal static CastleMapData Empty(CastleDocument doc)
        {
            int count = doc.Width * doc.Depth * doc.Levels;
            return new CastleMapData
            {
                width = doc.Width, depth = doc.Depth, height = doc.Levels,
                cells = new int[count], protectedCells = new bool[count], selectedRegion = new bool[count]
            };
        }

        internal static CastleState StateFor(int tile) => tile switch
        {
            1 => CastleState.Wall, 2 => CastleState.Tower, 3 => CastleState.LegacyGround,
            4 => CastleState.Gate, 5 => CastleState.Moat, _ => CastleState.UnknownLegacy
        };

        private static CastleLayer LayerFor(int tile, int level) => tile == 3 ? CastleLayer.Ground :
            level == 0 ? CastleLayer.Architecture : CastleLayer.Upper;
    }
}
