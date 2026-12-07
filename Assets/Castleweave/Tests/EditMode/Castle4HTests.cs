using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class Castle4HTests
    {
        [TestCase("DesignedCorpus")]
        [TestCase("UpperModesAndPreferences")]
        [TestCase("CrownEditing")]
        [TestCase("DetailAndAnchors")]
        [TestCase("CoordinatedScope")]
        [TestCase("EnhancedRanking")]
        public void ProceduralContract(string name)
        {
            var type = Type.GetType("CastlePCG.Editor.Castle4HChecks, Assembly-CSharp-Editor", true);
            try { type.GetMethod(name, BindingFlags.Static | BindingFlags.Public).Invoke(null, null); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        }
    }
}
