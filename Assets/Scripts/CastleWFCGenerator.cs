using System;
using System.Collections.Generic;
using UnityEngine;

namespace CastlePCG
{
    public enum PCGAlgorithm
    {
        WFC,
        Markov,
        Hybrid
    }

    // Resultado unificado que devuelven tanto WFC 3D como Cadenas de Markov 3D
    public class CastleGenerationResult
    {
        public bool Success;
        public PCGAlgorithm Algorithm;
        public int SeedUsed;
        public int EditableCells;
        public int Observations;
        public int Backtracks;
        public int Contradictions;
        public int Fallbacks;
        public string Message;
        public CastleMapData ResultMap;
    }

    /*
     * =========================================================================
     * ETAPA 3A: WAVE FUNCTION COLLAPSE 3D (INICIATIVA MIXTA)
     * =========================================================================
     * - Construye restricciones desde CastleLearningModel en 6 direcciones 3D.
     * - Respeta estrictamente celdas protegidas y zonas fuera de selectedRegion.
     * - Resuelve contradicciones mediante Backtracking con límite seguro.
     * - Si no existe solución compatible con las restricciones del diseñador,
     *   informa el problema sin modificar jamás el mapa original.
     */
    public static class CastleWFCGenerator
    {
        private struct Arc3D
        {
            public int x, y, z, direction;

            public Arc3D(int x, int y, int z, int direction)
            {
                this.x = x;
                this.y = y;
                this.z = z;
                this.direction = direction;
            }
        }

        private class Decision3D
        {
            public int x, y, z;
            public List<int>[] snapshot;
            public List<int> remaining;
        }

        public static CastleGenerationResult Generate(
            CastleMapData sourceMap,
            CastleLearningModel model,
            int seed,
            int maxBacktracks = 2000)
            => Generate(sourceMap, model, seed, maxBacktracks, null);

        internal static CastleGenerationResult Generate(CastleMapData sourceMap, CastleLearningModel model,
            int seed, int maxBacktracks, CastleSolverRules rules)
        {
            var result = new CastleGenerationResult
            {
                Algorithm = PCGAlgorithm.WFC,
                SeedUsed = seed
            };

            if (sourceMap == null || !sourceMap.IsValid)
            {
                result.Message = "Error WFC: El mapa origen no es válido.";
                return result;
            }

            if (model == null || !model.IsLearned)
            {
                result.Message = "Error WFC: Primero debes entrenar el modelo 3D con al menos un ejemplo.";
                return result;
            }

            int width = sourceMap.width;
            int height = sourceMap.height;
            int depth = sourceMap.depth;
            int totalCells = sourceMap.TotalCells;
            int tileCount = model.TileCount;

            // 1. Determinar qué tiles aparecieron al menos una vez en los ejemplos
            var availableTiles = new List<int>();
            for (int t = 0; t < tileCount; t++)
            {
                if (model.Frequencies[t] > 0 || rules?.IncludeUnobservedTiles == true)
                    availableTiles.Add(t);
            }

            if (availableTiles.Count == 0)
            {
                result.Message = "Error WFC: No hay bloques observados en los ejemplos.";
                return result;
            }

            // 2. Construir máscara de celdas editables respetando selección y protección
            bool hasSelection = sourceMap.HasAnySelection();
            bool[] editable = new bool[totalCells];
            int editableCount = 0;
            bool hasFixedCells = false;

            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = sourceMap.GetIndex(x, y, z);
                        bool isEditable = hasSelection
                            ? (sourceMap.IsSelected(x, y, z) && !sourceMap.IsProtected(x, y, z))
                            : !sourceMap.IsProtected(x, y, z);

                        editable[idx] = isEditable;
                        if (isEditable) editableCount++;
                        else hasFixedCells = true;
                    }
                }
            }

            result.EditableCells = editableCount;
            if (editableCount == 0)
            {
                result.Message = "WFC: No hay celdas editables (todas están protegidas o fuera de la selección).";
                return result;
            }

            // 3. Inicializar dominios: editables con todos los tiles disponibles; fijas con su tile actual
            var domains = new List<int>[totalCells];
            var pendingArcs = new Queue<Arc3D>();

            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = sourceMap.GetIndex(x, y, z);
                        if (editable[idx])
                        {
                            domains[idx] = rules == null ? new List<int>(availableTiles) :
                                availableTiles.FindAll(t => rules.Allows(idx,t));
                            if (domains[idx].Count == 0)
                            {
                                result.Contradictions++;
                                result.Message = $"WFC: empty initial domain at ({x},{y},{z}).";
                                return result;
                            }
                        }
                        else
                        {
                            int fixedTileIndex = model.GetTileIndex(sourceMap.GetCell(x, y, z));
                            domains[idx] = fixedTileIndex >= 0
                                ? new List<int> { fixedTileIndex }
                                : new List<int>(); // Si un tile fijo no existe en la paleta, no restringe vecinos
                        }
                    }
                }
            }

            // Encolar arcos iniciales SOLO hacia destinos editables (las celdas fijas nunca se modifican)
            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int srcIdx = sourceMap.GetIndex(x, y, z);
                        if (domains[srcIdx].Count > 0)
                        {
                            EnqueueToEditableNeighbors(sourceMap, editable, pendingArcs, x, y, z);
                        }
                    }
                }
            }

            var rng = new System.Random(seed);
            var decisions = new Stack<Decision3D>();
            bool firstObservation = !hasFixedCells; // Si hay borde fijo, empezamos directo por menor entropía

            // 4. Ciclo principal de WFC: Propagar -> (Backtrack si contradicción) -> Observar
            while (true)
            {
                bool contradiction = Propagate(sourceMap, model, editable, domains, pendingArcs, rules);

                if (contradiction)
                {
                    result.Contradictions++;
                    pendingArcs.Clear();

                    // Descartar decisiones pasadas sin alternativas restantes
                    while (decisions.Count > 0 && decisions.Peek().remaining.Count == 0)
                    {
                        decisions.Pop();
                    }

                    if (decisions.Count == 0)
                    {
                        result.Success = false;
                        result.Message =
                            "WFC 3D sin solución: las restricciones con las celdas protegidas o el borde fijo " +
                            "producen una contradicción irresoluble. El mapa original se mantuvo intacto.";
                        return result;
                    }

                    if (result.Backtracks >= maxBacktracks)
                    {
                        result.Success = false;
                        result.Message =
                            $"WFC 3D alcanzó el límite de {maxBacktracks} retrocesos (backtracks) sin hallar solución. " +
                            "Prueba otra semilla o amplía la región seleccionada.";
                        return result;
                    }

                    // Retroceder: restaurar snapshot y probar otra alternativa de esa celda
                    result.Backtracks++;
                    Decision3D decision = decisions.Peek();
                    domains = CloneDomains(decision.snapshot);

                    double[] weights = GetWeights(sourceMap, model, domains, decision.x, decision.y, decision.z, rules);
                    int chosen = ChooseWeighted(decision.remaining, weights, rng);
                    decision.remaining.Remove(chosen);

                    Collapse(sourceMap, editable, domains, pendingArcs, decision.x, decision.y, decision.z, chosen);
                    result.Observations++;
                    continue;
                }

                // Buscar siguiente celda editable sin resolver (dominio > 1)
                Vector3Int cell = firstObservation
                    ? FindRandomUnresolved(sourceMap, editable, domains, rng)
                    : FindLowestEntropy(sourceMap, model, editable, domains, rng, rules);

                if (cell.x < 0)
                {
                    // ¡Todas las celdas editables fueron resueltas!
                    break;
                }

                firstObservation = false;

                int cellIdx = sourceMap.GetIndex(cell.x, cell.y, cell.z);
                double[] cellWeights = GetWeights(sourceMap, model, domains, cell.x, cell.y, cell.z, rules);

                // Preserve zero-weight choices as valid backtracking alternatives.
                var remaining = new List<int>(domains[cellIdx]);

                int picked = ChooseWeighted(remaining, cellWeights, rng);
                remaining.Remove(picked);

                // Guardar decisión en la pila antes de colapsar (para Backtracking)
                decisions.Push(new Decision3D
                {
                    x = cell.x,
                    y = cell.y,
                    z = cell.z,
                    snapshot = CloneDomains(domains),
                    remaining = remaining
                });

                Collapse(sourceMap, editable, domains, pendingArcs, cell.x, cell.y, cell.z, picked);
                result.Observations++;
            }

            // 5. Construir el mapa propuesta clonando el original y escribiendo SOLO celdas editables
            CastleMapData proposal = sourceMap.Clone();
            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = sourceMap.GetIndex(x, y, z);
                        if (!editable[idx]) continue;

                        int tileIndex = domains[idx][0];
                        proposal.SetCell(x, y, z, model.GetTileId(tileIndex));
                    }
                }
            }

            result.Success = true;
            result.ResultMap = proposal;
            result.Message =
                $"WFC 3D completado (semilla {seed}): {editableCount} celdas generadas, " +
                $"{result.Observations} observaciones, {result.Backtracks} backtracks.";
            return result;
        }

        private static bool Propagate(
            CastleMapData map,
            CastleLearningModel model,
            bool[] editable,
            List<int>[] domains,
            Queue<Arc3D> pendingArcs, CastleSolverRules rules)
        {
            while (pendingArcs.Count > 0)
            {
                rules?.Spend();
                Arc3D arc = pendingArcs.Dequeue();
                Vector3Int offset = CastleLearningModel.Offsets[arc.direction];

                int nx = arc.x + offset.x;
                int ny = arc.y + offset.y;
                int nz = arc.z + offset.z;

                if (!map.InBounds(nx, ny, nz)) continue;

                int targetIdx = map.GetIndex(nx, ny, nz);
                if (!editable[targetIdx]) continue; // Nunca alteramos celdas protegidas o fijas

                List<int> sourceDomain = domains[map.GetIndex(arc.x, arc.y, arc.z)];
                List<int> targetDomain = domains[targetIdx];
                if (sourceDomain.Count == 0) continue;

                int beforeCount = targetDomain.Count;

                for (int i = targetDomain.Count - 1; i >= 0; i--)
                {
                    int candidate = targetDomain[i];
                    bool supported = false;

                    for (int s = 0; s < sourceDomain.Count; s++)
                    {
                        if ((rules?.RequireObservedPairs == false || model.IsCompatible(arc.direction, sourceDomain[s], candidate)) &&
                            (rules == null || rules.Pair(arc.direction,sourceDomain[s],candidate)))
                        {
                            supported = true;
                            break;
                        }
                    }

                    if (!supported)
                    {
                        targetDomain.RemoveAt(i);
                    }
                }

                if (targetDomain.Count == beforeCount) continue;

                // Dominio vacío -> contradicción
                if (targetDomain.Count == 0)
                    return true;

                EnqueueToEditableNeighbors(map, editable, pendingArcs, nx, ny, nz);
            }

            return false;
        }

        private static void EnqueueToEditableNeighbors(
            CastleMapData map,
            bool[] editable,
            Queue<Arc3D> pendingArcs,
            int x, int y, int z)
        {
            for (int d = 0; d < CastleLearningModel.DirectionCount; d++)
            {
                Vector3Int offset = CastleLearningModel.Offsets[d];
                int nx = x + offset.x;
                int ny = y + offset.y;
                int nz = z + offset.z;

                if (map.InBounds(nx, ny, nz) && editable[map.GetIndex(nx, ny, nz)])
                {
                    pendingArcs.Enqueue(new Arc3D(x, y, z, d));
                }
            }
        }

        private static void Collapse(
            CastleMapData map,
            bool[] editable,
            List<int>[] domains,
            Queue<Arc3D> pendingArcs,
            int x, int y, int z, int chosenTileIndex)
        {
            int idx = map.GetIndex(x, y, z);
            domains[idx].Clear();
            domains[idx].Add(chosenTileIndex);
            EnqueueToEditableNeighbors(map, editable, pendingArcs, x, y, z);
        }

        // Calcula pesos: frecuencias globales si no hay vecinos resueltos, o promedio de P(tile | vecino, Opposite(d))
        private static double[] GetWeights(
            CastleMapData map,
            CastleLearningModel model,
            List<int>[] domains,
            int x, int y, int z, CastleSolverRules rules)
        {
            var weights = new double[model.TileCount];
            List<int> domain = domains[map.GetIndex(x, y, z)];

            foreach (int t in domain)
            {
                weights[t] = model.GlobalProbability(t);
            }

            var policy=rules?.WeightPolicy;
            if (policy == null && rules?.GlobalWeights == true) return weights;

            int resolvedNeighbors = 0;
            var conditionalSum = new double[model.TileCount];
            var observations=policy == null ? null : new List<(int Direction,int State)>(6);

            for (int d = 0; d < CastleLearningModel.DirectionCount; d++)
            {
                Vector3Int offset = CastleLearningModel.Offsets[d];
                int nx = x + offset.x;
                int ny = y + offset.y;
                int nz = z + offset.z;

                if (!map.InBounds(nx, ny, nz)) continue;

                List<int> neighborDomain = domains[map.GetIndex(nx, ny, nz)];
                if (neighborDomain.Count == 1)
                {
                    int neighborTile = neighborDomain[0];
                    int oppositeDir = CastleLearningModel.Opposite(d);
                    observations?.Add((oppositeDir,neighborTile));
                    resolvedNeighbors++;

                    foreach (int t in domain)
                    {
                        conditionalSum[t] += model.GetConditionalProbability(oppositeDir, neighborTile, t);
                    }
                }
            }

            if (policy != null)
                return policy(new Vector3Int(x,y,z), domain.AsReadOnly(), observations.AsReadOnly(), model, weights);

            if (resolvedNeighbors > 0)
            {
                double total = 0.0;
                foreach (int t in domain) total += conditionalSum[t];

                if (total > 0.0)
                {
                    Array.Clear(weights, 0, weights.Length);
                    foreach (int t in domain)
                    {
                        weights[t] = conditionalSum[t] / resolvedNeighbors;
                    }
                }
            }

            return weights;
        }

        private static double CalculateEntropy(List<int> domain, double[] weights)
        {
            double sum = 0.0;
            double weightedLog = 0.0;

            foreach (int t in domain)
            {
                double w = weights[t];
                if (w > 0.0)
                {
                    sum += w;
                    weightedLog += w * Math.Log(w);
                }
            }

            if (sum <= 0.0) return 0.0;
            return Math.Log(sum) - (weightedLog / sum);
        }

        private static Vector3Int FindRandomUnresolved(
            CastleMapData map, bool[] editable, List<int>[] domains, System.Random rng)
        {
            int seen = 0;
            var selected = new Vector3Int(-1, -1, -1);

            for (int y = 0; y < map.height; y++)
            {
                for (int z = 0; z < map.depth; z++)
                {
                    for (int x = 0; x < map.width; x++)
                    {
                        int idx = map.GetIndex(x, y, z);
                        if (editable[idx] && domains[idx].Count > 1 && rng.Next(++seen) == 0)
                        {
                            selected = new Vector3Int(x, y, z);
                        }
                    }
                }
            }

            return selected;
        }

        private static Vector3Int FindLowestEntropy(
            CastleMapData map, CastleLearningModel model, bool[] editable, List<int>[] domains, System.Random rng, CastleSolverRules rules)
        {
            double bestEntropy = double.PositiveInfinity;
            var selected = new Vector3Int(-1, -1, -1);

            for (int y = 0; y < map.height; y++)
            {
                for (int z = 0; z < map.depth; z++)
                {
                    for (int x = 0; x < map.width; x++)
                    {
                        int idx = map.GetIndex(x, y, z);
                        if (!editable[idx] || domains[idx].Count <= 1) continue;

                        rules?.Spend();
                        double[] weights = GetWeights(map, model, domains, x, y, z, rules);
                        double entropy = CalculateEntropy(domains[idx], weights) + rng.NextDouble() * 1e-9;

                        if (entropy < bestEntropy)
                        {
                            bestEntropy = entropy;
                            selected = new Vector3Int(x, y, z);
                        }
                    }
                }
            }

            return selected;
        }

        internal static int ChooseWeighted(List<int> candidates, double[] weights, System.Random rng)
        {
            double total = 0.0;
            foreach (int t in candidates)
            {
                if (weights[t] > 0.0) total += weights[t];
            }

            if (total <= 0.0)
            {
                return candidates[rng.Next(candidates.Count)];
            }

            double roll = rng.NextDouble() * total;
            int last = candidates[0];

            foreach (int t in candidates)
            {
                if (weights[t] <= 0.0) continue;
                last = t;
                roll -= weights[t];
                if (roll < 0.0) return t;
            }

            return last;
        }

        private static List<int>[] CloneDomains(List<int>[] source)
        {
            var copy = new List<int>[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                copy[i] = new List<int>(source[i]);
            }
            return copy;
        }
    }
}
