using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CastlePCG.Editor
{
    public sealed partial class CastleConstructionWindow : EditorWindow
    {
        private enum Tool { Place, Erase, Select, Protect, Unprotect }

        [SerializeField] private CastleConstructionDocument target;
        [SerializeField] private Tool tool;
        [SerializeField] private CastleLayer layer = CastleLayer.Architecture;
        [SerializeField] private int level, rotation, width = 8, depth = 8, levels = 3, seed = 11;
        [SerializeField] private string variant = "Auto Wall";
        [SerializeField] private PCGAlgorithm algorithm = PCGAlgorithm.Hybrid;
        [SerializeField] private float intensity = .65f;
        [SerializeField] private bool coordinated;
        [SerializeField] private CastlePasses passes = CastlePasses.All;

        private const string AutoWall = "Auto Wall";
        private readonly CastleProposalSession session = new CastleProposalSession();
        private CastleDocument doc;
        private CastleRegion? region;
        private Vector3Int? dragStart, dragEnd;
        private CastleDocumentProposal proposal;
        private IReadOnlyList<CastleIssue> issues = Array.Empty<CastleIssue>();
        private string boundJson, message;
        private GameObject view;
        private Vector2 scroll;
        private int capturedControl;

        [MenuItem("Tools/Castleweave/Construction Editor")]
        private static void Open() => GetWindow<CastleConstructionWindow>("Castleweave");

        private void OnEnable()
        {
            minSize = new Vector2(430, 360);
            SceneView.duringSceneGui += OnSceneGUI;
            Undo.undoRedoPerformed += Synchronize;
            EditorApplication.hierarchyChanged += Synchronize;
            EditorApplication.playModeStateChanged += PlayModeChanged;
            Synchronize();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            Undo.undoRedoPerformed -= Synchronize;
            EditorApplication.hierarchyChanged -= Synchronize;
            EditorApplication.playModeStateChanged -= PlayModeChanged;
            ReleaseDrag();
            ClearProposal();
            DestroyView();
        }

        private void PlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                ReleaseDrag();
                ClearProposal();
                DestroyView();
                boundJson = null;
            }
            if (state == PlayModeStateChange.EnteredEditMode) Synchronize();
        }

        private void Synchronize()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!target) target = FindAnyObjectByType<CastleConstructionDocument>();
            if (target && doc != null && view && view.transform.parent == target.transform &&
                boundJson == target.Json) return;
            Reload();
        }

        private void Reload()
        {
            training = null;
            ReleaseDrag();
            doc = null;
            region = null;
            ClearProposal();
            boundJson = target ? target.Json : null;
            try { if (target) doc = target.Read(); }
            catch (Exception ex) { message = ex.Message; }
            if (doc != null) level = Mathf.Clamp(level, 0, doc.Levels - 1);
            Rebuild();
        }

        private void OnGUI()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Abre la herramienta en Edit Mode.", MessageType.Info);
                return;
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            var next = (CastleConstructionDocument)EditorGUILayout.ObjectField("Documento activo", target,
                typeof(CastleConstructionDocument), true);
            if (next != target)
            {
                target = next;
                Reload();
            }

            if (target && target.Catalog)
            {
                DrawDocumentCommands();
                if (doc != null)
                {
                    if (GUILayout.Button("Encuadrar documento")) FrameDocument();
                    DrawTools();
                    DrawGeneration();
                    DrawOptimization();
                }
            }
            else EditorGUILayout.HelpBox("Abre CW_ConstructionEditor o selecciona un controlador con catálogo.",
                MessageType.Info);

            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Info);
            if (issues.Count > 0)
                EditorGUILayout.HelpBox(string.Join("\n", issues.Take(4)) +
                    (issues.Count > 4 ? $"\n+ {issues.Count - 4} diagnósticos en la cuadrícula." : ""), MessageType.Warning);
            EditorGUILayout.EndScrollView();
            if (GUI.changed) SceneView.RepaintAll();
        }

        private void DrawDocumentCommands()
        {
            width = EditorGUILayout.IntSlider("Ancho", width, 1, 32);
            depth = EditorGUILayout.IntSlider("Fondo", depth, 1, 32);
            levels = EditorGUILayout.IntSlider("Pisos del mapa nuevo", levels, 1, 12);
            if (GUILayout.Button("Nuevo mapa con césped")) Run(() =>
            {
                var catalog = target.Catalog;
                var grid = new CWMetricGrid(catalog.horizontalCellSize, catalog.floorHeight);
                var map = new CastleDocument(Guid.NewGuid().ToString("N"), width, depth, levels, grid, seed,
                    doc?.Origin ?? Vector3.zero);
                var grass = catalog.Require("SM_Terrain_Grass");
                for (int z = 0; z < depth; z++)
                for (int x = 0; x < width; x++)
                    map.Add(new CastleElement
                    {
                        instanceId = $"ground-{x}-{z}", state = CastleState.Grass, assetId = grass.id,
                        family = grass.family, cell = new Vector3Int(x, 0, z), layer = CastleLayer.Ground
                    }, catalog);
                Commit(map, "Castleweave: New map", true);
            });

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(doc == null))
                    if (GUILayout.Button("Guardar JSON")) Run(() =>
                    {
                        string path = EditorUtility.SaveFilePanel("Guardar castillo", "", doc.Id + ".castle", "json");
                        if (path.Length != 0) File.WriteAllText(path, CastleDocumentJson.Save(doc));
                    });
                if (GUILayout.Button("Cargar JSON")) Run(() =>
                {
                    string path = EditorUtility.OpenFilePanel("Cargar castillo", "", "json");
                    if (path.Length != 0)
                        Commit(CastleDocumentJson.Load(File.ReadAllText(path), target.Catalog), "Castleweave: Load", true);
                });
            }
        }

        private void FrameDocument()
        {
            var scene = SceneView.lastActiveSceneView;
            if (!scene) return;
            var size = new Vector2(doc.Width, doc.Depth) * doc.Grid.horizontal;
            var midpoint = doc.Origin + new Vector3(size.x / 2, level * doc.Grid.floor, size.y / 2);
            scene.LookAt(target.transform.TransformPoint(midpoint), Quaternion.Euler(70, 0, 0),
                Mathf.Max(size.x, size.y) * .7f, true);
        }

        private void DrawTools()
        {
            tool = (Tool)EditorGUILayout.EnumPopup("Herramienta", tool);
            layer = (CastleLayer)EditorGUILayout.EnumPopup("Capa", layer);
            int nextLevel = EditorGUILayout.IntSlider("Nivel", level, 0, doc.Levels - 1);
            if (nextLevel != level)
            {
                level = nextLevel;
                region = null;
            }

            if (tool == Tool.Place)
            {
                var choices = target.Catalog.modules.Where(m => InLayer(CastleConnectivity.StateFor(m)))
                    .Select(m => m.id).ToList();
                if (layer is CastleLayer.Architecture or CastleLayer.Upper) choices.Insert(0, AutoWall);
                if (choices.Count != 0)
                {
                    int index = Mathf.Max(0, choices.IndexOf(variant));
                    var labels = choices.Select(id => id == AutoWall ? "Wall/Auto Wall" :
                        CastleConnectivity.StateFor(target.Catalog.Require(id)) + "/" + id).ToArray();
                    variant = choices[EditorGUILayout.Popup("Estado y variante", index, labels)];
                    var module = Module();
                    using (new EditorGUI.DisabledScope(variant == AutoWall))
                    {
                        var rotations = module.rotations;
                        int selected = Mathf.Max(0, Array.IndexOf(rotations, rotation));
                        rotation = rotations[EditorGUILayout.Popup("Rotación", selected,
                            rotations.Select(r => r + "°").ToArray())];
                    }
                }
            }

            if (region is CastleRegion bounds)
            {
                EditorGUILayout.LabelField($"Selección XZ  {bounds.Min.x},{bounds.Min.z} → {bounds.Max.x},{bounds.Max.z}");
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Proteger selección")) ChangeProtection(bounds, true);
                    if (GUILayout.Button("Desproteger selección")) ChangeProtection(bounds, false);
                    if (GUILayout.Button("Limpiar")) region = null;
                }
            }
        }

        private bool InLayer(CastleState state) => state switch
        {
            CastleState.Grass or CastleState.Path => layer == CastleLayer.Ground,
            CastleState.Roof or CastleState.Battlement => layer == CastleLayer.Crown,
            CastleState.Prop or CastleState.Nature => layer == CastleLayer.Detail,
            _ => layer is CastleLayer.Architecture or CastleLayer.Upper
        };

        private CWModule Module() => target.Catalog.Require(variant == AutoWall ? "SM_Wall_End" : variant);

        [SerializeField] private CastleProceduralSettings procedural = CastleProceduralSettings.For(CastleStyle.CompactCastle);
        [SerializeField] private bool showProcedural;
        [SerializeField] private int corpusIndex;
        private CastleDocument[] training;

        private void DrawGeneration()
        {
            var style = (CastleStyle)EditorGUILayout.EnumPopup("Perfil procedural", procedural.style);
            if (style != procedural.style)
            {
                procedural = CastleProceduralSettings.For(style);
                intensity = procedural.InitialHybrid;
                evaluationSettings.profile = procedural.EvaluationProfile;
            }
            training ??= CastleTrainingLibrary.Read(target.Corpus, target.Catalog);
            var names = new[] { "Completo", "Histórico" }.Concat(training.Select(e => e.Id)).ToArray();
            corpusIndex = EditorGUILayout.Popup("Corpus", Mathf.Clamp(corpusIndex, 0, names.Length - 1), names);
            showProcedural = EditorGUILayout.Foldout(showProcedural, "Alturas, decoración y entrenamiento", true);
            if (showProcedural)
            {
                procedural.maximumUpperLevel = EditorGUILayout.IntSlider("Último piso Upper", procedural.maximumUpperLevel, 0, 24);
                procedural.heightPreference = EditorGUILayout.Slider("Preferencia de altura", procedural.heightPreference, 0, 2);
                procedural.architectureDensity = EditorGUILayout.Slider("Densidad arquitectónica", procedural.architectureDensity, .1f, 2);
                procedural.decorationDensity = EditorGUILayout.Slider("Densidad decorativa", procedural.decorationDensity, 0, 2);
                if (GUILayout.Button("Añadir confirmado al corpus local")) Run(() =>
                {
                    message = "Ejemplo guardado: " + CastleTrainingLibrary.SaveExample(target.Read(), target.Catalog);
                    training = null;
                });
                if (GUILayout.Button("Recargar corpus")) training = null;
            }
            algorithm = (PCGAlgorithm)EditorGUILayout.EnumPopup("Algoritmo", algorithm);
            seed = EditorGUILayout.IntField("Semilla", seed);
            if (algorithm == PCGAlgorithm.Hybrid) intensity = EditorGUILayout.Slider("Intensidad Hybrid", intensity, 0, 1);
            coordinated = EditorGUILayout.Toggle("Generación coordinada", coordinated);
            if (coordinated)
            {
                passes = (CastlePasses)EditorGUILayout.EnumFlagsField("Pasadas", passes);
                EditorGUILayout.LabelField("Pisos coordinados", $"0 a {level}");
            }
            EditorGUILayout.HelpBox("Upper exige un STACK válido. Detail aprende en césped, fachadas y cubiertas con anclajes disponibles.", MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Proponer global")) Generate(null);
                using (new EditorGUI.DisabledScope(region == null))
                    if (GUILayout.Button("Proponer región")) Generate(region);
            }
            using (new EditorGUI.DisabledScope(proposal?.Success != true))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Aceptar")) Run(() => Commit(session.Accept(target.Read()), "Castleweave: Accept"));
                if (GUILayout.Button("Rechazar"))
                {
                    ClearProposal();
                    message = "Propuesta rechazada.";
                    Rebuild();
                }
            }
        }

        private void Generate(CastleRegion? bounds) => Run(() =>
        {
            ClearProposal();
            Rebuild();
            int start = coordinated ? 0 : level;
            if (bounds is CastleRegion b)
                bounds = new CastleRegion(new Vector3Int(b.Min.x, start, b.Min.z), new Vector3Int(b.Max.x, start, b.Max.z));
            var request = new CastleGenerationRequest(target.Read(), algorithm, seed, layer, start, bounds,
                !bounds.HasValue, hybridIntensity: intensity) { Procedural = procedural.Copy(), RespectVariantPins = true };
            var corpus = ReadCorpus();
            optimizationCache.Prepare(target.Catalog, corpus);
            request.DomainCache = optimizationCache;
            proposal = coordinated ? session.ProposeCoordinated(request, target.Catalog, corpus, passes, level)
                : session.Propose(request, target.Catalog, corpus);
            message = (proposal.Success ? $"Propuesta: {proposal.ChangedCells.Count} celdas. " : "Generación fallida. ") +
                string.Join("\n", proposal.Diagnostics);
            Rebuild();
        });

        private void OnSceneGUI(SceneView scene)
        {
            if (!target || doc == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var ev = Event.current;
            int control = GUIUtility.GetControlID(FocusType.Passive);
            bool picked = CastleConstruction.TryPick(doc, target.transform.worldToLocalMatrix,
                HandleUtility.GUIPointToWorldRay(ev.mousePosition), level, out var cell);
            bool navigating = ev.alt || ev.button == 1 || ev.button == 2 || Tools.current == UnityEditor.Tool.View;
            if (ev.type == EventType.Layout && !navigating && picked) HandleUtility.AddDefaultControl(control);
            if (navigating && capturedControl != 0) ReleaseDrag();

            if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
            {
                ReleaseDrag();
                region = null;
                ev.Use();
                Repaint();
                scene.Repaint();
                return;
            }

            if (!navigating && ev.type == EventType.MouseDown && ev.button == 0 && picked &&
                HandleUtility.nearestControl == control)
            {
                if (tool is Tool.Place or Tool.Erase)
                {
                    Run(() => Commit(Edit(cell), "Castleweave: " + tool));
                }
                else
                {
                    dragStart = dragEnd = cell;
                    capturedControl = GUIUtility.hotControl = control;
                }
                ev.Use();
            }
            else if (capturedControl != 0 && GUIUtility.hotControl == capturedControl)
            {
                if (ev.type == EventType.MouseDrag)
                {
                    if (picked) dragEnd = cell;
                    ev.Use();
                }
                if (ev.type == EventType.MouseUp && ev.button == 0)
                {
                    if (picked) dragEnd = cell;
                    region = new CastleRegion(dragStart.Value, dragEnd.Value);
                    ReleaseDrag();
                    Repaint();
                    if (tool is Tool.Protect or Tool.Unprotect) ChangeProtection(region.Value, tool == Tool.Protect);
                    ev.Use();
                }
            }

            if (ev.type == EventType.Repaint) DrawGrid(picked && !navigating ? cell : (Vector3Int?)null);
            if (ev.type == EventType.MouseMove || ev.type == EventType.Used) scene.Repaint();
        }

        private void ReleaseDrag()
        {
            if (capturedControl != 0 && GUIUtility.hotControl == capturedControl) GUIUtility.hotControl = 0;
            capturedControl = 0;
            dragStart = dragEnd = null;
        }

        private CastleDocument Edit(Vector3Int cell)
        {
            var module = tool == Tool.Place ? Module() : null;
            return CastleConstruction.Edit(doc, target.Catalog, cell, layer, module,
                module != null && variant == AutoWall ? 0 : rotation, module != null && variant == AutoWall);
        }

        private void DrawGrid(Vector3Int? hover)
        {
            float size = doc.Grid.horizontal;
            using var scope = new Handles.DrawingScope(target.transform.localToWorldMatrix *
                Matrix4x4.Translate(doc.Origin + Vector3.up * (level * doc.Grid.floor + .035f)));
            Handles.color = new Color(.85f, .85f, .85f, .45f);
            for (int x = 0; x <= doc.Width; x++)
                Handles.DrawLine(new Vector3(x * size, 0, 0), new Vector3(x * size, 0, doc.Depth * size));
            for (int z = 0; z <= doc.Depth; z++)
                Handles.DrawLine(new Vector3(0, 0, z * size), new Vector3(doc.Width * size, 0, z * size));

            void Mark(Vector3Int cell, Color color)
            {
                if (cell.y != level) return;
                var bounds = new CastleRegion(cell, cell);
                DrawRect(bounds, size, color);
            }

            DrawOptimizationOverlay(size);
            var visible = displayed ?? doc;
            foreach (var cell in visible.ProtectedCells.Concat(visible.Elements.Where(e => e.isProtected).Select(e => e.cell)).Distinct())
                Mark(cell, new Color(.2f, .55f, 1f, .35f));
            if (proposal?.Success == true)
                foreach (var cell in proposal.ChangedCells) Mark(cell, new Color(.75f, .3f, 1f, .4f));
            if (optimizationSelection != null)
                foreach (var cell in optimizationSelection.ChangedCells) Mark(cell, new Color(.75f, .3f, 1f, .4f));
            foreach (var issue in issues)
                if (issue.Cell is Vector3Int cell) Mark(cell, new Color(1f, .24f, .2f, .35f));
            if (region is CastleRegion selected) DrawRect(selected, size, new Color(1f, .85f, .15f, .22f));
            if (dragStart.HasValue && dragEnd.HasValue)
                DrawRect(new CastleRegion(dragStart.Value, dragEnd.Value), size, new Color(1f, .85f, .15f, .35f));

            if (hover is Vector3Int pointed)
            {
                bool valid = true;
                if (tool is Tool.Place or Tool.Erase)
                {
                    try { Edit(pointed); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
                    { valid = false; }
                }
                Mark(pointed, valid ? new Color(.2f, 1f, .3f, .38f) : new Color(1f, .15f, .15f, .5f));
            }
        }

        private static void DrawRect(CastleRegion bounds, float size, Color color)
        {
            float x = bounds.Min.x * size, z = bounds.Min.z * size;
            float east = (bounds.Max.x + 1) * size, north = (bounds.Max.z + 1) * size;
            Handles.DrawSolidRectangleWithOutline(new[] { new Vector3(x, 0, z), new Vector3(x, 0, north),
                new Vector3(east, 0, north), new Vector3(east, 0, z) }, color,
                new Color(color.r, color.g, color.b, .95f));
        }

        private void ChangeProtection(CastleRegion bounds, bool protect) => Run(() =>
            Commit(CastleConstruction.SetProtection(doc, bounds, protect),
                protect ? "Castleweave: Protect" : "Castleweave: Unprotect"));

        private void Commit(CastleDocument updated, string label, bool reset = false)
        {
            Undo.RecordObject(target, label);
            target.Write(updated);
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
            boundJson = target.Json;
            doc = updated;
            if (reset) { region = null; level = Mathf.Clamp(level, 0, doc.Levels - 1); }
            ClearProposal();
            Rebuild();
        }

        private void Run(Action action)
        {
            message = null;
            try { action(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or IOException)
            {
                message = ex.Message;
                if (proposal?.Success == true && session.Preview == null)
                {
                    ClearProposal();
                    Rebuild();
                }
            }
            Repaint();
            SceneView.RepaintAll();
        }

        private CastleDocument displayed;
        private void ClearProposal()
        {
            proposal = null;
            session.Reject();
            ClearOptimization();
        }

        private void DestroyView()
        {
            if (view) DestroyImmediate(view);
            view = null;
        }

        private void Rebuild()
        {
            DestroyView();
            displayed = session.Preview ?? doc;
            issues = Array.Empty<CastleIssue>();
            if (displayed != null)
            {
                var presentation = CastleDocumentPresentation.Build(displayed, target.Catalog, null, out issues);
                view = new GameObject("__CastleweavePreview") { hideFlags = HideFlags.HideAndDontSave };
                view.transform.SetParent(target.transform, false);
                var models = presentation.Instantiate(view.transform, "Castillo");
                foreach (var child in models.GetComponentsInChildren<Transform>(true))
                    child.gameObject.hideFlags = HideFlags.HideAndDontSave;
            }
            Repaint();
            SceneView.RepaintAll();
        }

        public static void CreateScene()
        {
            const string path = "Assets/Castleweave/Scenes/CW_ConstructionEditor.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var controller = new GameObject("Castleweave Construction").AddComponent<CastleConstructionDocument>();
            string dir = CastleGenerationChecks.Root + "/Examples/Documents/";
            var examples = new[] { "Castillo_Compacto", "Castillo_Rectangular", "Asentamiento_Amurallado" }
                .Select(name => AssetDatabase.LoadAssetAtPath<TextAsset>(dir + name + ".castle.json")).ToArray();
            controller.Configure(CastleGenerationChecks.Catalog, examples);
            controller.Read();
            if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("No se pudo guardar " + path);
        }
    }
}
