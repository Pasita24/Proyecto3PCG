using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleDocumentChecks
    {
        private const string Root = "Assets/Castleweave/Data";
        private const string LegacyScene = "Assets/Proyecto3.unity";
        private static readonly string[] Names = { "Castillo_Compacto", "Castillo_Rectangular", "Asentamiento_Amurallado" };
        private static CWCatalog Catalog => AssetDatabase.LoadAssetAtPath<CWCatalog>(Root + "/Catalog/CW_Catalog.asset");

        public static void VerifyAndExportExamples()
        {
            GridAndLayers();
            ProtectionAndCopy();
            PortsAndDiagnostics();
            PersistenceAndRejection();
            LegacyRoundTrip();
            MatrixRoundTripsAndPresentation();
            LegacyGenerators();
            string directory = Root + "/Examples/Documents";
            Directory.CreateDirectory(directory);
            foreach (string name in Names)
            {
                string path = $"{directory}/{name}.castle.json";
                string json = CastleDocumentJson.Save(Read(name));
                if (File.Exists(path))
                {
                    var existing = CastleDocumentJson.Load(File.ReadAllText(path), Catalog);
                    Check(CastleDocumentJson.Save(existing) == json, "Existing example differs: " + path);
                }
                else File.WriteAllText(path, json + "\n", new UTF8Encoding(false));
            }
            AssetDatabase.Refresh();
            Debug.Log("CW4A PASS: seven executable suites and three versioned documents.");
        }

        public static void GridAndLayers()
        {
            var document = New();
            var position = new Vector3Int(1,0,1);
            Check(document.Version == 1 && document.Id == "test" && document.Seed == 17, "Document header.");
            Check(document.ColumnIndex(1,1) == 4 && document.Contains(position), "Column indexing.");
            Check(!document.Contains(new Vector3Int(0,3,0)), "Level bound.");
            Reject<ArgumentOutOfRangeException>(() => document.ColumnIndex(3,0));
            Reject<ArgumentException>(() => new CastleDocument("bad",0,1,1,document.Grid));
            Check(document.TryNeighbor(position, CastleDirection.North, out var north) && north.z == 2, "North neighbor.");
            Check(!document.TryNeighbor(north, CastleDirection.North, out _), "Open map edge.");
            document.Add(Item("grass","SM_Terrain_Grass",position,CastleLayer.Ground),Catalog);
            document.Add(Item("wall","SM_Wall_Straight",position,CastleLayer.Architecture),Catalog);
            document.Add(Item("tower","SM_Tower_Square_Middle",position + Vector3Int.up,CastleLayer.Upper),Catalog);
            document.Add(Item("roof","SM_Roof_Pyramid",position + Vector3Int.up*2,CastleLayer.Crown),Catalog);
            var detail = Item("lantern","SM_Prop_Lantern",position,CastleLayer.Detail);
            detail.offset = new Vector2(.25f,-.36f);
            detail.visualHeight = 1.44f;
            document.Add(detail,Catalog);
            detail.instanceId = "lamp2";
            document.Add(detail,Catalog);
            Check(document.Column(1,1).Count()==6 && document.At(position,CastleLayer.Detail).Count()==2 &&
                document.IsOccupied(position,CastleLayer.Detail) && document.IsOccupied(position,CastleLayer.Architecture), "Layered occupancy.");
            Reject<InvalidOperationException>(() => document.Add(Item("duplicate","SM_Wall_End",position,CastleLayer.Architecture),Catalog));
            Reject<InvalidOperationException>(() => document.Add(Item("wall","SM_Wall_End",Vector3Int.zero,CastleLayer.Architecture),Catalog));
            var replaced = Item("wall","SM_Wall_End",position,CastleLayer.Architecture);
            document.Replace("wall",replaced,Catalog);
            Check(document.At(position,CastleLayer.Architecture).Single().assetId == replaced.assetId,"Replace.");
            document.Remove("lamp2");
            Check(document.At(position,CastleLayer.Detail).Count() == 1,"Remove.");
        }

        public static void ProtectionAndCopy()
        {
            var document = New();
            var item = Item("wall","SM_Wall_Straight",Vector3Int.zero,CastleLayer.Architecture);
            document.Add(item,Catalog);
            document.ProtectElement(item.instanceId,true);
            Reject<InvalidOperationException>(() => document.Remove(item.instanceId));
            Reject<InvalidOperationException>(() => document.Replace(item.instanceId,item,Catalog));
            var region = new CastleRegion(Vector3Int.zero,Vector3Int.right);
            document.Protect(region,true);
            document.ProtectElement(item.instanceId,false);
            Reject<InvalidOperationException>(() => document.Remove(item.instanceId));
            Reject<InvalidOperationException>(() => document.Add(Item("grass","SM_Terrain_Grass",Vector3Int.right,CastleLayer.Ground),Catalog));
            var selection = new CastleSelection();
            selection.Set(document,region,true);
            Check(selection.Cells.Count()==2 && selection.Contains(Vector3Int.right),"Selection.");
            selection.Set(document,region,false);
            Check(!selection.Cells.Any(),"Deselection.");
            var copy = document.DeepCopy();
            copy.Protect(region,false);
            copy.Remove(item.instanceId);
            Check(document.Elements.Count==1 && document.IsProtected(Vector3Int.right) && copy.Elements.Count==0,
                "Protected state and elements were shared by copy.");
        }

        public static void PortsAndDiagnostics()
        {
            var corner = Catalog.Require("SM_Wall_Corner");
            var expected = new[] { "1100","1001","0011","0110" };
            for (int i = 0; i < 4; i++)
            {
                var mask = string.Concat(Enumerable.Range(0,4).Select(d =>
                    CastleConnectivity.Port(corner,(CastleDirection)d,i*90) == "WALL" ? "1" : "0"));
                Check(mask == expected[i],"Rotated corner sockets.");
            }
            var document = New();
            var wall = Item("wall","SM_Wall_Straight",Vector3Int.zero,CastleLayer.Architecture);
            var end = Item("end","SM_Wall_End",Vector3Int.right,CastleLayer.Architecture);
            Check(CastleConnectivity.Between(wall,end,CastleDirection.East,Catalog) == CastleConnection.Compatible,"WALL seam.");
            end.rotation = 90;
            Check(CastleConnectivity.Between(wall,end,CastleDirection.East,Catalog) == CastleConnection.Incompatible,"Mismatched WALL seam.");
            document.Add(wall,Catalog);
            document.Add(end,Catalog);
            var roof = Item("roof","SM_Roof_Cone",new Vector3Int(2,2,2),CastleLayer.Crown);
            document.Add(roof,Catalog);
            var issues = CastleDocumentValidation.Inspect(document,Catalog);
            Check(issues.Any(i => i.Code == CastleIssueCode.IncompatiblePort) &&
                issues.Any(i => i.Code == CastleIssueCode.PossibleMissingSupport), "Geometry diagnostics.");
            var template = Catalog.Require("SM_Wall_Straight");
            var incomplete = ScriptableObject.CreateInstance<CWCatalog>();
            incomplete.modules = new[] { new CWModule {id=template.id,family=template.family,rotations=template.rotations} };
            try
            {
                var isolated = New();
                isolated.Add(wall,incomplete);
                Check(CastleDocumentValidation.Inspect(isolated,incomplete).Any(i => i.Code==CastleIssueCode.MissingPrefab),
                    "Missing prefab diagnostic.");
            }
            finally { Object.DestroyImmediate(incomplete); }
        }

        public static void PersistenceAndRejection()
        {
            var document = New();
            var item = Item("wall","SM_Wall_Straight",Vector3Int.zero,CastleLayer.Architecture);
            document.Add(item,Catalog);
            document.ProtectElement("wall",true);
            document.Protect(new CastleRegion(Vector3Int.zero,Vector3Int.right),true);
            var json = CastleDocumentJson.Save(document);
            Check(json == CastleDocumentJson.Save(CastleDocumentJson.Load(json,Catalog)),"Versioned JSON round trip.");
            Reject<InvalidDataException>(() => CastleDocumentJson.Load(json.Replace("SM_Wall_Straight","SM_Not_Found"),Catalog));
            Reject<InvalidDataException>(() => CastleDocumentJson.Load(json.Replace("\"version\": 1","\"version\": 2"),Catalog));
            Reject<InvalidDataException>(() => CastleDocumentJson.Load("{}",
                Catalog));
            var bad = item;
            bad.cell = new Vector3Int(-1,0,0);
            Reject<ArgumentOutOfRangeException>(() => document.Add(bad,Catalog));
            bad.cell = Vector3Int.one;
            bad.rotation = 45;
            Reject<ArgumentException>(() => document.Add(bad,Catalog));
            Reject<InvalidOperationException>(() => CastleLegacyMigration.ToLegacy(document,null,out _));
        }

        public static void LegacyRoundTrip() => WithLegacy(controller =>
        {
            var original = controller.mapData;
            string before = JsonUtility.ToJson(original);
            var document = CastleLegacyMigration.FromLegacy(original,Catalog,controller.seed,out var selection);
            Check(document.Elements.Count==72 && document.ProtectedCells.Count==100,"Legacy occupancy and locks.");
            var expected = new[] { new Vector3Int(4,2,2),new Vector3Int(6,2,2),new Vector3Int(7,2,3),
                new Vector3Int(2,2,4),new Vector3Int(7,2,5),new Vector3Int(2,2,6),new Vector3Int(3,2,7),new Vector3Int(5,2,7) };
            var moat = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Foso.prefab");
            var saved = CastleDocumentJson.Save(document);
            var visual = CastleDocumentPresentation.Build(document,Catalog,moat,out var issues);
            var missing = issues.Where(i => i.Code == CastleIssueCode.LegacyWallWithoutPorts).Select(i => i.Cell.Value).ToArray();
            Check(expected.Length == missing.Length && expected.All(missing.Contains),"Eight legacy wall coordinates.");
            Check(missing.All(c => document.At(c).Single().legacyId == 1),"Missing presentations changed IDs.");
            Check(visual.pieces.Count(p => p.layer == "Ground")==16,"Visual ground invented for legacy air.");
            Check(saved == CastleDocumentJson.Save(document),"Legacy presentation changed document.");
            var restored = CastleLegacyMigration.ToLegacy(CastleDocumentJson.Load(saved,Catalog),selection,out int seed);
            Check(seed==controller.seed && Same(original,restored) && before==JsonUtility.ToJson(original),"Legacy round trip.");
            var preview = controller.previewData;
            if (preview != null && preview.IsValid)
            {
                var previewDoc = CastleLegacyMigration.FromLegacy(preview,Catalog,controller.seed,out var previewSelection);
                Check(Same(preview,CastleLegacyMigration.ToLegacy(previewDoc,previewSelection,out _)),"Legacy preview round trip.");
            }
            var synthetic = original.Clone();
            synthetic.SetSelected(1,2,3,true);
            synthetic.SetCell(0,1,0,-17);
            synthetic.SetCell(1,1,0,5);
            var extra = CastleLegacyMigration.FromLegacy(synthetic,Catalog,42,out var selected);
            var mapped = CastleDocumentPresentation.Build(extra,Catalog,moat,out var legacyIssues);
            Check(legacyIssues.Any(i => i.Code==CastleIssueCode.LegacyUnrepresented && i.Cell==new Vector3Int(0,1,0)) &&
                mapped.pieces.Any(p => p.id=="Legacy_Foso"),"Unknown ID and provisional moat.");
            Check(Same(synthetic,CastleLegacyMigration.ToLegacy(extra,selected,out int syntheticSeed)) &&
                syntheticSeed == 42 && selected.Cells.Count() == 1, "Unknown ID and flag conservation.");
            foreach (var cell in missing) Debug.Log("CW4A LEGACY WALL " + cell + " mask=0, ID=1 retained");
        });

        public static void MatrixRoundTripsAndPresentation()
        {
            int[,] counts = {{25,18,4,6,12},{28,20,5,6,11},{42,27,7,9,11}};
            for (int i = 0; i < Names.Length; i++)
            {
                string name = Names[i];
                var document = Read(name);
                for (int j = 0; j < 5; j++)
                    Check(document.Elements.Count(e => e.layer == (CastleLayer)j) == counts[i,j],name + " layer count.");
                CheckSourceEntries(name,document);
                string json = CastleDocumentJson.Save(document);
                var loaded = CastleDocumentJson.Load(json,Catalog);
                var pieces = CastleDocumentPresentation.Build(loaded,Catalog,null,out var issues);
                Check(!issues.Any(i => i.IsError) && pieces.pieces.Count == loaded.Elements.Count,"Matrix view completeness.");
                var root = pieces.Instantiate(null,"CW4A test");
                try
                {
                    Check(root.GetComponentsInChildren<MeshFilter>().Length >= loaded.Elements.Count,"Prefab instantiation.");
                    foreach (var group in pieces.pieces.GroupBy(p => p.layer))
                    {
                        var child = root.transform.Find(group.Key);
                        Check(child != null && child.childCount == group.Count(),"Scene layer instance count.");
                        int index = 0;
                        foreach (var p in group)
                        {
                            var t = child.GetChild(index++);
                            Check(t.name == p.id && Vector3.Distance(t.localPosition,p.position) < .0001f &&
                                Quaternion.Angle(t.localRotation,p.rotation) < .05f,"Scene pose fidelity.");
                        }
                    }
                    Check(json == CastleDocumentJson.Save(loaded),"Matrix JSON or visual rebuild changed content.");
                }
                finally { Object.DestroyImmediate(root); }
                Reject<InvalidOperationException>(() => CastleLegacyMigration.ToLegacy(loaded,null,out _));
                Debug.Log($"CW4A MATRIX {name}: {loaded.Elements.Count} instances, {issues.Count} advisory diagnostics.");
            }
        }

        public static void LegacyGenerators() => WithLegacy(controller =>
        {
            var source = controller.mapData.Clone();
            var model = new CastleLearningModel();
            Check(model.Learn(controller.palette,controller.trainingExamples),model.StatusMessage);
            var wfc = CastleWFCGenerator.Generate(source,model,controller.seed,controller.maxWfcBacktracks);
            var markov = CastleMarkovGenerator.Generate(source,model,controller.seed);
            Check(wfc.Success && markov.Success,"Legacy generators smoke.");
            Check(Same(source,controller.mapData),"Legacy generator wrote source.");
            foreach (var result in new[]{wfc,markov})
            {
                Check(result.ResultMap.protectedCells.SequenceEqual(source.protectedCells) &&
                    result.ResultMap.selectedRegion.SequenceEqual(source.selectedRegion),"Legacy masks changed.");
                for (int i = 0; i < source.TotalCells; i++)
                    if (source.protectedCells[i]) Check(source.cells[i]==result.ResultMap.cells[i],"Legacy protected ID changed.");
            }
            Debug.Log($"CW4A LEGACY GENERATORS WFC={wfc.Success} ({wfc.EditableCells}), Markov={markov.Success} ({markov.EditableCells})");
        });

        private static void CheckSourceEntries(string name,CastleDocument doc)
        {
            using var reader = JsonReaderWriterFactory.CreateJsonReader(
                Encoding.UTF8.GetBytes(Example(name).text),XmlDictionaryReaderQuotas.Max);
            var tree = XElement.Load(reader);
            int i = 0;
            foreach (var layer in tree.Element("layers").Elements())
            foreach (var row in layer.Elements().Select((value,index)=>(value,index)))
            foreach (var cell in row.value.Elements().Select((value,index)=>(value,index)))
            foreach (var element in cell.value.Elements())
            {
                var entry = doc.Elements[i++];
                var o = element.Element("offset_xy_m").Elements().Select(e =>
                    float.Parse(e.Value,CultureInfo.InvariantCulture)).ToArray();
                float h = float.Parse(element.Element("z_m").Value,CultureInfo.InvariantCulture);
                int turn = int.Parse(element.Element("rotation_deg").Value,CultureInfo.InvariantCulture);
                Check(entry.assetId==element.Element("id").Value && entry.layer.ToString()==layer.Name.LocalName &&
                    entry.cell.x==cell.index && entry.cell.z==doc.Depth-1-row.index && entry.rotation==turn &&
                    entry.visualHeight==h && entry.offset.x==o[0] && entry.offset.y==o[1],"Original JSON entry fidelity.");
                var expected = new Vector3((cell.index-(doc.Width-1)*.5f)*4+o[0],h,
                    ((doc.Depth-1)*.5f-row.index)*4+o[1]);
                Check(Vector3.Distance(doc.Position(entry),expected)<.0001f,"Centered source transform.");
            }
            Check(i==doc.Elements.Count,"Matrix element count.");
        }

        private static void WithLegacy(Action<CastleMapController> run)
        {
            var scene = SceneManager.GetSceneByPath(LegacyScene);
            bool temporary = !scene.IsValid() || !scene.isLoaded;
            if (temporary) scene = EditorSceneManager.OpenScene(LegacyScene,OpenSceneMode.Additive);
            try
            {
                var controller = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<CastleMapController>(true)).Single();
                run(controller);
            }
            finally { if (temporary) EditorSceneManager.CloseScene(scene,true); }
        }

        private static bool Same(CastleMapData a, CastleMapData b) =>
            a.width==b.width && a.height==b.height && a.depth==b.depth &&
            a.cells.SequenceEqual(b.cells) && a.protectedCells.SequenceEqual(b.protectedCells) &&
            a.selectedRegion.SequenceEqual(b.selectedRegion);
        private static CastleDocument New() => new CastleDocument("test",3,3,3,new CWMetricGrid(4,3),17);
        private static TextAsset Example(string name) => AssetDatabase.LoadAssetAtPath<TextAsset>($"{Root}/Examples/{name}.json");
        private static CastleDocument Read(string name) => CWComposition.ReadDocument(Example(name).text,Catalog);

        private static CastleElement Item(string id,string assetId,Vector3Int cell,CastleLayer layer)
        {
            var module = Catalog.Require(assetId);
            return new CastleElement
            {
                instanceId=id, assetId=assetId, cell=cell, layer=layer,
                family=module.family, state=CastleConnectivity.StateFor(module), visualHeight=3*cell.y
            };
        }

        private static void Check(bool passed,string description)
        {
            if (!passed) throw new InvalidOperationException("CW4A test failed: " + description);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("CW4A test expected " + typeof(T).Name);
        }
    }
}
