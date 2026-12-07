using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEngine;
using UnityEngine.UIElements;

namespace CastlePCG.Runtime
{
    internal sealed class CastleRuntimeUI : IDisposable
    {
        private static readonly Color Cream = new Color(.96f, .92f, .81f);
        private static readonly Color Ink = new Color(.16f, .21f, .15f);
        private static readonly Color Paper = new Color(.91f, .88f, .77f, .97f);
        private static readonly Color Dark = new Color(.14f, .20f, .15f, .96f);
        private static readonly string[] Categories = { "Muros", "Torres", "Edificios", "Puertas", "Tejados", "Terreno", "Naturaleza", "Accesorios" };
        private readonly CastleRuntimeSession player;
        private readonly VisualElement root, hud, palette, modalLayer;
        private readonly ScrollView side, modules;
        private readonly Label toolLabel, layerLabel, state, hint, selectionLabel, algorithmProgress, score, details;
        private readonly Button undo, redo, regional, global, optimize, accept, reject;
        private readonly EnumField layer, algorithm;
        private readonly IntegerField seed, count;
        private readonly Slider intensity;
        private readonly Toggle coordinated, region;
        private readonly DropdownField corpus;
        private CastleProceduralSettings procedural = CastleProceduralSettings.For(CastleStyle.CompactCastle);
        private readonly Slider verticalGrowth, detailDensity, architectureDensity;
        private readonly IntegerField maxUpper;
        private readonly Foldout advanced, stages;
        private readonly VisualElement ranking;
        private readonly Dictionary<CastlePasses, Toggle> passes = new Dictionary<CastlePasses, Toggle>();
        private readonly Dictionary<CastleRuntimeTool, Button> toolButtons = new Dictionary<CastleRuntimeTool, Button>();
        private int group;
        private CastleOptimizationService lastSearch;
        private CastleRankedCandidate lastCandidate;
        private int lastAttempts = -1;
        private CastleEvaluationResult lastEvaluation;

        public CastleRuntimeUI(CastleRuntimeSession owner, VisualElement documentRoot)
        {
            player = owner;
            root = documentRoot;
            root.Clear();
            root.pickingMode = PickingMode.Ignore;
            root.style.color = Ink;
            hud = new VisualElement { pickingMode = PickingMode.Ignore };
            hud.style.flexGrow = 1;
            root.Add(hud);

            var top = Panel(hud, true);
            Pin(top, 14, 14, 14, null);
            top.style.flexDirection = FlexDirection.Row;
            top.style.alignItems = Align.Center;
            var title = Text(top, "CASTLEWEAVE", 22, Cream);
            title.style.marginRight = 17;
            Button(top, "Menú", ToggleMenu);
            Button(top, "Nuevo", NewDialog);
            Button(top, "Guardar", () => SavesDialog(true));
            Button(top, "Cargar", () => SavesDialog(false));
            undo = Button(top, "Deshacer", player.Undo);
            redo = Button(top, "Rehacer", player.Redo);
            Button(top, "Ajustes", SettingsDialog);
            Button(top, "Generación", () => side.style.display = side.resolvedStyle.display == DisplayStyle.None ? DisplayStyle.Flex : DisplayStyle.None);
            Button(top, "Presentación", player.TogglePresentation);

            var bottom = Panel(hud, true);
            Pin(bottom, 14, null, 14, 14);
            var toolbar = Row(bottom, true);
            foreach (CastleRuntimeTool tool in Enum.GetValues(typeof(CastleRuntimeTool)))
            {
                var button = Button(toolbar, ToolName(tool), () => player.SetTool(tool));
                toolButtons.Add(tool, button);
            }
            Button(toolbar, "Limpiar", () => player.SelectRegion(null));
            Button(toolbar, "Proteger selección", () => player.ProtectSelection(true));
            Button(toolbar, "Desbloquear", () => player.ProtectSelection(false));
            toolLabel = Text(toolbar, "", 13, Cream);
            toolLabel.style.marginLeft = 8;
            toolLabel.style.flexGrow = 1;

            var levels = Row(bottom, true);
            Button(levels, "− piso", () => player.SetLevel(player.Level - 1));
            layerLabel = Text(levels, "", 14, Cream);
            Button(levels, "+ piso", () => player.SetLevel(player.Level + 1));
            layer = Add(levels, new EnumField(player.Layer));
            layer.style.minWidth = 128;
            layer.RegisterValueChangedCallback(e => player.SetLayer((CastleLayer)e.newValue));
            ToggleField(levels, "Ocultar pisos altos", false, player.SetHideUpper, true);
            Button(levels, "Encuadrar", player.Frame);
            selectionLabel = Text(levels, "", 13, Cream);
            selectionLabel.style.marginLeft = 9;

            palette = Row(bottom, true);
            modules = new ScrollView(ScrollViewMode.Horizontal);
            modules.style.height = 82;
            modules.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            modules.horizontalScrollerVisibility = ScrollerVisibility.Auto;
            modules.contentContainer.style.flexDirection = FlexDirection.Row;
            bottom.Add(modules);
            BuildPalette();

            state = Text(bottom, "", 13, Cream);
            state.style.maxHeight = 38;
            state.style.whiteSpace = WhiteSpace.Normal;
            state.style.unityTextOverflowPosition = TextOverflowPosition.End;
            state.style.textOverflow = TextOverflow.Ellipsis;
            state.style.overflow = Overflow.Hidden;
            hint = Text(bottom, "", 12, new Color(1, .73f, .62f));

            side = new ScrollView();
            side.name = "Procedural";
            Skin(side, false);
            Pin(side, null, 76, 14, 251);
            side.style.width = 355;
            side.style.display = DisplayStyle.None;
            hud.Add(side);
            Text(side, "Generación y optimización", 19, Ink);
            algorithm = Add(side, new EnumField("Algoritmo", PCGAlgorithm.Hybrid));
            seed = Add(side, new IntegerField("Semilla") { value = owner.Document.Seed == 0 ? 11 : owner.Document.Seed });
            intensity = Add(side, new Slider("Intensidad Hybrid", 0, 1) { value = .65f, showInputField = true });
            corpus = Add(side, new DropdownField("Corpus", player.CorpusChoices.ToList(), 0));
            var style = Add(side, new EnumField("Estilo procedural", procedural.style));
            var tuning = Add(side, new Foldout { text = "Alturas, decoración y corpus", value = false });
            verticalGrowth = Add(tuning, new Slider("Preferencia de altura", 0, 2) { value = procedural.heightPreference });
            architectureDensity = Add(tuning, new Slider("Densidad arquitectónica", .1f, 2) { value = procedural.architectureDensity });
            detailDensity = Add(tuning, new Slider("Densidad decorativa", 0, 2) { value = procedural.decorationDensity });
            maxUpper = Add(tuning, new IntegerField("Último nivel Upper") { value = procedural.maximumUpperLevel });
            Button(tuning, "Añadir confirmado al corpus", () =>
            {
                player.AddTrainingExample();
                corpus.choices = player.CorpusChoices.ToList();
            });
            style.RegisterValueChangedCallback(e =>
            {
                procedural = CastleProceduralSettings.For((CastleStyle)e.newValue);
                verticalGrowth.value = procedural.heightPreference;
                detailDensity.value = procedural.decorationDensity;
                architectureDensity.value = procedural.architectureDensity;
                maxUpper.value = procedural.maximumUpperLevel;
                intensity.value = procedural.InitialHybrid;
                player.Settings.profile = procedural.EvaluationProfile;
                side.Q<EnumField>("EvaluationProfile")?.SetValueWithoutNotify(player.Settings.profile);
            });
            coordinated = ToggleField(side, "Pasadas coordinadas", false);
            stages = Add(side, new Foldout { text = "Capas coordinadas · base a piso activo" });
            foreach (var pass in new[] { CastlePasses.Ground, CastlePasses.Architecture, CastlePasses.Upper, CastlePasses.Crown, CastlePasses.Detail })
                passes.Add(pass, ToggleField(stages, pass.ToString(), true));
            stages.style.display = DisplayStyle.None;
            coordinated.RegisterValueChangedCallback(e => stages.style.display = e.newValue ? DisplayStyle.Flex : DisplayStyle.None);
            region = ToggleField(side, "Usar selección para optimizar", true);
            var generation = Row(side);
            global = Button(generation, "Proponer mapa", () => Generate(false, false));
            regional = Button(generation, "Proponer región", () => Generate(false, true));
            algorithmProgress = Text(side, "", 12, Ink);
            algorithmProgress.style.whiteSpace = WhiteSpace.Normal;

            Text(side, "Evaluación", 17, Ink);
            var profile = Add(side, new EnumField("Perfil", player.Settings.profile) { name = "EvaluationProfile" });
            profile.RegisterValueChangedCallback(e => player.Settings.profile = (CastleProfile)e.newValue);
            count = Add(side, new IntegerField("Alternativas (1–10)") { value = 5 });
            var weightPanel = Add(side, new Foldout { text = "Pesos y opciones", value = false });
            Weight(weightPanel, "Accesibilidad", player.Settings.accessibility, v => player.Settings.accessibility = v);
            Weight(weightPanel, "Continuidad", player.Settings.continuity, v => player.Settings.continuity = v);
            Weight(weightPanel, "Distribución", player.Settings.distribution, v => player.Settings.distribution = v);
            Weight(weightPanel, "Variedad", player.Settings.variety, v => player.Settings.variety = v);
            ToggleField(weightPanel, "Variedad vertical", player.Settings.verticalVariety, v => player.Settings.verticalVariety = v);
            ToggleField(weightPanel, "Variedad de Detail", player.Settings.detailVariety, v => player.Settings.detailVariety = v);
            var scoring = Row(side);
            Button(scoring, "Evaluar", () => player.Evaluate(corpus.index));
            optimize = Button(scoring, "Buscar alternativas", () => Generate(true, region.value && player.Selection.HasValue));
            score = Text(side, "", 14, Ink);
            score.style.whiteSpace = WhiteSpace.Normal;
            advanced = Add(side, new Foldout { text = "Diagnósticos", value = false });
            details = Text(advanced, "", 12, Ink);
            details.style.whiteSpace = WhiteSpace.Normal;
            ranking = Add(side, new VisualElement());
            var decision = Row(side);
            accept = Button(decision, "Aceptar", player.Accept);
            reject = Button(decision, "Rechazar", player.Reject);
            Text(side, "Upper conserva el contenido ante contradicciones. Detail usa césped y anclajes aprendidos.", 12, Ink)
                .style.whiteSpace = WhiteSpace.Normal;

            modalLayer = new VisualElement { name = "MenuModal" };
            modalLayer.AddToClassList("cw-block");
            Pin(modalLayer, 0, 0, 0, 0);
            modalLayer.style.alignItems = Align.Center;
            modalLayer.style.justifyContent = Justify.Center;
            modalLayer.style.backgroundColor = new Color(.07f, .12f, .08f, .46f);
            root.Add(modalLayer);
            Menu();
        }

        private void Generate(bool optimizeRequest, bool regionalRequest)
        {
            var activePasses = passes.Where(p => p.Value.value).Aggregate((CastlePasses)0, (mask, p) => mask | p.Key);
            if (coordinated.value && activePasses == 0) throw new InvalidOperationException("Habilita al menos una capa coordinada.");
            int alternatives = Mathf.Clamp(count.value, 1, 10);
            count.SetValueWithoutNotify(alternatives);
            procedural.heightPreference = verticalGrowth.value;
            procedural.decorationDensity = detailDensity.value;
            procedural.architectureDensity = architectureDensity.value;
            procedural.maximumUpperLevel = Mathf.Clamp(maxUpper.value, 0, 24);
            player.Generate(new CastleOptimizationOptions
            {
                algorithm = (PCGAlgorithm)algorithm.value, seed = seed.value, intensity = intensity.value,
                layer = player.Layer, level = player.Level, coordinated = coordinated.value, passes = activePasses,
                region = regionalRequest ? player.Selection : null, alternatives = alternatives,
                maxAttempts = alternatives * 4, budgetSeconds = 5, procedural = procedural.Copy()
            }, corpus.index, optimizeRequest);
        }

        public bool ModalOpen => modalLayer.resolvedStyle.display != DisplayStyle.None;
        public bool EditingText
        {
            get
            {
                for (var e = root.panel?.focusController?.focusedElement as VisualElement; e != null; e = e.parent)
                    if (e is TextField or IntegerField or FloatField || e.ClassListContains("unity-text-input")) return true;
                return false;
            }
        }

        public bool Blocks(Vector2 point)
        {
            if (root.panel == null || root.resolvedStyle.display == DisplayStyle.None) return false;
            var panelPoint = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(point.x, Screen.height - point.y));
            for (var e = root.panel.Pick(panelPoint); e != null; e = e.parent)
                if (e.ClassListContains("cw-block")) return true;
            return false;
        }

        public void ReleaseTextFocus()
        {
            if (EditingText && root.panel?.focusController?.focusedElement is VisualElement field) field.Blur();
        }

        public void SetDocumentSeed(int value) => seed.SetValueWithoutNotify(value);

        public void SetVisible(bool visible) => root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        public void HoverHint(string value)
        {
            value ??= "";
            if (hint.text != value) hint.text = value;
        }

        public void Refresh()
        {
            hud.style.display = player.Started ? DisplayStyle.Flex : DisplayStyle.None;
            state.text = player.Status ?? "";
            state.tooltip = state.text;
            toolLabel.text = $"{ToolName(player.Tool)} · {player.Variant} · {player.Rotation}°";
            layerLabel.text = $" Piso {player.Level + 1}/{player.Document.Levels} ";
            layer.SetValueWithoutNotify(player.Layer);
            foreach (var pair in toolButtons)
                pair.Value.style.backgroundColor = player.Tool == pair.Key ? new Color(.63f, .73f, .50f) : Cream;
            selectionLabel.text = player.Selection is CastleRegion s ? $"XZ {s.Min.x},{s.Min.z} → {s.Max.x},{s.Max.z}" : "";
            undo.SetEnabled(player.CanUndo);
            redo.SetEnabled(player.CanRedo);
            global.SetEnabled(!player.Busy);
            regional.SetEnabled(!player.Busy && player.Selection.HasValue);
            optimize.SetEnabled(!player.Busy);
            accept.SetEnabled(!player.Busy && player.HasPreview);
            reject.SetEnabled(player.Busy || player.HasPreview || player.Search != null);
            reject.text = player.Busy ? "Cancelar" : "Rechazar";
            var search = player.Search;
            algorithmProgress.text = search == null ? (player.Busy ? "Preparando…" : "") :
                $"{search.Completion} · {search.Ranked.Count} disponibles · {search.Attempts.Count} intentos";
            var current = player.Evaluation;
            if (search == lastSearch && player.Selected == lastCandidate && search?.Attempts.Count == lastAttempts &&
                lastEvaluation == current) return;
            lastSearch = search;
            lastCandidate = player.Selected;
            lastAttempts = search?.Attempts.Count ?? -1;
            lastEvaluation = current;
            UpdateResults(search, current);
        }

        private void UpdateResults(CastleOptimizationService search, CastleEvaluationResult current)
        {
            ranking.Clear();
            var chosen = player.Selected;
            score.text = current == null ? "" : $"Original  {Value(current.Score)}" +
                (chosen == null ? "" : $"  →  {Value(chosen.Evaluation.Score)}  ({Delta(chosen.DifferenceFrom(current))})") +
                "\n" + string.Join("\n", current.Heuristics.Select((metric, i) =>
                {
                    var after = chosen?.Evaluation.Heuristics[i];
                    return $"{MetricName(metric.Kind)}  {Value(metric.Score)}" +
                        (after == null ? "" : $" → {Value(after.Score)} ({Delta(after.Score - metric.Score)})");
                }));
            var reading = chosen?.Evaluation ?? current;
            details.text = reading == null ? "" : string.Join("\n", reading.Heuristics.Select(metric =>
                $"{MetricName(metric.Kind)} · {string.Join(" / ", metric.Metrics.Select(p => $"{p.Key} {p.Value:F1}"))}"));
            if (search == null) return;
            details.text += $"\n{search.ElapsedMs:F1} ms · {search.InvalidCount} inválidas · {search.DuplicateCount} repetidas";
            details.text += "\n" + string.Join("\n", search.Attempts.Where(a => a.Status == "Invalid").Take(3).Select(a => a.Diagnostic));
            if (!search.Done) return;
            if (!search.FoundImprovement) Text(ranking, "No se encontró una mejora del original.", 12, Ink);
            Button(ranking, "Ver original", () => player.Preview(null));
            foreach (var result in search.Ranked)
            {
                string badge = result == search.Recommended ? " · Recomendada" : "";
                var row = Button(ranking, $"{Value(result.Evaluation.Score)} ({Delta(result.DifferenceFrom(current))}) · {result.Seed}{badge}",
                    () => player.Preview(result));
                if (result == chosen) row.style.backgroundColor = new Color(.70f, .77f, .54f);
            }
        }

        private void BuildPalette()
        {
            palette.Clear();
            for (int i = 0; i < Categories.Length; i++)
            {
                int index = i;
                var tab = Button(palette, Categories[i], () => { group = index; BuildPalette(); });
                if (index == group) tab.style.backgroundColor = new Color(.65f, .75f, .52f);
            }
            modules.Clear();
            if (group == 0) Card(null, "Automática");
            foreach (var item in player.Catalog.modules.Where(m => Category(m) == group)) Card(item, Name(item.id));
        }

        private void Card(CWModule module, string label)
        {
            var button = Button(modules, label, () => player.Choose(module?.id));
            button.style.width = 122;
            button.style.height = 66;
            button.style.whiteSpace = WhiteSpace.Normal;
            button.style.fontSize = 11;
            button.tooltip = module?.id ?? "Adapta rectas, esquinas y cruces a los vecinos.";
            var thumbnail = player.Thumbnail(module?.id ?? "SM_Wall_Straight");
            if (thumbnail)
            {
                var preview = new Image { image = thumbnail, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                preview.style.height = 44;
                preview.style.position = Position.Absolute;
                preview.style.left = 0; preview.style.right = 0; preview.style.top = 0;
                button.style.paddingTop = 42;
                button.Add(preview);
            }
        }

        private static int Category(CWModule module) => CastleConnectivity.StateFor(module) switch
        {
            CastleState.Wall => 0, CastleState.Tower => 1, CastleState.Building => 2,
            CastleState.Gate => 3, CastleState.Roof or CastleState.Battlement => 4,
            CastleState.Grass or CastleState.Path => 5, CastleState.Nature => 6, _ => 7
        };

        private static string Name(string id) => id.Replace("SM_", "").Replace('_', ' ');
        private static string Value(float? value) => value.HasValue ? value.Value.ToString("F2") : "—";
        private static string Delta(float? value) => value.HasValue ? value.Value.ToString("+0.00;-0.00;0.00") : "—";
        private static string MetricName(CastleHeuristicKind kind) => kind switch
        {
            CastleHeuristicKind.Accessibility => "Accesibilidad", CastleHeuristicKind.Continuity => "Continuidad",
            CastleHeuristicKind.Distribution => "Distribución", _ => "Variedad"
        };

        private static string ToolName(CastleRuntimeTool tool) => tool switch
        {
            CastleRuntimeTool.Place => "Colocar", CastleRuntimeTool.Erase => "Borrar",
            CastleRuntimeTool.Select => "Seleccionar", CastleRuntimeTool.Protect => "Proteger", _ => "Desproteger"
        };

        public void ToggleMenu()
        {
            if (ModalOpen && player.Started) CloseModal();
            else Menu();
        }

        public void CloseModal()
        {
            modalLayer.style.display = DisplayStyle.None;
        }

        private VisualElement Dialog(string title)
        {
            modalLayer.Clear();
            modalLayer.style.display = DisplayStyle.Flex;
            var panel = Panel(modalLayer, false);
            panel.style.width = 455;
            panel.style.maxWidth = Length.Percent(92);
            var heading = Text(panel, title, 27, Ink);
            heading.style.marginBottom = 10;
            return panel;
        }

        private void Menu()
        {
            var menu = Dialog("Castleweave");
            Button(menu, player.Started ? "Volver al castillo" : "Jugar con el castillo de ejemplo", player.Begin);
            Button(menu, "Nuevo castillo", NewDialog);
            Button(menu, "Cargar castillo", () => SavesDialog(false));
            Button(menu, "Demo de optimización", player.LoadOptimizationDemo);
            Button(menu, "Ajustes", SettingsDialog);
            Button(menu, "Controles", Controls);
#if !UNITY_WEBGL
            Button(menu, "Salir", Application.Quit);
#endif
        }

        private void Back() { if (player.Started) CloseModal(); else Menu(); }

        private void NewDialog()
        {
            var panel = Dialog("Nuevo castillo");
            Text(panel, "Terreno inicial con césped y sin estructuras.", 13, Ink);
            var width = Add(panel, new IntegerField("Ancho (3–24)") { value = 8 });
            var depth = Add(panel, new IntegerField("Fondo (3–24)") { value = 8 });
            var levels = Add(panel, new IntegerField("Pisos (1–6)") { value = 3 });
            Button(panel, "Crear mapa", () => player.NewMap(width.value, depth.value, levels.value, seed.value));
            Button(panel, "Volver", Back);
        }

        private void SavesDialog(bool saving)
        {
            var panel = Dialog(saving ? "Guardar castillo" : "Cargar castillo");
            var files = player.Saves.Names();
            var list = Add(panel, new ScrollView());
            list.style.maxHeight = 210;
            var name = saving ? Add(panel, new TextField("Nombre") { value = "Mi castillo" }) : null;
            if (files.Length == 0) Text(list, "Todavía no hay guardados locales.", 13, Ink);
            foreach (var file in files)
            {
                string selectedName = file;
                Button(list, selectedName, () => { if (saving) name.value = selectedName; else player.Load(selectedName); });
            }
            if (saving)
                Button(panel, "Guardar", () =>
                {
                    if (player.Saves.Exists(name.value))
                    {
                        var confirm = Dialog("Sobrescribir guardado");
                        Text(confirm, name.value, 15, Ink);
                        Button(confirm, "Confirmar", () => { player.Save(name.value, true); CloseModal(); player.Say("Castillo guardado."); });
                        Button(confirm, "Cancelar", () => SavesDialog(true));
                    }
                    else { player.Save(name.value, false); CloseModal(); player.Say("Castillo guardado."); }
                });
#if !UNITY_WEBGL || UNITY_EDITOR
            Button(panel, "Copiar JSON", () =>
            {
                GUIUtility.systemCopyBuffer = CastleDocumentJson.Save(player.Document);
                CloseModal();
                player.Say("JSON copiado al portapapeles.");
            });
            if (!saving) Button(panel, "Importar JSON del portapapeles", () => player.Import(GUIUtility.systemCopyBuffer));
#endif
            Button(panel, "Volver", Back);
        }

        private void SettingsDialog()
        {
            var panel = Dialog("Ajustes");
            SliderField(panel, "Sensibilidad de cámara", .03f, .55f, player.OrbitCamera.Sensitivity, v => player.OrbitCamera.Sensitivity = v);
            SliderField(panel, "Velocidad de desplazamiento", 3, 35, player.OrbitCamera.PanSpeed, v => player.OrbitCamera.PanSpeed = v);
            SliderField(panel, "Volumen general", 0, 1, AudioListener.volume, v => AudioListener.volume = v);
            ToggleField(panel, "Mostrar cuadrícula", player.GridVisible, v => player.GridVisible = v);
            Button(panel, "Volver", Back);
            Button(panel, "Controles", Controls);
        }

        private void Controls()
        {
            var panel = Dialog("Controles");
            Text(panel, "Clic izquierdo · usar herramienta\nArrastre izquierdo · pintar o seleccionar\nBotón derecho · orbitar\nBotón central · desplazar\nRueda · zoom · WASD · desplazamiento\nR · variante · Shift+R · girar pieza colocada\nX · borrar · Q/E · piso · F · encuadrar\nCtrl+Z / Ctrl+Shift+Z · deshacer / rehacer\nTab · presentación · F12 · captura limpia\nEsc · cancelar o menú", 15, Ink);
            Button(panel, "Volver", Back);
        }

        public void Dispose() => root.Clear();

        private static T Add<T>(VisualElement parent, T element) where T : VisualElement
        {
            parent.Add(element);
            return element;
        }

        private Button Button(VisualElement parent, string label, Action action)
        {
            var button = Add(parent, new Button(() => player.Run(() =>
            {
                try { action(); }
                catch (Exception ex) when (ModalOpen &&
                    (ex is ArgumentException || ex is InvalidOperationException || ex is System.IO.IOException ||
                     ex is UnauthorizedAccessException || ex is PlatformNotSupportedException))
                {
                    var feedback = modalLayer.Q<Label>("ErrorModal");
                    if (feedback == null)
                    {
                        feedback = Text(modalLayer.ElementAt(0), "", 13, new Color(.58f, .17f, .12f));
                        feedback.name = "ErrorModal";
                        feedback.style.whiteSpace = WhiteSpace.Normal;
                    }
                    feedback.text = ex.Message;
                }
            })) { text = label, name = label });
            button.style.backgroundColor = Cream;
            button.style.color = Ink;
            button.style.minHeight = 26;
            button.style.marginLeft = 2;
            button.style.marginRight = 2;
            button.style.marginTop = 2;
            button.style.marginBottom = 2;
            button.style.paddingLeft = 8;
            button.style.paddingRight = 8;
            return button;
        }

        private static Label Text(VisualElement parent, string value, int size, Color color)
        {
            var label = Add(parent, new Label(value));
            label.style.fontSize = size;
            label.style.color = color;
            return label;
        }

        private static VisualElement Row(VisualElement parent, bool wrap = false)
        {
            var row = Add(parent, new VisualElement());
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            if (wrap) row.style.flexWrap = Wrap.Wrap;
            return row;
        }

        private static VisualElement Panel(VisualElement parent, bool dark)
        {
            var panel = Add(parent, new VisualElement());
            Skin(panel, dark);
            return panel;
        }

        private static void Skin(VisualElement panel, bool dark)
        {
            panel.AddToClassList("cw-block");
            panel.style.backgroundColor = dark ? Dark : Paper;
            panel.style.color = dark ? Cream : Ink;
            panel.style.paddingLeft = panel.style.paddingRight = 9;
            panel.style.paddingTop = panel.style.paddingBottom = 7;
            panel.style.borderTopLeftRadius = panel.style.borderTopRightRadius = 8;
            panel.style.borderBottomLeftRadius = panel.style.borderBottomRightRadius = 8;
        }

        private static void Pin(VisualElement element, int? left, int? top, int? right, int? bottom)
        {
            element.style.position = Position.Absolute;
            if (left.HasValue) element.style.left = left.Value;
            if (top.HasValue) element.style.top = top.Value;
            if (right.HasValue) element.style.right = right.Value;
            if (bottom.HasValue) element.style.bottom = bottom.Value;
        }

        private static Toggle ToggleField(VisualElement parent, string label, bool initial, Action<bool> update = null, bool dark = false)
        {
            var toggle = Add(parent, new Toggle(label) { value = initial });
            if (dark) toggle.style.color = Cream;
            if (update != null) toggle.RegisterValueChangedCallback(e => update(e.newValue));
            return toggle;
        }

        private static void Weight(VisualElement parent, string label, float initial, Action<float> update)
        {
            var field = Add(parent, new FloatField(label) { value = initial });
            field.RegisterValueChangedCallback(e => update(float.IsNaN(e.newValue) ? 0 : Mathf.Clamp(e.newValue, 0, 1000)));
        }

        private static void SliderField(VisualElement parent, string label, float min, float max, float initial, Action<float> update)
        {
            var slider = Add(parent, new Slider(label, min, max) { value = initial, showInputField = true });
            slider.RegisterValueChangedCallback(e => update(e.newValue));
        }
    }
}
