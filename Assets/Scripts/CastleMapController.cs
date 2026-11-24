using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace CastlePCG
{
    public class CastleMapController : MonoBehaviour
    {
        [Header("Configuración de Recursos (Sin tocar código)")]
        public TilePaletteSO palette;
        public List<TrainingExampleSO> trainingExamples = new List<TrainingExampleSO>();

        [Header("Dimensiones y Visualización por Capas")]
        public float cellSize = 1f;
        [Tooltip("Actívalo para ocultar capas superiores mientras editas pisos bajos.")]
        public bool filterByLayer = false;
        [Min(0)] public int visibleMaxLayer = 3;

        [Header("Parámetros de Generación Procedural")]
        public bool useRandomSeed = true;
        public int seed = 12345;
        [Min(100)] public int maxWfcBacktracks = 2000;

        public CastleMapData mapData = new CastleMapData();

        [HideInInspector]
        public CastleMapData previewData; // Muestra la propuesta antes de Aceptar o Rechazar

        public CastleLearningModel LearningModel { get; private set; } = new CastleLearningModel();
        public CastleGenerationResult LastGenerationResult { get; private set; }

        private const string VisualRootName = "__CastleVisualRoot";

        public bool HasPendingProposal => previewData != null && previewData.IsValid;

        public CastleMapData ActiveDisplayData =>
            HasPendingProposal ? previewData : mapData;

        public void EnsureMapInitialized(int width = 10, int height = 4, int depth = 10)
        {
            if (mapData == null) mapData = new CastleMapData();
            if (!mapData.IsValid)
                mapData.Initialize(width, height, depth, 0);
        }

        // =========================================================================
        // 1. CREACIÓN DE EJEMPLO Y APRENDIZAJE
        // =========================================================================

        [ContextMenu("1. Crear Castillo 3D de Prueba (4 Capas)")]
        public void CreateQuickTestCastle()
        {
            previewData = null;
            mapData.Initialize(10, 4, 10, 0);

            for (int z = 2; z <= 7; z++)
            {
                for (int x = 2; x <= 7; x++)
                {
                    bool isCorner = (x == 2 || x == 7) && (z == 2 || z == 7);
                    bool isBorder = (x == 2 || x == 7 || z == 2 || z == 7);
                    bool isDoor = (x == 4 && z == 2);

                    if (isCorner) mapData.SetCell(x, 0, z, 2);
                    else if (isDoor) mapData.SetCell(x, 0, z, 4);
                    else if (isBorder) mapData.SetCell(x, 0, z, 1);
                    else mapData.SetCell(x, 0, z, 3);

                    if (isCorner) mapData.SetCell(x, 1, z, 2);
                    else if (isBorder) mapData.SetCell(x, 1, z, 1);

                    if (isCorner) mapData.SetCell(x, 2, z, 2);
                    else if (isBorder && (x + z) % 2 == 0) mapData.SetCell(x, 2, z, 1);

                    if (isCorner) mapData.SetCell(x, 3, z, 2);
                }
            }

            visibleMaxLayer = mapData.height - 1;
            RebuildVisuals();
        }

        [ContextMenu("2. Guardar Mapa Actual en Ejemplo 0")]
        public void SaveCurrentMapToFirstExample()
        {
            if (trainingExamples == null || trainingExamples.Count == 0 || trainingExamples[0] == null)
            {
                Debug.LogWarning("[CastlePCG] Crea un TrainingExampleSO y arrástralo al Element 0 de Training Examples.");
                return;
            }

            if (mapData == null || !mapData.IsValid)
            {
                Debug.LogWarning("[CastlePCG] No hay un mapa válido en la escena para guardar.");
                return;
            }

            trainingExamples[0].CopyFromMap(mapData);

#if UNITY_EDITOR
            EditorUtility.SetDirty(trainingExamples[0]);
            AssetDatabase.SaveAssets();
#endif
            Debug.Log($"[CastlePCG] Mapa guardado en '{trainingExamples[0].name}' ({mapData.width}x{mapData.height}x{mapData.depth}).");
        }

        [ContextMenu("3. Entrenar Modelo 3D (Ver Resumen en Consola)")]
        private void TrainModelFromContextMenu()
        {
            TrainModel(true);
        }

        public bool TrainModel(bool logSummary = true)
        {
            if (LearningModel == null) LearningModel = new CastleLearningModel();

            bool ok = LearningModel.Learn(palette, trainingExamples);
            if (!ok)
            {
                Debug.LogWarning($"[CastlePCG] {LearningModel.StatusMessage}");
                return false;
            }

            if (logSummary)
            {
                Debug.Log(LearningModel.BuildDebugSummary(palette));
            }

            return true;
        }

        // =========================================================================
        // 2. GENERACIÓN PROCEDURAL (WFC 3D Y CADENAS DE MARKOV 3D)
        // =========================================================================

        [ContextMenu("4A. Proponer Generación con WFC 3D")]
        private void ProposeWFCFromMenu()
        {
            GenerateProposal(PCGAlgorithm.WFC);
        }

        [ContextMenu("4B. Proponer Generación con Markov 3D")]
        private void ProposeMarkovFromMenu()
        {
            GenerateProposal(PCGAlgorithm.Markov);
        }

        [ContextMenu("5A. Aceptar Propuesta Actual")]
        public void AcceptProposal()
        {
            if (!HasPendingProposal)
            {
                Debug.LogWarning("[CastlePCG] No hay ninguna propuesta pendiente para aceptar.");
                return;
            }

            mapData = previewData.Clone();
            previewData = null;
            RebuildVisuals();
            Debug.Log("[CastlePCG] Propuesta ACEPTADA y aplicada al mapa principal.");
        }

        [ContextMenu("5B. Rechazar Propuesta Actual")]
        public void RejectProposal()
        {
            if (!HasPendingProposal)
            {
                Debug.LogWarning("[CastlePCG] No hay ninguna propuesta pendiente para rechazar.");
                return;
            }

            previewData = null;
            RebuildVisuals();
            Debug.Log("[CastlePCG] Propuesta RECHAZADA. Se restauró el mapa anterior.");
        }

        [ContextMenu("Test Protección: Proteger Planta Baja (Capa 0)")]
        public void TestProtectGroundLayer()
        {
            EnsureMapInitialized();
            mapData.ClearProtection();
            for (int z = 0; z < mapData.depth; z++)
                for (int x = 0; x < mapData.width; x++)
                    mapData.SetProtected(x, 0, z, true);

            Debug.Log("[CastlePCG] Capa 0 (Planta Baja) protegida. WFC y Markov ahora solo regenerarán las capas 1..3 encima de ella.");
        }

        [ContextMenu("Test Protección: Limpiar Todas las Protecciones")]
        public void ClearAllProtections()
        {
            if (mapData != null && mapData.IsValid)
            {
                mapData.ClearProtection();
                Debug.Log("[CastlePCG] Protecciones limpiadas.");
            }
        }

        // Ejecuta WFC o Markov generando una propuesta sin modificar mapData
        public CastleGenerationResult GenerateProposal(PCGAlgorithm algorithm, int? overrideSeed = null)
        {
            EnsureMapInitialized();

            if (!LearningModel.IsLearned && !TrainModel(false))
            {
                return new CastleGenerationResult
                {
                    Success = false,
                    Algorithm = algorithm,
                    Message = LearningModel.StatusMessage
                };
            }

            int nextSeed = overrideSeed ?? (useRandomSeed ? Guid.NewGuid().GetHashCode() : seed);
            seed = nextSeed;

            CastleGenerationResult result = algorithm == PCGAlgorithm.WFC
                ? CastleWFCGenerator.Generate(mapData, LearningModel, nextSeed, maxWfcBacktracks)
                : CastleMarkovGenerator.Generate(mapData, LearningModel, nextSeed);

            LastGenerationResult = result;

            if (result.Success)
            {
                previewData = result.ResultMap;
                RebuildVisuals();
                Debug.Log($"[CastlePCG] PROPUESTA LISTA -> {result.Message} (Usa 'Aceptar' o 'Rechazar').");
            }
            else
            {
                Debug.LogWarning($"[CastlePCG] {result.Message}");
            }

            return result;
        }

        // =========================================================================
        // 3. VISUALIZACIÓN 3D POR CAPAS
        // =========================================================================

        [ContextMenu("Reconstruir Visuales 3D")]
        public void RebuildVisuals()
        {
            if (palette == null)
            {
                Debug.LogWarning("[CastlePCG] Asigna una TilePaletteSO antes de reconstruir visuales.");
                return;
            }

            CastleMapData dataToRender = ActiveDisplayData;
            if (dataToRender == null || !dataToRender.IsValid)
                return;

            Transform root = transform.Find(VisualRootName);
            if (root != null)
            {
                if (Application.isPlaying) Destroy(root.gameObject);
                else DestroyImmediate(root.gameObject);
            }

            GameObject rootObj = new GameObject(VisualRootName);
            rootObj.transform.SetParent(transform, false);

            int maxY = filterByLayer
                ? Mathf.Clamp(visibleMaxLayer, 0, dataToRender.height - 1)
                : dataToRender.height - 1;

            for (int y = 0; y <= maxY; y++)
            {
                GameObject layerObj = new GameObject($"Capa_{y}");
                layerObj.transform.SetParent(rootObj.transform, false);

                for (int z = 0; z < dataToRender.depth; z++)
                {
                    for (int x = 0; x < dataToRender.width; x++)
                    {
                        int tileId = dataToRender.GetCell(x, y, z);
                        TileDefinition def = palette.GetTileById(tileId);
                        if (def == null || def.isEmpty || def.prefab == null) continue;

                        Vector3 localPos = GridToLocalPosition(x, y, z);
                        GameObject instance = InstantiateTilePrefab(def.prefab, layerObj.transform);
                        instance.name = $"{def.tileName}_{x}_{y}_{z}";
                        instance.transform.localPosition = localPos;
                    }
                }
            }
        }

        private GameObject InstantiateTilePrefab(GameObject prefab, Transform parent)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                GameObject obj = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                if (obj != null) return obj;
            }
#endif
            return Instantiate(prefab, parent);
        }

        public Vector3 GridToLocalPosition(int x, int y, int z)
        {
            return new Vector3((x + 0.5f) * cellSize, (y + 0.5f) * cellSize, (z + 0.5f) * cellSize);
        }

        public Vector3 GridToWorldPosition(int x, int y, int z)
        {
            return transform.TransformPoint(GridToLocalPosition(x, y, z));
        }

        public bool WorldToGrid(Vector3 worldPos, out int x, out int y, out int z)
        {
            Vector3 local = transform.InverseTransformPoint(worldPos);
            x = Mathf.FloorToInt(local.x / cellSize);
            y = Mathf.FloorToInt(local.y / cellSize);
            z = Mathf.FloorToInt(local.z / cellSize);
            return mapData != null && mapData.IsValid && mapData.InBounds(x, y, z);
        }

        public bool WorldToGridOnLayer(Vector3 worldPos, int targetLayer, out int x, out int z)
        {
            Vector3 local = transform.InverseTransformPoint(worldPos);
            x = Mathf.FloorToInt(local.x / cellSize);
            z = Mathf.FloorToInt(local.z / cellSize);
            return mapData != null && mapData.IsValid && mapData.InBounds(x, targetLayer, z);
        }
    }
}