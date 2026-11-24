using System;
using UnityEngine;

namespace CastlePCG
{
    [Serializable]
    public class CastleMapData
    {
        // Dimensiones 3D: X = ancho, Y = capas/pisos, Z = profundidad
        public int width = 10;
        public int height = 4;
        public int depth = 10;

        // Arreglos lineales (Unity serializa mejor arreglos 1D que 3D int[,,])
        public int[] cells;
        public bool[] protectedCells;
        public bool[] selectedRegion;

        public int TotalCells => width * height * depth;

        public bool IsValid =>
            width > 0 && height > 0 && depth > 0 &&
            cells != null &&
            protectedCells != null &&
            selectedRegion != null &&
            cells.Length == TotalCells &&
            protectedCells.Length == TotalCells &&
            selectedRegion.Length == TotalCells;

        public void Initialize(int w, int h, int d, int defaultTileId = 0)
        {
            width = Mathf.Max(3, w);
            height = Mathf.Max(1, h);
            depth = Mathf.Max(3, d);

            int total = width * height * depth;
            cells = new int[total];
            protectedCells = new bool[total];
            selectedRegion = new bool[total];

            for (int i = 0; i < total; i++)
                cells[i] = defaultTileId;
        }

        public bool InBounds(int x, int y, int z) =>
            x >= 0 && x < width &&
            y >= 0 && y < height &&
            z >= 0 && z < depth;

        // Agrupa las celdas por capa horizontal 'y', luego por fila 'z' y columna 'x'
        public int GetIndex(int x, int y, int z) => (y * depth + z) * width + x;

        public int GetCell(int x, int y, int z) =>
            InBounds(x, y, z) ? cells[GetIndex(x, y, z)] : 0;

        public void SetCell(int x, int y, int z, int tileId)
        {
            if (InBounds(x, y, z)) cells[GetIndex(x, y, z)] = tileId;
        }

        public bool IsProtected(int x, int y, int z) =>
            InBounds(x, y, z) && protectedCells[GetIndex(x, y, z)];

        public void SetProtected(int x, int y, int z, bool value)
        {
            if (InBounds(x, y, z)) protectedCells[GetIndex(x, y, z)] = value;
        }

        public bool IsSelected(int x, int y, int z) =>
            InBounds(x, y, z) && selectedRegion[GetIndex(x, y, z)];

        public void SetSelected(int x, int y, int z, bool value)
        {
            if (InBounds(x, y, z)) selectedRegion[GetIndex(x, y, z)] = value;
        }

        // Selecciona o deselecciona una capa completa (muy útil al editar por pisos)
        public void SetLayerSelected(int y, bool value)
        {
            if (y < 0 || y >= height || !IsValid) return;
            for (int z = 0; z < depth; z++)
                for (int x = 0; x < width; x++)
                    selectedRegion[GetIndex(x, y, z)] = value;
        }

        public void ClearSelection()
        {
            if (selectedRegion == null) return;
            Array.Fill(selectedRegion, false);
        }

        public void ClearProtection()
        {
            if (protectedCells == null) return;
            Array.Fill(protectedCells, false);
        }

        public bool HasAnySelection()
        {
            if (selectedRegion == null) return false;
            for (int i = 0; i < selectedRegion.Length; i++)
                if (selectedRegion[i]) return true;
            return false;
        }

        public CastleMapData Clone()
        {
            return new CastleMapData
            {
                width = width,
                height = height,
                depth = depth,
                cells = (int[])cells.Clone(),
                protectedCells = (bool[])protectedCells.Clone(),
                selectedRegion = (bool[])selectedRegion.Clone()
            };
        }
    }
}