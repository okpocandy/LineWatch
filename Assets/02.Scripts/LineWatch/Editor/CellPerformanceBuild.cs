using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LineWatch.Editor
{
    public static class CellPerformanceBuild
    {
        public static object BuildOneCell()
        {
            var scene = SceneManager.GetActiveScene();
            if (EditorApplication.isPlaying || scene.isDirty || scene.path != "Assets/01.Scenes/LineWatch.unity")
                throw new InvalidOperationException("Build from clean stopped LineWatch; preserve unsaved user edits.");
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone) != ScriptingImplementation.Mono2x)
                throw new InvalidOperationException("Use the project's Windows x64 Mono target.");
            bool frameTiming = PlayerSettings.enableFrameTimingStats;
            string settingsPath = "ProjectSettings/ProjectSettings.asset";
            byte[] settingsBefore = File.ReadAllBytes(settingsPath);
            var preloadedBefore = PlayerSettings.GetPreloadedAssets().Select(GlobalObjectId.GetGlobalObjectIdSlow).ToArray();
            string originalScene = scene.path;
            string copy = AssetDatabase.GenerateUniqueAssetPath("Assets/01.Scenes/__LineWatchBenchmarkBuild.unity");
            bool created = false;
            Directory.CreateDirectory("Logs/Performance");
            try
            {
                // A unique temporary scene keeps benchmark-only components out of ordinary build caches.
                created = AssetDatabase.CopyAsset(originalScene, copy);
                if (!created) throw new BuildFailedException("Cannot create temporary benchmark scene.");
                var buildScene = EditorSceneManager.OpenScene(copy, OpenSceneMode.Single);
                var cells = buildScene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<LineWatchCellLayout>(true)).ToArray();
                if (cells.Length != 1) throw new BuildFailedException("Use exactly one robot cell.");
                cells[0].gameObject.AddComponent<CellBenchmarkRunner>();
                var publisher = new SerializedObject(cells[0].GetComponent<CellStatePublisher>());
                publisher.FindProperty("serverUrl").stringValue = CellBenchmarkRunner.ServerUrl;
                publisher.ApplyModifiedPropertiesWithoutUndo();
                if (!EditorSceneManager.SaveScene(buildScene)) throw new BuildFailedException("Cannot save benchmark scene.");
                PlayerSettings.enableFrameTimingStats = true;
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { copy },
                    locationPathName = "Builds/Performance-1Cell/LineWatch.exe", target = BuildTarget.StandaloneWindows64, options = BuildOptions.None });
                var s = report.summary;
                var result = new { succeeded = s.result == BuildResult.Succeeded, result = s.result.ToString(), errors = s.totalErrors,
                    warnings = s.totalWarnings, bytes = s.totalSize, seconds = s.totalTime.TotalSeconds, buildGuid = s.guid.ToString(),
                    development = false, frameTimingEnabledForBuild = true, originalFrameTiming = frameTiming,
                    output = s.outputPath, sourceScene = originalScene, benchmarkServer = CellBenchmarkRunner.ServerUrl };
                File.WriteAllText("Logs/Performance/player-build.json", JsonConvert.SerializeObject(result, Formatting.Indented));
                if (!result.succeeded) throw new BuildFailedException("Performance Player build failed: " + s.totalErrors + " errors.");
                return result;
            }
            finally
            {
                PlayerSettings.enableFrameTimingStats = frameTiming;
                PlayerSettings.SetPreloadedAssets(preloadedBefore.Select(GlobalObjectId.GlobalObjectIdentifierToObjectSlow).ToArray());
                File.WriteAllBytes(settingsPath, settingsBefore);
                if (SceneManager.GetActiveScene().path != originalScene) EditorSceneManager.OpenScene(originalScene, OpenSceneMode.Single);
                if (created && !AssetDatabase.DeleteAsset(copy)) Debug.LogWarning("Temporary benchmark scene cleanup failed: " + copy);
            }
        }
    }
}
