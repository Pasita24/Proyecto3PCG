using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class CastleGenerationTests
    {
        [TestCase("Learning")]
        [TestCase("WfcCore")]
        [TestCase("DocumentAlgorithms")]
        [TestCase("MarkovFallback")]
        [TestCase("ProposalsAndLocks")]
        [TestCase("LegacyRepair")]
        public void SharedGeneration(string name)
        {
            var type=Type.GetType("CastlePCG.Editor.CastleGenerationChecks, Assembly-CSharp-Editor",true);
            try { type.GetMethod(name,BindingFlags.Public|BindingFlags.Static).Invoke(null,null); }
            catch(TargetInvocationException error) when(error.InnerException!=null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
        }
    }
}
