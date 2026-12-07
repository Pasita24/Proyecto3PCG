using System;
using System.Linq;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public static class CastleContextGeometry
    {
        public static bool Supports(CastleElement lower, CastleElement upper, CWCatalog catalog) =>
            Supports(lower, catalog.Find(upper.assetId), upper.state, catalog);

        internal static bool Supports(CastleElement lower, CWModule upper, CastleState upperState, CWCatalog catalog)
        {
            var support = catalog.Find(lower.assetId);
            if (upper == null || support == null || lower.layer is not (CastleLayer.Architecture or CastleLayer.Upper)) return false;
            var socket = upper.vertical.down;
            return socket == support.vertical.up &&
                (socket.StartsWith("STACK", StringComparison.Ordinal) ||
                    socket == "OPEN" && lower.state == CastleState.Wall && upperState == CastleState.Wall);
        }

        public static Bounds BoundsOf(CastleDocument doc, CastleElement element, CWModule module) =>
            BoundsAt(doc.Position(element), element.rotation, module);

        internal static Bounds BoundsAt(Vector3 position, int rotation, CWModule module)
        {
            var orientation = Quaternion.Euler(0, -rotation, 0);
            var low = module.boundsMin;
            var high = module.boundsMax;
            var bounds = new Bounds(position + orientation * low, Vector3.zero);
            for (int d = 1; d < 8; d++)
                bounds.Encapsulate(position + orientation * new Vector3((d & 1) == 0 ? low.x : high.x,
                    (d & 2) == 0 ? low.y : high.y, (d & 4) == 0 ? low.z : high.z));
            return bounds;
        }

        public static bool Intersects(Bounds a, Bounds b, float tolerance = .035f)
        {
            var min = Vector3.Max(a.min, b.min);
            var max = Vector3.Min(a.max, b.max);
            return max.x - min.x > tolerance && max.y - min.y > tolerance && max.z - min.z > tolerance;
        }

        internal static bool IsLocked(CastleDocument doc, CastleElement element, bool pins) =>
            doc.IsProtected(element.cell) || element.isProtected || (pins && element.variantPinned);

        internal static string IdFor(CastleDocument doc, string key)
        {
            var ids = doc.Elements.Select(e => e.instanceId).ToHashSet(StringComparer.Ordinal);
            while (ids.Contains(key)) key += "-";
            return key;
        }
    }
}
