using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public enum CastleIssueCode
    {
        InvalidDocument, InvalidElement, UnknownAsset, MissingPrefab, InvalidRotation,
        OutOfBounds, OccupiedSlot, DuplicateId, IncompatiblePort, PossibleMissingSupport,
        LegacyUnrepresented, LegacyWallWithoutPorts
    }

    public sealed class CastleIssue
    {
        public CastleIssueCode Code { get; }
        public bool IsError { get; }
        public Vector3Int? Cell { get; }
        public string Message { get; }

        public CastleIssue(CastleIssueCode code, bool isError, string message, Vector3Int? cell = null)
        {
            Code = code;
            IsError = isError;
            Message = message;
            Cell = cell;
        }

        public override string ToString() => $"{Code} {Cell}: {Message}";
    }

    public static class CastleDocumentValidation
    {
        internal static IEnumerable<CastleIssue> CheckElement(CastleDocument doc, CastleElement item, CWCatalog catalog)
        {
            CastleIssue Issue(CastleIssueCode code, string message, bool error = true) =>
                new CastleIssue(code, error, message, item.cell);

            if (!doc.Contains(item.cell))
                yield return Issue(CastleIssueCode.OutOfBounds, item.instanceId);
            if (string.IsNullOrWhiteSpace(item.instanceId) || !Enum.IsDefined(typeof(CastleState), item.state) ||
                !Enum.IsDefined(typeof(CastleLayer), item.layer) ||
                !CastleDocument.Finite(item.visualHeight) || !CastleDocument.Finite(item.offset.x) ||
                !CastleDocument.Finite(item.offset.y))
                yield return Issue(CastleIssueCode.InvalidElement, "Missing instance ID, invalid state/layer or non-finite pose.");
            if (item.rotation < 0 || item.rotation >= 360 || item.rotation % 90 != 0)
                yield return Issue(CastleIssueCode.InvalidRotation, item.instanceId);
            if (item.layer != CastleLayer.Detail &&
                (Mathf.Abs(item.visualHeight - item.cell.y * doc.Grid.floor) > .001f || item.offset != Vector2.zero))
                yield return Issue(CastleIssueCode.InvalidElement, "Ground and structure must align with their anchor and floor.");
            if (!MatchesLayer(item.state, item.layer))
                yield return Issue(CastleIssueCode.InvalidElement, "State and layer do not match.");
            if (item.fromLegacy && (item.legacyId == 0 ||
                CastleLegacyMigration.StateFor(item.legacyId) != item.state))
                yield return Issue(CastleIssueCode.InvalidElement, "Invalid legacy source ID for state.");
            if (!item.fromLegacy && (item.state is CastleState.UnknownLegacy or CastleState.LegacyGround or CastleState.Moat))
                yield return Issue(CastleIssueCode.InvalidElement, "Legacy-only state requires a source ID.");
            if (item.state is CastleState.UnknownLegacy or CastleState.Moat)
                yield return Issue(CastleIssueCode.LegacyUnrepresented, $"Legacy ID {item.legacyId} has no kit equivalent.", false);
            if (string.IsNullOrEmpty(item.assetId)) yield break; // Logic may precede variant resolution.
            var module = catalog.Find(item.assetId);
            if (module == null)
            {
                yield return Issue(CastleIssueCode.UnknownAsset, item.assetId);
                yield break;
            }
            if (module.prefab == null)
                yield return Issue(CastleIssueCode.MissingPrefab, item.assetId, false);
            if (module.rotations == null || !module.rotations.Contains(item.rotation))
                yield return Issue(CastleIssueCode.InvalidRotation, item.assetId + ": quarter-turn unavailable.");
            if (item.family != module.family || CastleConnectivity.StateFor(module) != item.state)
                yield return Issue(CastleIssueCode.InvalidElement, "Variant, family and logical state do not match.");
        }

        private static bool MatchesLayer(CastleState state, CastleLayer layer) => state switch
        {
            CastleState.Grass or CastleState.Path or CastleState.LegacyGround => layer == CastleLayer.Ground,
            CastleState.Roof or CastleState.Battlement => layer == CastleLayer.Crown,
            CastleState.Prop or CastleState.Nature => layer == CastleLayer.Detail,
            _ => layer is CastleLayer.Architecture or CastleLayer.Upper
        };

        public static IReadOnlyList<CastleIssue> Inspect(CastleDocument doc, CWCatalog catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var issues = new List<CastleIssue>();
            if (doc == null || !doc.HasValidHeader())
            {
                issues.Add(new CastleIssue(CastleIssueCode.InvalidDocument, true, "Invalid document header."));
                return issues;
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var occupancy = new HashSet<(Vector3Int, bool)>();
            var locks = new HashSet<Vector3Int>();
            foreach (var cell in doc.ProtectedCells)
                if (!doc.Contains(cell) || !locks.Add(cell))
                    issues.Add(new CastleIssue(CastleIssueCode.InvalidDocument, true, "Invalid or duplicate region lock.", cell));
            foreach (var item in doc.Elements)
            {
                issues.AddRange(CheckElement(doc, item, catalog));
                if (!ids.Add(item.instanceId))
                    issues.Add(new CastleIssue(CastleIssueCode.DuplicateId, true, item.instanceId, item.cell));
                if (item.layer != CastleLayer.Detail && !occupancy.Add((item.cell, item.layer == CastleLayer.Ground)))
                    issues.Add(new CastleIssue(CastleIssueCode.OccupiedSlot, true, item.layer.ToString(), item.cell));
            }
            if (issues.Any(i => i.IsError)) return issues;

            var byId = doc.Elements.ToDictionary(e => e.instanceId, StringComparer.Ordinal);
            foreach (var detail in doc.Elements.Where(e => !string.IsNullOrEmpty(e.hostId)))
                if (detail.layer != CastleLayer.Detail || string.IsNullOrEmpty(detail.anchor) ||
                    !byId.TryGetValue(detail.hostId, out var host) || host.cell != detail.cell ||
                    host.layer is not (CastleLayer.Architecture or CastleLayer.Upper or CastleLayer.Crown))
                    issues.Add(new CastleIssue(CastleIssueCode.InvalidElement, true,
                        "El detalle vinculado necesita su anfitrión en la misma celda.", detail.cell));
            var byCell = doc.Elements.ToLookup(item => item.cell);
            foreach (var item in doc.Elements)
            {
                if (item.cell.y > 0 && item.layer != CastleLayer.Detail &&
                    !byCell[item.cell + Vector3Int.down].Any(b => CastleConnectivity.Supports(b.state)))
                    issues.Add(new CastleIssue(CastleIssueCode.PossibleMissingSupport, false, item.instanceId, item.cell));
                foreach (var direction in new[] { CastleDirection.North, CastleDirection.East, CastleDirection.Up })
                    foreach (var other in byCell[item.cell + CastleConnectivity.Offset(direction)])
                        if (CastleConnectivity.Between(item, other, direction, catalog) == CastleConnection.Incompatible)
                            issues.Add(new CastleIssue(CastleIssueCode.IncompatiblePort, false,
                                $"{item.instanceId} / {other.instanceId} ({direction})", item.cell));
            }
            return issues;
        }
    }

    public static class CastleDocumentJson
    {
        public static string Save(CastleDocument document) => JsonUtility.ToJson(document, true);

        public static CastleDocument Load(string json, CWCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Empty castle document.");
            var document = JsonUtility.FromJson<CastleDocument>(json);
            if (document == null || document.Version != CastleDocument.CurrentVersion)
                throw new InvalidDataException("Unsupported castle document version.");
            var errors = CastleDocumentValidation.Inspect(document, catalog).Where(issue => issue.IsError).ToArray();
            if (errors.Length != 0)
                throw new InvalidDataException(string.Join("; ", errors.Select(issue => issue.ToString())));
            return document;
        }
    }
}
