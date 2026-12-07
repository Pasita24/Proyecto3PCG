using System;
using System.Collections.Generic;
using UnityEngine;

namespace CastlePCG
{
    /// <summary>Optional domain restrictions for the existing solvers. A null context keeps legacy behavior.</summary>
    internal sealed class CastleSolverRules
    {
        public bool GlobalWeights = true;
        public bool RequireObservedPairs = true;
        public bool IncludeUnobservedTiles;
        public Func<int,int,int,bool> Geometry;
        public Func<int,int,bool> CellAllows;
        public Func<Vector3Int,IReadOnlyList<int>,IReadOnlyList<(int Direction,int State)>,
            CastleLearningModel,double[],double[]> WeightPolicy;
        public int RemainingChecks;

        public bool Allows(int cell, int tile) => CellAllows(cell,tile);
        public bool Pair(int direction,int from,int to)
        {
            Spend();
            return Geometry(direction,from,to);
        }

        public void Spend()
        {
            if (--RemainingChecks < 0)
                throw new CastleSearchLimitException("Search budget exhausted.");
        }
    }

    internal sealed class CastleSearchLimitException : InvalidOperationException
    {
        public CastleSearchLimitException(string message) : base(message) { }
    }
}
