using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace CastlePCG.Runtime
{
    public enum CastleRuntimeTool { Place, Erase, Select, Protect, Unprotect }

    [RequireComponent(typeof(UIDocument))]
    public sealed class CastleRuntimeSession : MonoBehaviour
    {
        [SerializeField] private CastleConstructionDocument configuration;
        [SerializeField] private CastleOrbit orbit;
        [SerializeField] private TextAsset optimizationDemo;
        [SerializeField] private Texture2D[] thumbnails;
        [SerializeField] private CastleHeuristicSettings initialHeuristics = new CastleHeuristicSettings();

        private const int HistoryLimit = 24;
        private readonly List<CastleDocument> undo = new List<CastleDocument>();
        private readonly List<CastleDocument> redo = new List<CastleDocument>();
        private readonly HashSet<Vector3Int> painted = new HashSet<Vector3Int>();
        private readonly CastleProposalSession proposals = new CastleProposalSession();
        private readonly CastleGenerationCache cache = new CastleGenerationCache();
        private CastleDocument confirmed, working, candidate;
        private CastleDocument[] corpus;
        private CastleDocument[] expandedCorpus;
        private CastleRuntimeView world;
        private CastleRuntimeUI ui;
        private Camera cameraView;
        private CWModule module;
        private bool autoWall = true, cameraOrbit, cameraPan, gesture, started, presenting, capturing;
        private Vector3Int? start, end, lastPaint, hoverCell;
        private CastleDocument hoverDoc;
        private CastleDocument hoverEdit;
        private string hoverError;
        private CastleRuntimeTool hoverTool;
        private CWModule hoverModule;
        private bool hoverAuto;
        private int hoverRotation;
        private Action pending;
        private int pendingFrame;
        private CastleOptimizationService search;
        private CastleEvaluationResult evaluation;
        private CastleRankedCandidate selected;
        private IReadOnlyList<Vector3Int> changed = Array.Empty<Vector3Int>();

        public CastleDocument Document => confirmed;
        public CastleDocument Active => working ?? candidate ?? confirmed;
        public CWCatalog Catalog => configuration.Catalog;
        public CastleSaveStore Saves { get; private set; }
        public CastleRuntimeTool Tool { get; private set; } = CastleRuntimeTool.Place;
        public CastleLayer Layer { get; private set; } = CastleLayer.Architecture;
        public int Level { get; private set; }
        public int Rotation { get; private set; }
        public string Variant => autoWall ? "Muralla automática" : module?.id;
        public CastleRegion? Selection { get; private set; }
        public CastleRegion? DragSelection => start.HasValue && end.HasValue ? new CastleRegion(start.Value, end.Value) : null;
        public bool HideUpper { get; private set; }
        public bool GridVisible { get; set; } = true;
        public bool Presenting => presenting;
        public bool Busy => pending != null || search?.Done == false;
        public bool HasPreview => candidate != null;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;
        public bool Started => started;
        public string Status { get; private set; }
        public IReadOnlyList<Vector3Int> Changed => changed;
        public CastleOptimizationService Search => search;
        public CastleRankedCandidate Selected => selected;
        public CastleEvaluationResult Evaluation => search?.Original ?? evaluation;
        public CastleHeuristicSettings Settings { get; private set; }
        public CastleOrbit OrbitCamera => orbit;
        public string[] CorpusChoices => new[] { "Completo", "Histórico" }.Concat(expandedCorpus.Select(d => d.Id)).ToArray();

        public void AddTrainingExample()
        {
            string id = CastleTrainingLibrary.SaveExample(confirmed, Catalog);
            expandedCorpus = CastleTrainingLibrary.Read(configuration.Corpus, Catalog);
            Say("Ejemplo añadido: " + id);
        }
        public Texture2D Thumbnail(string id) => thumbnails?.FirstOrDefault(t => t && t.name == id);
        public bool PointerBlocked(Vector2 p) => ui?.Blocks(p) ?? true;

        public void Configure(CastleConstructionDocument source, CastleOrbit camera, TextAsset demo, Texture2D[] icons)
        {
            configuration = source;
            orbit = camera;
            optimizationDemo = demo;
            thumbnails = icons;
        }

        private void Start()
        {
            confirmed = configuration.Read();
            corpus = configuration.Corpus.Select(t => CastleDocumentJson.Load(t.text, Catalog)).ToArray();
            expandedCorpus = CastleTrainingLibrary.Read(configuration.Corpus, Catalog);
            cameraView = orbit.GetComponent<Camera>();
            module = Catalog.Require("SM_Wall_End");
            Settings = initialHeuristics.Copy();
            Saves = new CastleSaveStore();
            world = new CastleRuntimeView(transform, Catalog);
            ui = new CastleRuntimeUI(this, GetComponent<UIDocument>().rootVisualElement);
            orbit.Frame(confirmed, transform, true);
            Refresh();
        }

        public void Begin()
        {
            started = true;
            ui?.CloseModal();
            Say("Elige una pieza o abre Generación.");
        }

        public void NewMap(int width, int depth, int levels, int seed)
        {
            if (width < 3 || depth < 3 || width > 24 || depth > 24 || levels < 1 || levels > 6)
                throw new ArgumentException("Tamaños disponibles: 3–24 celdas por lado y 1–6 pisos.");
            var doc = new CastleDocument(Guid.NewGuid().ToString("N"), width, depth, levels,
                new CWMetricGrid(Catalog.horizontalCellSize, Catalog.floorHeight), seed);
            var grass = Catalog.Require("SM_Terrain_Grass");
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
                doc.Add(new CastleElement { instanceId = $"grass-{x}-{z}", cell = new Vector3Int(x, 0, z),
                    layer = CastleLayer.Ground, state = CastleState.Grass, family = grass.family, assetId = grass.id }, Catalog);
            ReplaceDocument(doc);
        }

        public void LoadDemo() => ReplaceDocument(configuration.Read());

        public void LoadOptimizationDemo()
        {
            if (!optimizationDemo) throw new InvalidOperationException("Demo de optimización no disponible.");
            ReplaceDocument(CastleDocumentJson.Load(optimizationDemo.text, Catalog));
            SetLayer(CastleLayer.Architecture);
            ui?.SetDocumentSeed(11);
            SelectRegion(new CastleRegion(new Vector3Int(0, 0, 1), new Vector3Int(confirmed.Width - 1, 0, confirmed.Depth - 1)));
        }

        public void Load(string name) => ReplaceDocument(Saves.Read(name, Catalog));
        public void Import(string json) => ReplaceDocument(CastleDocumentJson.Load(json, Catalog));
        public void Save(string name, bool overwrite) => Saves.Write(name, confirmed, overwrite);

        private void ReplaceDocument(CastleDocument doc)
        {
            AbortGesture();
            Commit(doc);
            Level = 0;
            Layer = CastleLayer.Architecture;
            Selection = null;
            autoWall = true;
            module = Catalog.Require("SM_Wall_End");
            Rotation = module.rotations[0];
            Tool = CastleRuntimeTool.Place;
            ui?.SetDocumentSeed(doc.Seed);
            orbit.Frame(doc, transform, true);
            Begin();
            Refresh();
        }

        public void SetTool(CastleRuntimeTool tool)
        {
            AbortGesture();
            Tool = tool;
            Refresh();
        }

        public void SetLayer(CastleLayer layer)
        {
            AbortGesture();
            Layer = layer;
            if (layer == CastleLayer.Ground) SetLevel(0);
            if (layer is CastleLayer.Upper or CastleLayer.Crown && Level == 0 && confirmed.Levels > 1) SetLevel(1);
            Refresh();
        }

        public void SetLevel(int level)
        {
            AbortGesture();
            int next = Mathf.Clamp(level, 0, confirmed.Levels - 1);
            if (next == Level) return;
            Level = next;
            if (Level > 0 && Layer == CastleLayer.Ground) Layer = CastleLayer.Upper;
            if (Level == 0 && Layer is CastleLayer.Upper or CastleLayer.Crown) Layer = CastleLayer.Architecture;
            Selection = null;
            Refresh();
        }

        public void SetHideUpper(bool value) { HideUpper = value; Refresh(); }

        public void Choose(string id)
        {
            AbortGesture();
            autoWall = id == null;
            module = Catalog.Require(id ?? "SM_Wall_End");
            Rotation = module.rotations[0];
            Tool = CastleRuntimeTool.Place;
            var state = CastleConnectivity.StateFor(module);
            SetLayer(state switch
            {
                CastleState.Grass or CastleState.Path => CastleLayer.Ground,
                CastleState.Roof or CastleState.Battlement => CastleLayer.Crown,
                CastleState.Nature or CastleState.Prop => CastleLayer.Detail,
                _ => Level > 0 ? CastleLayer.Upper : CastleLayer.Architecture
            });
        }

        public void RotateVariant()
        {
            if (autoWall)
            {
                Say("La muralla automática se orienta según sus vecinos. Shift+R gira una pieza existente.");
                return;
            }
            Rotation = module.rotations[(Array.IndexOf(module.rotations, Rotation) + 1) % module.rotations.Length];
            Refresh();
        }

        public void RotatePlaced(Vector3Int cell)
        {
            var item = confirmed.At(cell, Layer).LastOrDefault();
            Commit(CastleConstruction.Rotate(confirmed, Catalog, cell, Layer, item.instanceId, true));
            Refresh();
        }

        public void SelectRegion(CastleRegion? bounds)
        {
            if (bounds is CastleRegion r && (!confirmed.Contains(r.Min) || !confirmed.Contains(r.Max) ||
                r.Min.y != Level || r.Max.y != Level)) throw new ArgumentException("Selecciona una región del piso activo.");
            Selection = bounds;
            Refresh();
        }

        public void ProtectSelection(bool value)
        {
            if (Selection is not CastleRegion bounds) throw new InvalidOperationException("Selecciona un rectángulo primero.");
            Commit(CastleConstruction.SetProtection(confirmed, bounds, value));
            Say(value ? "Región protegida en todas las capas del piso." : "Región desbloqueada.");
        }

        public bool TryPick(Vector2 pointer, out Vector3Int cell) =>
            CastleConstruction.TryPick(confirmed, transform.worldToLocalMatrix,
                cameraView.ScreenPointToRay(pointer), Level, out cell);

        public bool CanStartPointer(Vector2 pointer) =>
            started && !presenting && !capturing && !PointerBlocked(pointer) && !cameraOrbit && !cameraPan;

        public bool StartPointer(Vector3Int cell)
        {
            if (!confirmed.Contains(cell) || cell.y != Level || gesture) return false;
            if (Busy || HasPreview)
            {
                Say("Primero acepta, rechaza o cancela la propuesta activa.");
                return false;
            }
            gesture = true;
            painted.Clear();
            if (Tool is CastleRuntimeTool.Place or CastleRuntimeTool.Erase)
                MovePointer(cell);
            else start = end = cell;
            return true;
        }

        public void MovePointer(Vector3Int? cell)
        {
            if (!gesture) return;
            if (!cell.HasValue) { lastPaint = null; return; }
            if (start.HasValue) { end = cell; return; }
            var from = lastPaint ?? cell.Value;
            lastPaint = cell;
            int steps = Mathf.Max(Mathf.Abs(from.x - cell.Value.x), Mathf.Abs(from.z - cell.Value.z));
            string failure = null;
            for (int i = 0; i <= steps; i++)
            {
                var point = Vector3Int.RoundToInt(Vector3.Lerp(from, cell.Value, steps == 0 ? 0 : (float)i / steps));
                if (!painted.Add(point)) continue;
                try { working = Edit(working ?? confirmed, point); }
                catch (Exception ex) when (Recoverable(ex)) { failure = ex.Message; }
            }
            if (failure != null) Say(failure);
            world?.Render(Active, HideUpper ? Level : int.MaxValue);
        }

        private CastleDocument Edit(CastleDocument doc, Vector3Int cell) =>
            CastleConstruction.Edit(doc, Catalog, cell, Layer, Tool == CastleRuntimeTool.Erase ? null : module,
                Rotation, autoWall && Tool == CastleRuntimeTool.Place, true);

        public void EndPointer()
        {
            if (!gesture) return;
            var bounds = DragSelection;
            var edited = working;
            AbortGesture(false);
            if (edited != null) Commit(edited);
            if (bounds.HasValue)
            {
                Selection = bounds;
                if (Tool is CastleRuntimeTool.Protect or CastleRuntimeTool.Unprotect)
                    ProtectSelection(Tool == CastleRuntimeTool.Protect);
            }
            Refresh();
        }

        private void AbortGesture(bool refresh = true)
        {
            bool redraw = working != null;
            gesture = false;
            working = null;
            start = end = lastPaint = null;
            painted.Clear();
            if (refresh && redraw) Refresh();
        }

        private void Commit(CastleDocument doc)
        {
            if (CastleDocumentJson.Save(confirmed) == CastleDocumentJson.Save(doc)) return;
            Push(undo, confirmed);
            redo.Clear();
            confirmed = doc;
            ResetProposal();
        }

        private static void Push(List<CastleDocument> entries, CastleDocument doc)
        {
            entries.Add(doc);
            if (entries.Count > HistoryLimit) entries.RemoveAt(0);
        }

        public void Undo() => Restore(undo, redo);
        public void Redo() => Restore(redo, undo);

        private void Restore(List<CastleDocument> from, List<CastleDocument> to)
        {
            if (from.Count == 0) return;
            AbortGesture(false);
            ResetProposal();
            Push(to, confirmed);
            var previous = confirmed;
            confirmed = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            if (previous.Id != confirmed.Id || previous.Width != confirmed.Width || previous.Depth != confirmed.Depth)
                orbit.Frame(confirmed, transform, true);
            Level = Mathf.Min(Level, confirmed.Levels - 1);
            Selection = null;
            Refresh();
        }

        private CastleDocument[] Corpus(int index, bool expanded) => !expanded || index == 1 ? corpus :
            index <= 0 ? expandedCorpus : new[] { expandedCorpus[index - 2] };

        public void Evaluate(int corpusIndex)
        {
            if (Busy) return;
            evaluation = CastleHeuristicEvaluator.Evaluate(confirmed, Catalog, Settings, Corpus(corpusIndex, true));
            Refresh();
        }

        public void Generate(CastleOptimizationOptions options, int corpusIndex, bool optimize)
        {
            if (Busy || gesture) throw new InvalidOperationException("Ya hay una operación en curso.");
            ResetProposal();
            var source = confirmed;
            var settings = Settings.Copy();
            var requested = options.Copy();
            var examples = Corpus(corpusIndex, requested.procedural != null);
            int requestLevel = requested.coordinated ? 0 : requested.level;
            CastleRegion? AtLevel(CastleRegion? bounds) => bounds is CastleRegion r
                ? new CastleRegion(new Vector3Int(r.Min.x, requestLevel, r.Min.z), new Vector3Int(r.Max.x, requestLevel, r.Max.z))
                : null;
            pending = () =>
            {
                if (!ReferenceEquals(source, confirmed)) return;
                if (optimize)
                {
                    search = new CastleOptimizationService(source, Catalog, examples, settings, requested, cache);
                    Say("Buscando alternativas…");
                    return;
                }
                var region = AtLevel(requested.region);
                var request = new CastleGenerationRequest(source, requested.algorithm, requested.seed, requested.layer,
                    requestLevel, region, !region.HasValue, hybridIntensity: requested.intensity)
                    { RespectVariantPins = true, DomainCache = cache, Procedural = requested.procedural };
                cache.Prepare(Catalog, examples);
                var result = requested.coordinated ? proposals.ProposeCoordinated(request, Catalog, examples,
                    requested.passes, requested.level) : proposals.Propose(request, Catalog, examples);
                candidate = proposals.Preview;
                changed = result.ChangedCells;
                Say((result.Success ? $"Propuesta · {changed.Count} celdas · {result.ElapsedMs:F1} ms" :
                    "Sin solución en el ámbito solicitado.") + " " + string.Join(" ", result.Diagnostics.Where(d => !d.StartsWith("Inherited:", StringComparison.Ordinal) && !d.StartsWith("Inherited fixed", StringComparison.Ordinal)).Take(8)));
            };
            pendingFrame = Time.frameCount + 2;
            Say("Preparando generación…");
        }

        public void Preview(CastleRankedCandidate option)
        {
            if (Busy) return;
            proposals.Reject();
            if (option != null) search.Stage(option, confirmed, proposals);
            selected = option;
            candidate = proposals.Preview;
            changed = option?.ChangedCells ?? Array.Empty<Vector3Int>();
            Refresh();
        }

        public void Accept()
        {
            if (Busy || candidate == null) return;
            var accepted = proposals.Accept(confirmed);
            Commit(accepted);
            ResetProposal();
            Say("Propuesta confirmada.");
        }

        public void Reject()
        {
            ResetProposal();
            Say("Vista confirmada. Operación cancelada.");
        }

        private void ResetProposal()
        {
            pending = null;
            search?.Cancel();
            search = null;
            selected = null;
            evaluation = null;
            candidate = null;
            changed = Array.Empty<Vector3Int>();
            proposals.Reject();
        }

        public void TogglePresentation()
        {
            AbortGesture(false);
            presenting = !presenting;
            ui.SetVisible(!presenting);
            Refresh();
        }

        public void Frame() => orbit.Frame(confirmed, transform);
        public void CleanImage()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (!capturing) StartCoroutine(CaptureClean());
#endif
        }

        private System.Collections.IEnumerator CaptureClean()
        {
            capturing = true;
            AbortGesture(false);
            ui.SetVisible(false);
            world.Indicators(this, null, null, 0, true);
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(Application.persistentDataPath, $"Castleweave-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            Texture2D capture = null;
            try
            {
                capture = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(path, capture.EncodeToPNG());
                Say("Captura guardada en el almacenamiento de Castleweave.");
            }
            catch (Exception ex) when (Recoverable(ex)) { Say(ex.Message); }
            finally
            {
                if (capture) Destroy(capture);
                capturing = false;
                ui.SetVisible(!presenting);
            }
        }

        public void Say(string message) { Status = message; Refresh(); }

        private void Refresh()
        {
            hoverDoc = null;
            if (confirmed == null) return;
            world?.Render(Active, HideUpper ? Level : int.MaxValue);
            ui?.Refresh();
        }

        public void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) when (Recoverable(ex)) { Say(ex.Message); }
        }

        private static bool Recoverable(Exception ex) => ex is ArgumentException || ex is InvalidOperationException ||
            ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException ||
            ex is KeyNotFoundException;

        private void Update()
        {
            if (confirmed == null || ui == null) return;
            if (pending != null && Time.frameCount >= pendingFrame)
            {
                var execute = pending;
                pending = null;
                Run(execute);
            }
            else if (search?.Done == false)
            {
                try
                {
                    search.Step();
                    if (search.Done) Say(search.FoundImprovement ? "Hay una alternativa con mejora." :
                        "Las alternativas disponibles no superan al original. Puedes conservarlo.");
                    else ui.Refresh();
                }
                catch (Exception ex) when (Recoverable(ex)) { Reject(); Say(ex.Message); }
            }
            ReadInput();
        }

        private void ReadInput()
        {
            var mouse = Mouse.current;
            var key = Keyboard.current;
            if (mouse == null) return;
            var pointer = mouse.position.ReadValue();
            bool blocked = PointerBlocked(pointer);
            if (!blocked && mouse.leftButton.wasPressedThisFrame) ui.ReleaseTextFocus();
            bool keyboardBlocked = ui.EditingText;
            if (key != null && !keyboardBlocked)
            {
                if (key.escapeKey.wasPressedThisFrame)
                {
                    if (gesture) AbortGesture();
                    else if (Busy || HasPreview) Reject();
                    else if (presenting) TogglePresentation();
                    else ui.ToggleMenu();
                }
                if (started && !ui.ModalOpen)
                {
                    if (key.tabKey.wasPressedThisFrame) TogglePresentation();
                    if (key.fKey.wasPressedThisFrame) Frame();
                    if (key.f12Key.wasPressedThisFrame) CleanImage();
                    if (!presenting) ReadEditingKeys(key, pointer, blocked);
                    orbit.Walk(new Vector2((key.dKey.isPressed ? 1 : 0) - (key.aKey.isPressed ? 1 : 0),
                        (key.wKey.isPressed ? 1 : 0) - (key.sKey.isPressed ? 1 : 0)), Time.unscaledDeltaTime);
                }
            }

            if (started && !ui.ModalOpen)
            {
                if (mouse.rightButton.wasPressedThisFrame) cameraOrbit = !blocked;
                if (mouse.middleButton.wasPressedThisFrame) cameraPan = !blocked;
                cameraOrbit &= mouse.rightButton.isPressed;
                cameraPan &= mouse.middleButton.isPressed;
                if ((cameraOrbit || cameraPan) && gesture) EndPointer();
                if (cameraOrbit) orbit.Orbit(mouse.delta.ReadValue());
                else if (cameraPan) orbit.Pan(mouse.delta.ReadValue());
                else if (!blocked && !gesture)
                {
                    float scroll = mouse.scroll.ReadValue().y;
                    orbit.Zoom(Mathf.Abs(scroll) <= 8 ? scroll : scroll / 120f);
                }
            }
            else { cameraPan = cameraOrbit = false; }

            bool worldInput = CanStartPointer(pointer) && !ui.ModalOpen && !mouse.rightButton.isPressed && !mouse.middleButton.isPressed;
            Vector3Int? at = worldInput && TryPick(pointer, out var cell) ? cell : (Vector3Int?)null;
            if (at.HasValue && mouse.leftButton.wasPressedThisFrame) Run(() => StartPointer(at.Value));
            else if (gesture && mouse.leftButton.isPressed) MovePointer(at);
            if (gesture && !mouse.leftButton.isPressed)
            {
                if (at.HasValue) MovePointer(at);
                Run(EndPointer);
            }

            CWModule ghost = null;
            int turn = Rotation;
            bool valid = at.HasValue;
            if (at.HasValue && Tool is CastleRuntimeTool.Place or CastleRuntimeTool.Erase)
            {
                if (hoverDoc != Active || hoverCell != at || hoverTool != Tool || hoverModule != module ||
                    hoverRotation != Rotation || hoverAuto != autoWall)
                {
                    hoverDoc = Active; hoverCell = at; hoverTool = Tool; hoverModule = module;
                    hoverRotation = Rotation; hoverAuto = autoWall; hoverEdit = null; hoverError = null;
                    try { hoverEdit = Edit(Active, at.Value); }
                    catch (Exception ex) when (Recoverable(ex)) { hoverError = ex.Message; }
                }
                ui.HoverHint(hoverError);
                valid = hoverEdit != null && !HasPreview && !Busy;
                if (Tool == CastleRuntimeTool.Place)
                {
                    var placement = hoverEdit?.At(at.Value, Layer).FirstOrDefault();
                    ghost = placement.HasValue ? Catalog.Find(placement.Value.assetId) : module;
                    turn = placement?.rotation ?? Rotation;
                }
            }
            else ui.HoverHint(null);
            world.Indicators(this, at, ghost, turn, presenting || capturing || ui.ModalOpen, valid);
        }

        private void ReadEditingKeys(Keyboard key, Vector2 pointer, bool blocked)
        {
            bool ctrl = key.leftCtrlKey.isPressed || key.rightCtrlKey.isPressed;
            bool shift = key.leftShiftKey.isPressed || key.rightShiftKey.isPressed;
            if (ctrl && key.zKey.wasPressedThisFrame) { if (shift) Redo(); else Undo(); }
            if (ctrl && key.yKey.wasPressedThisFrame) Redo();
            if (key.qKey.wasPressedThisFrame) SetLevel(Level - 1);
            if (key.eKey.wasPressedThisFrame) SetLevel(Level + 1);
            if (key.xKey.wasPressedThisFrame) SetTool(CastleRuntimeTool.Erase);
            if (!key.rKey.wasPressedThisFrame || gesture || cameraOrbit || cameraPan) return;
            if (shift)
            {
                if (!blocked && !Busy && !HasPreview && TryPick(pointer, out var cell)) Run(() => RotatePlaced(cell));
            }
            else RotateVariant();
        }

        private void OnApplicationFocus(bool focus)
        {
            if (focus) return;
            cameraOrbit = cameraPan = false;
            AbortGesture();
        }

        private void OnDestroy()
        {
            ResetProposal();
            ui?.Dispose();
            world?.Dispose();
        }
    }
}
