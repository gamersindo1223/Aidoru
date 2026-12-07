using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Assembles one playable idol from the game's own bundles: head prefab,
    /// body mesh, body texture, rebuilt toon/cutout materials, head hung on the
    /// body's neck.
    /// </summary>
    public sealed class CharacterBuilder : IDisposable
    {
        static Shader _opaque;
        static Shader _transparent;
        static Shader _additive;

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly Dictionary<string, string> _bodies;
        readonly BodyCatalog _catalog;
        readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        readonly List<UnityEngine.Object> _accessory = new List<UnityEngine.Object>();

        public GameObject Root { get; private set; }
        public GameObject Body { get; private set; }
        public GameObject Head { get; private set; }
        public string Error { get; private set; }
        public string CharaId { get; private set; }
        public string DressId { get; private set; }
        public string BodyName { get; private set; }
        public string LastAttachBone { get; private set; }
        public FaceSet Face { get; private set; }

        public CharacterBuilder(BundleIndex index, BundleHost host, Dictionary<string, string> bodies)
        {
            _index = index;
            _host = host;
            _bodies = bodies;
            LoadShaders();
        }

        public CharacterBuilder(BundleIndex index, BundleHost host, BodyCatalog catalog)
        {
            _index = index;
            _host = host;
            _catalog = catalog;
            LoadShaders();
        }

        static void LoadShaders()
        {
            _opaque ??= Resources.Load<Shader>("CGSSOpaque");
            _transparent ??= Resources.Load<Shader>("CGSSTransparent");
            _additive ??= Resources.Load<Shader>("CGSSAdditive");
            if (_opaque == null) _opaque = Shader.Find("CGSS/Opaque") ?? Shader.Find(CgssShaders.UnlitOpaque);
            if (_transparent == null) _transparent = Shader.Find("CGSS/Transparent") ?? Shader.Find(CgssShaders.UnlitTransparent);
            if (_additive == null) _additive = Shader.Find("CGSS/Additive") ?? _transparent;
        }

        public static Material NewMaterial(Texture texture, bool transparent = false)
        {
            LoadShaders();
            var mat = new Material(transparent ? _transparent : _opaque) { mainTexture = texture };
            return mat;
        }

        public static Material NewTintedMaterial(Texture texture, Color tint, bool transparent = false)
        {
            LoadShaders();
            var mat = new Material(transparent ? _transparent : _opaque) { mainTexture = texture };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            return mat;
        }

        public static Material NewAdditiveMaterial(Texture texture, Color tint)
        {
            LoadShaders();
            var mat = new Material(_additive) { mainTexture = texture };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            return mat;
        }

        public static string CharaIdOf(string headName)
        {
            BodyCatalog.ParseHeadName(headName, out string charaId, out _);
            return charaId;
        }

        public static string DressIdOf(string headName)
        {
            BodyCatalog.ParseHeadName(headName, out _, out string dressId);
            return dressId;
        }

        public bool Build(string headName)
        {
            Error = null;
            try
            {
                var headBundle = _host.Load(headName);
                if (headBundle == null)
                {
                    Error = headName + ": failed to load bundle";
                    return false;
                }
                var headAssets = headBundle.LoadAllAssets();
                var prefab = headAssets.OfType<GameObject>().FirstOrDefault();
                if (prefab == null)
                {
                    Error = headName + ": no GameObject inside";
                    return false;
                }

                var textures = LoadHeadTextures(headName, headAssets);
                var head = UnityEngine.Object.Instantiate(prefab);
                head.name = prefab.name;
                Head = head;
                Remap(head, textures, null);

                Face = FaceSet.From(head.transform, headAssets.OfType<RuntimeAnimatorController>().FirstOrDefault());
                Root = head;
                BodyCatalog.ParseHeadName(headName, out string charaId, out string dressId);
                CharaId = charaId;
                DressId = dressId;

                string bodyName = ResolveBodyBundle(charaId, dressId);
                if (!string.IsNullOrEmpty(bodyName))
                {
                    var body = AttachBody(head, bodyName, charaId, dressId);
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

        string ResolveBodyBundle(string charaId, string dressId)
        {
            if (_catalog != null)
                return _catalog.ResolveBodyMesh(charaId, dressId);

            if (_bodies != null)
            {
                if (dressId != null && _bodies.TryGetValue(dressId, out string byDress)) return byDress;
                if (charaId != null && _bodies.TryGetValue(charaId, out string byChara)) return byChara;
                if (_bodies.TryGetValue("0001", out string common)) return common;
            }
            return null;
        }

        GameObject AttachBody(GameObject head, string bodyName, string charaId, string dressId)
        {
            var bodyBundle = _host.Load(bodyName);
            if (bodyBundle == null) return null;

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
            Texture bodyTexture = LoadBodyTexture(bodyName, charaId, dressId, bodyTextures);
            Remap(body, bodyTextures, bodyTexture);
            BodyName = bodyName;

            Transform bodyHead = FindBone(body, CgssSkeleton.HeadBone);
            Transform bodyNeck = FindBone(body, CgssSkeleton.NeckBone) ?? bodyHead;
            Transform headHead = FindBone(head, CgssSkeleton.HeadBone);

            if (bodyNeck != null && headHead != null && bodyHead != null)
            {
                head.transform.SetParent(bodyNeck, true);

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

            return body;
        }

        static Transform FindBone(GameObject root, string name)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                if (transform.name == name) return transform;
            return null;
        }

        Texture2D[] LoadHeadTextures(string headName, UnityEngine.Object[] assets)
        {
            // Prefer Rich (_hq) head textures when cached on disk for crisper face/hair detail.
            if (headName.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal) && !headName.Contains("_hq"))
            {
                string hqName = headName.Substring(0, headName.Length - CgssBundles.Unity3dExt.Length) + "_hq" + CgssBundles.Unity3dExt;
                if (_index != null && _index.TryGet(hqName, out var hqInfo) && hqInfo.Present)
                {
                    try
                    {
                        var hqTex = _host.Textures(hqName);
                        if (hqTex != null && hqTex.Count > 0)
                        {
                            var baseTex = TexturesOf(headName, assets);
                            var merged = new List<Texture2D>(hqTex);
                            foreach (var bt in baseTex)
                                if (bt != null && !merged.Any(x => x != null && string.Equals(x.name, bt.name, StringComparison.OrdinalIgnoreCase)))
                                    merged.Add(bt);
                            return merged.ToArray();
                        }
                    }
                    catch (Exception) { }
                }
            }
            return TexturesOf(headName, assets);
        }

        Texture2D[] TexturesOf(string bundleName, UnityEngine.Object[] assets)
        {
            var decoded = _host.Textures(bundleName);
            return decoded.Count > 0
                ? decoded.ToArray()
                : assets.OfType<Texture2D>().ToArray();
        }

        Texture LoadBodyTexture(string bodyName, string charaId, string dressId, List<Texture2D> textures)
        {
            var candidates = new List<string>(3);
            if (_catalog != null)
            {
                string resolved = _catalog.ResolveBodyTexture(charaId, dressId, bodyName);
                if (!string.IsNullOrEmpty(resolved)) candidates.Add(resolved);
            }

            string stem = bodyName.Replace(CgssBundles.BodyMeshPrefix, CgssBundles.BodyTexPrefix)
                                  .Replace(CgssBundles.Unity3dExt, "");
            if (!stem.EndsWith("_hq", StringComparison.Ordinal))
                candidates.Add(stem + "_hq" + CgssBundles.Unity3dExt);
            candidates.Add(stem + CgssBundles.Unity3dExt);
            if (stem.EndsWith("_hq", StringComparison.Ordinal))
                candidates.Add(stem.Substring(0, stem.Length - 3) + CgssBundles.Unity3dExt);

            foreach (string texBundle in candidates)
            {
                if (_index == null || !_index.TryGet(texBundle, out var info) || !info.Present) continue;
                try
                {
                    var decoded = _host.Textures(texBundle)
                        .Where(t => t != null && !IsMaskTexture(t.name))
                        .ToList();
                    if (decoded.Count > 0)
                    {
                        textures.AddRange(decoded);
                        return decoded.OrderByDescending(t => (long)t.width * t.height).First();
                    }

                    var texture = _host.Load(texBundle)?.LoadAllAssets()
                        .OfType<Texture2D>()
                        .FirstOrDefault(t => !IsMaskTexture(t.name));
                    if (texture != null)
                    {
                        textures.Add(texture);
                        return texture;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[chara] {texBundle}: texture load failed, {e.Message}");
                }
            }

            return textures
                .Where(t => t != null && !IsMaskTexture(t.name))
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();
        }

        static bool IsMaskTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName)) return false;
            string low = texName.ToLowerInvariant();
            return low.EndsWith("_multi", StringComparison.Ordinal)
                || low.EndsWith("_spec", StringComparison.Ordinal)
                || low.Contains("_ctrl");
        }

        void Remap(GameObject go, IList<Texture2D> textures, Texture preferred)
        {
            foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                var origMats = renderer.sharedMaterials;
                int slots = origMats != null ? origMats.Length : 0;
                if (slots == 0) slots = mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 1;

                var rebuilt = new Material[slots];
                for (int i = 0; i < slots; i++)
                {
                    Material orig = origMats != null && i < origMats.Length ? origMats[i] : null;
                    rebuilt[i] = BuildMaterial(renderer, orig, textures, preferred);
                }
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

        Material BuildMaterial(Renderer renderer, Material origMat, IList<Texture2D> textures, Texture preferred)
        {
            bool isCheek = LooksTransparent(renderer, origMat);
            Texture texture = isCheek
                ? PickTexture(renderer, origMat, textures)
                : (preferred ?? PickTexture(renderer, origMat, textures));
            Shader shader = isCheek ? _transparent : _opaque;

            var material = new Material(shader) { mainTexture = texture };
            if (material.HasProperty("_Cutoff"))
            {
                string low = NameOf(renderer, origMat).ToLowerInvariant();
                // Face/eye/mouth planes do not alpha-cut skin; lace/lashes/ribbons use crisp cutout
                float cutoff = (low.Contains("face") || low.Contains("skin")) ? 0.02f : 0.25f;
                material.SetFloat("_Cutoff", cutoff);
            }
            _created.Add(material);
            return material;
        }

        static bool LooksTransparent(Renderer renderer, Material origMat)
        {
            string name = NameOf(renderer, origMat).ToLowerInvariant();
            // Only cheek blush overlays and explicit alpha/glass parts use ZWrite-Off alpha blend.
            // Hair, eyes, brows, mouths, and outfits use ZWrite-On alpha-cutout for proper depth sorting!
            return name.Contains("cheek") || name.Contains("glass") || name.Contains("_alpha");
        }

        static string NameOf(Renderer renderer, Material origMat)
        {
            var mesh = MeshOf(renderer);
            return renderer.name + " "
                 + (mesh != null ? mesh.name : "") + " "
                 + (origMat != null ? origMat.name : "");
        }

        static Texture PickTexture(Renderer renderer, Material origMat, IList<Texture2D> textures)
        {
            if (textures == null || textures.Count == 0) return null;

            string name = NameOf(renderer, origMat).ToLowerInvariant();
            if (name.Contains("cheek"))
            {
                var cheek = textures.FirstOrDefault(t => t != null && t.name.ToLowerInvariant().Contains("cheek"));
                if (cheek != null) return cheek;
            }

            if (origMat != null && origMat.mainTexture != null)
            {
                string want = origMat.mainTexture.name;
                var exact = textures.FirstOrDefault(t => t != null &&
                    string.Equals(t.name, want, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            return textures
                       .Where(t => t != null && !t.name.ToLowerInvariant().Contains("cheek") && !IsMaskTexture(t.name))
                       .OrderByDescending(t => (long)t.width * t.height)
                       .FirstOrDefault()
                   ?? textures[0];
        }

        public static Bounds WorldBounds(GameObject root)
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled) continue;
                var mesh = MeshOf(renderer);
                var box = mesh != null
                    ? TransformBox(renderer.transform.localToWorldMatrix, mesh.bounds)
                    : renderer.bounds;

                if (!any) { bounds = box; any = true; }
                else bounds.Encapsulate(box);
            }
            return any ? bounds : new Bounds(root.transform.position, Vector3.one * 0.5f);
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

            string meshName = CgssBundles.AccessoryMeshPrefix + id + CgssBundles.Unity3dExt;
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

        public void RemoveAccessory()
        {
            foreach (var created in _accessory)
                if (created != null) UnityEngine.Object.Destroy(created);
            _accessory.Clear();
            LastAttachBone = null;
        }

        public IReadOnlyList<string> AttachBones()
        {
            if (Root == null) return Array.Empty<string>();

            var wanted = new[] { CgssSkeleton.DefaultAttachBone, "Head_Attach_L01", "Head_Attach_R01",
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

            var attach = transforms.FirstOrDefault(t => t.name == CgssSkeleton.DefaultAttachBone);
            if (attach != null) return attach;

            var head = transforms.FirstOrDefault(t => t.name == CgssSkeleton.HeadBone);
            return head != null ? head : Root.transform;
        }

        List<Texture2D> AccessoryTextures(string id, int variant)
        {
            var found = new List<Texture2D>();
            foreach (string name in new[]
            {
                $"{CgssBundles.AccessoryTexPrefix}{id}_{variant}_hq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_{variant}{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0{CgssBundles.Unity3dExt}",
            })
            {
                if (_index == null || !_index.TryGet(name, out var info) || !info.Present) continue;
                if (found.Count > 0) break;
                found.AddRange(_host.Textures(name).Where(t => t != null && !IsMaskTexture(t.name)));
            }
            return found;
        }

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

            if (Root != null)
            {
                UnityEngine.Object.Destroy(Root);
                Root = null;
            }
            Body = null;
            Head = null;
        }
    }
}
