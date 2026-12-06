using System;
using System.Collections.Generic;
using UnityEngine;

namespace Castleweave
{
    [CreateAssetMenu(menuName = "Castleweave/Modular Catalog")]
    public sealed class CWCatalog : ScriptableObject
    {
        public float horizontalCellSize = 4f;
        public float floorHeight = 3f;
        public CWModule[] modules;

        public CWModule Find(string id)
        {
            foreach (var module in modules)
                if (module.id == id) return module;
            return null;
        }

        public CWModule Require(string id)
        {
            return Find(id) ?? throw new ArgumentException("Unknown Castleweave module: " + id);
        }
    }

    [Serializable]
    public sealed class CWModule
    {
        public string id, category, family, fbx, pivotAnchor;
        public GameObject prefab;
        public Vector3 dimensions, boundsMin, boundsMax, pivot;
        public Vector2Int footprint = Vector2Int.one;
        public CWPorts lateral;
        public CWVerticalPorts vertical;
        public int[] rotations;
        public string[] materials, tags;
        public Mesh[] uncrownedMeshes;
        public int triangles;

        public int WallMask
        {
            get
            {
                int mask = 0;
                for (int d = 0; d < 4; d++)
                    if (lateral.Get(d) == "WALL") mask |= 1 << d;
                return mask;
            }
        }
    }

    [Serializable]
    public sealed class CWPorts
    {
        public string N, E, S, W;

        public string Get(int index) => index switch
        {
            0 => N, 1 => E, 2 => S, 3 => W,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
    }

    [Serializable]
    public sealed class CWVerticalPorts
    {
        public string down, up;
    }

    [Serializable]
    public struct CWMetricGrid
    {
        [Min(.01f)] public float horizontal;
        [Min(.01f)] public float floor;

        public CWMetricGrid(float horizontal, float floor)
        {
            if (horizontal <= 0 || floor <= 0)
                throw new ArgumentOutOfRangeException(nameof(horizontal), "Grid spacing must be positive.");
            this.horizontal = horizontal;
            this.floor = floor;
        }

        public Vector3 At(int x, int level, int z) =>
            new Vector3((x + .5f) * horizontal, level * floor, (z + .5f) * horizontal);
    }

    public readonly struct CWPlacement
    {
        public readonly string id, layer;
        public readonly GameObject prefab;
        public readonly Vector3 position;
        public readonly Quaternion rotation;
        private readonly Mesh[] overrideMeshes;

        public CWPlacement(string id, string layer, GameObject prefab, Vector3 position, Quaternion rotation,
            Mesh[] overrideMeshes = null)
        {
            this.id = id;
            this.layer = layer;
            this.prefab = prefab;
            this.position = position;
            this.rotation = rotation;
            this.overrideMeshes = overrideMeshes;
        }

        public CWPlacement(CWModule module, string layer, Vector3 position, int blenderDegrees, bool uncrowned = false)
            : this(module.id, layer, module.prefab, position, Quaternion.Euler(0, -blenderDegrees, 0),
                uncrowned ? module.uncrownedMeshes : null)
        {
        }

        public CWPlacement WithOffset(string targetLayer, Vector3 translation) =>
            new CWPlacement(id, targetLayer, prefab, position + translation, rotation, overrideMeshes);

        public void Apply(GameObject instance)
        {
            instance.name = id;
            instance.transform.SetLocalPositionAndRotation(position,rotation);
            if (overrideMeshes == null || overrideMeshes.Length == 0) return;
            var filters = instance.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
                filters[i].sharedMesh = overrideMeshes[i];
        }
    }

    public sealed class CWPresentation
    {
        public readonly List<CWPlacement> pieces = new List<CWPlacement>();
        public readonly List<string> diagnostics = new List<string>();

        public GameObject Instantiate(Transform parent, string name)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var groups = new Dictionary<string, Transform>();
            foreach (var piece in pieces)
            {
                if (!groups.TryGetValue(piece.layer, out var group))
                {
                    group = new GameObject(piece.layer).transform;
                    group.SetParent(root.transform, false);
                    groups.Add(piece.layer, group);
                }
                var instance = UnityEngine.Object.Instantiate(piece.prefab, group);
                piece.Apply(instance);
            }
            return root;
        }
    }
}
