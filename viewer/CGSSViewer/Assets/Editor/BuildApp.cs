using System;
using System.IO;
using CGSSViewer.App;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Creates the boot scene and builds a Windows player. The scene is generated
    /// here rather than committed as YAML so it cannot drift from the scripts.
    ///
    ///   Unity.exe -batchmode -quit -projectPath G:/R/Aidoru/viewer/CGSSViewer \
    ///       -executeMethod CGSSViewer.EditorTools.BuildApp.BuildWindows -logFile -
    /// </summary>
    public static class BuildApp
    {
        const string ScenePath = "Assets/Scenes/Main.unity";

        [MenuItem("CGSS/Build Windows Player")]
        public static void BuildWindows()
        {
            int exit = 1;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var cam = new GameObject("Main Camera").AddComponent<Camera>();
                cam.tag = "MainCamera";
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.07f, 0.08f, 0.10f);
                cam.fieldOfView = 26f;
                cam.nearClipPlane = 0.02f;
                cam.farClipPlane = 200f;
                cam.orthographic = false;

                new GameObject("Viewer").AddComponent<ViewerApp>();

                if (!EditorSceneManager.SaveScene(scene, ScenePath))
                    throw new Exception($"could not save {ScenePath}");

                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

                Directory.CreateDirectory(ViewerPaths.Build);
                string output = ViewerPaths.Build + "/CGSSViewer.exe";
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = output,
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.None,
                });

                var summary = report.summary;
                Debug.Log($"[build] {summary.result} {summary.totalSize / 1e6:F1} MB, " +
                          $"{summary.totalErrors} errors -> {output}");
                exit = summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (Application.isBatchMode) EditorApplication.Exit(exit);
        }
    }
}
