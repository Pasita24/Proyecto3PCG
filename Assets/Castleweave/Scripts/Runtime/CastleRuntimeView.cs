using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace CastlePCG.Runtime
{
    public sealed class CastleRuntimeView : IDisposable
    {
        private readonly Transform root, models;
        private readonly CWCatalog catalog;
        private sealed class PlacementComparer : IEqualityComparer<CWPlacement>
        {
            public bool Equals(CWPlacement a, CWPlacement b) => a.Equals(b);
            public int GetHashCode(CWPlacement piece) => HashCode.Combine(piece.id, piece.layer, piece.position, piece.rotation);
        }

        private static readonly PlacementComparer PlacementKeys = new PlacementComparer();
        private Dictionary<CWPlacement, Queue<GameObject>> instances =
            new Dictionary<CWPlacement, Queue<GameObject>>(PlacementKeys);
        private CastleDocument rendered, marked;
        private int visibleLevel = int.MaxValue, markedLevel = -1;
        private readonly GameObject markers;
        private readonly Mesh overlay;
        private readonly Material overlayMaterial, ghostMaterial;
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Color> colors = new List<Color>();
        private readonly List<int> indices = new List<int>();
        private CastleRegion? markedSelection;
        private Vector3Int? markedHover;
        private IReadOnlyList<Vector3Int> markedChanges;
        private bool markedValid, markedGrid, wasHidden;
        private GameObject ghost;
        private CWModule ghostModule;
        private IReadOnlyList<CastleIssue> issues = Array.Empty<CastleIssue>();

        public CastleRuntimeView(Transform parent, CWCatalog catalog)
        {
            this.catalog = catalog;
            root = Child(parent, "Castleweave view");
            models = Child(root, "Modules");
            markers = Child(root, "Grid and diagnostics").gameObject;
            overlay = new Mesh { name = "Construction markers", indexFormat = IndexFormat.UInt32 };
            overlay.MarkDynamic();
            markers.AddComponent<MeshFilter>().sharedMesh = overlay;
            // Sprite shader retains per-vertex marker colors and alpha.
            overlayMaterial = new Material(Shader.Find("Sprites/Default")) { renderQueue = 3020 };
            markers.AddComponent<MeshRenderer>().sharedMaterial = overlayMaterial;
            ghostMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            ghostMaterial.SetFloat("_Surface", 1);
            ghostMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            ghostMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            ghostMaterial.SetInt("_ZWrite", 0);
            ghostMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            ghostMaterial.renderQueue = 3010;
        }

        private static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        public void Render(CastleDocument doc, int maxLevel)
        {
            if (doc == rendered && maxLevel == visibleLevel) return;
            rendered = doc;
            visibleLevel = maxLevel;
            var model = CastleDocumentPresentation.Build(doc, catalog, null, out issues);
            var levels = maxLevel == int.MaxValue ? null : doc.Elements
                .Where(e => !string.IsNullOrEmpty(e.assetId)).ToLookup(e => (e.assetId, doc.Position(e), e.layer.ToString()));
            var next = new Dictionary<CWPlacement, Queue<GameObject>>(PlacementKeys);
            foreach (var piece in model.pieces)
            {
                if (!next.TryGetValue(piece, out var group))
                    next.Add(piece, group = new Queue<GameObject>());
                int index = group.Count;
                GameObject instance;
                if (instances.TryGetValue(piece, out var old) && old.Count > 0) instance = old.Dequeue();
                else
                {
                    instance = Object.Instantiate(piece.prefab, models);
                    piece.Apply(instance);
                }
                if (levels != null)
                {
                    var logical = levels[(piece.id, piece.position, piece.layer)].Skip(index).Select(e => (int?)e.cell.y).FirstOrDefault();
                    instance.SetActive((logical ?? Mathf.RoundToInt((piece.position.y - doc.Origin.y) / doc.Grid.floor)) <= maxLevel);
                }
                else instance.SetActive(true);
                group.Enqueue(instance);
            }
            foreach (var remaining in instances.Values)
                foreach (var instance in remaining) { instance.SetActive(false); Object.Destroy(instance); }
            instances = next;
        }

        public void Indicators(CastleRuntimeSession player, Vector3Int? hover, CWModule module, int rotation,
            bool hidden, bool valid = false)
        {
            markers.SetActive(!hidden);
            if (hidden)
            {
                if (ghost) ghost.SetActive(false);
                wasHidden = true;
                return;
            }
            var doc = player.Active;
            var bounds = player.DragSelection ?? player.Selection;
            var changes = player.Changed;
            int level = player.Level;
            if (wasHidden || marked != doc || markedLevel != level || !Nullable.Equals(markedSelection, bounds)
                || markedHover != hover || markedValid != valid || markedGrid != player.GridVisible || markedChanges != changes)
            {
                wasHidden = false;
                marked = doc; markedLevel = level; markedSelection = bounds; markedHover = hover;
                markedValid = valid; markedGrid = player.GridVisible; markedChanges = changes;
                BuildMarkers(doc, level, player.GridVisible, bounds, hover, changes, valid);
            }
            if (!hover.HasValue || module == null)
            {
                if (ghost) ghost.SetActive(false);
                return;
            }
            if (ghostModule != module)
            {
                if (ghost) { ghost.SetActive(false); Object.Destroy(ghost); }
                ghostModule = module;
                ghost = Object.Instantiate(module.prefab, root);
                ghost.name = "Ghost";
                foreach (var collider in ghost.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (var renderer in ghost.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.sharedMaterials = Enumerable.Repeat(ghostMaterial, renderer.sharedMaterials.Length).ToArray();
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
            }
            var cell = hover.Value;
            ghost.transform.SetLocalPositionAndRotation(doc.Origin + doc.Grid.At(cell.x, cell.y, cell.z) + Vector3.up * .04f,
                Quaternion.Euler(0, -rotation, 0));
            ghostMaterial.SetColor("_BaseColor", valid ? new Color(.33f, 1f, .51f, .43f) : new Color(1f, .24f, .16f, .48f));
            ghost.SetActive(true);
        }

        private void BuildMarkers(CastleDocument doc, int level, bool grid, CastleRegion? selection,
            Vector3Int? hover, IReadOnlyList<Vector3Int> changed, bool valid)
        {
            vertices.Clear(); indices.Clear(); colors.Clear();
            float size = doc.Grid.horizontal;
            var origin = doc.Origin + Vector3.up * (level * doc.Grid.floor + .055f);
            void Quad(float x, float z, float width, float depth, float height, Color color)
            {
                int first = vertices.Count;
                Vector3 a = origin + new Vector3(x, height, z);
                vertices.Add(a);
                vertices.Add(a + new Vector3(0, 0, depth));
                vertices.Add(a + new Vector3(width, 0, depth));
                vertices.Add(a + new Vector3(width, 0, 0));
                for (int i = 0; i < 4; i++) colors.Add(color);
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
                indices.Add(first); indices.Add(first + 2); indices.Add(first + 3);
            }

            void Cell(Vector3Int cell, float height, Color color)
            {
                if (cell.y == level) Quad(cell.x * size + .06f, cell.z * size + .06f, size - .12f, size - .12f, height, color);
            }

            if (grid)
            {
                var color = new Color(.96f, .97f, .85f, .32f);
                for (int x = 0; x <= doc.Width; x++) Quad(x * size, 0, .04f, doc.Depth * size, 0, color);
                for (int z = 0; z <= doc.Depth; z++) Quad(0, z * size, doc.Width * size, .04f, 0, color);
            }
            foreach (var cell in doc.ProtectedCells.Concat(doc.Elements.Where(e => e.isProtected).Select(e => e.cell)).Distinct())
                Cell(cell, .009f, new Color(.2f, .55f, 1f, .24f));
            if (selection is CastleRegion b && b.Min.y == level)
                Quad(b.Min.x * size, b.Min.z * size, (b.Max.x - b.Min.x + 1) * size,
                    (b.Max.z - b.Min.z + 1) * size, .015f, new Color(1f, .83f, .25f, .19f));
            foreach (var cell in changed) Cell(cell, .02f, new Color(.73f, .29f, .95f, .31f));
            foreach (var diagnostic in issues)
                if (diagnostic.Cell is Vector3Int c && c.y == level)
                    Quad(c.x * size + .1f, c.z * size + .1f, .3f, .3f, .025f, new Color(.95f, .2f, .13f, .8f));
            if (hover.HasValue)
                Cell(hover.Value, .03f, valid ? new Color(.3f, 1f, .45f, .24f) : new Color(1f, .19f, .13f, .38f));
            overlay.Clear();
            overlay.SetVertices(vertices);
            overlay.SetColors(colors);
            overlay.SetTriangles(indices, 0);
        }

        public void Dispose()
        {
            Object.Destroy(root.gameObject);
            Object.Destroy(overlay);
            Object.Destroy(overlayMaterial);
            Object.Destroy(ghostMaterial);
        }
    }
}
