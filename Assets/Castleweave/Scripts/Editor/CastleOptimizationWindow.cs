using System;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using UnityEditor;
using UnityEngine;

namespace CastlePCG.Editor
{
    public sealed partial class CastleConstructionWindow
    {
        [SerializeField] private bool showOptimization = true;
        [SerializeField] private bool showMetrics, showAccess, showContinuity;
        [SerializeField] private CastleHeuristicSettings evaluationSettings = new CastleHeuristicSettings();
        [SerializeField] private int alternativeCount = 5, attemptLimit = 20;
        [SerializeField] private float optimizationBudget = 5;
        [SerializeField] private bool optimizeRegion = true;

        private CastleOptimizationService optimization;
        private CastleRankedCandidate optimizationSelection;
        private CastleEvaluationResult currentEvaluation;
        private readonly CastleGenerationCache optimizationCache = new CastleGenerationCache();

        private CastleDocument[] ReadCorpus()
        {
            training ??= CastleTrainingLibrary.Read(target.Corpus, target.Catalog);
            return corpusIndex == 0 ? training : corpusIndex == 1 ? training.Take(target.Corpus.Length).ToArray() :
                new[] { training[Mathf.Clamp(corpusIndex - 2, 0, training.Length - 1)] };
        }

        private void DrawOptimization()
        {
            EditorGUILayout.Space();
            showOptimization = EditorGUILayout.Foldout(showOptimization, "Optimization", true);
            if (!showOptimization) return;

            bool running = optimization?.Done == false;
            using (new EditorGUI.DisabledScope(running))
            {
                EditorGUI.BeginChangeCheck();
                evaluationSettings.profile = (CastleProfile)EditorGUILayout.EnumPopup("Perfil", evaluationSettings.profile);
                evaluationSettings.accessibility = Weight("Accesibilidad", evaluationSettings.accessibility);
                evaluationSettings.continuity = Weight("Continuidad", evaluationSettings.continuity);
                evaluationSettings.distribution = Weight("Distribución", evaluationSettings.distribution);
                evaluationSettings.variety = Weight("Variedad", evaluationSettings.variety);
                evaluationSettings.isolatedPenalty = EditorGUILayout.Slider("Penalización por aislamiento",
                    evaluationSettings.isolatedPenalty, 0, 1);
                evaluationSettings.openPerimeterPenalty = EditorGUILayout.Slider("Penalización por perímetro abierto",
                    evaluationSettings.openPerimeterPenalty, 0, 1);
                evaluationSettings.verticalVariety = EditorGUILayout.Toggle("Variedad vertical", evaluationSettings.verticalVariety);
                evaluationSettings.detailVariety = EditorGUILayout.Toggle("Variedad de Detail", evaluationSettings.detailVariety);
                evaluationSettings.customDistribution = EditorGUILayout.Toggle("Distribución personalizada",
                    evaluationSettings.customDistribution);
                if (evaluationSettings.customDistribution)
                    evaluationSettings.target = EditorGUILayout.Vector4Field("Torre / arquitectura / camino / abierto",
                        evaluationSettings.target);
                if (EditorGUI.EndChangeCheck())
                {
                    if (optimization != null)
                    {
                        ClearProposal();
                        Rebuild();
                    }
                    currentEvaluation = null;
                }

                alternativeCount = EditorGUILayout.IntSlider("Alternativas", alternativeCount, 1, 30);
                attemptLimit = EditorGUILayout.IntSlider("Intentos máximos", Mathf.Max(attemptLimit, alternativeCount),
                    alternativeCount, 120);
                optimizationBudget = EditorGUILayout.Slider("Presupuesto activo (s)", optimizationBudget, .25f, 120);
                using (new EditorGUI.DisabledScope(region == null))
                    optimizeRegion = EditorGUILayout.Toggle("Usar región seleccionada", optimizeRegion);
                EditorGUILayout.LabelField("Ámbito", region != null && optimizeRegion ? "Región" : "Global");
                EditorGUILayout.LabelField("Configuración de generación", $"{algorithm} · semilla {seed} · " +
                    (coordinated ? $"pisos 0–{level}" : $"{layer} · piso {level}"));
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Evaluar original")) Run(() =>
                        currentEvaluation = CastleHeuristicEvaluator.Evaluate(target.Read(), target.Catalog,
                            evaluationSettings, ReadCorpus()));
                    if (GUILayout.Button("Generar y ordenar")) StartOptimization();
                }
            }
            if (running && GUILayout.Button("Cancelar búsqueda"))
            {
                optimization.Cancel();
                EditorApplication.update -= AdvanceOptimization;
            }

            showAccess = EditorGUILayout.Toggle("Overlay de accesibilidad", showAccess);
            showContinuity = EditorGUILayout.Toggle("Overlay de continuidad", showContinuity);
            showMetrics = EditorGUILayout.Toggle("Métricas y explicación", showMetrics);
            var original = optimization?.Original ?? currentEvaluation;
            if (original == null) return;

            DrawScores(original, optimizationSelection?.Evaluation);
            if (optimization == null) return;

            EditorGUILayout.LabelField($"{optimization.Completion} · {optimization.Attempts.Count} intentos · " +
                $"{optimization.Ranked.Count} válidas · {optimization.InvalidCount} inválidas · " +
                $"{optimization.DuplicateCount} duplicadas · {optimization.ElapsedMs:F1} ms", EditorStyles.wordWrappedLabel);
            if (optimization.Done && !optimization.FoundImprovement)
                EditorGUILayout.HelpBox("No se encontró una mejora del original con los criterios actuales.", MessageType.Info);

            using (new EditorGUI.DisabledScope(running))
            {
                if (GUILayout.Toggle(optimizationSelection == null, $"Original · {Format(original.Score)}", "Button") &&
                    optimizationSelection != null) PreviewOptimization(null);
                foreach (var candidate in optimization.Ranked)
                {
                    string recommendation = candidate == optimization.Recommended ? " · Recomendada" : "";
                    string label = $"{Format(candidate.Evaluation.Score)} ({Delta(candidate.DifferenceFrom(original))}) · " +
                        $"{candidate.Algorithm} {candidate.Seed} · {candidate.ChangedElements} cambios{recommendation}";
                    if (GUILayout.Toggle(candidate == optimizationSelection, label, "Button") && candidate != optimizationSelection)
                        PreviewOptimization(candidate);
                    if (candidate == optimizationSelection)
                    {
                        EditorGUILayout.LabelField($"Seleccionada · generación {candidate.GenerationMs:F1} ms · " +
                            $"evaluación {candidate.EvaluationMs:F1} ms");
                        if (candidate.Diagnostics.Count != 0)
                            EditorGUILayout.HelpBox(string.Join("\n", candidate.Diagnostics), MessageType.Info);
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(optimizationSelection == null))
                        if (GUILayout.Button("Aceptar alternativa"))
                            Run(() => Commit(session.Accept(target.Read()), "Castleweave: Accept optimized"));
                    if (GUILayout.Button("Rechazar alternativas"))
                    {
                        ClearProposal();
                        currentEvaluation = original;
                        Rebuild();
                    }
                }
            }

            if (showMetrics)
                foreach (var attempt in optimization.Attempts.Where(a => a.Status != "Valid"))
                    EditorGUILayout.HelpBox($"{attempt.Status} · semilla {attempt.Seed} · {attempt.Milliseconds:F1} ms\n" +
                        attempt.Diagnostic, attempt.Status == "Invalid" ? MessageType.Warning : MessageType.Info);
        }

        private static float Weight(string label, float value) =>
            Mathf.Max(0, EditorGUILayout.FloatField(label + " (0 desactiva)", value));

        private static string Format(float? score) => score.HasValue ? score.Value.ToString("F2") : "N/A";
        private static string Delta(float? score) => score.HasValue ? score.Value.ToString("+0.00;-0.00;0.00") : "N/A";

        private void DrawScores(CastleEvaluationResult original, CastleEvaluationResult selected)
        {
            EditorGUILayout.LabelField(selected == null ? $"Original · {Format(original.Score)} / 100" :
                $"Original {Format(original.Score)} → Selección {Format(selected.Score)} ({Delta(selected.Score - original.Score)})",
                EditorStyles.boldLabel);
            for (int i = 0; i < original.Heuristics.Count; i++)
            {
                var before = original.Heuristics[i];
                var after = selected?.Heuristics[i];
                string label = $"{before.Kind} · {Format(before.Score)}";
                if (after != null)
                    label += $" → {Format(after.Score)} ({Delta(after.Score - before.Score)})";
                var rect = EditorGUILayout.GetControlRect();
                EditorGUI.ProgressBar(rect, (after ?? before).Score.GetValueOrDefault() / 100f, label);
                if (showMetrics)
                {
                    float usedWeight = (selected ?? original).Weights[before.Kind];
                    EditorGUILayout.HelpBox($"{(after ?? before).Explanation}\nPeso efectivo: {usedWeight:P1}\n" +
                        string.Join(" · ", (after ?? before).Metrics.Select(p => $"{p.Key} {p.Value:F2}")), MessageType.None);
                }
            }
        }

        private void StartOptimization() => Run(() =>
        {
            ClearProposal();
            Rebuild();
            bool useRegion = optimizeRegion && region.HasValue;
            var options = new CastleOptimizationOptions
            {
                alternatives = alternativeCount, maxAttempts = attemptLimit, budgetSeconds = optimizationBudget,
                seed = seed, level = level, algorithm = algorithm, intensity = intensity, layer = layer,
                coordinated = coordinated, passes = passes, region = useRegion ? region : null, procedural = procedural.Copy()
            };
            optimization = new CastleOptimizationService(target.Read(), target.Catalog, ReadCorpus(),
                evaluationSettings, options, optimizationCache);
            EditorApplication.update -= AdvanceOptimization;
            EditorApplication.update += AdvanceOptimization;
        });

        private void AdvanceOptimization()
        {
            if (!target || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ClearProposal();
                return;
            }
            if (target.Json != boundJson)
            {
                Reload();
                return;
            }
            Run(() =>
            {
                try { optimization?.Step(); }
                catch { optimization?.Cancel(); throw; }
                finally
                {
                    if (optimization?.Done != false) EditorApplication.update -= AdvanceOptimization;
                }
            });
        }

        private void PreviewOptimization(CastleRankedCandidate candidate) => Run(() =>
        {
            session.Reject();
            if (candidate != null) optimization.Stage(candidate, target.Read(), session);
            optimizationSelection = candidate;
            Rebuild();
        });

        private void ClearOptimization()
        {
            EditorApplication.update -= AdvanceOptimization;
            optimization = null;
            optimizationSelection = null;
            currentEvaluation = null;
        }

        private void DrawOptimizationOverlay(float size)
        {
            var evaluation = optimizationSelection?.Evaluation ?? optimization?.Original ?? currentEvaluation;
            if (evaluation == null) return;
            void Marks(CastleHeuristicKind kind, Color positive, Color problem)
            {
                var score = evaluation.Heuristics[(int)kind];
                if (score.Domain is CastleRegion bounds && bounds.Min.y == level)
                    DrawRect(bounds, size, new Color(positive.r, positive.g, positive.b, .045f));
                foreach (var c in score.PositiveCells.Where(c => c.y == level))
                    DrawRect(new CastleRegion(c, c), size, positive);
                foreach (var c in score.ProblemCells.Where(c => c.y == level))
                    DrawRect(new CastleRegion(c, c), size, problem);
            }

            if (showAccess)
                Marks(CastleHeuristicKind.Accessibility, new Color(.15f, .95f, .6f, .16f), new Color(1, .25f, .2f, .30f));
            if (showContinuity)
                Marks(CastleHeuristicKind.Continuity, new Color(.25f, .65f, 1, .13f), new Color(1, .59f, .2f, .28f));
        }
    }
}
