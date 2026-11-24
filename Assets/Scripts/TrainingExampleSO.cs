using UnityEngine;

namespace CastlePCG
{
    [CreateAssetMenu(fileName = "CastleExample3D", menuName = "Castle PCG/Training Example 3D")]
    public class TrainingExampleSO : ScriptableObject
    {
        [Min(3)] public int width = 10;
        [Min(1)] public int height = 4; // Cantidad de capas/pisos verticales (Y)
        [Min(3)] public int depth = 10;

        [HideInInspector] public int[] grid;
        [SerializeField, HideInInspector] private int savedWidth;
        [SerializeField, HideInInspector] private int savedHeight;
        [SerializeField, HideInInspector] private int savedDepth;

        public int TotalCells => width * height * depth;

        private void OnValidate()
        {
            width = Mathf.Max(3, width);
            height = Mathf.Max(1, height);
            depth = Mathf.Max(3, depth);

            if (grid == null || grid.Length != TotalCells ||
                savedWidth != width || savedHeight != height || savedDepth != depth)
            {
                Resize(width, height, depth);
            }
        }

        public void Resize(int newWidth, int newHeight, int newDepth)
        {
            int[] newGrid = new int[newWidth * newHeight * newDepth];

            if (grid != null && grid.Length > 0 &&
                savedWidth > 0 && savedHeight > 0 && savedDepth > 0 &&
                grid.Length == savedWidth * savedHeight * savedDepth)
            {
                int copyW = Mathf.Min(savedWidth, newWidth);
                int copyH = Mathf.Min(savedHeight, newHeight);
                int copyD = Mathf.Min(savedDepth, newDepth);

                for (int y = 0; y < copyH; y++)
                {
                    for (int z = 0; z < copyD; z++)
                    {
                        for (int x = 0; x < copyW; x++)
                        {
                            int oldIdx = (y * savedDepth + z) * savedWidth + x;
                            int newIdx = (y * newDepth + z) * newWidth + x;
                            newGrid[newIdx] = grid[oldIdx];
                        }
                    }
                }
            }

            width = savedWidth = newWidth;
            height = savedHeight = newHeight;
            depth = savedDepth = newDepth;
            grid = newGrid;
        }

        public bool InBounds(int x, int y, int z) =>
            x >= 0 && x < width &&
            y >= 0 && y < height &&
            z >= 0 && z < depth;

        public int GetIndex(int x, int y, int z) => (y * depth + z) * width + x;

        public int GetCell(int x, int y, int z)
        {
            if (!InBounds(x, y, z) || grid == null || grid.Length != TotalCells) return 0;
            return grid[GetIndex(x, y, z)];
        }

        public void SetCell(int x, int y, int z, int tileId)
        {
            if (!InBounds(x, y, z) || grid == null || grid.Length != TotalCells) return;
            grid[GetIndex(x, y, z)] = tileId;
        }

        // Permite guardar el mapa actual de la escena directamente como ejemplo de entrenamiento
        public void CopyFromMap(CastleMapData source)
        {
            if (source == null || !source.IsValid) return;
            width = savedWidth = source.width;
            height = savedHeight = source.height;
            depth = savedDepth = source.depth;
            grid = (int[])source.cells.Clone();
        }
    }
}