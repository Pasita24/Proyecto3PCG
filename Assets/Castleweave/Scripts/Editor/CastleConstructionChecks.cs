using System;
using System.Linq;
using CastlePCG.Documents;
using CastlePCG.Generation;
using Castleweave;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CastlePCG.Editor
{
    public static class CastleConstructionChecks
    {
        private static CWCatalog Catalog => CastleGenerationChecks.Catalog;
        private static Vector3Int Center => new Vector3Int(2, 0, 2);
        private static CastleDocument Empty() => new CastleDocument("construction-test", 5, 5, 2, new CWMetricGrid(4, 3));
        private static CastleDocument Wall(CastleDocument source, Vector3Int cell, bool auto = true) =>
            CastleConstruction.Edit(source, Catalog, cell, CastleLayer.Architecture,
                Catalog.Require("SM_Wall_End"), autoWall: auto);
        private static CastleElement At(CastleDocument doc, Vector3Int cell) => doc.At(cell).Single();
        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        public static void PlaceEraseAndAdapt()
        {
            var north = new Vector3Int(0, 0, 1);
            var east = Vector3Int.right;
            var doc = Wall(Empty(), Center);
            doc = Wall(doc, Center + north);
            Check(At(doc, Center).assetId == "SM_Wall_End" &&
                At(doc, Center + north).rotation != At(doc, Center).rotation, "Reciprocal ends.");
            doc = Wall(doc, Center - north);
            Check(At(doc, Center).assetId == "SM_Wall_Straight", "Straight wall.");
            doc = Wall(doc, Center + east);
            Check(At(doc, Center).assetId == "SM_Wall_TJunction", "T junction.");
            doc = Wall(doc, Center - east);
            Check(At(doc, Center).assetId == "SM_Wall_CrossJunction", "Cross junction.");
            doc = CastleConstruction.Edit(doc, Catalog, Center - east, CastleLayer.Architecture, null);
            doc = CastleConstruction.Edit(doc, Catalog, Center - north, CastleLayer.Architecture, null);
            Check(!doc.At(Center - north).Any() && At(doc, Center).assetId == "SM_Wall_Corner", "Erase and corner.");
            doc = Wall(doc, Center, false);
            doc = Wall(doc, Center - north);
            Check(At(doc, Center).assetId == "SM_Wall_End" && At(doc, Center).rotation == 0, "Fixed wall.");
        }

        public static void ProtectionSelectionAndPicking()
        {
            var doc = Wall(Empty(), Center);
            var region = new CastleRegion(new Vector3Int(3, 0, 4), Center);
            var locked = CastleConstruction.SetProtection(doc, region, true);
            Check(locked.ProtectedCells.Count == 6 && !doc.IsProtected(Center), "Inclusive rectangle.");
            locked.ProtectElement(At(locked, Center).instanceId, true);
            try { Wall(locked, Center); }
            catch (InvalidOperationException)
            {
                var unlocked = CastleConstruction.SetProtection(locked, region, false);
                Check(!At(unlocked, Center).isProtected && !unlocked.IsProtected(Center), "Explicit unlock.");
                var offset = new Vector3(7, 2, -9);
                var originDoc = new CastleDocument("picking", 5, 5, 2, new CWMetricGrid(4, 3), origin: offset);
                var matrix = Matrix4x4.TRS(Vector3.one, Quaternion.Euler(15, 90, 0), new Vector3(2, 1, .5f));
                var local = offset + originDoc.Grid.At(2, 1, 2);
                var ray = new Ray(matrix.MultiplyPoint3x4(local + Vector3.up * 20),
                    matrix.MultiplyVector(Vector3.down));
                Check(CastleConstruction.TryPick(originDoc, matrix.inverse, ray, 1, out var cell) &&
                    cell == Center + Vector3Int.up, "Transformed floor picking.");
                return;
            }
            throw new InvalidOperationException("Protected cells must reject editing.");
        }

        public static void RegionalProposalUndoAndPersistence()
        {
            var go = new GameObject("Construction test");
            var owner = go.AddComponent<CastleConstructionDocument>();
            int group = Undo.GetCurrentGroup();
            try
            {
                owner.Configure(Catalog, Array.Empty<TextAsset>());
                var doc = CastleGenerationChecks.Scenario(true);
                owner.Write(doc);
                string confirmed = owner.Json;
                var session = new CastleProposalSession();
                var request = CastleGenerationChecks.Request(doc, PCGAlgorithm.Hybrid, 11, true);
                var proposal = session.Propose(request, Catalog, CastleGenerationChecks.Corpus());
                var region = CastleGenerationChecks.RepairRegion(doc);
                Check(proposal.Success && proposal.ChangedCells.Count > 0 &&
                    proposal.ChangedCells.All(c => region.Cells().Contains(c)), string.Join("\n", proposal.Diagnostics));
                session.Reject();
                Check(session.Preview == null && owner.Json == confirmed, "Reject preserves source.");
                proposal = session.Propose(request, Catalog, CastleGenerationChecks.Corpus());
                var accepted = session.Accept(owner.Read());
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
                Undo.RecordObject(owner, "Accept castle");
                owner.Write(accepted);
                Undo.FlushUndoRecordObjects();
                string after = owner.Json;
                Check(after != confirmed, "Accept changes confirmed document.");
                var presentation = CastleDocumentPresentation.Build(accepted, Catalog);
                Check(presentation.Instantiate(go.transform, "Accepted layout").transform.childCount > 0,
                    "Accepted document instantiates catalog prefabs.");
                Undo.PerformUndo();
                Check(owner.Json == confirmed, "Undo.");
                Undo.PerformRedo();
                Check(owner.Json == after, "Redo.");
                Check(CastleDocumentJson.Save(owner.Read()) == after, "JSON round trip.");
                Check(typeof(CastleConstruction).Assembly != typeof(CastleConstructionWindow).Assembly,
                    "Runtime and editor must be in separate assemblies.");
            }
            finally
            {
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(go);
            }
        }
    }
}
