using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CGSSViewer.Assets;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CGSSViewer.App
{
    // Project SEKAI (ProSek) passive cached character loader.
    // data: cache/desktop/data (includes prosek/*.json); assets: cache/decoded_cache/unityfs.
    public static class SekaiModels
    {
        const string Prefix = "live_pv/model/characterv2/";
        const string Common = Prefix + "face/common";
        const string Live = "shader/live";

        public sealed class Entry
        {
            public string Id;
            public string Name;
            public float Height;
            public int CharacterId;
        }

#pragma warning disable CS0649 // JsonUtility fields
        [Serializable] sealed class Catalog { public Character[] characters, characterUnits; public BundleEntry[] bundles; }
        [Serializable] sealed class Character
        {
            public int id, gameCharacterId;
            public string firstNameEnglish, givenNameEnglish, unit;
            public float height;
        }
        [Serializable] sealed class BundleEntry { public string name; }
#pragma warning restore CS0649

        sealed class Model
        {
            internal string id, name, body, face;
            internal float height;
            internal int charaId;
            internal Dictionary<string, string> files;
        }

        static Catalog ReadCatalog(string data, string file)
        {
            var path = Path.Combine(data, "prosek", file);
            if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Missing or oversized ProSek catalog: " + file);
            return JsonUtility.FromJson<Catalog>(File.ReadAllText(path, Encoding.UTF8))
                ?? throw new InvalidDataException("Invalid ProSek JSON: " + file);
        }

        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        static readonly ConcurrentDictionary<string, (long length, long mtime, string unityfs)> DigestCache =
            new ConcurrentDictionary<string, (long, long, string)>(StringComparer.OrdinalIgnoreCase);

        // ProSek content-addressed store lookup (read-only; caches SHA256 by size+mtime for instant re-scans).
        static string Cached(string data, string assets, string name)
        {
            string store;
            using (var md5 = MD5.Create())
            {
                string Hash(string s) => Hex(md5.ComputeHash(Encoding.UTF8.GetBytes(s)));
                int slash = name.LastIndexOf('/');
                if (slash <= 0) return null;
                store = Path.Combine(data, Hash(name.Substring(0, slash)).Substring(0, 4), Hash(name));
            }
            var info = new FileInfo(store);
            if (!info.Exists) return null;
            string cacheKey = store + "|" + assets;
            long len = info.Length, mtime = info.LastWriteTimeUtc.Ticks;
            if (DigestCache.TryGetValue(cacheKey, out var hit) && hit.length == len && hit.mtime == mtime)
                return hit.unityfs;

            string resolved = null;
            using (var sha = SHA256.Create())
            using (var source = info.OpenRead())
            {
                string tag = "unityfs:" + Hex(sha.ComputeHash(source)) + ":1.0.0";
                string digest = Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(tag)));
                string path = Path.Combine(assets, digest.Substring(0, 2), digest + ".unityfs");
                if (File.Exists(path))
                {
                    using var file = File.OpenRead(path);
                    using var reader = new BinaryReader(file);
                    if (file.Length > 48 && reader.ReadUInt64() == 0x0053467974696E55UL) resolved = path; // UnityFS\0
                }
            }
            DigestCache[cacheKey] = (len, mtime, resolved);
            return resolved;
        }

        static IEnumerable<Model> Models(string data, string assets, string requested)
        {
            if (string.IsNullOrWhiteSpace(data) || string.IsNullOrWhiteSpace(assets)) yield break;
            data = Path.GetFullPath(data);
            assets = Path.GetFullPath(assets);
            if (data.StartsWith(@"\\", StringComparison.Ordinal) || assets.StartsWith(@"\\", StringComparison.Ordinal))
                throw new ArgumentException("Project SEKAI needs local folders.");
            if (!Directory.Exists(assets) || !File.Exists(Path.Combine(data, "prosek", "songs.json"))) yield break;

            var roster = ReadCatalog(data, "songs.json");
            var manifest = ReadCatalog(data, "manifest_index.json");
            if (roster.characters == null || roster.characterUnits == null || manifest.bundles == null)
                throw new InvalidDataException("Invalid ProSek catalog.");

            var shader = Cached(data, assets, Live);
            var common = Cached(data, assets, Common);
            if (shader == null || common == null) yield break;

            var parts = manifest.bundles.Select(x => x?.name).Where(n => n != null &&
                (n.StartsWith(Prefix + "body/", StringComparison.Ordinal) || n.StartsWith(Prefix + "face/", StringComparison.Ordinal)) &&
                !ModelVariant.IsChibi(n))
                .Select(n => (name: n, path: n.Split('/'))).Where(p => p.path.Length >= 6 && p.path[4].Length == 2)
                .GroupBy(p => p.path[4]).OrderBy(g => g.Key, StringComparer.Ordinal);

            foreach (var group in parts)
            {
                if (!int.TryParse(group.Key, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
                string id = "pjsk_" + group.Key;
                if (requested != null && !string.Equals(requested, id, StringComparison.OrdinalIgnoreCase)) continue;
                var unit = roster.characterUnits.FirstOrDefault(u => u != null && u.id == number);
                var person = roster.characters.FirstOrDefault(c => c != null && c.id == (unit?.gameCharacterId ?? number));
                if (person == null || !(person.height > 50f && person.height < 250f)) continue;

                var body = group.Where(p => p.path[3] == "body" && p.path.Length == 7)
                    .Select(p => (p.name, costume: p.path[5], file: Cached(data, assets, p.name)))
                    .FirstOrDefault(p => p.file != null);
                if (body.file == null) continue;

                var face = group.Where(p => p.path[3] == "face" && p.path.Length == 6)
                    .OrderByDescending(p => p.path[5] == body.costume)
                    .Select(p => (p.name, file: Cached(data, assets, p.name)))
                    .FirstOrDefault(p => p.file != null);
                if (face.file == null) continue;

                string name = ((person.firstNameEnglish ?? "") + " " + (person.givenNameEnglish ?? "")).Trim();
                if (string.IsNullOrEmpty(name)) name = "Character " + group.Key;
                if (person.id != number && !string.IsNullOrEmpty(unit?.unit)) name += " (" + unit.unit + ")";
                if (ModelVariant.IsChibi(name) || ModelVariant.IsChibi(unit?.unit)) continue;

                yield return new Model
                {
                    id = id,
                    name = name,
                    height = person.height * 0.01f,
                    charaId = person.id,
                    body = body.name,
                    face = face.name,
                    files = new Dictionary<string, string>
                    {
                        [Live] = shader,
                        [Common] = common,
                        [body.name] = body.file,
                        [face.name] = face.file,
                    },
                };
            }
        }

        public static Entry[] List(string data, string assets) =>
            Models(data, assets, null).Select(m => new Entry { Id = m.id, Name = m.name, Height = m.height, CharacterId = m.charaId }).ToArray();

        static readonly Dictionary<int, string> PortraitIconKeys = new Dictionary<int, string>
        {
            [1] = "ichika", [2] = "saki", [3] = "honami", [4] = "shiho",
            [5] = "minori", [6] = "haruka", [7] = "airi", [8] = "shizuku",
            [9] = "kohane", [10] = "an", [11] = "akito", [12] = "touya",
            [13] = "tsukasa", [14] = "emu", [15] = "nene", [16] = "rui",
            [17] = "kanade", [18] = "mafuyu", [19] = "ena", [20] = "mizuki",
            [21] = "miku", [22] = "rin", [23] = "len", [24] = "luka",
            [25] = "meiko", [26] = "kaito",
        };

        static AssetBundle _portraitBundle;
        static readonly Dictionary<int, Texture2D> _portraitCache = new Dictionary<int, Texture2D>();
        static string _portraitLoadedData;

        public static void UnloadPortraits()
        {
            _portraitCache.Clear();
            _portraitLoadedData = null;
            if (_portraitBundle != null)
            {
                _portraitBundle.Unload(true);
                _portraitBundle = null;
            }
        }

        // Loads native 400x400 character head icons directly from ProSek's custom_profile/character_icon bundle.
        public static Texture2D GetPortrait(string data, int characterId)
        {
            if (characterId <= 0 || string.IsNullOrWhiteSpace(data)) return null;
            if (_portraitLoadedData != data)
            {
                UnloadPortraits();
                _portraitLoadedData = data;
                TryLoadPortraitBundle(data);
            }
            return _portraitCache.TryGetValue(characterId, out var tex) ? tex : null;
        }

        static void TryLoadPortraitBundle(string data)
        {
            try
            {
                const string bundleName = "custom_profile/character_icon";
                string d4, h;
                using (var md5 = MD5.Create())
                {
                    d4 = Hex(md5.ComputeHash(Encoding.UTF8.GetBytes("custom_profile"))).Substring(0, 4);
                    h = Hex(md5.ComputeHash(Encoding.UTF8.GetBytes(bundleName)));
                }
                string fullData = Path.GetFullPath(data);
                var candidates = new[]
                {
                    Path.Combine(fullData, d4, h),
                    Path.GetFullPath(Path.Combine(fullData, "..", "..", "data", d4, h)),
                };
                string file = candidates.FirstOrDefault(File.Exists);
                if (file == null) return;

                byte[] raw = File.ReadAllBytes(file);
                if (raw.Length <= 48) return;

                byte[] payload;
                // Already plain UnityFS?
                if (raw.Length > 8 && raw[0] == 'U' && raw[1] == 'n' && raw[2] == 'i' && raw[3] == 't' && raw[4] == 'y')
                {
                    payload = raw;
                }
                else
                {
                    int flags = BitConverter.ToInt32(raw, 0);
                    if (flags != 0x10 && flags != 0x00) return;
                    payload = new byte[raw.Length - 4];
                    Buffer.BlockCopy(raw, 4, payload, 0, payload.Length);
                    if (flags == 0x10)
                    {
                        int lim = Math.Min(128, payload.Length);
                        for (int i = 0; i < lim; i++)
                            if ((i % 8) < 5) payload[i] ^= 0xFF;
                    }
                    if (payload.Length < 8 || payload[0] != 'U' || payload[1] != 'n' || payload[2] != 'i') return;
                }

                _portraitBundle = AssetBundle.LoadFromMemory(payload);
                if (_portraitBundle == null) return;

                var byName = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in _portraitBundle.LoadAllAssets<Texture2D>())
                {
                    if (t != null && !string.IsNullOrEmpty(t.name))
                        byName[t.name] = t;
                }
                foreach (var kv in PortraitIconKeys)
                {
                    if (byName.TryGetValue("profile_chr_icon_" + kv.Value, out var tex))
                        _portraitCache[kv.Key] = tex;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[sekai] Portrait bundle load skipped: " + e.Message);
            }
        }

        static Transform Part(AssetBundle bundle, string part)
        {
            var path = bundle.GetAllAssetNames().SingleOrDefault(p => p.EndsWith("/" + part + ".prefab", StringComparison.Ordinal));
            var prefab = path == null ? null : bundle.LoadAsset<GameObject>(path);
            if (!prefab) throw new InvalidDataException("Missing Sekai prefab: " + part);
            return prefab.transform;
        }

        public static GameObject Load(string data, string assets, string id)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException(nameof(id));
            var model = Models(data, assets, id).FirstOrDefault()
                ?? throw new FileNotFoundException("No cached Sekai body and face: " + id);

            var shader = Resources.Load<Shader>("GuestSekai") ?? Shader.Find("CGSS/GuestSekai");
            if (!shader || !shader.isSupported)
                throw new InvalidOperationException("CGSS/GuestSekai shader unavailable.");

            var root = new GameObject("Sekai " + model.id);
            root.SetActive(false);
            var owner = root.AddComponent<SekaiModelResources>();
            try
            {
                owner.Open(model.files[Live], Live, passivePrefab: false);
                owner.Open(model.files[Common], Common, passivePrefab: false);
                var body = Part(owner.Open(model.files[model.body], model.body, passivePrefab: true), "body");
                var faceBundle = owner.Open(model.files[model.face], model.face, passivePrefab: true);
                var face = Part(faceBundle, "face");

                var bones = new Dictionary<Transform, Transform> { [body] = root.transform, [face] = root.transform };
                Transform Copy(Transform source)
                {
                    if (!source) throw new InvalidDataException("Missing or external Sekai bone.");
                    if (bones.TryGetValue(source, out var existing)) return existing;
                    var parent = Copy(source.parent);
                    var t = new GameObject(source.name).transform;
                    t.SetParent(parent, false);
                    t.localPosition = source.localPosition;
                    t.localRotation = source.localRotation;
                    t.localScale = source.localScale;
                    bones.Add(source, t);
                    return t;
                }

                var offset = body.Find("Position/PositionOffset");
                const string chain = "Hip/Waist/Spine/Chest/Neck/Head";
                var head = offset ? offset.Find(chain) : null;
                var faceHead = face.Find("Position/" + chain);
                if (!head || !faceHead) throw new InvalidDataException("Missing Sekai hip-to-head chain.");

                var match = head;
                for (var node = faceHead; match != offset; node = node.parent, match = match.parent)
                    bones.Add(node, Copy(match));

                var heel = body.Find("Position/OffsetValue");
                var position = Copy(offset);
                position.localScale = Vector3.one * model.height;
                position.localPosition = Vector3.up * (heel ? heel.localPosition.y * model.height : 0f);

                foreach (var part in new[] { body, face })
                {
                    foreach (var src in part.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        var mesh = src.sharedMesh;
                        var joints = src.bones;
                        if (part == face && mesh && joints.Length > mesh.bindposeCount)
                        {
                            var complete = faceBundle.LoadAllAssets<Mesh>()
                                .SingleOrDefault(m => m.name == mesh.name && m.bindposeCount == joints.Length);
                            if (complete)
                            {
                                var poses = complete.bindposes;
                                joints = mesh.bindposes
                                    .Select(p => joints[Enumerable.Range(0, poses.Length).Single(i => poses[i].Equals(p))])
                                    .ToArray();
                            }
                        }
                        var slots = src.sharedMaterials;
                        if (!mesh || mesh.vertexCount == 0 || mesh.subMeshCount == 0 || mesh.subMeshCount != slots.Length ||
                            joints.Length == 0 || joints.Length != mesh.bindposeCount || mesh.GetIndexCount(0) < 3 ||
                            mesh.GetTopology(0) != MeshTopology.Triangles)
                            throw new InvalidDataException("Invalid Sekai skin: " + src.name);

                        var skin = Copy(src.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                        skin.sharedMesh = mesh;
                        var fallback = src.rootBone ? src.rootBone : (part == face ? head : offset.Find("Hip"));
                        skin.rootBone = Copy(fallback);
                        skin.bones = Array.ConvertAll(joints, joint => Copy(joint ? joint : fallback));
                        skin.sharedMaterials = Array.ConvertAll(slots, m => owner.Remap(m, shader));
                        skin.localBounds = src.localBounds;
                        skin.updateWhenOffscreen = true;
                    }
                }

                root.SetActive(true);
                return root;
            }
            catch
            {
                owner.Release();
                if (Application.isPlaying) Object.Destroy(root);
                else Object.DestroyImmediate(root);
                throw;
            }
        }
    }

    internal sealed class SekaiModelResources : MonoBehaviour
    {
        static readonly Dictionary<string, (AssetBundle bundle, int users)> Bundles =
            new Dictionary<string, (AssetBundle, int)>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> paths = new List<string>();
        readonly List<Material> materials = new List<Material>();

        internal AssetBundle Open(string path, string expectedName, bool passivePrefab)
        {
            if (!Bundles.TryGetValue(path, out var item))
            {
                if (passivePrefab)
                {
                    if (new FileInfo(path).Length > 64 << 20)
                        throw new InvalidDataException("Oversized Sekai model bundle.");
                    var bytes = BundlePlatform.Retarget(File.ReadAllBytes(path), BundlePlatform.Windows64, passivePrefab: true);
                    if (bytes == null) throw new InvalidDataException("Unsupported Sekai model bundle: " + expectedName);
                    item.bundle = AssetBundle.LoadFromMemory(bytes);
                }
                else
                {
                    item.bundle = AssetBundle.LoadFromFile(path);
                }
                if (!item.bundle) throw new InvalidDataException("Cannot load Sekai bundle: " + expectedName);
            }
            Bundles[path] = (item.bundle, item.users + 1);
            paths.Add(path);
            if (!string.Equals(item.bundle.name, expectedName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected Sekai bundle name: " + item.bundle.name);
            return item.bundle;
        }

        internal Material Remap(Material source, Shader shader)
        {
            if (!source) throw new InvalidDataException("Missing Sekai material.");
            var mat = new Material(source) { name = source.name };
            materials.Add(mat);
            mat.shader = shader;
            mat.renderQueue = -1;
            if (!mat.GetTexture("_MainTex")) throw new InvalidDataException("No _MainTex on " + source.name);

            bool highlight = source.name.IndexOf("_ehl_", StringComparison.OrdinalIgnoreCase) >= 0;
            bool eye = highlight || source.name.IndexOf("_eye_", StringComparison.OrdinalIgnoreCase) >= 0;
            bool cutout = source.name.IndexOf("_eyebrow_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          source.name.IndexOf("_eyelash_", StringComparison.OrdinalIgnoreCase) >= 0;
            mat.SetFloat("_Shadows", eye ? 0f : 1f);
            mat.SetFloat("_EyeHighlight", highlight ? 1f : 0f);
            mat.SetFloat("_Cutoff", cutout ? 0.05f : 0f);
            if (highlight || cutout) mat.SetOverrideTag("RenderType", "TransparentCutout");
            if (!eye)
            {
                Color Skin(string key, Color fallback)
                {
                    if (!source.HasProperty(key)) return fallback;
                    var c = source.GetColor(key);
                    // Avoid near-pure-white uninitialized color props clipping anime faces.
                    if (key == "_DefaultSkinColor" && c.r > 0.99f && c.g > 0.985f && c.b > 0.98f) return fallback;
                    return c;
                }
                mat.SetColor("_Skin", Skin("_DefaultSkinColor", new Color(0.980f, 0.918f, 0.875f)));
                mat.SetColor("_Shadow1", Skin("_Shadow1SkinColor", new Color(0.935f, 0.785f, 0.752f)));
                mat.SetColor("_Shadow2", Skin("_Shadow2SkinColor", new Color(0.870f, 0.655f, 0.635f)));
                if (source.name.IndexOf("_face_", StringComparison.OrdinalIgnoreCase) >= 0 && mat.GetTexture("_FaceShadowTex"))
                    mat.SetFloat("_UseFaceSDF", 1f);
            }
            return mat;
        }

        void OnDestroy() => Release();

        internal void Release()
        {
            foreach (var mat in materials)
            {
                if (!mat) continue;
                if (Application.isPlaying) Destroy(mat);
                else DestroyImmediate(mat);
            }
            materials.Clear();
            for (int i = paths.Count - 1; i >= 0; i--)
            {
                string path = paths[i];
                if (!Bundles.TryGetValue(path, out var item)) continue;
                if (item.users > 1) Bundles[path] = (item.bundle, item.users - 1);
                else
                {
                    Bundles.Remove(path);
                    if (item.bundle) item.bundle.Unload(true);
                }
            }
            paths.Clear();
        }
    }
}
