using System;
using System.Collections.Generic;
using System.Linq;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public enum CastleLayer { Ground, Architecture, Upper, Crown, Detail }
    public enum CastleState
    {
        Grass, Path, Wall, Tower, Gate, Building, Roof, Battlement, Prop, Nature,
        LegacyGround, Moat, UnknownLegacy
    }

    [Serializable]
    public struct CastleElement
    {
        public string instanceId;
        public CastleState state;
        public string assetId;
        public string family;
        public Vector3Int cell; // X/Z anchor and Y logical level.
        public CastleLayer layer;
        public int rotation; // Blender degrees. Positive quarter turn sends east to north.
        public float visualHeight; // Metres above the document origin.
        public Vector2 offset; // Metres in Unity X/Z.
        public bool isProtected;
        public bool variantPinned; // Explicit manual placement, preserved by optimization.
        public bool autoWall; // Opt in to local variant adaptation.
        public bool derived;
        public string hostId;
        public string anchor;
        public bool fromLegacy;
        public int legacyId;
    }

    [Serializable]
    public sealed class CastleDocument
    {
        public const int CurrentVersion = 1;

        [SerializeField] private int version;
        [SerializeField] private string documentId;
        [SerializeField] private int width, depth, levels, seed;
        [SerializeField] private CWMetricGrid grid;
        [SerializeField] private Vector3 origin;
        [SerializeField] private List<CastleElement> elements;
        [SerializeField] private List<Vector3Int> protectedCells;

        public int Version => version;
        public string Id => documentId;
        public int Width => width;
        public int Depth => depth;
        public int Levels => levels;
        public int Seed => seed;
        public CWMetricGrid Grid => grid;
        public Vector3 Origin => origin;
        public IReadOnlyList<CastleElement> Elements => elements.AsReadOnly();
        public IReadOnlyList<Vector3Int> ProtectedCells => protectedCells.AsReadOnly();

        public CastleDocument(string id, int width, int depth, int levels, CWMetricGrid grid, int seed = 0,
            Vector3 origin = default)
        {
            version = CurrentVersion;
            documentId = id;
            this.width = width;
            this.depth = depth;
            this.levels = levels;
            this.grid = grid;
            this.seed = seed;
            this.origin = origin;
            elements = new List<CastleElement>();
            protectedCells = new List<Vector3Int>();
            if (!HasValidHeader()) throw new ArgumentException("Invalid document ID, dimensions, grid or origin.");
        }

        internal bool HasValidHeader() => version == CurrentVersion && !string.IsNullOrWhiteSpace(documentId) &&
            width > 0 && depth > 0 && levels > 0 && (long)width * depth <= int.MaxValue / levels &&
            Finite(grid.horizontal) && grid.horizontal > 0 && Finite(grid.floor) && grid.floor > 0 &&
            Finite(origin.x) && Finite(origin.y) && Finite(origin.z) && elements != null && protectedCells != null;

        internal static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        public bool Contains(Vector3Int cell) => cell.x >= 0 && cell.x < width && cell.z >= 0 &&
            cell.z < depth && cell.y >= 0 && cell.y < levels;

        public int ColumnIndex(int x, int z)
        {
            RequireCell(new Vector3Int(x, 0, z));
            return z * width + x;
        }

        public IEnumerable<CastleElement> Column(int x, int z)
        {
            ColumnIndex(x, z);
            return elements.Where(item => item.cell.x == x && item.cell.z == z);
        }

        public IEnumerable<CastleElement> At(Vector3Int cell, CastleLayer? layer = null)
        {
            RequireCell(cell);
            return elements.Where(item => item.cell == cell && (!layer.HasValue || item.layer == layer.Value));
        }

        public bool IsOccupied(Vector3Int cell, CastleLayer layer)
        {
            RequireCell(cell);
            return elements.Any(item => item.cell == cell &&
                (layer == CastleLayer.Detail ? item.layer == layer : SameSlot(item.layer, layer)));
        }

        public bool TryNeighbor(Vector3Int cell, CastleDirection direction, out Vector3Int neighbor)
        {
            RequireCell(cell);
            neighbor = cell + CastleConnectivity.Offset(direction);
            return Contains(neighbor);
        }

        public bool IsProtected(Vector3Int cell)
        {
            RequireCell(cell);
            return protectedCells.Contains(cell);
        }

        public void Protect(CastleRegion region, bool value)
        {
            RequireCell(region.Min);
            RequireCell(region.Max);
            foreach (var cell in region.Cells())
            {
                if (value && !protectedCells.Contains(cell)) protectedCells.Add(cell);
                if (!value) protectedCells.Remove(cell);
            }
        }

        public void ProtectElement(string instanceId, bool value)
        {
            int index = Find(instanceId);
            var item = elements[index];
            item.isProtected = value;
            elements[index] = item;
        }

        public void Add(CastleElement item, CWCatalog catalog)
        {
            RequireEditable(item.cell);
            CheckInsert(item, catalog, -1);
            elements.Add(item);
        }

        public void Replace(string instanceId, CastleElement replacement, CWCatalog catalog)
        {
            int index = Find(instanceId);
            RequireUnlocked(elements[index]);
            RequireEditable(replacement.cell);
            if (replacement.instanceId != instanceId)
                throw new ArgumentException("Replacement must retain the instance ID.");
            CheckInsert(replacement, catalog, index);
            elements[index] = replacement;
        }

        public void Remove(string instanceId)
        {
            int index = Find(instanceId);
            RequireUnlocked(elements[index]);
            elements.RemoveAt(index);
        }

        public CastleDocument DeepCopy()
        {
            var copy = new CastleDocument(documentId, width, depth, levels, grid, seed, origin);
            copy.elements.AddRange(elements);
            copy.protectedCells.AddRange(protectedCells);
            return copy;
        }

        public Vector3 Position(CastleElement item)
        {
            RequireCell(item.cell);
            var position = origin + grid.At(item.cell.x, item.cell.y, item.cell.z);
            return new Vector3(position.x + item.offset.x, origin.y + item.visualHeight, position.z + item.offset.y);
        }

        internal static bool SameSlot(CastleLayer a, CastleLayer b) =>
            a == CastleLayer.Ground ? b == CastleLayer.Ground :
            a != CastleLayer.Detail && b != CastleLayer.Detail && b != CastleLayer.Ground;

        private void CheckInsert(CastleElement item, CWCatalog catalog, int replaced)
        {
            var issue = CastleDocumentValidation.CheckElement(this, item, catalog).FirstOrDefault(x => x.IsError);
            if (issue != null) throw new ArgumentException(issue.ToString());
            for (int i = 0; i < elements.Count; i++)
            {
                if (i == replaced) continue;
                var existing = elements[i];
                if (existing.instanceId == item.instanceId)
                    throw new InvalidOperationException("Duplicate element ID: " + item.instanceId);
                if (existing.cell == item.cell && SameSlot(existing.layer, item.layer))
                    throw new InvalidOperationException("Occupied slot at " + item.cell);
            }
        }

        private int Find(string id)
        {
            int index = elements.FindIndex(item => item.instanceId == id);
            return index >= 0 ? index : throw new KeyNotFoundException("Unknown element instance: " + id);
        }

        private void RequireUnlocked(CastleElement item)
        {
            RequireEditable(item.cell);
            if (item.isProtected) throw new InvalidOperationException("Protected element: " + item.instanceId);
        }

        private void RequireEditable(Vector3Int cell)
        {
            if (IsProtected(cell)) throw new InvalidOperationException("Protected cell: " + cell);
        }

        private void RequireCell(Vector3Int cell)
        {
            if (!Contains(cell)) throw new ArgumentOutOfRangeException(nameof(cell), cell, "Cell outside the document.");
        }
    }

    public readonly struct CastleRegion
    {
        public Vector3Int Min { get; }
        public Vector3Int Max { get; }

        public CastleRegion(Vector3Int a, Vector3Int b)
        {
            Min = Vector3Int.Min(a, b);
            Max = Vector3Int.Max(a, b);
        }

        public IEnumerable<Vector3Int> Cells()
        {
            for (int y = Min.y; y <= Max.y; y++)
            for (int z = Min.z; z <= Max.z; z++)
            for (int x = Min.x; x <= Max.x; x++)
                yield return new Vector3Int(x, y, z);
        }
    }

    /// <summary>Session state. The persistent document JSON never includes selections.</summary>
    public sealed class CastleSelection
    {
        private readonly HashSet<Vector3Int> selected = new HashSet<Vector3Int>();
        public IEnumerable<Vector3Int> Cells => selected.Where(_ => true);
        public bool Contains(Vector3Int cell) => selected.Contains(cell);
        public void Set(CastleDocument document, CastleRegion region, bool value)
        {
            if (!document.Contains(region.Min) || !document.Contains(region.Max))
                throw new ArgumentOutOfRangeException(nameof(region));
            foreach (var cell in region.Cells())
                if (value) selected.Add(cell);
                else selected.Remove(cell);
        }
    }
}
