#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24-006: tracked project files change on disk part-way through a batch test run, before this assembly's
    // fixtures run (they run after the Demo assembly's), so a lazy snapshot taken at the first E006R1 receipt would
    // describe those writes instead of the checkout that was compiled. Observed with Unity 6000.6.5f1 (evidence in the
    // ENG-M24-006 TASKS note):
    //   - ProjectSettings/ProjectSettings.asset is re-serialized by the editor in every batch run, even a run of only
    //     this fixture (the tracked file lacks the trailing spaces Unity writes, and Unity expands the collapsed
    //     m_BuildTargetPlatformIcons slots); in the full suite the write landed when
    //     the existing NeutralSignedNativeBundleEditorTests (BuildPipeline.BuildAssetBundles) started;
    //   - the existing NeutralOfficialAddressablesEditModeTests (ENG-M11-008; AssetDatabase.SaveAssets and
    //     AddressableAssetSettings.BuildPlayerContent) writes four tracked Assets/AddressableAssetsData files.
    // In a batch -runTests session only, the working-tree snapshot is therefore taken at domain load, before any test
    // runs. Interactive editors are untouched.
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
