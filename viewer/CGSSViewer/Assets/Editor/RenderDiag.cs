using System;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// One-shot diagnostic for the 3D preview path.
    ///
    /// Renders a built-in cube, a static accessory and a skinned head through the
    /// same code, so a blank render can be blamed on the mesh, the material or
    /// the harness instead of being guessed at.
    /// </summary>
    public static class RenderDiag
    {
        public static void Run()
        {
            Cube();

            BundleIndex index = null;
            BundleHost host = null;
            try
            {
                index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                host = new BundleHost(index);

                Shot(host, "3d_md_acc0001.unity3d", "diag_acc");
                Shot(host, "3d_chara_head_0020_9001.unity3d", "diag_head");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                host?.Dispose();
            }
            Debug.Log("[diag] done");
        }

        static void Cube()
        {
            var preview = new PreviewRenderUtility();
            GameObject cube = null;
            try
            {
                cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                preview.AddSingleGO(cube);

                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = new Color(0.08f, 0.16f, 0.35f);
                preview.camera.fieldOfView = 26f;
                preview.camera.nearClipPlane = 0.02f;
                preview.camera.farClipPlane = 200f;

                var rotation = Quaternion.Euler(8f, 160f, 0f);
                preview.camera.transform.rotation = rotation;
                preview.camera.transform.position = rotation * Vector3.back * 4f;

                preview.BeginPreview(new Rect(0, 0, 512, 512), GUIStyle.none);
                preview.camera.Render();
                Texture shot = preview.EndPreview();
                TextureExport.Save(shot, ViewerPaths.Root + "/viewer/preview/diag_cube.png");
                Debug.Log($"[diag] cube: rendered {shot.width}x{shot.height}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                preview.Cleanup();
                if (cube != null) UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        static void Shot(BundleHost host, string name, string stem)
        {
            var bundle = host.Load(name);
            var assets = bundle.LoadAllAssets();
            var prefab = assets.OfType<GameObject>().FirstOrDefault();
            if (prefab == null)
            {
                Debug.Log($"[diag] {name}: no GameObject");
                return;
            }

            var textures = assets.OfType<Texture2D>().ToArray();
            Texture fallback = textures
                .Where(t => !t.name.ToLowerInvariant().Contains("cheek"))
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();

            // AddSingleGO takes ownership of the object it is handed rather than
            // copying it: handing it the prefab asset gets the asset moved into
            // the preview scene and then destroyed by Cleanup. So make an
            // instance first.
            var instance = UnityEngine.Object.Instantiate(prefab);
            instance.name = prefab.name;

            var unlit = new Material(Shader.Find("Unlit/Texture") ?? Shader.Find("Standard")) { mainTexture = fallback };
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = renderer is SkinnedMeshRenderer s ? s.sharedMesh
                    : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                renderer.sharedMaterials = Enumerable.Repeat(unlit, Mathf.Max(1, mesh.subMeshCount)).ToArray();
                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }

            var bounds = WorldBounds(instance);
            Vector3 pivot = bounds.center;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.02f);
            float distance = radius * 2.3f;

            var preview = new PreviewRenderUtility();
            try
            {
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = new Color(0.08f, 0.16f, 0.35f);
                preview.camera.fieldOfView = 26f;
                preview.camera.nearClipPlane = 0.02f;
                preview.camera.farClipPlane = 200f;

                var rotation = Quaternion.Euler(8f, 160f, 0f);
                preview.camera.transform.rotation = rotation;
                preview.camera.transform.position = pivot + rotation * Vector3.back * distance;

                Debug.Log($"[diag] {stem}: instance active={instance.activeInHierarchy} " +
                          $"sceneValid={instance.scene.IsValid()} " +
                          $"cam={preview.camera.transform.position} pivot={pivot} radius={radius:F3}");

                preview.AddSingleGO(instance);
                Debug.Log($"[diag] {stem}: after add sceneValid={instance.scene.IsValid()} " +
                          $"name='{instance.scene.name}'");

                preview.BeginPreview(new Rect(0, 0, 1024, 1024), GUIStyle.none);
                preview.camera.Render();
                Texture shot = preview.EndPreview();

                string path = ViewerPaths.Root + "/viewer/preview/" + stem + ".png";
                TextureExport.Save(shot, path);
                Debug.Log($"[diag] {stem}: -> {path}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                preview.Cleanup();
            }
        }

        static Bounds WorldBounds(GameObject root)
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = renderer is SkinnedMeshRenderer s ? s.sharedMesh
                    : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                var box = mesh != null
                    ? Transform(renderer.transform.localToWorldMatrix, mesh.bounds)
                    : renderer.bounds;

                if (!any) { bounds = box; any = true; }
                else bounds.Encapsulate(box);
            }
            return any ? bounds : new Bounds(Vector3.zero, Vector3.one * 0.1f);
        }

        static Bounds Transform(Matrix4x4 matrix, Bounds local)
        {
            var world = new Bounds(matrix.MultiplyPoint3x4(local.center), Vector3.zero);
            Vector3 e = local.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? -e.x : e.x,
                    (i & 2) == 0 ? -e.y : e.y,
                    (i & 4) == 0 ? -e.z : e.z);
                world.Encapsulate(matrix.MultiplyPoint3x4(local.center + corner));
            }
            return world;
        }
    }
}
