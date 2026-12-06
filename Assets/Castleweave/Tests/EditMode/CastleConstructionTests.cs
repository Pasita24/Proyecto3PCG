using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class CastleConstructionTests
    {
        [TestCase("PlaceEraseAndAdapt")]
        [TestCase("ProtectionSelectionAndPicking")]
        [TestCase("RegionalProposalUndoAndPersistence")]
        public void ConstructionContract(string name)
        {
            var type = Type.GetType("CastlePCG.Editor.CastleConstructionChecks, Assembly-CSharp-Editor", true);
            try { type.GetMethod(name, BindingFlags.Static | BindingFlags.Public).Invoke(null, null); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        }
    }
}
