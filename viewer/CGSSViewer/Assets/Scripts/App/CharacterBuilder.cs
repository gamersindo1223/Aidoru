using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Assembles one playable idol from the game's own bundles: head prefab,
    /// body mesh, body texture, rebuilt materials, head hung on the body's neck.
    ///
    /// This is the runtime twin of the Editor's ModelViewer, and the only place
    /// that knows how the two rigs fit together. The body carries the body bones
    /// plus <c>Head</c>/<c>Neck</c>; the head carries the face and hair bones
    /// plus its own <c>Head</c>/<c>Neck</c> stubs, and only those names are
    /// shared, so the head keeps its own hierarchy and is moved as a whole until
    /// its stub <c>Head</c> bone lands exactly on the body's.
    /// </summary>
    public sealed class CharacterBuilder : IDisposable
    {
        static Shader _opaque;
        static Shader _transparent;

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly Dictionary<string, string> _bodies;
        readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        readonly List<UnityEngine.Object> _accessory = new List<UnityEngine.Object>();

        public GameObject Root { get; private set; }

        /// <summary>
        /// The body prefab, which is the root of the animatable skeleton: a
        /// dance clip is authored against this hierarchy, so it is what an
        /// <see cref="UnityEngine.Animator"/> has to sit on.
        /// </summary>
        public GameObject Body { get; private set; }
        public string Error { get; private set; }
        public string CharaId { get; private set; }
        public string BodyName { get; private set; }

        /// <summary>The bone the last accessory was hung from, or null.</summary>
        public string LastAttachBone { get; private set; }

        /// <summary>The head's expression clips, or null when it has none.</summary>
        public FaceSet Face { get; private set; }

        public CharacterBuilder(BundleIndex index, BundleHost host, Dictionary<string, string> bodies)
        {
            _index = index;
            _host = host;
            _bodies = bodies;
            LoadShaders();
        }

        static void LoadShaders()
        {
            _opaque ??= Resources.Load<Shader>("CGSSOpaque");
            _transparent ??= Resources.Load<Shader>("CGSSTransparent");
            if (_opaque == null) _opaque = Shader.Find("Unlit/Texture");
            if (_transparent == null) _transparent = Shader.Find("Unlit/Transparent");
        }

        /// <summary>
        /// A material in one of the viewer's own shaders. Everything from a
        /// bundle needs this: the game's shaders do not load on Windows, so any
        /// renderer drawn from the cache is rebuilt here.
        /// </summary>
        public static Material NewMaterial(Texture texture, bool transparent = false)
        {
            LoadShaders();
            return new Material(transparent ? _transparent : _opaque) { mainTexture = texture };
        }

        /// <summary>"3d_chara_head_0020_9001.unity3d" -> "0020".</summary>
        public static string CharaIdOf(string headName)
        {
            var parts = headName.Split('_');
            return parts.Length > 3 && parts[3].Length >= 3 ? parts[3] : null;
        }

        public bool Build(string headName)
        {
            Error = null;
            try
            {
                var headBundle = _host.Load(headName);
                var headAssets = headBundle.LoadAllAssets();
                var prefab = headAssets.OfType<GameObject>().FirstOrDefault();
                if (prefab == null)
                {
                    Error = headName + ": no GameObject inside";
                    return false;
                }

                var textures = TexturesOf(headName, headAssets);
                var head = UnityEngine.Object.Instantiate(prefab);
                head.name = prefab.name;
                Remap(head, textures, null);

                Face = FaceSet.From(head.transform, headAssets.OfType<RuntimeAnimatorController>().FirstOrDefault());
                Root = head;
                CharaId = CharaIdOf(headName);

                if (CharaId != null && _bodies.TryGetValue(CharaId, out var bodyName))
                {
                    var body = AttachBody(head, bodyName);
                    if (body != null) Root = body;
                }

                return true;
            }
            catch (Exception e)
            {
                Error = e.Message;
                Debug.LogException(e);
                return false;
            }
        }

        GameObject AttachBody(GameObject head, string bodyName)
        {
            var bodyBundle = _host.Load(bodyName);
            var bodyAssets = bodyBundle.LoadAllAssets();
            var bodyPrefab = bodyAssets.OfType<GameObject>().FirstOrDefault();
            if (bodyPrefab == null)
            {
                Debug.Log($"[chara] {bodyName}: no GameObject");
                return null;
            }

            var body = UnityEngine.Object.Instantiate(bodyPrefab);
            body.name = bodyPrefab.name;
            Body = body;

            var bodyTextures = TexturesOf(bodyName, bodyAssets).ToList();
            Texture bodyTexture = LoadBodyTexture(bodyName, bodyTextures);
            Remap(body, bodyTextures, bodyTexture);
            BodyName = bodyName;

            Transform bodyHead = FindBone(body, "Head");
            Transform bodyNeck = FindBone(body, "Neck") ?? bodyHead;
            Transform headHead = FindBone(head, "Head");

            if (bodyNeck != null && headHead != null)
            {
                head.transform.SetParent(bodyNeck, true);

                // Rigid offset that carries the head's own Head bone onto the
                // body's, applied to the whole head hierarchy at once.
                var from = Matrix4x4.TRS(headHead.position, headHead.rotation, Vector3.one);
                var to = Matrix4x4.TRS(bodyHead.position, bodyHead.rotation, Vector3.one);
                var moved = to * from.inverse * head.transform.localToWorldMatrix;

                head.transform.position = moved.GetColumn(3);
                head.transform.rotation = moved.rotation;
            }
            else
            {
                head.transform.SetParent(body.transform, true);
            }

            Debug.Log($"[chara] {bodyName}: {bodyAssets.Length} assets, " +
                      $"{body.GetComponentsInChildren<Transform>(true).Length} bones, " +
                      $"body texture {(bodyTexture != null ? bodyTexture.name : "none")}");
            return body;
        }

        static Transform FindBone(GameObject root, string name)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                if (transform.name == name) return transform;
            return null;
        }

        /// <summary>
        /// The bundle's textures: the viewer's own decode when it produced any,
        /// otherwise whatever Unity loaded. The fallback matters only in the
        /// Editor, where Unity can still decode ETC.
        /// </summary>
        Texture2D[] TexturesOf(string bundleName, UnityEngine.Object[] assets)
        {
            var decoded = _host.Textures(bundleName);
            return decoded.Count > 0
                ? decoded.ToArray()
                : assets.OfType<Texture2D>().ToArray();
        }

        /// <summary>
        /// The body's texture lives in its own bundle,
        /// <c>3d_tx_body&lt;id&gt;_a_b_c</c>, named after the mesh bundle.
        /// </summary>
        Texture LoadBodyTexture(string bodyName, List<Texture2D> textures)
        {
            string stem = bodyName.Replace("3d_md_body", "3d_tx_body").Replace(".unity3d", "");
            if (_index.TryGet(stem + ".unity3d", out var info) && info.Present)
            {
                try
                {
                    var decoded = _host.Textures(stem + ".unity3d");
                    if (decoded.Count > 0)
                    {
                        textures.AddRange(decoded);
                        return decoded.OrderByDescending(t => (long)t.width * t.height).First();
                    }

                    var texture = _host.Load(stem + ".unity3d").LoadAllAssets()
                        .OfType<Texture2D>().FirstOrDefault();
                    if (texture != null)
                    {
                        textures.Add(texture);
                        return texture;
                    }
                }
                catch (Exception e)
                {
                    Debug.Log($"[chara] {stem}: texture load failed, {e.Message}");
                }
            }
            return textures.OrderByDescending(t => (long)t.width * t.height).FirstOrDefault();
        }

        void Remap(GameObject go, IList<Texture2D> textures, Texture preferred)
        {
            foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                int slots = renderer.sharedMaterials.Length;
                if (slots == 0) slots = mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 1;

                var rebuilt = new Material[slots];
                for (int i = 0; i < slots; i++)
                    rebuilt[i] = BuildMaterial(renderer, textures, preferred);
                renderer.sharedMaterials = rebuilt;

                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        Material BuildMaterial(Renderer renderer, IList<Texture2D> textures, Texture preferred)
        {
            Texture texture = preferred ?? PickTexture(renderer, textures);
            Shader shader = LooksTransparent(renderer) ? _transparent : _opaque;

            var material = new Material(shader) { mainTexture = texture };
            _created.Add(material);
            return material;
        }

        static bool LooksTransparent(Renderer renderer)
        {
            string name = NameOf(renderer).ToLowerInvariant();
            return name.Contains("cheek") || name.Contains("hair") || name.Contains("eye")
                   || name.Contains("brow") || name.Contains("mouth");
        }

        static string NameOf(Renderer renderer)
        {
            var mesh = MeshOf(renderer);
            return renderer.name + " " + (mesh != null ? mesh.name : "");
        }

        static Texture PickTexture(Renderer renderer, IList<Texture2D> textures)
        {
            if (textures == null || textures.Count == 0) return null;

            string name = NameOf(renderer).ToLowerInvariant();
            if (name.Contains("cheek"))
            {
                var cheek = textures.FirstOrDefault(t => t.name.ToLowerInvariant().Contains("cheek"));
                if (cheek != null) return cheek;
            }

            return textures
                       .Where(t => !t.name.ToLowerInvariant().Contains("cheek"))
                       .OrderByDescending(t => (long)t.width * t.height)
                       .FirstOrDefault()
                   ?? textures[0];
        }

        /// <summary>World bounds of everything under the root.</summary>
        public static Bounds WorldBounds(GameObject root)
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                var box = mesh != null
                    ? TransformBox(renderer.transform.localToWorldMatrix, mesh.bounds)
                    : renderer.bounds;

                if (!any) { bounds = box; any = true; }
                else bounds.Encapsulate(box);
            }
            return any ? bounds : new Bounds(Vector3.zero, Vector3.one * 0.1f);
        }

        static Bounds TransformBox(Matrix4x4 matrix, Bounds local)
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

        /// <summary>
        /// Hangs an accessory on the character. The mesh is authored in the
        /// space of the bone it hangs from — its own <c>Position</c> node sits
        /// a few centimetres off the skull — so it is parented with an identity
        /// local transform and needs no placement arithmetic.
        ///
        /// The material is rebuilt here for the same reason as everywhere else:
        /// the game's shader does not load on Windows. Its texture ships in a
        /// separate bundle, <c>3d_tx_acc&lt;id&gt;_&lt;variant&gt;</c>. Accessories
        /// without UVs are drawn from a flat colour taken from that texture, as
        /// they would otherwise sample one arbitrary texel.
        /// </summary>
        public bool AddAccessory(string id, int variant = 0, string attachBone = null)
        {
            try
            {
                return AddAccessoryCore(id, variant, attachBone);
            }
            catch (Exception e)
            {
                Error = e.Message;
                return false;
            }
        }

        bool AddAccessoryCore(string id, int variant, string attachBone)
        {
            Error = null;
            if (Root == null)
            {
                Error = "no character to hang an accessory on";
                return false;
            }

            string meshName = "3d_md_acc" + id + ".unity3d";
            var bundle = _host.Load(meshName);
            if (bundle == null)
            {
                Error = meshName + ": will not load";
                return false;
            }

            var assets = bundle.LoadAllAssets();
            var prefab = assets.OfType<GameObject>().FirstOrDefault();
            GameObject instance;
            if (prefab != null)
            {
                instance = UnityEngine.Object.Instantiate(prefab);
            }
            else
            {
                // Some accessories ship as a bare mesh with no prefab.
                var mesh = assets.OfType<Mesh>().FirstOrDefault();
                if (mesh == null)
                {
                    Error = meshName + ": no GameObject or mesh inside";
                    return false;
                }

                instance = new GameObject("acc" + id);
                instance.AddComponent<MeshFilter>().sharedMesh = mesh;
                instance.AddComponent<MeshRenderer>();
            }

            instance.name = "acc" + id;

            var textures = AccessoryTextures(id, variant);
            Texture2D flat = null;
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                bool mapped = mesh == null || !mesh.isReadable || mesh.uv.Length > 0;
                Texture texture = mapped ? (Texture)textures.FirstOrDefault() : null;
                if (texture == null && textures.Count > 0)
                {
                    flat ??= FlatColour(textures);
                    texture = flat;
                }

                var material = new Material(_opaque) { mainTexture = texture };
                _accessory.Add(material);
                renderer.sharedMaterials = Enumerable.Repeat(material, Mathf.Max(1, renderer.sharedMaterials.Length)).ToArray();
            }

            var bone = FindAttachBone(attachBone);
            instance.transform.SetParent(bone, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            LastAttachBone = bone.name;
            _accessory.Add(instance);
            return true;
        }

        /// <summary>Takes the accessory off again, leaving the character intact.</summary>
        public void RemoveAccessory()
        {
            foreach (var created in _accessory)
                if (created != null) UnityEngine.Object.Destroy(created);
            _accessory.Clear();
            LastAttachBone = null;
        }

        /// <summary>
        /// The bones an accessory can hang from, in the order the viewer cycles
        /// them: the crown, the temples, the hands, the chest.
        /// </summary>
        public IReadOnlyList<string> AttachBones()
        {
            if (Root == null) return Array.Empty<string>();

            var wanted = new[] { "Head_Attach", "Head_Attach_L01", "Head_Attach_R01",
                                 "Hand_Attach_L", "Hand_Attach_R" };
            var found = new List<string>();
            var transforms = Root.GetComponentsInChildren<Transform>(true);
            foreach (string name in wanted)
                if (transforms.Any(t => t.name == name)) found.Add(name);
            return found;
        }

        Transform FindAttachBone(string name)
        {
            var transforms = Root.GetComponentsInChildren<Transform>(true);
            if (!string.IsNullOrEmpty(name))
            {
                var chosen = transforms.FirstOrDefault(t => t.name == name);
                if (chosen != null) return chosen;
            }

            var attach = transforms.FirstOrDefault(t => t.name == "Head_Attach");
            if (attach != null) return attach;

            var head = transforms.FirstOrDefault(t => t.name == "Head");
            return head != null ? head : Root.transform;
        }

        /// <summary>The texture bundles of an accessory, best variant first.</summary>
        List<Texture2D> AccessoryTextures(string id, int variant)
        {
            var found = new List<Texture2D>();
            foreach (string name in new[] { $"3d_tx_acc{id}_{variant}.unity3d", $"3d_tx_acc{id}_0.unity3d" })
            {
                if (!_index.TryGet(name, out var info) || !info.Present) continue;
                if (found.Count > 0) break;
                found.AddRange(_host.Textures(name));
            }
            return found;
        }

        /// <summary>
        /// A one-pixel texture of an atlas's average colour, for accessories
        /// that carry no UVs and so cannot address the atlas themselves.
        /// </summary>
        Texture2D FlatColour(IList<Texture2D> textures)
        {
            var source = textures[0];
            var pixels = source.GetPixels32();
            long r = 0, g = 0, b = 0, a = 0;
            foreach (var pixel in pixels)
            {
                r += pixel.r; g += pixel.g; b += pixel.b; a += pixel.a;
            }

            long count = Math.Max(1, pixels.Length);
            var colour = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), (byte)(a / count));
            var flat = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = source.name + "_flat" };
            flat.SetPixels32(new[] { colour });
            flat.Apply();
            _accessory.Add(flat);
            return flat;
        }

        public void Dispose()
        {
            RemoveAccessory();

            if (Face != null)
            {
                Face.Dispose();
                Face = null;
            }

            foreach (var created in _created)
                if (created != null) UnityEngine.Object.Destroy(created);
            _created.Clear();
            Root = null;
        }
    }
}
