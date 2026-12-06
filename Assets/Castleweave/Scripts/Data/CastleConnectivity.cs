using System;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Documents
{
    public enum CastleDirection { North, East, South, West, Up, Down }
    public enum CastleConnection { Unspecified, Compatible, Incompatible }

    /// <summary>Physical ports and semantic properties. Training must supply learned rules separately.</summary>
    public static class CastleConnectivity
    {
        public static Vector3Int Offset(CastleDirection direction) => direction switch
        {
            CastleDirection.North => new Vector3Int(0, 0, 1),
            CastleDirection.East => new Vector3Int(1, 0, 0),
            CastleDirection.South => new Vector3Int(0, 0, -1),
            CastleDirection.West => new Vector3Int(-1, 0, 0),
            CastleDirection.Up => new Vector3Int(0, 1, 0),
            CastleDirection.Down => new Vector3Int(0, -1, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };

        public static CastleDirection Opposite(CastleDirection direction) => direction switch
        {
            CastleDirection.Up => CastleDirection.Down,
            CastleDirection.Down => CastleDirection.Up,
            CastleDirection.North or CastleDirection.East or CastleDirection.South or CastleDirection.West
                => (CastleDirection)(((int)direction + 2) % 4),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };

        public static string Port(CWModule module, CastleDirection direction, int rotation)
        {
            if (module == null || rotation % 90 != 0) throw new ArgumentException("A module and a quarter-turn are required.");
            if (direction == CastleDirection.Up) return module.vertical.up;
            if (direction == CastleDirection.Down) return module.vertical.down;
            if ((int)direction < 0 || (int)direction > 3) throw new ArgumentOutOfRangeException(nameof(direction));
            int turns = (rotation / 90 % 4 + 4) % 4;
            return module.lateral.Get(((int)direction + turns) % 4);
        }

        public static CastleConnection Between(CastleElement a, CastleElement b, CastleDirection direction, CWCatalog catalog)
        {
            if (b.cell != a.cell + Offset(direction))
                throw new ArgumentException("Connection checks require adjacent logical anchors.");
            var left = string.IsNullOrEmpty(a.assetId) ? null : catalog.Find(a.assetId);
            var right = string.IsNullOrEmpty(b.assetId) ? null : catalog.Find(b.assetId);
            if (left == null || right == null || a.layer == CastleLayer.Detail || b.layer == CastleLayer.Detail)
                return CastleConnection.Unspecified;
            if (direction != CastleDirection.Up && direction != CastleDirection.Down &&
                (a.layer == CastleLayer.Ground) != (b.layer == CastleLayer.Ground))
                return CastleConnection.Unspecified;
            string p = Port(left, direction, a.rotation), q = Port(right, Opposite(direction), b.rotation);
            if (p == "OPEN" && q == "OPEN") return CastleConnection.Unspecified;
            if (p == q && !string.IsNullOrEmpty(p)) return CastleConnection.Compatible;
            // Ground is a surface: it has no vertical STACK interface.
            if ((a.layer == CastleLayer.Ground || b.layer == CastleLayer.Ground) &&
                (direction == CastleDirection.Up || direction == CastleDirection.Down))
                return CastleConnection.Unspecified;
            return CastleConnection.Incompatible;
        }

        public static CastleState StateFor(CWModule module) => module.family switch
        {
            "Ground" => CastleState.Grass,
            "Path" => CastleState.Path,
            "Wall" => module.id == "SM_Wall_Arch" ? CastleState.Gate : CastleState.Wall,
            "Tower" => module.id.EndsWith("_Battlement", StringComparison.Ordinal) ? CastleState.Battlement : CastleState.Tower,
            "Building" => CastleState.Building,
            "Roof" => CastleState.Roof,
            "Decoration" => CastleState.Prop,
            "Nature" => CastleState.Nature,
            _ => throw new ArgumentException("Unknown module family: " + module.family)
        };

        public static bool Supports(CastleState state) => state is CastleState.Wall or CastleState.Tower or
            CastleState.Gate or CastleState.Building or CastleState.Grass or CastleState.Path or CastleState.LegacyGround;

        public static bool IsWalkable(CastleState state) =>
            state is CastleState.Grass or CastleState.Path or CastleState.LegacyGround or CastleState.Gate;
    }
}
