using System;
using System.IO;
using CGSSViewer.App;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Creates the boot scene, ensures built-in fallback shaders are retained in
    /// GraphicsSettings, and builds a Windows standalone player.
    ///
    ///   Unity.exe -batchmode -quit -projectPath &lt;repo&gt;/viewer/CGSSViewer-build \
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
                EnsureAlwaysIncludedShaders(
                    "Standard", "CGSS/Opaque",
                    "CGSS/Cheek",
                    "CGSS/Transparent",
                    "CGSS/Additive",
                    "CGSS/StageOpaque",
                    "CGSS/StageMonitor",
                    "CGSS/StageMirror",
                    "CGSS/StageMultiply",
                    "CGSS/StageSplitAlpha",
                    "CGSS/StageSplat",
                    "CGSS/StageWater",
                    "CGSS/Cyalume",
                    "CGSS/LivePost",
                    CgssShaders.UnlitOpaque,
                    CgssShaders.UnlitTransparent,
                    CgssShaders.SpritesDefault,
                    "Legacy Shaders/Diffuse",
                    "CGSS/GuestToon",
                    "CGSS/GuestGmdl",
                    "CGSS/GuestZzz",
                    "CGSS/GuestGenshin",
                    "CGSS/GuestSekai");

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

        static void EnsureAlwaysIncludedShaders(params string[] shaderNames)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (assets == null || assets.Length == 0) return;

            var so = new SerializedObject(assets[0]);
            var prop = so.FindProperty("m_AlwaysIncludedShaders");
            if (prop == null) return;

            bool changed = false;
            foreach (string name in shaderNames)
            {
                var shader = Shader.Find(name);
                if (shader == null) continue;

                bool exists = false;
                for (int i = 0; i < prop.arraySize; i++)
                {
                    if (prop.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists) continue;

                int idx = prop.arraySize;
                prop.InsertArrayElementAtIndex(idx);
                prop.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
                changed = true;
            }

            if (changed)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssets();
            }
        }
    }
}
