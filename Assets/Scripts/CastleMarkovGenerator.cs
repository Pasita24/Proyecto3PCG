using System;
using System.Collections.Generic;
using UnityEngine;

namespace CastlePCG
{
    /*
     * =========================================================================
     * ETAPA 3B: CADENAS DE MARKOV 3D (INICIATIVA MIXTA)
     * =========================================================================
     * - Orden de generación: capa por capa de abajo hacia arriba (y = 0..height-1),
     *   y dentro de cada piso fila por fila (z = 0..depth-1, x = 0..width-1).
     * - Contexto considerado: todos los vecinos ya resueltos o protegidos/fijos
     *   en las 6 direcciones cardinales 3D.
     * - Combinación de probabilidades: media geométrica de P(t | vecino, Opposite(d))
     *   para evitar bloques flotantes sin sesgar en exceso hacia el Aire; si ninguna
     *   opción es viable (conflicto de borde), usa promedio aritmético como respaldo.
     * - Límites del mapa: frontera abierta (los vecinos fuera de rango se omiten).
     */
    public static class CastleMarkovGenerator
    {
        public static CastleGenerationResult Generate(
            CastleMapData sourceMap,
            CastleLearningModel model,
            int seed)
            => Generate(sourceMap,model,seed,null);

        internal static CastleGenerationResult Generate(CastleMapData sourceMap, CastleLearningModel model,
            int seed, CastleSolverRules rules)
        {
            var result = new CastleGenerationResult
            {
                Algorithm = PCGAlgorithm.Markov,
                SeedUsed = seed
            };

            if (sourceMap == null || !sourceMap.IsValid)
            {
                result.Message = "Error Markov: El mapa origen no es válido.";
                return result;
            }

            if (model == null || !model.IsLearned)
            {
                result.Message = "Error Markov: Primero debes entrenar el modelo 3D con al menos un ejemplo.";
                return result;
            }

            int width = sourceMap.width;
            int height = sourceMap.height;
            int depth = sourceMap.depth;
            int totalCells = sourceMap.TotalCells;
            int tileCount = model.TileCount;

            // 1. Determinar celdas editables respetando región seleccionada y celdas protegidas
            bool hasSelection = sourceMap.HasAnySelection();
            bool[] editable = new bool[totalCells];
            bool[] known = new bool[totalCells]; // Celdas ya conocidas (fijas desde el inicio o ya generadas)
            int[] workingIndices = new int[totalCells];
            int editableCount = 0;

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

                        if (isEditable)
                        {
                            editableCount++;
                            known[idx] = false;
                            workingIndices[idx] = -1;
                        }
                        else
                        {
                            int tileIdx = model.GetTileIndex(sourceMap.GetCell(x, y, z));
                            workingIndices[idx] = tileIdx;
                            known[idx] = tileIdx >= 0;
                        }
                    }
                }
            }

            result.EditableCells = editableCount;
            if (editableCount == 0)
            {
                result.Message = "Markov: No hay celdas editables (todas están protegidas o fuera de la selección).";
                return result;
            }

            var rng = new System.Random(seed);
            var probs = new double[tileCount];
            var contextDirs = new List<int>(6);
            var contextTiles = new List<int>(6);

            var candidates = new List<int>(tileCount);
            var neighbors = new List<int>(6);
            var neighborDirections = new List<int>(6);

            // 2. Recorrido determinista capa por capa (de abajo hacia arriba: Y -> Z -> X)
            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = sourceMap.GetIndex(x, y, z);
                        if (!editable[idx]) continue; // Preserva intactas las celdas fijas/protegidas

                        // Reunir contexto: vecinos dentro de los límites que ya están conocidos
                        contextDirs.Clear();
                        contextTiles.Clear();
                        neighbors.Clear();
                        neighborDirections.Clear();

                        for (int d = 0; d < CastleLearningModel.DirectionCount; d++)
                        {
                            Vector3Int offset = CastleLearningModel.Offsets[d];
                            int nx = x + offset.x;
                            int ny = y + offset.y;
                            int nz = z + offset.z;

                            // Tratamiento de límites: si sale del mapa, se omite del contexto
                            if (!sourceMap.InBounds(nx, ny, nz)) continue;

                            int nIdx = sourceMap.GetIndex(nx, ny, nz);
                            neighbors.Add(nIdx);
                            neighborDirections.Add(d);
                            if (known[nIdx])
                            {
                                contextDirs.Add(CastleLearningModel.Opposite(d));
                                contextTiles.Add(workingIndices[nIdx]);
                            }
                        }

                        if (rules != null)
                        {
                            candidates.Clear();
                            for (int t = 0; t < tileCount; t++)
                            {
                                rules.Spend();
                                if ((!rules.IncludeUnobservedTiles && model.Frequencies[t] == 0) || !rules.Allows(idx,t)) continue;
                                bool valid = true;
                                for (int j = 0; valid && j < neighbors.Count; j++)
                                {
                                    int n = neighbors[j], direction = neighborDirections[j];
                                    if (known[n])
                                        valid = rules.Pair(direction,t,workingIndices[n]);
                                    else if (editable[n])
                                    {
                                        valid = false;
                                        for (int next = 0; !valid && next < tileCount; next++)
                                            if ((rules.IncludeUnobservedTiles || model.Frequencies[next] > 0) && rules.Allows(n,next))
                                                valid = rules.Pair(direction,t,next);
                                    }
                                }
                                if (valid) candidates.Add(t);
                            }
                            if (candidates.Count == 0)
                            {
                                result.Contradictions++;
                                result.Message = $"Markov: no geometrically possible candidate at ({x},{y},{z}).";
                                return result;
                            }
                        }

                        // Calcular distribución de transición para esta celda
                        if (contextDirs.Count == 0)
                        {
                            // Sin vecinos conocidos (ej. esquina inicial (0,0,0)): usar frecuencia global P(t)
                            for (int t = 0; t < tileCount; t++)
                                probs[t] = model.GlobalProbability(t);
                        }
                        else
                        {
                            // Combinar probabilidades condicionales con media geométrica
                            int k = contextDirs.Count;
                            double invK = 1.0 / k;
                            double sum = 0.0;

                            for (int t = 0; t < tileCount; t++)
                            {
                                if (rules != null && !candidates.Contains(t)) { probs[t] = 0; continue; }
                                double prod = 1.0;
                                for (int c = 0; c < k; c++)
                                {
                                    prod *= model.GetConditionalProbability(contextDirs[c], contextTiles[c], t);
                                }

                                probs[t] = prod > 0.0 ? Math.Pow(prod, invK) : 0.0;
                                sum += probs[t];
                            }

                            // Respaldo (fallback) si hubo conflicto 0 entre vecinos: promedio aritmético
                            if (sum <= 0.0)
                            {
                                result.Fallbacks++;
                                for (int t = 0; t < tileCount; t++)
                                {
                                    if (rules != null && !candidates.Contains(t)) { probs[t] = 0; continue; }
                                    double avg = 0.0;
                                    for (int c = 0; c < k; c++)
                                    {
                                        avg += model.GetConditionalProbability(contextDirs[c], contextTiles[c], t);
                                    }

                                    probs[t] = avg / k;
                                    sum += probs[t];
                                }
                            }

                            // Respaldo final si tampoco hubo datos: frecuencia global
                            if (sum <= 0.0)
                            {
                                for (int t = 0; t < tileCount; t++)
                                    probs[t] = model.GlobalProbability(t);
                            }
                        }

                        if (rules?.WeightPolicy != null)
                        {
                            var observations = new List<(int Direction,int State)>(contextDirs.Count);
                            for (int c = 0; c < contextDirs.Count; c++)
                                observations.Add((contextDirs[c], contextTiles[c]));
                            probs = rules.WeightPolicy(new Vector3Int(x, y, z), candidates, observations, model, probs);
                        }
                        int chosen = rules == null ? SampleDistribution(probs, rng) :
                            CastleWFCGenerator.ChooseWeighted(candidates,probs,rng);
                        workingIndices[idx] = chosen;
                        known[idx] = true;
                        result.Observations++;
                    }
                }
            }

            // 3. Construir el mapa propuesta clonando el original y modificando SOLO celdas editables
            CastleMapData proposal = sourceMap.Clone();
            for (int y = 0; y < height; y++)
            {
                for (int z = 0; z < depth; z++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = sourceMap.GetIndex(x, y, z);
                        if (!editable[idx]) continue;

                        proposal.SetCell(x, y, z, model.GetTileId(workingIndices[idx]));
                    }
                }
            }

            result.Success = true;
            result.ResultMap = proposal;
            result.Message =
                $"Markov 3D completado (semilla {seed}): {editableCount} celdas generadas, " +
                $"{result.Fallbacks} respaldos (fallbacks) en bordes conflictivos.";
            return result;
        }

        private static int SampleDistribution(double[] probs, System.Random rng)
        {
            double total = 0.0;
            for (int i = 0; i < probs.Length; i++)
            {
                if (probs[i] > 0.0) total += probs[i];
            }

            if (total <= 0.0)
                return rng.Next(probs.Length);

            double roll = rng.NextDouble() * total;
            int last = 0;

            for (int i = 0; i < probs.Length; i++)
            {
                if (probs[i] <= 0.0) continue;
                last = i;
                roll -= probs[i];
                if (roll < 0.0) return i;
            }

            return last;
        }
    }
}
