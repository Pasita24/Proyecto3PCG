using System;
using System.Collections.Generic;

namespace CastlePCG.Generation
{
    public static class CastleHybridWeights
    {
        public static double[] Blend(IReadOnlyList<int> domain,
            IReadOnlyList<(int Direction,int State)> neighbors, CastleLearningModel model,
            double[] global, float intensity)
        {
            if (!(intensity>=0 && intensity<=1) || global.Length!=model.TileCount || domain.Count==0)
                throw new ArgumentException("Invalid hybrid weighting inputs.");
            var contextual=new double[global.Length];
            var weights=new double[global.Length];
            double globalMass=0, contextMass=0;
            foreach (int candidate in domain)
            {
                globalMass+=global[candidate];
                if (neighbors.Count==0 || intensity==0) continue;
                double product=1;
                foreach (var neighbor in neighbors)
                    product*=model.GetConditionalProbability(neighbor.Direction,neighbor.State,candidate);
                double value=Math.Pow(product,1.0/neighbors.Count);
                contextual[candidate]=value;
                contextMass+=value;
            }
            foreach (int candidate in domain)
            {
                double baseline=globalMass>0 ? global[candidate]/globalMass : 1.0/domain.Count;
                weights[candidate]=contextMass>0
                    ? (1-intensity)*baseline+intensity*contextual[candidate]/contextMass
                    : baseline;
            }
            return weights;
        }
    }
}
