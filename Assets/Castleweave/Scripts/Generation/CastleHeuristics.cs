using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    public enum CastleProfile { Compact, Courtyard, WalledSettlement, Free }
    public enum CastleHeuristicKind { Accessibility, Continuity, Distribution, Variety }

    [Serializable]
    public sealed class CastleHeuristicSettings
    {
        public CastleProfile profile;
        [Min(0)] public float accessibility = 40, continuity = 30, distribution = 20, variety = 10;
        [Range(0, 1)] public float isolatedPenalty = .2f, openPerimeterPenalty = .15f;
        public bool verticalVariety, detailVariety, customDistribution;
        public Vector4 target = new Vector4(.18f, .12f, .22f, .48f);

        internal float Weight(CastleHeuristicKind kind) => kind switch
        {
            CastleHeuristicKind.Accessibility => accessibility,
            CastleHeuristicKind.Continuity => continuity,
            CastleHeuristicKind.Distribution => distribution,
            _ => variety
        };

        internal CastleHeuristicSettings Copy() => (CastleHeuristicSettings)MemberwiseClone();
    }

    public sealed class CastleHeuristicScore
    {
        public CastleHeuristicKind Kind { get; }
        public float? Score { get; }
        public string Explanation { get; }
        public IReadOnlyDictionary<string, float> Metrics { get; }
        public IReadOnlyList<Vector3Int> ProblemCells { get; }
        public IReadOnlyList<Vector3Int> PositiveCells { get; }
        public CastleRegion? Domain { get; }

        internal CastleHeuristicScore(CastleHeuristicKind kind, float? score, string explanation,
            Dictionary<string, float> metrics, IEnumerable<Vector3Int> problems = null,
            IEnumerable<Vector3Int> positive = null, CastleRegion? domain = null)
        {
            Kind = kind;
            Score = score.HasValue ? Mathf.Clamp(score.Value, 0, 100) : (float?)null;
            Explanation = explanation;
            Metrics = new System.Collections.ObjectModel.ReadOnlyDictionary<string, float>(metrics);
            ProblemCells = Array.AsReadOnly(problems?.Distinct().ToArray() ?? Array.Empty<Vector3Int>());
            PositiveCells = Array.AsReadOnly(positive?.Distinct().ToArray() ?? Array.Empty<Vector3Int>());
            Domain = domain;
        }
    }

    public sealed class CastleEvaluationResult
    {
        public CastleProfile Profile { get; }
        public float? Score { get; }
        public IReadOnlyList<CastleHeuristicScore> Heuristics { get; }
        public IReadOnlyDictionary<CastleHeuristicKind, float> Weights { get; }

        internal CastleEvaluationResult(CastleHeuristicSettings settings, CastleHeuristicScore[] scores)
        {
            Profile = settings.profile;
            Heuristics = Array.AsReadOnly(scores);
            var active = scores.ToDictionary(s => s.Kind, s =>
            {
                float weight = settings.Weight(s.Kind);
                return s.Score.HasValue && CastleDocument.Finite(weight) ? Math.Max(0d, weight) : 0d;
            });
            double sum = active.Values.Sum();
            Weights = new System.Collections.ObjectModel.ReadOnlyDictionary<CastleHeuristicKind, float>(
                active.ToDictionary(pair => pair.Key, pair => sum == 0 ? 0f : (float)(pair.Value / sum)));
            Score = sum == 0 ? (float?)null : scores.Sum(s => s.Score.GetValueOrDefault() * Weights[s.Kind]);
        }
    }

    public static class CastleHeuristicEvaluator
    {
        private static readonly CastleDirection[] Horizontal = { CastleDirection.North, CastleDirection.East,
            CastleDirection.South, CastleDirection.West };

        public static CastleEvaluationResult Evaluate(CastleDocument doc, CWCatalog catalog,
            CastleHeuristicSettings settings, IEnumerable<CastleDocument> references = null)
        {
            if (doc == null || catalog == null || settings == null) throw new ArgumentNullException();
            var ground = doc.Elements.Where(e => e.cell.y == 0).ToLookup(e => e.cell);
            var defensive = doc.Elements.Where(IsDefensive).ToDictionary(e => e.cell);
            return new CastleEvaluationResult(settings, new[]
            {
                Accessibility(doc, catalog, settings.profile, ground, defensive),
                Continuity(doc, catalog, settings, defensive),
                Distribution(doc, settings, references),
                Variety(doc, settings)
            });
        }

        private static bool IsDefensive(CastleElement e) =>
            (e.layer is CastleLayer.Architecture or CastleLayer.Upper) &&
            (e.state is CastleState.Wall or CastleState.Gate or CastleState.Tower);

        private static HashSet<Vector3Int> Flood(IEnumerable<Vector3Int> starts, Func<Vector3Int, IEnumerable<Vector3Int>> edges)
        {
            var visited = new HashSet<Vector3Int>(starts);
            var queue = new Queue<Vector3Int>(visited);
            while (queue.Count > 0)
                foreach (var next in edges(queue.Dequeue()))
                    if (visited.Add(next)) queue.Enqueue(next);
            return visited;
        }

        private static List<HashSet<Vector3Int>> Components(IEnumerable<Vector3Int> cells,
            Func<Vector3Int, IEnumerable<Vector3Int>> edges)
        {
            var components = new List<HashSet<Vector3Int>>();
            var remaining = new HashSet<Vector3Int>(cells);
            // Iterating the original order also makes component ties deterministic.
            foreach (var cell in cells)
            {
                if (!remaining.Contains(cell)) continue;
                var connected = Flood(new[] { cell }, edges);
                remaining.ExceptWith(connected);
                components.Add(connected);
            }
            return components;
        }

        private static CastleHeuristicScore Accessibility(CastleDocument doc, CWCatalog catalog, CastleProfile profile,
            ILookup<Vector3Int, CastleElement> ground, Dictionary<Vector3Int, CastleElement> defensive)
        {
            var gates = new Dictionary<Vector3Int, CastleElement>();
            var walkable = new HashSet<Vector3Int>();
            foreach (var group in ground)
            {
                var architecture = group.Where(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown).ToArray();
                if (architecture.Length != 0)
                {
                    if (architecture.Length != 1 || architecture[0].state != CastleState.Gate ||
                        catalog.Find(architecture[0].assetId) == null) continue;
                    gates[group.Key] = architecture[0];
                }
                if (gates.ContainsKey(group.Key) ||
                    group.Any(e => e.layer == CastleLayer.Ground && CastleConnectivity.IsWalkable(e.state)))
                    walkable.Add(group.Key);
            }

            bool CanExit(Vector3Int cell, CastleDirection direction) => !gates.TryGetValue(cell, out var gate) ||
                CastleConnectivity.Port(catalog.Require(gate.assetId), direction, gate.rotation) != "WALL";

            IEnumerable<Vector3Int> Edges(Vector3Int cell)
            {
                foreach (var direction in Horizontal)
                {
                    var next = cell + CastleConnectivity.Offset(direction);
                    if (walkable.Contains(next) && CanExit(cell, direction) &&
                        CanExit(next, CastleConnectivity.Opposite(direction))) yield return next;
                }
            }

            var wallBase = defensive.Keys.Where(c => c.y == 0).ToArray();
            var min = wallBase.Length == 0 ? Vector3Int.zero : wallBase.Aggregate(Vector3Int.Min);
            var max = wallBase.Length == 0 ? new Vector3Int(doc.Width - 1, 0, doc.Depth - 1) : wallBase.Aggregate(Vector3Int.Max);
            var domain = new CastleRegion(min, max);
            bool Inside(Vector3Int c) => c.x >= min.x && c.x <= max.x && c.z >= min.z && c.z <= max.z;
            bool Boundary(Vector3Int c) => c.x == min.x || c.x == max.x || c.z == min.z || c.z == max.z;
            var goals = walkable.Where(Inside).OrderBy(docIndex).ToArray();
            int docIndex(Vector3Int cell) => doc.ColumnIndex(cell.x, cell.z);
            IEnumerable<Vector3Int> DomainEdges(Vector3Int cell) => Edges(cell).Where(Inside);
            var entries = gates.Keys.Where(c => Inside(c) && Horizontal.Any(d =>
            {
                var opposite = CastleConnectivity.Opposite(d);
                var next = c + CastleConnectivity.Offset(d);
                var prev = c + CastleConnectivity.Offset(opposite);
                bool Passable(Vector3Int p, CastleDirection facing) =>
                    !doc.Contains(p) || walkable.Contains(p) && CanExit(p, facing);
                return CanExit(c, d) && CanExit(c, opposite) && Passable(next, opposite) && Passable(prev, d)
                    && (walkable.Contains(next) || walkable.Contains(prev));
            })).ToArray();
            var starts = entries.AsEnumerable();
            if (profile is CastleProfile.Free or CastleProfile.Courtyard)
                starts = starts.Concat(goals.Where(c => Boundary(c) && !gates.ContainsKey(c)));
            var reached = Flood(starts, DomainEdges);
            var components = Components(goals, DomainEdges);
            var missing = goals.Where(c => !reached.Contains(c));
            return new CastleHeuristicScore(CastleHeuristicKind.Accessibility,
                goals.Length == 0 ? (float?)null : 100f * reached.Count / goals.Length,
                goals.Length == 0 ? "Sin superficie transitable evaluable." :
                "Planta 0, objetivo dentro de la caja defensiva. Compact y WalledSettlement exigen una puerta válida. Courtyard y Free admiten accesos por el borde.",
                new Dictionary<string, float> { ["Entradas"] = entries.Length, ["Transitables"] = goals.Length,
                    ["Alcanzables"] = reached.Count, ["Inaccesibles"] = goals.Length - reached.Count,
                    ["Componentes"] = components.Count, ["Componentes sin acceso"] = components.Count(c => !c.Overlaps(reached)) },
                missing, goals.Where(reached.Contains), domain);
        }

        private static CastleHeuristicScore Continuity(CastleDocument doc, CWCatalog catalog,
            CastleHeuristicSettings settings, Dictionary<Vector3Int, CastleElement> defensive)
        {
            string Port(CastleElement e, CastleDirection d) => catalog.Find(e.assetId) is CWModule module
                ? CastleConnectivity.Port(module, d, e.rotation) : null;

            IEnumerable<Vector3Int> Edges(Vector3Int cell)
            {
                foreach (var d in Horizontal.Concat(new[] { CastleDirection.Up, CastleDirection.Down }))
                {
                    var next = cell + CastleConnectivity.Offset(d);
                    if (!defensive.TryGetValue(next, out var other)) continue;
                    var port = Port(defensive[cell], d);
                    var matched = Port(other, CastleConnectivity.Opposite(d));
                    if (port == matched && (port == "WALL" || port != null && port.StartsWith("STACK", StringComparison.Ordinal)))
                        yield return next;
                }
            }

            var cells = defensive.Keys.OrderBy(c => c.y).ThenBy(c => doc.ColumnIndex(c.x, c.z)).ToArray();
            var components = Components(cells, Edges);
            var primary = components.OrderByDescending(c => c.Count).FirstOrDefault() ?? new HashSet<Vector3Int>();
            int isolated = components.Count(c => c.Count == 1);
            var free = cells.Where(c => Horizontal.Any(d => Port(defensive[c], d) == "WALL" &&
                (!defensive.TryGetValue(c + CastleConnectivity.Offset(d), out var other) ||
                Port(other, CastleConnectivity.Opposite(d)) != "WALL"))).ToArray();

            // Peel branch ends on the base plane. A nonempty 2-core in an undirected graph contains a cycle.
            var core = new HashSet<Vector3Int>(primary.Where(c => c.y == 0));
            var degrees = core.ToDictionary(c => c, c => Edges(c).Count(core.Contains));
            var leaves = new Queue<Vector3Int>(core.Where(c => degrees[c] < 2));
            while (leaves.Count > 0)
            {
                var leaf = leaves.Dequeue();
                if (!core.Remove(leaf)) continue;
                foreach (var neighbor in Edges(leaf).Where(core.Contains))
                    if (--degrees[neighbor] == 1) leaves.Enqueue(neighbor);
            }

            bool closed = core.Count != 0;
            bool expectsClosed = settings.profile is CastleProfile.Compact or CastleProfile.WalledSettlement;
            float? score = cells.Length == 0 ? (float?)null : 100f * (primary.Count / (float)cells.Length -
                Mathf.Clamp01(settings.isolatedPenalty) * isolated / cells.Length -
                (expectsClosed && !closed ? Mathf.Clamp01(settings.openPerimeterPenalty) : 0));
            return new CastleHeuristicScore(CastleHeuristicKind.Continuity, score,
                cells.Length == 0 ? "Sin estructuras defensivas." :
                "Se cuentan enlaces WALL y STACK compatibles. El perímetro cerrado requiere un ciclo en la base del componente principal.",
                new Dictionary<string, float> { ["Defensas"] = cells.Length, ["Componente principal"] = primary.Count,
                    ["Componentes"] = components.Count, ["Aislados"] = isolated, ["Celdas con puerto libre"] = free.Length,
                    ["Ciclo basal"] = closed ? 1 : 0 },
                cells.Where(c => !primary.Contains(c)).Concat(free).Concat(components.Where(c => c.Count == 1).SelectMany(c => c)),
                cells.Where(primary.Contains));
        }

        public static Vector4 DistributionOf(CastleDocument doc)
        {
            int area = doc.Width * doc.Depth;
            var counts = Vector4.zero;
            var byCell = doc.Elements.Where(e => e.cell.y == 0 && e.layer != CastleLayer.Detail).ToLookup(e => e.cell);
            foreach (var group in byCell)
            {
                if (group.Any(e => e.state == CastleState.Tower)) counts.x++;
                else if (group.Any(e => e.layer != CastleLayer.Ground)) counts.y++;
                else if (group.Any(e => e.state == CastleState.Path)) counts.z++;
                else if (group.Any(e => CastleConnectivity.IsWalkable(e.state))) counts.w++;
            }
            return counts / area;
        }

        public static Vector4 DistributionTarget(CastleHeuristicSettings settings, IEnumerable<CastleDocument> references)
        {
            int index = settings.profile == CastleProfile.Compact ? 0 :
                settings.profile == CastleProfile.Courtyard ? 1 : 2;
            var reference = references?.Skip(index).FirstOrDefault();
            var target = settings.customDistribution ? settings.target :
                settings.profile == CastleProfile.Free ? new Vector4(.05f, .15f, .15f, .65f) :
                reference == null ? settings.target : DistributionOf(reference);
            for (int i = 0; i < 4; i++)
                target[i] = CastleDocument.Finite(target[i]) ? Mathf.Clamp01(target[i]) : 0;
            float sum = target.x + target.y + target.z + target.w;
            return sum > 1 ? target / sum : target;
        }

        private static CastleHeuristicScore Distribution(CastleDocument doc, CastleHeuristicSettings settings,
            IEnumerable<CastleDocument> references)
        {
            var observed = DistributionOf(doc);
            var target = DistributionTarget(settings, references);
            var difference = observed - target;
            float empty = 1 - observed.x - observed.y - observed.z - observed.w;
            float error = (Mathf.Abs(difference.x) + Mathf.Abs(difference.y) + Mathf.Abs(difference.z) +
                Mathf.Abs(difference.w) + Mathf.Abs(difference.x + difference.y + difference.z + difference.w)) * .5f;
            var area = (float)doc.Width * doc.Depth;
            float gardens = doc.Elements.Where(e => e.cell.y == 0 && e.state == CastleState.Nature)
                .Select(e => e.cell).Distinct().Count() / area;
            return new CastleHeuristicScore(CastleHeuristicKind.Distribution, empty >= 1 ? 0 : 100 * (1 - error),
                "Distancia de variación total sobre torre, otra arquitectura, camino, espacio abierto y vacío. Vegetación se informa por separado.",
                new Dictionary<string, float> { ["Torres %"] = 100 * observed.x, ["Otra arquitectura %"] = 100 * observed.y,
                    ["Caminos %"] = 100 * observed.z, ["Abierto %"] = 100 * observed.w, ["Vacío %"] = 100 * empty,
                    ["Vegetación %"] = 100 * gardens, ["Objetivo torres %"] = 100 * target.x,
                    ["Objetivo arquitectura %"] = 100 * target.y, ["Objetivo caminos %"] = 100 * target.z,
                    ["Objetivo abierto %"] = 100 * target.w, ["Desviación %"] = 100 * error });
        }

        private static CastleHeuristicScore Variety(CastleDocument doc, CastleHeuristicSettings settings)
        {
            var structure = doc.Elements.Where(e => e.layer == CastleLayer.Architecture ||
                e.layer == CastleLayer.Crown && (settings.verticalVariety || e.cell.y == 0) ||
                settings.verticalVariety && e.layer == CastleLayer.Upper ||
                settings.detailVariety && e.layer == CastleLayer.Detail).ToArray();
            var types = structure.GroupBy(e => e.state).Select(g => g.Count()).ToArray();
            var variants = structure.GroupBy(e => string.IsNullOrEmpty(e.assetId) ? e.state.ToString() : e.assetId)
                .Select(g => g.Count()).ToArray();
            float Diversity(int[] bins, int cap)
            {
                if (structure.Length <= 1) return 1;
                float concentration = bins.Sum(n => (n / (float)structure.Length) * (n / (float)structure.Length));
                return Mathf.Clamp01((1 - concentration) / (1 - 1f / Math.Min(cap, structure.Length)));
            }

            float semantic = Diversity(types, 3), variation = Diversity(variants, 4);
            var heights = structure.Where(e => e.layer != CastleLayer.Detail).GroupBy(e => (e.cell.x, e.cell.z))
                .Select(column => column.Max(e => e.cell.y)).Distinct().Count();
            float score = 100 * (.65f * semantic + .35f * variation);
            var activeDetails = doc.Elements.Where(e => e.layer == CastleLayer.Detail).ToArray();
            float detailPerCell = activeDetails.Length / (float)(doc.Width * doc.Depth);
            if (settings.detailVariety) score *= 1 - .3f * Mathf.Clamp01((detailPerCell - 1.25f) / 1.25f);
            if (settings.verticalVariety && doc.Levels > 1 && structure.Any(e => e.cell.y > 0))
            {
                int tallest = structure.Max(e => e.cell.y);
                int heightGoal = settings.profile == CastleProfile.Compact ? 3 : 4;
                score = .9f * score + 10 * Mathf.Clamp01(heights / 2f);
                score *= 1 - .2f * Mathf.Clamp01((tallest - heightGoal) / 3f);
            }
            return new CastleHeuristicScore(CastleHeuristicKind.Variety,
                structure.Length == 0 ? (float?)null : score,
                structure.Length == 0 ? "Sin piezas en las capas habilitadas." :
                "Diversidad de Simpson normalizada con metas de tres estados y cuatro variantes, acotadas al tamaño de la muestra.",
                new Dictionary<string, float> { ["Piezas"] = structure.Length, ["Estados"] = types.Length,
                    ["Familias"] = structure.Select(e => e.family).Distinct().Count(), ["Variantes"] = variants.Length,
                    ["Alturas de columna"] = heights, ["Detalles por celda basal"] = detailPerCell, ["Remates"] = structure.Where(e => e.layer == CastleLayer.Crown)
                        .Select(e => e.assetId).Distinct().Count(),
                    ["Variante dominante %"] = structure.Length == 0 ? 0 : 100f * variants.Max() / structure.Length });
        }
    }
}
