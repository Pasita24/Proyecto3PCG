using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace CastlePCG.Tests
{
    public sealed class CastleRuntimePlayTests
    {
#if UNITY_EDITOR
        [UnityTest] public IEnumerator SceneUIAndInput() => Check(nameof(SceneUIAndInput));
        [UnityTest] public IEnumerator ConstructionAndPersistence() => Check(nameof(ConstructionAndPersistence));
        [UnityTest] public IEnumerator GenerationAndOptimization() => Check(nameof(GenerationAndOptimization));

        [UnityTest] public IEnumerator Procedural4H() => Check(nameof(Procedural4H));

        private static IEnumerator Check(string name)
        {
            var host = Type.GetType("CastlePCG.Editor.CastleRuntimePlayChecks, Assembly-CSharp-Editor", true);
            var check = host.GetMethod(name, BindingFlags.Static | BindingFlags.Public);
            Assert.That(check, Is.Not.Null);
            yield return (IEnumerator)check.Invoke(null, null);
        }
#endif
    }
}
