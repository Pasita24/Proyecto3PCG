using System;
using System.Collections.Generic;
using System.Linq;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public static class CastleDocumentPresentation
    {
        public static CWPresentation Build(CastleDocument document, CWCatalog catalog, GameObject legacyMoat = null)
            => Build(document, catalog, legacyMoat, out _);

        public static CWPresentation Build(CastleDocument document, CWCatalog catalog, GameObject legacyMoat,
            out IReadOnlyList<CastleIssue> diagnostics)
        {
            var issues = CastleDocumentValidation.Inspect(document, catalog).ToList();
            var result = new CWPresentation();
            if (!issues.Any(i => i.IsError))
            {
                foreach (var item in document.Elements)
                {
                    if (string.IsNullOrEmpty(item.assetId)) continue;
                    var module = catalog.Require(item.assetId);
                    if (module.prefab != null)
                        result.pieces.Add(new CWPlacement(module, item.layer.ToString(), document.Position(item), item.rotation));
                }
                AddLegacy(document, catalog, legacyMoat, result, issues);
            }
            result.diagnostics.AddRange(issues.Select(issue => issue.ToString()));
            diagnostics = issues.AsReadOnly();
            return result;
        }

        private static void AddLegacy(CastleDocument doc, CWCatalog catalog, GameObject moat, CWPresentation result,
            List<CastleIssue> issues)
        {
            var legacyItems = doc.Elements.Where(item => item.fromLegacy && string.IsNullOrEmpty(item.assetId)).ToArray();
            if (legacyItems.Length == 0) return;
            var map = CastleLegacyMigration.Empty(doc);
            var byCell = new Dictionary<Vector3Int, CastleElement>();
            foreach (var item in legacyItems)
            {
                var c = item.cell;
                if (byCell.ContainsKey(c))
                {
                    issues.Add(new CastleIssue(CastleIssueCode.LegacyUnrepresented, false,
                        "Legacy topology requires one source element per voxel.", c));
                    continue;
                }
                byCell.Add(c, item);
                map.SetCell(c.x,c.y,c.z,item.legacyId);
            }
            var adapter = new CastleLegacyVisualAdapter(catalog, doc.Grid, moat);
            var view = adapter.Build(map, presentationGround: false, onUnresolvedWall: (cell, mask) =>
                issues.Add(new CastleIssue(CastleIssueCode.LegacyWallWithoutPorts, false,
                    $"No WALL variant matches mask {mask}; original ID 1 retained.", cell)));
            foreach (var piece in view.pieces)
            {
                var cell = new Vector3Int(Mathf.FloorToInt(piece.position.x / doc.Grid.horizontal),
                    Mathf.RoundToInt((piece.position.y - (piece.id == "Legacy_Foso" ? .5f : 0)) / doc.Grid.floor),
                    Mathf.FloorToInt(piece.position.z / doc.Grid.horizontal));
                // The legacy view may decorate empty ground or generate crowns. The document owns those slots.
                if (piece.layer == "Crown" || !byCell.TryGetValue(cell, out var item)) continue;
                if ((piece.layer == "Ground" || piece.layer == "ElevatedGround") && item.layer != CastleLayer.Ground) continue;
                result.pieces.Add(piece.WithOffset(item.layer.ToString(), doc.Origin));
            }
            result.diagnostics.AddRange(view.diagnostics);
        }
    }
}
