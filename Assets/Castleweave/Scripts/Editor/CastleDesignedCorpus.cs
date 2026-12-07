using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEngine;

namespace CastlePCG.Editor
{
    public static class CastleDesignedCorpus
    {
        public const string Folder = "Assets/Castleweave/Data/Resources/Castleweave/Corpus";
        private static CWCatalog Catalog => CastleGenerationChecks.Catalog;

        public static void Export()
        {
            Directory.CreateDirectory(Folder);
            var examples = new[]
            {
                Design("H01_TowerKeep", 9, 9, 6, false, false, true, new[]{ 1, 2, 1, 2 }, 1),
                Design("H02_GrandFortress", 11, 10, 6, false, false, true, new[]{ 1, 4, 2, 3 }, 2),
                Design("H03_CourtyardCastle", 10, 9, 5, false, false, false, new[]{ 1, 1, 2, 2 }, 3),
                Design("H04_MedievalSettlement", 12, 10, 4, false, false, false, new[]{ 1, 1, 1, 2 }, 4),
                Design("H05_IrregularCastle", 12, 11, 6, true, false, true, new[]{ 2, 3, 1, 2 }, 5),
                Design("H06_GardenFortress", 12, 11, 5, false, false, false, new[]{ 1, 2, 1, 2 }, 6),
                Design("H07_MultipleGates", 11, 10, 5, false, true, false, new[]{ 2, 2, 3, 1 }, 7)
            };
            foreach (var doc in examples)
            {
                var errors = CastleDocumentValidation.Inspect(doc, Catalog).Where(i => i.IsError ||
                    i.Code is CastleIssueCode.IncompatiblePort or CastleIssueCode.PossibleMissingSupport).ToArray();
                if (errors.Length != 0) throw new InvalidOperationException(doc.Id + ": " + string.Join(" | ", errors.Select(e => e.ToString())));
            }
            foreach (var doc in examples)
            {
                File.WriteAllText($"{Folder}/{doc.Id}.castle.json", CastleDocumentJson.Save(doc));
                Debug.Log($"CW4H CORPUS {doc.Id}: {string.Join(", ", doc.Elements.GroupBy(e => e.layer).Select(g => g.Key + " " + g.Count()))}");
            }
            AssetDatabase.Refresh();
        }

        private static CastleDocument Design(string id, int width, int depth, int levels,
            bool notch, bool northGate, bool keep, int[] heights, int style)
        {
            var doc = new CastleDocument(id, width, depth, levels, new CWMetricGrid(4, 3), style);
            int left = 1, right = width - 2, bottom = 1, top = depth - 2, pathX = width / 2;
            var corners = new[] { (left, bottom), (right, bottom), (right, top), (left, top) };
            var route = notch ? new[] { (left, bottom), (right, bottom), (right, top - 3),
                (right - 3, top - 3), (right - 3, top), (left, top) } : corners;
            var wall = new HashSet<Vector3Int>();
            for (int i = 0; i < route.Length; i++)
            {
                var a = route[i]; var b = route[(i + 1) % route.Length];
                int length = Math.Abs(a.Item1 - b.Item1) + Math.Abs(a.Item2 - b.Item2);
                for (int k = 0; k < length; k++)
                    wall.Add(new Vector3Int(a.Item1 + Math.Sign(b.Item1 - a.Item1) * k, 0,
                        a.Item2 + Math.Sign(b.Item2 - a.Item2) * k));
            }
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                bool path = (northGate || style is 3 or 6) && x == pathX &&
                    (northGate || z < bottom);
                // Full-length paths cross two opposite gates. Other designs retain pavement-free courtyards.
                Add(doc, new Vector3Int(x, 0, z), CastleLayer.Ground,
                    path && northGate ? "SM_Terrain_StonePath" : "SM_Terrain_Grass", 0);
            }

            var towerSites = corners.Select(c => new Vector3Int(c.Item1, 0, c.Item2)).Where(wall.Contains).ToArray();
            foreach (var cell in wall.OrderBy(c => c.z).ThenBy(c => c.x))
            {
                int index = Array.IndexOf(towerSites, cell);
                if (index >= 0) { Tower(doc, cell, index % 2 == 0, heights[index], style + index); continue; }
                int mask = 0;
                for (int d = 0; d < 4; d++)
                    if (wall.Contains(cell + CastleConnectivity.Offset((CastleDirection)d))) mask |= 1 << d;
                if (cell.x == pathX && (cell.z == bottom || (northGate && cell.z == top)))
                {
                    Add(doc, cell, CastleLayer.Architecture, "SM_Wall_Arch");
                    continue;
                }
                var variants = new[] { "SM_Wall_Straight", "SM_Wall_Corner", "SM_Wall_End",
                    "SM_Wall_TJunction", "SM_Wall_CrossJunction" };
                var variant = variants.Select(name => Catalog.Require(name)).First(m => CastleLegacyVisualAdapter.TryRotation(m, mask, out _));
                CastleLegacyVisualAdapter.TryRotation(variant, mask, out int angle);
                Add(doc, cell, CastleLayer.Architecture, variant.id, angle);
            }

            if (keep) Tower(doc, new Vector3Int(pathX - 1, 0, depth / 2), style % 2 == 1, Math.Min(levels - 1, 4), style);
            var buildings = style switch
            {
                1 => new[] { new Vector3Int(6, 0, 5) },
                2 => new[] { new Vector3Int(3, 0, 3), new Vector3Int(7, 0, 5) },
                3 => new[] { new Vector3Int(3, 0, 3), new Vector3Int(7, 0, 5) },
                4 => new[] { new Vector3Int(3, 0, 3), new Vector3Int(5, 0, 3), new Vector3Int(8, 0, 3), new Vector3Int(7, 0, 6) },
                5 => new[] { new Vector3Int(3, 0, 3), new Vector3Int(8, 0, 3) },
                6 => new[] { new Vector3Int(3, 0, 3), new Vector3Int(8, 0, 7) },
                _ => new[] { new Vector3Int(3, 0, 3), new Vector3Int(7, 0, 6) }
            };
            for (int i = 0; i < buildings.Length; i++)
            {
                var cell = buildings[i];
                int angle = (i % 2) * 90;
                int height = (style + i) % 3 == 0 ? 1 : 2;
                Add(doc, cell, CastleLayer.Architecture, "SM_Building_Base", angle);
                for (int y = 1; y < height; y++) Add(doc, cell + Vector3Int.up * y, CastleLayer.Upper, "SM_Building_Upper", angle);
                Add(doc, cell + Vector3Int.up * height, CastleLayer.Crown, "SM_Roof_Gable", angle);
            }

            foreach (var site in CastleContextDecoration.Sites(doc, Catalog, levels - 1).ToArray())
            {
                int r = (site.Cell.x * 13 + site.Cell.z * 7 + site.Cell.y * 17 + style * 11 +
                    site.Key[site.Key.Length - 1]) & 255;
                string chosen = null;
                if (site.Key == "ground:0" && r % (style == 6 ? 3 : 5) == 0)
                    chosen = new[] { "SM_Nature_TreeBroad", "SM_Nature_TreeTall", "SM_Nature_Bush",
                        "SM_Nature_Rocks", "SM_Nature_FlowersGrass" }[(r / 5) % 5];
                else if (site.Key == "ground:1" && r % (style == 6 ? 3 : 7) == 0) chosen = "SM_Nature_FlowersGrass";
                else if (site.Key == "roof:chimney" && r % 2 == 0) chosen = "SM_Prop_Chimney";
                else if (site.Key.StartsWith("door:") && r % 5 == 0) chosen = "SM_Prop_WoodDoor";
                else if (site.Key.StartsWith("face:") && r % 5 == 0)
                    chosen = site.Host.state switch
                    {
                        CastleState.Tower => r % 2 == 0 ? "SM_Prop_RoundWindow" : "SM_Prop_Banner",
                        CastleState.Building => site.Host.cell.y > 0 && r % 4 == 0 ? "SM_Prop_Balcony" : "SM_Prop_ArchWindow",
                        CastleState.Gate => "SM_Prop_Lantern",
                        _ => r % 2 == 0 ? "SM_Prop_Banner" : "SM_Prop_Lantern"
                    };
                if (chosen != null) CastleContextDecoration.TryPlace(doc, Catalog, site, Catalog.Require(chosen));
            }
            return doc;
        }

        private static void Tower(CastleDocument doc, Vector3Int cell, bool square, int height, int accent)
        {
            string prefix = square ? "SM_Tower_Square" : "SM_Tower_Round";
            Add(doc, cell, CastleLayer.Architecture, prefix + "_Base");
            for (int y = 1; y < height; y++) Add(doc, cell + Vector3Int.up * y, CastleLayer.Upper, prefix + "_Middle");
            Add(doc, cell + Vector3Int.up * height, CastleLayer.Crown, accent % 2 == 0 ?
                (square ? "SM_Roof_Pyramid" : "SM_Roof_Cone") : prefix + "_Battlement");
        }

        private static void Add(CastleDocument doc, Vector3Int cell, CastleLayer layer, string id, int rotation = 0)
        {
            var module = Catalog.Require(id);
            doc.Add(new CastleElement
            {
                instanceId = $"{layer}-{cell.x}-{cell.y}-{cell.z}", cell = cell, layer = layer,
                state = CastleConnectivity.StateFor(module), family = module.family, assetId = id,
                rotation = rotation, visualHeight = cell.y * doc.Grid.floor
            }, Catalog);
        }
    }
}
