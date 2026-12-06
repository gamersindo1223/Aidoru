using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Works out the face mechanism from the asset itself.
    ///
    /// The head bundle carries 58 AnimationClips named
    /// <c>an_chr0020_9001_face00_eyeL_close</c> and the like, so expressions are
    /// poses the game applies to the face bones rather than anything baked into
    /// the mesh. This prints the curves one clip drives, then plays clips on a
    /// plainly instantiated prefab — no CharacterBuilder involved — and renders
    /// each, so the viewer can reproduce the mechanism instead of guessing it.
    ///
    ///     -executeMethod CGSSViewer.EditorTools.FaceClip.Run
    /// </summary>
    public static class FaceClip
    {
        const string Head = "3d_chara_head_0020_9001.unity3d";

        /// <summary>Clips worth seeing: one per axis of variation.</summary>
        static readonly string[] Show =
        {
            "an_chr0020_9001_face00_eyeL_open",
            "an_chr0020_9001_face00_eyeL_close",
            "an_chr0020_9001_face00_eyeL_half",
            "an_chr0020_9001_face00_eyeL_openBig",
            "an_chr0020_9001_face00_eyeR_close",
            "an_chr0020_9001_face00_mouth_close",
            "an_chr0020_9001_face00_mouth_a",
            "an_chr0020_9001_face00_mouth_i",
            "an_chr0020_9001_face00_mouth_smile",
            "an_chr0020_9001_face00_mouth_laugh",
            "an_chr0020_9001_face01_eyeL_close",
            "an_chr0020_9001_face01_eyeR_close",
            "an_chr0020_9001_face02_eyeL_close",
            "an_chr0020_9001_face10_eyeL_close",
            "an_chr0020_9001_face11_eyeL_wink",
            "an_chr0020_9001_face12_eyeL_close",
        };

        public static void Run()
        {
            AssetBundle bundle = null;
            GameObject root = null;
            BundleHost host = null;
            try
            {
                var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                host = new BundleHost(index);
                bundle = host.Load(Head);
                if (bundle == null)
                {
                    Debug.Log("[faceclip] Unity refused the bundle");
                    return;
                }

                var prefab = bundle.LoadAllAssets<GameObject>()
                    .FirstOrDefault(g => g.GetComponentInChildren<SkinnedMeshRenderer>(true) != null);
                if (prefab == null)
                {
                    Debug.Log("[faceclip] no prefab in bundle");
                    return;
                }

                // The bundle never exposes the clips by name, but the controller
                // references them, and loading it pulls them in.
                var controller = bundle.LoadAllAssets<RuntimeAnimatorController>().FirstOrDefault();
                var clips = (controller != null ? controller.animationClips : null)
                    ?.Where(c => c != null)
                    .GroupBy(c => c.name)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
                    ?? new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
                Debug.Log($"[faceclip] prefab {prefab.name}, controller {(controller != null ? controller.name : "null")}, {clips.Count} clips");
                Debug.Log($"[faceclip] clip names: {string.Join(", ", clips.Keys.OrderBy(k => k, StringComparer.Ordinal).Take(8))}");

                if (controller is UnityEditor.Animations.AnimatorController animatorController)
                {
                    foreach (var layer in animatorController.layers)
                        Debug.Log($"[faceclip] layer {layer.name}: {layer.stateMachine.states.Length} states, " +
                                  string.Join(", ", layer.stateMachine.states.Take(8).Select(s => s.state.name)));
                }

                Curves(clips);

                root = UnityEngine.Object.Instantiate(prefab);
                var animator = root.GetComponent<Animator>();
                Debug.Log($"[faceclip] animator={(animator != null)} " +
                          $"avatar={(animator != null && animator.avatar != null ? animator.avatar.name : "null")} " +
                          $"controller={(animator != null && animator.runtimeAnimatorController != null ? animator.runtimeAnimatorController.name : "null")}");
                if (animator == null)
                {
                    Debug.Log("[faceclip] prefab has no Animator; clips cannot bind");
                    return;
                }

                string dir = ViewerPaths.Root + "/viewer/preview/clip";
                Directory.CreateDirectory(dir);

                Shot(root, dir + "/00_none.png");

                // Two things can make a clip look like it does nothing: the
                // clip not being applied, or the renderer ignoring the bones.
                // Editing a bone by hand separates them.
                foreach (string bone in new[] { "Eye_L", "Mouth_up_01_C", "Nose" })
                {
                    var t = Find(root, bone);
                    if (t == null)
                    {
                        Debug.Log($"[faceclip] no bone {bone}");
                        continue;
                    }

                    Vector3 scale = t.localScale, position = t.localPosition;
                    t.localScale = Vector3.zero;
                    Shot(root, $"{dir}/90_{bone}_zero.png");
                    Debug.Log($"[faceclip] {bone} zeroed: {Report(root)}");

                    t.localScale = scale;
                    t.localPosition = position + Vector3.up * 0.05f;
                    Shot(root, $"{dir}/91_{bone}_up.png");
                    Debug.Log($"[faceclip] {bone} moved: {Report(root)}");

                    t.localPosition = position;
                    t.localScale = scale;
                }

                Debug.Log($"[faceclip] rest: {Report(root)}");

                foreach (string name in Show)
                {
                    if (!clips.TryGetValue(name, out var clip))
                    {
                        Debug.Log($"[faceclip] missing {name}");
                        continue;
                    }

                    PlayableGraph graph = default;
                    try
                    {
                        graph = Play(animator, clip);
                        Debug.Log($"[faceclip] {name} @{clip.length:F3}s: {Report(root)}");
                        Shot(root, $"{dir}/{name.Replace("an_chr0020_9001_", "")}.png");
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                    finally
                    {
                        if (graph.IsValid()) graph.Destroy();
                    }
                }

                Debug.Log("[faceclip] done");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (bundle != null) bundle.Unload(true);
                if (host != null) host.Dispose();
            }

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>Prints what the first few clips animate.</summary>
        static void Curves(Dictionary<string, AnimationClip> clips)
        {
            foreach (string name in new[]
                     {
                         "an_chr0020_9001_face00_eyeL_open",
                         "an_chr0020_9001_face00_eyeL_close",
                         "an_chr0020_9001_face00_mouth_a",
                     })
            {
                if (!clips.TryGetValue(name, out var clip)) continue;

                var bindings = AnimationUtility.GetCurveBindings(clip);
                Debug.Log($"[faceclip] {name}: length {clip.length:F2}s, {bindings.Length} curves");
                foreach (var binding in bindings.Take(12))
                {
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    string keys = curve != null
                        ? string.Join(", ", curve.keys.Take(4).Select(k => $"t{k.time:F2}={k.value:F3}"))
                        : "none";
                    Debug.Log($"[faceclip]    {binding.path} :: {binding.propertyName} [{keys}]");
                }
            }
        }

        static Transform Find(GameObject root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        /// <summary>The face bones that should move, as they stand now.</summary>
        static string Report(GameObject root)
        {
            var parts = new List<string>();
            foreach (string name in new[] { "Eye_L", "Eye_up_01_L", "Mouth_up_01_C", "Nose" })
            {
                var t = Find(root, name);
                if (t == null) continue;
                parts.Add($"{name}(p {t.localPosition.y:F3} s {t.localScale.x:F2})");
            }
            return string.Join(" ", parts);
        }

        static PlayableGraph Play(Animator animator, AnimationClip clip)
        {
            var graph = PlayableGraph.Create("face");
            var output = AnimationPlayableOutput.Create(graph, "face", animator);
            var playable = AnimationClipPlayable.Create(graph, clip);
            playable.SetApplyFootIK(false);
            output.SetSourcePlayable(playable);
            graph.Play();
            graph.Evaluate(clip.length * 0.5f);
            return graph;
        }

        static void Shot(GameObject root, string path)
        {
            var eyeBones = root.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name == "Eye_L" || t.name == "Eye_R").ToArray();
            Vector3 pivot = eyeBones.Length == 2
                ? (eyeBones[0].position + eyeBones[1].position) * 0.5f
                : root.transform.position + Vector3.up * 1.4f;
            pivot += Vector3.down * 0.02f;
            float distance = 0.52f;

            var cameraObject = new GameObject("FaceClipCamera");
            RenderTexture target = null;
            Texture2D read = null;
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.07f, 0.08f, 0.10f);
                camera.fieldOfView = 26f;
                camera.nearClipPlane = 0.02f;
                camera.farClipPlane = 200f;

                var rotation = Quaternion.Euler(4f, 180f, 0f);
                camera.transform.rotation = rotation;
                camera.transform.position = pivot + rotation * Vector3.back * distance;

                target = new RenderTexture(512, 512, 24);
                camera.targetTexture = target;
                camera.Render();

                read = new Texture2D(512, 512, TextureFormat.RGBA32, false);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
                read.Apply();
                File.WriteAllBytes(path, read.EncodeToPNG());
            }
            finally
            {
                if (read != null) UnityEngine.Object.DestroyImmediate(read);
                if (target != null)
                {
                    if (RenderTexture.active == target) RenderTexture.active = null;
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }
    }
}
