using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class CastleHybridTests
    {
        [TestCase("ContextualWeights")]
        [TestCase("ThreeSeedComparison")]
        [TestCase("CoordinatedDependencies")]
        [TestCase("ProtectedRegionalRepair")]
        [TestCase("RequiredFailureRollsBack")]
        public void HybridContract(string check)
        {
            var type=Type.GetType("CastlePCG.Editor.CastleHybridChecks, Assembly-CSharp-Editor",true);
            try { type.GetMethod(check).Invoke(null,null); }
            catch(TargetInvocationException error) when(error.InnerException!=null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
        }
    }
}
