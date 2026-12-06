using System;
using System.Linq;
using CastlePCG;
using UnityEngine;

namespace Castleweave
{
    /// <summary>Projects a legacy map into prefab placements. All generation data stays in the caller.</summary>
    public sealed class CastleLegacyVisualAdapter
    {
        private static readonly Vector3Int[] Directions =
        {
            new Vector3Int(0,0,1), new Vector3Int(1,0,0),
            new Vector3Int(0,0,-1), new Vector3Int(-1,0,0)
        };
        private static readonly string[] Walls =
        {
            "SM_Wall_End", "SM_Wall_Straight", "SM_Wall_Corner",
            "SM_Wall_TJunction", "SM_Wall_CrossJunction"
        };

        private readonly CWCatalog catalog;
        private readonly CWMetricGrid grid;
        private readonly GameObject legacyMoat;

        public CastleLegacyVisualAdapter(CWCatalog catalog, CWMetricGrid grid, GameObject legacyMoat)
        {
            this.catalog = catalog;
            this.grid = grid;
            this.legacyMoat = legacyMoat;
        }

        public CWPresentation Build(CastleMapData source, bool presentationGround = true) =>
            Build(source, presentationGround, null);

        public CWPresentation Build(CastleMapData source, bool presentationGround, Action<Vector3Int, int> onUnresolvedWall)
        {
            if (source == null || !source.IsValid)
                throw new ArgumentException("A valid legacy map is required.", nameof(source));
            var map = source.Clone();
            var result = new CWPresentation();
            var gates = new int[map.TotalCells];
            for (int y = 0; y < map.height; y++)
            for (int z = 0; z < map.depth; z++)
            for (int x = 0; x < map.width; x++)
            {
                if (map.GetCell(x,y,z) != 4) continue;
                int mask = 0;
                for (int d = 0; d < 4; d++)
                {
                    var at = new Vector3Int(x,y,z) + Directions[d];
                    int id = map.GetCell(at.x,at.y,at.z);
                    if (id == 1 || TowerSocket(map,at,(d+2)%4)) mask |= 1 << d;
                }
                if (mask == 5 || mask == 10) gates[map.GetIndex(x,y,z)] = mask;
                else result.diagnostics.Add($"Gate {x},{y},{z} omitted: requires an opposite wall pair (mask {mask}).");
            }

            for (int z = 0; z < map.depth; z++)
            for (int x = 0; x < map.width; x++)
            {
                bool path = GroundPath(map,gates,x,z,out int pathRotation);
                if (presentationGround || map.GetCell(x,0,z) == 3 || path)
                    Add(result,path ? "SM_Terrain_StonePath" : "SM_Terrain_Grass","Ground",x,0,z,pathRotation);

                for (int y = 0; y < map.height; y++)
                {
                    int id = map.GetCell(x,y,z);
                    switch (id)
                    {
                        case 0: break;
                        case 1: AddWall(result,map,gates,x,y,z,onUnresolvedWall); break;
                        case 2: AddTower(result,map,x,y,z); break;
                        case 3:
                            if (y > 0)
                            {
                                Add(result,"SM_Terrain_Grass","ElevatedGround",x,y,z,0);
                                result.diagnostics.Add($"Elevated legacy ground at {x},{y},{z} uses a reversible terrain slab.");
                            }
                            break;
                        case 4:
                            int gateMask = gates[map.GetIndex(x,y,z)];
                            var arch = catalog.Require("SM_Wall_Arch");
                            if (gateMask != 0 && TryRotation(arch,gateMask,out int gateRotation))
                                Add(result,arch.id,"Architecture",x,y,z,gateRotation,map.GetCell(x,y+1,z) != 0);
                            break;
                        case 5:
                            if (legacyMoat != null)
                                result.pieces.Add(new CWPlacement("Legacy_Foso","LegacyFallback",legacyMoat,
                                    grid.At(x,y,z) + Vector3.up * .5f,Quaternion.identity));
                            result.diagnostics.Add($"Legacy moat at {x},{y},{z}: original unit prefab fallback.");
                            break;
                        default: result.diagnostics.Add($"Unknown legacy ID {id} at {x},{y},{z}."); break;
                    }
                }
            }
            return result;
        }

        private bool TowerSocket(CastleMapData map, Vector3Int at, int direction) =>
            map.GetCell(at.x,at.y,at.z) == 2 && map.GetCell(at.x,at.y-1,at.z) != 2 &&
            catalog.Require(TowerPrefix(at.x,at.z) + "_Base").lateral.Get(direction) == "WALL";

        private void AddWall(CWPresentation result, CastleMapData map, int[] gates, int x, int y, int z,
            Action<Vector3Int, int> onUnresolvedWall)
        {
            int mask = 0;
            for (int d = 0; d < 4; d++)
            {
                var at = new Vector3Int(x,y,z) + Directions[d];
                int other = map.GetCell(at.x,at.y,at.z);
                int opposite = (d+2)%4;
                if (other == 1 || TowerSocket(map,at,opposite) ||
                    other == 4 && (gates[map.GetIndex(at.x,at.y,at.z)] & (1 << opposite)) != 0)
                    mask |= 1 << d;
                else if (other == 2)
                    result.diagnostics.Add($"Wall {x},{y},{z}: adjacent tower storey has no WALL socket.");
            }

            foreach (string id in Walls)
            {
                var piece = catalog.Require(id);
                if (!TryRotation(piece,mask,out int rotation)) continue;
                Add(result,id,"Architecture",x,y,z,rotation,map.GetCell(x,y+1,z) != 0);
                if (y > 0 && map.GetCell(x,y-1,z) == 1)
                    result.diagnostics.Add($"Stacked legacy wall {x},{y},{z}: lower crenels hidden by a presentation mesh.");
                else if (y > 0 && map.GetCell(x,y-1,z) == 0)
                    result.diagnostics.Add($"Floating legacy wall {x},{y},{z} shown at its original level.");
                return;
            }
            onUnresolvedWall?.Invoke(new Vector3Int(x,y,z), mask);
            result.diagnostics.Add($"Wall {x},{y},{z} omitted: no matching WALL port mask ({mask}).");
        }

        public static int RotateWallMask(int mask, int blenderDegrees)
        {
            int turns = ((blenderDegrees / 90) % 4 + 4) % 4;
            return ((mask >> turns) | (mask << (4-turns))) & 15;
        }

        public static bool TryRotation(CWModule module, int mask, out int rotation)
        {
            foreach (int degrees in module.rotations.OrderBy(value => value))
                if (RotateWallMask(module.WallMask,degrees) == mask)
                {
                    rotation = degrees;
                    return true;
                }
            rotation = 0;
            return false;
        }

        private void AddTower(CWPresentation result, CastleMapData map, int x, int y, int z)
        {
            string family = TowerPrefix(x,z);
            bool first = map.GetCell(x,y-1,z) != 2;
            var section = catalog.Require(family + (first ? "_Base" : "_Middle"));
            Add(result,section.id,"Architecture",x,y,z,0);
            if (first && y > 0)
                result.diagnostics.Add($"Upper or floating legacy tower run at {x},{y},{z}; level preserved.");
            if (map.GetCell(x,y+1,z) != 0) return;
            for (int above = y+2; above < map.height; above++)
                if (map.GetCell(x,above,z) != 0)
                {
                    result.diagnostics.Add($"Tower crown omitted above {x},{y},{z}: occupied column above a gap.");
                    return;
                }
            string crownId = (x % 2 == 0) ? family + "_Battlement" :
                family.EndsWith("Round",StringComparison.Ordinal) ? "SM_Roof_Cone" : "SM_Roof_Pyramid";
            var crown = catalog.Require(crownId);
            if (section.vertical.up == crown.vertical.down)
                Add(result,crown.id,"Crown",x,y+1,z,0);
            else
                result.diagnostics.Add($"Tower crown omitted at {x},{y},{z}: incompatible STACK ports.");
        }

        private static string TowerPrefix(int x, int z) =>
            (x+z)%2 == 0 ? "SM_Tower_Round" : "SM_Tower_Square";

        private static bool GroundPath(CastleMapData map, int[] gates,int x,int z,out int rotation)
        {
            rotation = 0;
            int id = map.GetCell(x,0,z);
            if (id == 4)
            {
                int mask = gates[map.GetIndex(x,0,z)];
                rotation = mask == 5 ? 90 : 0;
                return mask != 0;
            }
            if (id != 0 && id != 3) return false;
            for (int d = 0; d < 4; d++)
            {
                var at = new Vector3Int(x,0,z) + Directions[d];
                if (map.GetCell(at.x,0,at.z) != 4) continue;
                int mask = gates[map.GetIndex(at.x,0,at.z)];
                if (mask == 0 || (mask & (1 << d)) != 0) continue;
                rotation = d%2 == 0 ? 0 : 90;
                return true;
            }
            return false;
        }

        private void Add(CWPresentation result, string id, string layer, int x,int y,int z,int rotation,bool uncrowned=false) =>
            result.pieces.Add(new CWPlacement(catalog.Require(id),layer,grid.At(x,y,z),rotation,uncrowned));
    }
}
