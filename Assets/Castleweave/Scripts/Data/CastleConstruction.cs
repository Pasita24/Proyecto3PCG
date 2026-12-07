using System;
using System.Linq;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public static class CastleConstruction
    {
        public static bool TryPick(CastleDocument doc, Matrix4x4 worldToLocal, Ray worldRay, int level,
            out Vector3Int cell)
        {
            cell = default;
            var start = worldToLocal.MultiplyPoint3x4(worldRay.origin) - doc.Origin;
            var direction = worldToLocal.MultiplyVector(worldRay.direction);
            if (Mathf.Abs(direction.y) < .00001f) return false;
            float distance = (level * doc.Grid.floor - start.y) / direction.y;
            if (distance < 0) return false;
            var hit = start + direction * distance;
            cell = new Vector3Int(Mathf.FloorToInt(hit.x / doc.Grid.horizontal), level,
                Mathf.FloorToInt(hit.z / doc.Grid.horizontal));
            return doc.Contains(cell);
        }

        public static CastleDocument Edit(CastleDocument source, CWCatalog catalog, Vector3Int cell,
            CastleLayer layer, CWModule module, int rotation = 0, bool autoWall = false, bool requireVerticalPorts = false)
        {
            var doc = source.DeepCopy();
            if (doc.IsProtected(cell)) throw new InvalidOperationException("Celda protegida.");
            var existing = doc.At(cell, layer).ToArray();
            if (existing.Any(e => e.isProtected)) throw new InvalidOperationException("Elemento protegido.");

            foreach (var replaced in existing) EnsureNoAttachments(doc, replaced);
            CastleElement? crownToMove = null;
            if (layer == CastleLayer.Upper && module != null)
            {
                var cap = doc.At(cell, CastleLayer.Crown).SingleOrDefault();
                if (!string.IsNullOrEmpty(cap.instanceId))
                {
                    RequireMovableCrown(doc, cap);
                    doc.Remove(cap.instanceId);
                    crownToMove = cap;
                }
            }
            if (layer == CastleLayer.Upper && module == null && doc.Contains(cell + Vector3Int.up))
            {
                var cap = doc.At(cell + Vector3Int.up, CastleLayer.Crown).SingleOrDefault();
                if (!string.IsNullOrEmpty(cap.instanceId) && cap.derived)
                {
                    RequireMovableCrown(doc, cap);
                    doc.Remove(cap.instanceId);
                    crownToMove = cap;
                }
            }

            if (module == null)
            {
                if (existing.Length == 0) throw new InvalidOperationException("La capa activa está vacía.");
                foreach (var item in existing) doc.Remove(item.instanceId);
            }
            else
            {
                var item = new CastleElement
                {
                    instanceId = existing.Length == 0 ? Guid.NewGuid().ToString("N") : existing[0].instanceId,
                    cell = cell, layer = layer, assetId = module.id, family = module.family,
                    state = CastleConnectivity.StateFor(module), rotation = rotation,
                    visualHeight = cell.y * doc.Grid.floor, autoWall = autoWall, variantPinned = true
                };
                if (!Supported(doc, item, catalog, requireVerticalPorts)) throw new InvalidOperationException("Falta soporte en el piso inferior.");
                if (existing.Length == 0) doc.Add(item, catalog);
                else
                {
                    doc.Replace(item.instanceId, item, catalog);
                    foreach (var extra in existing.Skip(1)) doc.Remove(extra.instanceId);
                }
            }

            if (crownToMove is CastleElement moved)
            {
                moved.cell = module == null ? cell : cell + Vector3Int.up;
                if (!doc.Contains(moved.cell) || doc.IsProtected(moved.cell) ||
                    !Supported(doc, moved, catalog, true))
                    throw new InvalidOperationException("El remate derivado no tiene un destino compatible.");
                moved.visualHeight = moved.cell.y * doc.Grid.floor;
                var crownModule = catalog.Require(moved.assetId);
                var bounds = CastleContextGeometry.BoundsOf(doc, moved, crownModule);
                if (doc.Elements.Any(e => e.layer != CastleLayer.Ground && e.cell != moved.cell + Vector3Int.down &&
                    Math.Abs(e.cell.x - moved.cell.x) <= 2 && Math.Abs(e.cell.z - moved.cell.z) <= 2 &&
                    catalog.Find(e.assetId) is CWModule obstacle &&
                    CastleContextGeometry.Intersects(bounds, CastleContextGeometry.BoundsOf(doc, e, obstacle))))
                    throw new InvalidOperationException("El remate derivado interseca otra pieza en su destino.");
                doc.Add(moved, catalog);
            }
            FinishEdit(source, doc, catalog, cell, requireVerticalPorts);
            return doc;
        }

        public static CastleDocument Rotate(CastleDocument source, CWCatalog catalog, Vector3Int cell,
            CastleLayer layer, string instanceId, bool requireVerticalPorts = false)
        {
            var item = source.At(cell, layer).LastOrDefault(e => e.instanceId == instanceId);
            if (string.IsNullOrEmpty(item.instanceId) || string.IsNullOrEmpty(item.assetId))
                throw new InvalidOperationException("No hay pieza con variante para girar.");
            var module = catalog.Require(item.assetId);
            EnsureNoAttachments(source, item);
            var rotations = module.rotations.OrderBy(angle => angle).ToArray();
            if (rotations.Length <= 1) throw new InvalidOperationException("La pieza no tiene giros alternativos.");
            item.rotation = rotations[(Array.IndexOf(rotations, item.rotation) + 1) % rotations.Length];
            item.autoWall = false;
            item.variantPinned = true;
            var copy = source.DeepCopy();
            copy.Replace(item.instanceId, item, catalog);
            if (!Supported(copy, item, catalog, requireVerticalPorts))
                throw new InvalidOperationException("El giro no conserva el soporte.");
            FinishEdit(source, copy, catalog, cell, requireVerticalPorts);
            return copy;
        }

        private static void EnsureNoAttachments(CastleDocument doc, CastleElement host)
        {
            if (doc.At(host.cell, CastleLayer.Detail).Any(e => e.hostId == host.instanceId))
                throw new InvalidOperationException("Quita los accesorios vinculados antes de modificar su anfitrión.");
        }

        private static void RequireMovableCrown(CastleDocument doc, CastleElement crown)
        {
            if (!crown.derived || CastleContextGeometry.IsLocked(doc, crown, true))
                throw new InvalidOperationException("El remate manual o fijado ocupa ese nivel.");
            EnsureNoAttachments(doc, crown);
        }

        private static void FinishEdit(CastleDocument source, CastleDocument doc, CWCatalog catalog, Vector3Int cell,
            bool requireVerticalPorts)
        {
            var above = cell + Vector3Int.up;
            if (doc.Contains(above) && doc.At(above).Any(item =>
                Supported(source, item, catalog, requireVerticalPorts) && !Supported(doc, item, catalog, requireVerticalPorts)))
                throw new InvalidOperationException("La operación dejaría una pieza superior sin soporte.");

            Adapt(doc, catalog, cell);
            for (int d = 0; d < 4; d++)
                if (doc.TryNeighbor(cell, (CastleDirection)d, out var neighbor))
                    Adapt(doc, catalog, neighbor);
        }

        public static CastleDocument SetProtection(CastleDocument source, CastleRegion region, bool protect)
        {
            var copy = source.DeepCopy();
            copy.Protect(region, protect);
            if (!protect)
                foreach (var item in copy.Elements.Where(e => e.isProtected && e.cell.x >= region.Min.x &&
                    e.cell.x <= region.Max.x && e.cell.y >= region.Min.y && e.cell.y <= region.Max.y &&
                    e.cell.z >= region.Min.z && e.cell.z <= region.Max.z).ToArray())
                    copy.ProtectElement(item.instanceId, false);
            return copy;
        }

        private static bool Supported(CastleDocument doc, CastleElement item, CWCatalog catalog, bool strict)
        {
            if (item.layer == CastleLayer.Detail) return true;
            if (item.cell.y == 0)
                return !strict || item.layer is not (CastleLayer.Upper or CastleLayer.Crown);
            if (!strict)
                return doc.At(item.cell + Vector3Int.down).Any(b => CastleConnectivity.Supports(b.state));
            if (item.layer == CastleLayer.Ground) return false;
            return doc.At(item.cell + Vector3Int.down).Any(b => CastleContextGeometry.Supports(b, item, catalog));
        }

        private static void Adapt(CastleDocument doc, CWCatalog catalog, Vector3Int cell)
        {
            if (doc.IsProtected(cell)) return;
            foreach (var wall in doc.At(cell).Where(e => e.state == CastleState.Wall && e.autoWall && !e.isProtected &&
                !doc.At(cell, CastleLayer.Detail).Any(detail => detail.hostId == e.instanceId)).ToArray())
            {
                int mask = 0;
                for (int d = 0; d < 4; d++)
                {
                    var direction = (CastleDirection)d;
                    if (!doc.TryNeighbor(cell, direction, out var neighbor)) continue;
                    if (doc.At(neighbor).Any(e => e.state == CastleState.Wall && e.autoWall && !e.isProtected &&
                        !doc.IsProtected(neighbor) ||
                        (e.state is CastleState.Wall or CastleState.Gate or CastleState.Tower) &&
                        catalog.Find(e.assetId) is CWModule other &&
                        CastleConnectivity.Port(other, CastleConnectivity.Opposite(direction), e.rotation) == "WALL"))
                        mask |= 1 << d;
                }
                // The kit has no zero-port wall. Keep the visible piece when it is isolated.
                if (mask == 0) continue;
                foreach (var variant in catalog.modules.Where(m => CastleConnectivity.StateFor(m) == CastleState.Wall &&
                    m.id != "SM_Wall_Window"))
                {
                    if (!CastleLegacyVisualAdapter.TryRotation(variant, mask, out int rotation)) continue;
                    if (wall.assetId == variant.id && wall.rotation == rotation) break;
                    var updated = wall;
                    updated.assetId = variant.id;
                    updated.rotation = rotation;
                    doc.Replace(wall.instanceId, updated, catalog);
                    break;
                }
            }
        }
    }
}
