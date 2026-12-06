using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class CastleOptimizationTests
    {
        [TestCase("AccessAndConnectivity")]
        [TestCase("CompositionWeightsAndDeterminism")]
        [TestCase("AlternativesScopeAndTransactions")]
        public void OptimizationContract(string check)
        {
            var type = Type.GetType("CastlePCG.Editor.CastleOptimizationChecks, Assembly-CSharp-Editor", true);
            try { type.GetMethod(check, BindingFlags.Static | BindingFlags.Public).Invoke(null, null); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        }
    }
}
