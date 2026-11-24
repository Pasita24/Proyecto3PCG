using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace CastlePCG
{
    /*
     * =========================================================================
     * ETAPA 2: MODELO DE APRENDIZAJE 3D COMPARTIDO (WFC + CADENAS DE MARKOV)
     * =========================================================================
     * Evolución directa de WFCTileSet (Lab 8) adaptada a 3D:
     * - Lee uno o más TrainingExampleSO configurados en el Inspector.
     * - Calcula frecuencias globales P(t).
     * - Cuenta relaciones locales en 6 direcciones (N, E, S, W, Arriba, Abajo).
     * - Calcula probabilidades condicionales P(b | a, d) usadas por WFC y Markov.
     */
    public class CastleLearningModel
    {
        // Las 6 direcciones cardinales en 3D (sistema de coordenadas de Unity)
        public static readonly Vector3Int[] Offsets =
        {
            new Vector3Int(0, 0, 1),   // 0: Norte (+Z)
            new Vector3Int(1, 0, 0),   // 1: Este  (+X)
            new Vector3Int(0, 0, -1),  // 2: Sur   (-Z)
            new Vector3Int(-1, 0, 0),  // 3: Oeste (-X)
            new Vector3Int(0, 1, 0),   // 4: Arriba (+Y)
            new Vector3Int(0, -1, 0)   // 5: Abajo  (-Y)
        };

        public static readonly string[] DirectionNames =
        {
            "Norte (+Z)",
            "Este (+X)",
            "Sur (-Z)",
            "Oeste (-X)",
            "Arriba (+Y)",
            "Abajo (-Y)"
        };

        public const int DirectionCount = 6;

        // Devuelve la dirección opuesta (ej: Norte <-> Sur, Arriba <-> Abajo)
        public static int Opposite(int direction)
        {
            if (direction < 4) return (direction + 2) % 4;
            return direction == 4 ? 5 : 4;
        }

        // Datos aprendidos (mismas estructuras del Lab 8, usando índices 0..TileCount-1)
        public int TileCount { get; private set; }
        public int TotalSamples { get; private set; }
        public int ExamplesUsed { get; private set; }
        public int[] TileIds { get; private set; }             // Traduce índice interno -> ID de TilePaletteSO
        public int[] Frequencies { get; private set; }         // f(t): apariciones globales de cada bloque
        public int[,,] Counts { get; private set; }            // f(a, b, d): [dirección, origen a, vecino b]
        public double[,,] Weights { get; private set; }        // P(b | a, d): probabilidad condicional
        public bool IsLearned { get; private set; }
        public string StatusMessage { get; private set; } = "Modelo no entrenado.";

        private Dictionary<int, int> idToIndex = new Dictionary<int, int>();

        // Entrena el modelo leyendo todos los ejemplos asignados en la lista (uno o varios)
        public bool Learn(TilePaletteSO palette, List<TrainingExampleSO> examples)
        {
            IsLearned = false;

            if (palette == null || palette.Count == 0)
            {
                StatusMessage = "Error: Asigna una TilePaletteSO con al menos un bloque.";
                return false;
            }

            if (examples == null || examples.Count == 0)
            {
                StatusMessage = "Error: Agrega al menos un TrainingExampleSO a la lista.";
                return false;
            }

            // 1. Mapear los IDs de la paleta a índices consecutivos (0..TileCount-1)
            TileCount = palette.Count;
            TileIds = new int[TileCount];
            idToIndex.Clear();

            for (int i = 0; i < TileCount; i++)
            {
                int id = palette.tiles[i].id;
                TileIds[i] = id;
                if (!idToIndex.ContainsKey(id))
                    idToIndex.Add(id, i);
            }

            // Inicializar tablas de conteo
            Frequencies = new int[TileCount];
            Counts = new int[DirectionCount, TileCount, TileCount];
            Weights = new double[DirectionCount, TileCount, TileCount];
            TotalSamples = 0;
            ExamplesUsed = 0;

            // 2. Acumular frecuencias globales y conteos de vecinos 3D de todos los ejemplos válidos
            foreach (TrainingExampleSO example in examples)
            {
                if (example == null || example.grid == null || example.grid.Length != example.TotalCells)
                    continue;

                ExamplesUsed++;
                CountFromExample(example);
            }

            if (ExamplesUsed == 0 || TotalSamples == 0)
            {
                StatusMessage = "Error: No se encontraron ejemplos de entrenamiento válidos.";
                return false;
            }

            // 3. Transformar los conteos en probabilidades condicionales P(b | a, d)
            CalculateProbabilities();

            IsLearned = true;
            StatusMessage = $"Aprendizaje 3D completado: {ExamplesUsed} ejemplo(s), {TotalSamples} celdas analizadas.";
            return true;
        }

        // Recorre un ejemplo 3D capa por capa (y, z, x) contando frecuencias y los 6 vecinos válidos
        private void CountFromExample(TrainingExampleSO example)
        {
            for (int y = 0; y < example.height; y++)
            {
                for (int z = 0; z < example.depth; z++)
                {
                    for (int x = 0; x < example.width; x++)
                    {
                        int originId = example.GetCell(x, y, z);
                        int originIndex = GetTileIndex(originId);
                        if (originIndex < 0) continue;

                        // Frecuencia global f(t)
                        Frequencies[originIndex]++;
                        TotalSamples++;

                        // Conteo de vecinos en las 6 direcciones 3D (N, E, S, W, Arriba, Abajo)
                        for (int d = 0; d < DirectionCount; d++)
                        {
                            int nx = x + Offsets[d].x;
                            int ny = y + Offsets[d].y;
                            int nz = z + Offsets[d].z;

                            // Evitar leer vecinos fuera de los límites del ejemplo
                            if (!example.InBounds(nx, ny, nz)) continue;

                            int neighborId = example.GetCell(nx, ny, nz);
                            int neighborIndex = GetTileIndex(neighborId);
                            if (neighborIndex < 0) continue;

                            Counts[d, originIndex, neighborIndex]++;
                        }
                    }
                }
            }
        }

        // Fórmula del Lab 8: P(b | a, d) = f(a, b, d) / sum_k f(a, k, d)
        private void CalculateProbabilities()
        {
            for (int d = 0; d < DirectionCount; d++)
            {
                for (int a = 0; a < TileCount; a++)
                {
                    int total = 0;
                    for (int k = 0; k < TileCount; k++)
                    {
                        total += Counts[d, a, k];
                    }

                    if (total > 0)
                    {
                        for (int b = 0; b < TileCount; b++)
                        {
                            Weights[d, a, b] = (double)Counts[d, a, b] / total;
                        }
                    }
                }
            }
        }

        // --- Consultas que utilizarán WFC 3D y Cadenas de Markov 3D ---

        // Probabilidad global P(t) = f(t) / N
        public double GlobalProbability(int tileIndex)
        {
            if (!IsLearned || TotalSamples == 0 || tileIndex < 0 || tileIndex >= TileCount)
                return 0.0;
            return (double)Frequencies[tileIndex] / TotalSamples;
        }

        // Regla de compatibilidad para WFC: solo es válido si apareció al menos 1 vez en el entrenamiento
        public bool IsCompatible(int direction, int originIndex, int neighborIndex)
        {
            if (!IsLearned) return false;
            return Counts[direction, originIndex, neighborIndex] > 0;
        }

        // Probabilidad condicional P(b | a, d) para pesos de WFC y transiciones de Markov
        public double GetConditionalProbability(int direction, int originIndex, int neighborIndex)
        {
            if (!IsLearned) return 0.0;
            return Weights[direction, originIndex, neighborIndex];
        }

        public int GetTileIndex(int tileId)
        {
            return idToIndex.TryGetValue(tileId, out int idx) ? idx : -1;
        }

        public int GetTileId(int tileIndex)
        {
            if (TileIds == null || tileIndex < 0 || tileIndex >= TileIds.Length) return 0;
            return TileIds[tileIndex];
        }

        // Genera un reporte legible en consola para verificar qué aprendió el sistema
        public string BuildDebugSummary(TilePaletteSO palette)
        {
            if (!IsLearned || palette == null) return StatusMessage;

            var sb = new StringBuilder();
            sb.AppendLine($"=== RESUMEN DE APRENDIZAJE 3D ({StatusMessage}) ===");
            sb.AppendLine("--- Frecuencias Globales P(t) ---");

            for (int i = 0; i < TileCount; i++)
            {
                string name = palette.tiles[i].tileName;
                sb.AppendLine($"  [{TileIds[i]}] {name}: {Frequencies[i]} celdas ({GlobalProbability(i):P2})");
            }

            sb.AppendLine("--- Reglas Verticales Aprendidas (Arriba y Abajo) ---");
            for (int d = 4; d <= 5; d++)
            {
                sb.AppendLine($"  Dirección {DirectionNames[d]}:");
                for (int a = 0; a < TileCount; a++)
                {
                    var validNeighbors = new List<string>();
                    for (int b = 0; b < TileCount; b++)
                    {
                        if (Counts[d, a, b] > 0)
                        {
                            validNeighbors.Add($"{palette.tiles[b].tileName} ({Weights[d, a, b]:P0})");
                        }
                    }

                    string listText = validNeighbors.Count > 0 ? string.Join(", ", validNeighbors) : "Ninguno (solo en borde)";
                    sb.AppendLine($"    {palette.tiles[a].tileName} -> {listText}");
                }
            }

            return sb.ToString();
        }
    }
}