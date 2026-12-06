using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;

namespace CastlePCG.Tests
{
    public sealed class CastleDocumentTests
    {
        // Bridge to the existing predefined assemblies without moving or changing phase 1–3 scripts.
        [TestCase("GridAndLayers")]
        [TestCase("ProtectionAndCopy")]
        [TestCase("PortsAndDiagnostics")]
        [TestCase("PersistenceAndRejection")]
        [TestCase("LegacyRoundTrip")]
        [TestCase("MatrixRoundTripsAndPresentation")]
        [TestCase("LegacyGenerators")]
        public void RunDocumentContract(string name)
        {
            var type = Type.GetType("CastlePCG.Editor.CastleDocumentChecks, Assembly-CSharp-Editor", throwOnError: true);
            var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public);
            Assert.That(method, Is.Not.Null);
            try { method.Invoke(null, null); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }
        }
    }
}
