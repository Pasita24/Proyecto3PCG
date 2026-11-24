using System;
using System.Collections.Generic;
using UnityEngine;

namespace CastlePCG
{
    [Serializable]
    public class TileDefinition
    {
        public int id;
        public string tileName = "Nuevo Bloque";
        public GameObject prefab;
        public Color editorColor = Color.gray;

        [Header("Propiedades 3D y Heurísticas")]
        [Tooltip("True solo para el bloque de Aire/Vacío (generalmente ID 0). No instancia prefab.")]
        public bool isEmpty;

        [Tooltip("True para bloques sólidos que pueden sostener otro bloque encima (Suelo, Muro, Torre).")]
        public bool providesSupport = true;

        [Tooltip("True para Suelo o Puerta (celdas transitables por las que se puede caminar).")]
        public bool isWalkable;

        [Tooltip("True para Muro o Torre (estructura defensiva que cierra el castillo).")]
        public bool isDefensiveStructure;

        [Tooltip("True si esta celda actúa como entrada/puerta del castillo.")]
        public bool isEntrance;
    }

    [CreateAssetMenu(fileName = "CastlePalette", menuName = "Castle PCG/Tile Palette")]
    public class TilePaletteSO : ScriptableObject
    {
        public List<TileDefinition> tiles = new List<TileDefinition>();

        public int Count => tiles.Count;

        public TileDefinition GetTileById(int id)
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].id == id)
                    return tiles[i];
            }
            return null;
        }

        // Devuelve el índice dentro de la lista 'tiles' (útil para arreglos de WFC y Markov)
        public int GetIndexById(int id)
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].id == id)
                    return i;
            }
            return -1;
        }

        public bool ContainsId(int id) => GetTileById(id) != null;

        public List<int> GetAllIds()
        {
            List<int> ids = new List<int>(tiles.Count);
            foreach (var tile in tiles)
                ids.Add(tile.id);
            return ids;
        }
    }
}