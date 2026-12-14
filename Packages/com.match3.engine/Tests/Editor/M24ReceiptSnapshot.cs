#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-006: Unity rewrites Addressables and ProjectSettings files part-way through a batch test run (after the
    // tests that touch them). This assembly's fixtures run after the Demo assembly's, so a lazy snapshot taken at the
    // first E006R1 receipt would describe Unity's own mid-run edits instead of the checkout that was compiled. In a
    // batch -runTests session only, take the working-tree snapshot at domain load, before any test runs; the receipt
    // then reports the tree the tested assemblies were compiled from. Interactive editors are untouched.
    internal static class M24ReceiptSnapshot
    {
        [InitializeOnLoadMethod]
        private static void CaptureBeforeTests()
        {
            if (!Application.isBatchMode || !Environment.GetCommandLineArgs().Contains("-runTests"))
                return;
            var unused = M24ReceiptSource.Tree.Value;
        }
    }
}
#endif
