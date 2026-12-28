using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace CGSSViewer.App
{
    // Track allocations, not renderer contents: callers can inspect or export after loading.
    sealed class GmdlAssets : MonoBehaviour
    {
        readonly List<Object> owned = new List<Object>();
        internal T Own<T>(T asset) where T : Object { owned.Add(asset); return asset; }

        internal static void Free(Object asset)
        {
            if (!asset) return;
            if (Application.isPlaying) Destroy(asset);
            else DestroyImmediate(asset);
        }

        internal void Release()
        {
            foreach (var asset in owned) Free(asset);
            owned.Clear();
        }

        void OnDestroy() => Release();
    }

    public static class GmdlModels
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly string[] Albedo = { "_MainTex", "MainTex", "BaseMap", "BaseColor", "BaseCol", "BaseColTex", "BaseDiffTexture", "D", "_BaseMap" };

        public sealed class PackageMeta
        {
            public string Game;
            public string Category;
            public string Id;
            public string Name;
            public string[] MeshNames;
        }

        static void Check(bool ok, string field)
        {
            if (!ok) throw new InvalidDataException("Invalid or oversized GMDL " + field);
        }

        static bool Segment(string s)
        {
            if (s.Length == 0 || s.Length > 160 || s != s.Trim() || s.EndsWith(".", StringComparison.Ordinal) ||
                s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || s.IndexOfAny(new[] { '/', '\\', ':', '~' }) >= 0) return false;
            string stem = s.Split('.')[0].TrimEnd().ToUpperInvariant();
            return stem != "CON" && stem != "PRN" && stem != "AUX" && stem != "NUL" && stem != "CONIN$" && stem != "CONOUT$" &&
                !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                  "0123456789¹²³".Contains(stem[3]));
        }

        static bool Plain(FileSystemInfo entry) => entry.Exists &&
            (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;

        static DirectoryInfo Folder(string root)
        {
            Check(!string.IsNullOrWhiteSpace(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) &&
                !root.StartsWith("//", StringComparison.Ordinal), "root");
            var dir = new DirectoryInfo(root);
            for (var d = dir; d != null; d = d.Parent) Check(Plain(d), "folder: " + d.FullName);
            return dir;
        }

        public static bool IsPackageDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            try
            {
                var dir = new DirectoryInfo(dirPath);
                return Plain(dir) &&
                    Plain(new FileInfo(Path.Combine(dir.FullName, "model.json"))) &&
                    Plain(new FileInfo(Path.Combine(dir.FullName, "skeleton.json"))) &&
                    Plain(new FileInfo(Path.Combine(dir.FullName, "materials.json"))) &&
                    Plain(new DirectoryInfo(Path.Combine(dir.FullName, "meshes")));
            }
            catch { return false; }
        }

        static string TextCI(XElement parent, string name)
        {
            if (parent == null) return null;
            foreach (var child in parent.Elements())
                if (string.Equals(child.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                    return Kind(child) == "null" ? null : child.Value;
            return null;
        }

        internal static bool IsChibi(XElement model)
        {
            if (model == null) return false;
            return string.Equals(TextCI(model, "isChibi"), "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(TextCI(model, "isMini"), "true", StringComparison.OrdinalIgnoreCase) ||
                ModelVariant.IsChibi(TextCI(model, "variant")) || ModelVariant.IsChibi(TextCI(model, "game")) ||
                ModelVariant.IsChibi(TextCI(model, "id")) || ModelVariant.IsChibi(TextCI(model, "name")) ||
                ModelVariant.IsChibi(TextCI(model, "category")) || ModelVariant.IsChibi(TextCI(model, "modelType")) ||
                ModelVariant.IsChibi(TextCI(model, "sourcePath")) ||
                model.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "meshes", StringComparison.OrdinalIgnoreCase))
                    ?.Elements().Any(m => ModelVariant.IsChibi(TextCI(m, "name"))) == true;
        }

        public static PackageMeta TryReadMeta(string packageDir)
        {
            try
            {
                if (!IsPackageDirectory(packageDir)) return null;
                var info = new FileInfo(Path.Combine(packageDir, "model.json"));
                if (info.Length <= 0 || info.Length > (2 << 20)) return null;
                byte[] bytes = File.ReadAllBytes(info.FullName);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32 });
                var root = XElement.Load(reader);
                if (ModelVariant.IsChibi(info.Directory.Name) || IsChibi(root)) return null;
                var meshList = new List<string>();
                var meshesEl = root.Element("meshes");
                if (meshesEl != null && Kind(meshesEl) == "array")
                {
                    foreach (var m in meshesEl.Elements())
                    {
                        string mn = Text(m, "name");
                        if (!string.IsNullOrEmpty(mn)) meshList.Add(mn);
                    }
                }
                return new PackageMeta
                {
                    Game = Text(root, "game") ?? "",
                    Category = Text(root, "category") ?? "",
                    Id = Text(root, "id") ?? "",
                    Name = Text(root, "name") ?? "",
                    MeshNames = meshList.ToArray(),
                };
            }
            catch { return null; }
        }

        public static IEnumerable<string> List(string root)
        {
            var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return result;
            int left = 8192;
            void Visit(DirectoryInfo dir, string label, int depth)
            {
                try
                {
                    if (!Plain(dir) || ModelVariant.IsChibi(dir.Name)) return;
                    if (IsPackageDirectory(dir.FullName))
                    {
                        if (TryReadMeta(dir.FullName) != null) result.Add(label.Length == 0 ? "." : label);
                        return;
                    }
                    if (depth == 12) return;
                    foreach (var child in dir.EnumerateDirectories())
                    {
                        if (--left < 0) break;
                        if (Segment(child.Name)) Visit(child, label.Length == 0 ? child.Name : label + "/" + child.Name, depth + 1);
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            Visit(Folder(root), "", 0);
            return result;
        }

        public static GameObject LoadPackage(string packageDir)
        {
            var dir = Folder(packageDir);
            return new Package(dir.FullName).Build();
        }

        public static GameObject Load(string root, string id)
        {
            var dir = Folder(root);
            Check(!string.IsNullOrEmpty(id) && id.Length <= 2048, "id");
            if (ModelVariant.IsChibi(id)) throw new InvalidDataException("Chibi models are not supported.");
            if (id != ".")
            {
                var parts = id.Split('/');
                Check(parts.Length <= 12 && parts.All(Segment), "id");
                foreach (string part in parts)
                {
                    dir = new DirectoryInfo(Path.Combine(dir.FullName, part));
                    Check(Plain(dir), "package directory");
                }
            }
            return new Package(dir.FullName).Build();
        }

        // The framework JSON reader exposes dynamic keys (including names with spaces/hyphens)
        // via the `item` attribute without requiring Newtonsoft.Json.
        static string PropKey(XElement e) => (string)e.Attribute("item") ?? e.Name.LocalName;
        static string Kind(XElement e) => (string)e?.Attribute("type");
        static string Text(XElement e, string key) => (string)e?.Element(key);

        static string Name(XElement e)
        {
            string name = Text(e, "name");
            Check(!string.IsNullOrWhiteSpace(name) && name.Length <= 128 && !name.Any(char.IsControl), "name");
            return name;
        }

        static XElement[] Items(XElement e, int min, int max)
        {
            Check(Kind(e) == "array", "array");
            var items = e.Elements().Take(max + 1).ToArray();
            Check(items.Length >= min && items.Length <= max, "array size");
            return items;
        }

        static float ParseFloat(XElement v) =>
            float.Parse(v.Value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);

        static float[] Values(XElement e, int count)
        {
            var values = Items(e, count, count);
            var outArr = new float[count];
            for (int i = 0; i < count; i++)
            {
                Check(Kind(values[i]) == "number", "components");
                float f = ParseFloat(values[i]);
                Check(Math.Abs(f) <= 10000f, "components");
                outArr[i] = f;
            }
            return outArr;
        }

        static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        sealed class TexRef
        {
            public string Slot;
            public string File;
            public bool Srgb;
            public string Role;
        }

        sealed class ParsedMat
        {
            public int Index;
            public string Name;
            public string GameShader;
            public string ShaderClass;
            public string BlendMode;
            public string CullMode;
            public bool TwoSided;
            public int RenderQueue;
            public float AlphaCutoff;
            public readonly Dictionary<string, bool> Switches = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, float> Floats = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, Vector4> Vectors = new Dictionary<string, Vector4>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, TexRef> Textures = new Dictionary<string, TexRef>(StringComparer.OrdinalIgnoreCase);
            public TexRef Diffuse;
            public Material UnityMaterial;
        }

        sealed class Package
        {
            readonly string folder;
            readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, byte[]> rawPngs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            int bytesLeft = 160 << 20, pixelsLeft = 48 << 20;
            int verticesLeft = 200000, indicesLeft = 900000, shapesLeft = 512, shapeVerticesLeft = 12000000, deltasLeft = 500000;
            GmdlAssets assets;
            string game;
            Transform[] bones;
            Matrix4x4[] poses;
            Material[] materials;

            internal Package(string folder) => this.folder = folder;

            byte[] Read(string file, int limit)
            {
                var info = new FileInfo(Path.Combine(folder, file));
                Check(Plain(info.Directory) && Plain(info), "path: " + file);
                using var stream = info.OpenRead();
                long length = stream.Length;
                Check(length > 0 && length <= limit && length <= bytesLeft, "file: " + file);
                bytesLeft -= (int)length;
                using var reader = new BinaryReader(stream);
                var bytes = reader.ReadBytes((int)length);
                Check(bytes.Length == length, "short read: " + file);
                return bytes;
            }

            XElement Json(string file)
            {
                var bytes = Read(file, 2 << 20);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32 });
                return XElement.Load(reader);
            }

            internal GameObject Build()
            {
                var model = Json("model.json");
                string folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (ModelVariant.IsChibi(folderName) || IsChibi(model))
                    throw new InvalidDataException("Chibi models are not supported.");
                game = (Text(model, "game") ?? "").Trim().ToLowerInvariant();
                Check(!string.IsNullOrWhiteSpace(game) && game.Length <= 64 && (int?)model.Element("formatVersion") == 1 &&
                    Text(model, "skeletonFile") == "skeleton.json" && Text(model, "materialsFile") == "materials.json", "manifest");
                var meshes = Items(model.Element("meshes"), 1, 32);
                var skeleton = Items(Json("skeleton.json").Element("bones"), 0, 1024);
                var table = Json("materials.json");
                var entries = Items(Kind(table) == "array" ? table : table.Element("materials"), 1, 128);
                var root = new GameObject(Name(model));
                try
                {
                    root.SetActive(false);
                    assets = root.AddComponent<GmdlAssets>();
                    Skeleton(Child(root.transform, "Skeleton"), skeleton);

                    bool zzz = game == "zzz";
                    bool genshin = game == "genshin";
                    if (zzz) RestoreBindPose(Name(meshes[0]));
                    string shaderRes = zzz ? "GuestZzz" : genshin ? "GuestGenshin" : "GuestGmdl";
                    string shaderName = zzz ? "CGSS/GuestZzz" : genshin ? "CGSS/GuestGenshin" : "CGSS/GuestGmdl";
                    var shader = Resources.Load<Shader>(shaderRes) ?? Shader.Find(shaderName);
                    if (!shader || !shader.isSupported)
                        throw new InvalidOperationException("Missing guest shader for " + game);

                    materials = new Material[entries.Length];
                    for (int i = 0; i < entries.Length; i++)
                        materials[i] = BuildMaterial(entries[i], i, shader, zzz, genshin);

                    for (int i = 0; i < meshes.Length; i++) Part(root.transform, meshes[i], i);
                    root.SetActive(true);
                    return root;
                }
                catch
                {
                    // Unity skips OnDestroy for objects that were never active.
                    if (assets) assets.Release();
                    GmdlAssets.Free(root);
                    throw;
                }
            }

            void Skeleton(Transform parent, XElement[] entries)
            {
                bones = new Transform[entries.Length];
                poses = new Matrix4x4[entries.Length];
                var depths = new int[entries.Length];
                var parents = entries.Select(e => (int?)e.Element("parentIndex") ?? -2).ToArray();
                var branches = new HashSet<int>(parents);
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    int p = parents[i];
                    Check((int?)e.Element("index") == i && p >= -1 && p < i, "bone order");
                    depths[i] = p < 0 ? 1 : depths[p] + 1;
                    Check(depths[i] <= 64, "bone depth");
                    var pos = Values(e.Element("localPosition"), 3);
                    var rot = Values(e.Element("localRotation"), 4);
                    var scale = Values(e.Element("localScale"), 3);
                    var bind = Values(e.Element("bindPose"), 16);
                    var q = new Quaternion(rot[0], rot[1], rot[2], rot[3]);
                    bool leaf = p >= 0 && !branches.Contains(i);
                    float minScale = (game == "genshin" && leaf) ? 1e-4f : (leaf ? .5f : .8f);
                    float maxScale = (game == "genshin" && leaf) ? 200f : (leaf ? 2f : 1.2f);
                    Check(Math.Abs(Quaternion.Dot(q, q) - 1) < .01f && scale.All(x =>
                        Math.Abs(x) >= minScale && Math.Abs(x) <= maxScale), "rest pose");
                    var bone = bones[i] = Child(p < 0 ? parent : bones[p], Name(e));
                    bone.localPosition = new Vector3(pos[0], pos[1], pos[2]);
                    bone.localRotation = q.normalized;
                    bone.localScale = new Vector3(scale[0], scale[1], scale[2]);
                    for (int k = 0; k < 16; k++) poses[i][k / 4, k % 4] = bind[k];
                }
            }

            // Some ZZZ skeletons store a posed snapshot (even crossed feet). Only skinned
            // joints have mesh-relative bind matrices; helper entries are world inverses.
            void RestoreBindPose(string meshName)
            {
                var mesh = Array.Find(bones, b => b.name == meshName);
                int hip = Array.FindIndex(bones, b => b.name == "Bip001 Pelvis");
                if (!mesh || hip < 0) return;
                Matrix4x4 basis = mesh.localToWorldMatrix;
                if (Vector3.Distance((basis * poses[hip].inverse).GetColumn(3), bones[hip].position) < 0.001f) return;
                var rest = new Dictionary<Transform, Matrix4x4>();
                for (int i = hip; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (!bone.IsChildOf(bones[hip])) continue;
                    var offset = bone.localToWorldMatrix * poses[i];
                    if (((Vector3)offset.GetColumn(3)).sqrMagnitude < 1e-6f && Quaternion.Angle(offset.rotation, Quaternion.identity) < 0.1f) continue;
                    var bind = basis * poses[i].inverse;
                    if (!bind.ValidTRS()) return;
                    rest[bone] = bind;
                    // Unweighted elbows/knees share a pivot with their skin twist helpers.
                    if (bone.localPosition.sqrMagnitude < 1e-6f && bone.parent.name.StartsWith("Bip001 ", StringComparison.Ordinal))
                        rest.TryAdd(bone.parent, bind);
                }
                if (!rest.ContainsKey(bones[hip])) return;
                foreach (var bone in bones)
                    if (rest.TryGetValue(bone, out var bind)) bone.SetPositionAndRotation(bind.GetColumn(3), bind.rotation);
            }

            ParsedMat ParseMaterial(XElement e, int index)
            {
                Check(((int?)e.Element("index") ?? index) == index && Kind(e.Element("textures")) == "object", "material");
                var pm = new ParsedMat
                {
                    Index = (int?)e.Element("index") ?? index,
                    Name = Name(e),
                    GameShader = Text(e, "gameShader") ?? Text(e, "masterMaterial") ?? "",
                    ShaderClass = Text(e, "shaderClass") ?? "prop_lit",
                    BlendMode = Text(e, "blendMode") ?? "Opaque",
                    CullMode = Text(e, "cullMode") ?? "Back",
                    TwoSided = (bool?)e.Element("twoSided") == true,
                    RenderQueue = (int?)e.Element("renderQueue") ?? 2000,
                    AlphaCutoff = (float?)e.Element("opacityMaskClipValue") ?? 0.5f,
                };

                var sw = e.Element("switches");
                if (sw != null && Kind(sw) == "object")
                {
                    foreach (var el in sw.Elements())
                        if (Kind(el) == "boolean") pm.Switches[PropKey(el)] = (bool)el;
                }

                var fl = e.Element("floats");
                if (fl != null && Kind(fl) == "object")
                {
                    foreach (var el in fl.Elements())
                        if (Kind(el) == "number") pm.Floats[PropKey(el)] = ParseFloat(el);
                }

                var vc = e.Element("vectors");
                if (vc != null && Kind(vc) == "object")
                {
                    foreach (var el in vc.Elements())
                    {
                        if (Kind(el) != "array") continue;
                        var nums = el.Elements().Where(x => Kind(x) == "number").Take(4).Select(ParseFloat).ToArray();
                        pm.Vectors[PropKey(el)] = new Vector4(
                            nums.Length > 0 ? nums[0] : 0f,
                            nums.Length > 1 ? nums[1] : 0f,
                            nums.Length > 2 ? nums[2] : 0f,
                            nums.Length > 3 ? nums[3] : 1f);
                    }
                }

                var tx = e.Element("textures");
                int texCount = 0;
                foreach (var map in tx.Elements())
                {
                    string slot = PropKey(map);
                    string file = Text(map, "file");
                    Check(++texCount <= 64 && !pm.Textures.ContainsKey(slot) &&
                        file != null && file.Length > 13 && file.Length <= 160 &&
                        file.StartsWith("textures/", StringComparison.Ordinal) && file.EndsWith(".png", StringComparison.Ordinal) &&
                        Segment(file.Substring(9)), "texture slot");
                    var tr = new TexRef
                    {
                        Slot = slot,
                        File = file,
                        Srgb = (bool?)map.Element("srgb") ?? true,
                        Role = Text(map, "role") ?? "other",
                    };
                    pm.Textures.Add(slot, tr);
                    if (pm.Diffuse == null && (tr.Role == "albedo" || tr.Role == "diffuse"))
                        pm.Diffuse = tr;
                }
                foreach (var key in Albedo)
                {
                    if (pm.Textures.TryGetValue(key, out var found))
                    {
                        pm.Diffuse = found;
                        break;
                    }
                }
                return pm;
            }

            Material BuildMaterial(XElement e, int index, Shader shader, bool zzz, bool genshin)
            {
                var pm = ParseMaterial(e, index);
                var mat = pm.UnityMaterial = assets.Own(new Material(shader));
                mat.name = pm.Name;

                if (pm.Diffuse != null)
                    mat.SetTexture("_BaseMap", Texture(pm.Diffuse.File, !zzz && !genshin && !pm.Diffuse.Srgb));

                pm.TwoSided |= string.Equals(pm.CullMode, "Off", StringComparison.OrdinalIgnoreCase);
                mat.SetFloat("_Cull", pm.TwoSided ? 0f : string.Equals(pm.CullMode, "Front", StringComparison.OrdinalIgnoreCase) ? 1f : 2f);
                bool masked = pm.BlendMode == "Cutout" || pm.BlendMode == "BLEND_Masked";

                if (zzz)
                {
                    // Port of UmaViewer GmdlLoader.cs ZZZ binding (NapAvatarStandard / Face / Eye).
                    bool face = pm.GameShader.EndsWith("StandardFace", StringComparison.Ordinal);
                    bool eye = pm.GameShader.EndsWith("StandardEye", StringComparison.Ordinal);
                    bool emptyScreen = pm.Diffuse == null &&
                        pm.GameShader.IndexOf("AvatarScreen", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!eye && pm.Textures.TryGetValue("_LightTex", out var light))
                    {
                        mat.SetTexture("_LightTex", Texture(light.File, linear: true));
                        mat.SetFloat("_LightMode", face ? 2f : 1f);
                    }
                    if (pm.Vectors.TryGetValue("_ShadowColor", out var shade)) mat.SetColor("_ShadowColor", shade);
                    if (emptyScreen)
                    {
                        // NapAvatarScreen overlays (e.g. AriaRobot_Eyes) bind their 4x4 flipbook
                        // at runtime via C++ state rather than material m_TexEnvs. Discarding the
                        // unpopulated overlay reveals the character's underlying painted face eyes
                        // instead of covering them with Unity's white fallback texture.
                        mat.SetColor("_Color", new Color(0f, 0f, 0f, 0f));
                        masked = true;
                        pm.AlphaCutoff = 0.5f;
                    }
                    else if (pm.Vectors.TryGetValue("_Color", out var tint))
                    {
                        mat.SetColor("_Color", tint);
                    }
                    if (pm.Floats.TryGetValue("_SoftLightWidth", out var width)) mat.SetFloat("_SoftLightWidth", Mathf.Clamp01(width));
                    if (pm.RenderQueue >= 2000 && pm.RenderQueue <= 3000) mat.renderQueue = pm.RenderQueue;
                    if (pm.BlendMode == "Transparent")
                    {
                        mat.SetOverrideTag("RenderType", "Transparent");
                        mat.SetFloat("_Transparent", 1f);
                        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        if (pm.Floats.TryGetValue("_ZWrite", out var write)) mat.SetFloat("_ZWrite", write == 1f ? 1f : 0f);
                        else mat.SetFloat("_ZWrite", 0f);
                        if (mat.renderQueue <= (int)RenderQueue.GeometryLast) mat.renderQueue = (int)RenderQueue.Transparent;
                    }
                    else if (masked)
                    {
                        mat.SetOverrideTag("RenderType", "TransparentCutout");
                        if (mat.renderQueue == (int)RenderQueue.Geometry) mat.renderQueue = (int)RenderQueue.AlphaTest;
                    }
                }
                else if (genshin)
                {
                    BindGenshin(pm, masked);
                }
                else
                {
                    // Port of UmaViewer GmdlStageMaterial + StarRailMaterial + WuWaMaterial + SilverPalaceMaterial.
                    BindStageMaterial(pm, masked);
                }

                float cutoff = pm.AlphaCutoff;
                if (pm.Floats.TryGetValue("_OpacityMaskClipValue", out float clip) ||
                    pm.Floats.TryGetValue("_MainTexAlphaCutoff", out clip) ||
                    pm.Floats.TryGetValue("_Cutoff", out clip))
                    cutoff = clip;
                Check(cutoff >= 0f && cutoff <= 1f, "alpha cutoff");
                pm.AlphaCutoff = masked ? ((zzz || genshin) && cutoff == 0f ? 0.5f : cutoff) : 0f;
                mat.SetFloat("_Cutoff", pm.AlphaCutoff);
                return mat;
            }

            void BindGenshin(ParsedMat pm, bool masked)
            {
                var mat = pm.UnityMaterial;
                bool isFace = pm.ShaderClass == "character_face" || pm.Textures.ContainsKey("_FaceMapTex");

                if (pm.Vectors.TryGetValue("_Color", out var tint))
                    mat.SetColor("_Color", new Color(tint.x, tint.y, tint.z, 1f));
                if (pm.Vectors.TryGetValue("_FirstShadowMultColor", out var shadowCol))
                    mat.SetColor("_ShadowColor", new Color(shadowCol.x, shadowCol.y, shadowCol.z, 1f));
                if (pm.Vectors.TryGetValue("_MTMapLightColor", out var mtLight))
                    mat.SetColor("_MTLightColor", new Color(mtLight.x, mtLight.y, mtLight.z, 1f));
                if (pm.Vectors.TryGetValue("_MTMapDarkColor", out var mtDark))
                    mat.SetColor("_MTDarkColor", new Color(mtDark.x, mtDark.y, mtDark.z, 1f));
                if (pm.Floats.TryGetValue("_LightArea", out var lightArea))
                    mat.SetFloat("_Threshold", Mathf.Clamp(lightArea, 0.25f, 0.75f));
                if (pm.Floats.TryGetValue("_UseBackFaceUV2", out var bfUv2) && bfUv2 > 0.5f)
                    mat.SetFloat("_BackFaceUV2", 1f);

                if (pm.Textures.TryGetValue("_LightMapTex", out var lm))
                    mat.SetTexture("_LightMap", Texture(lm.File, linear: true));

                if (isFace)
                {
                    mat.SetFloat("_GenshinMode", 2f);
                    if (pm.Textures.TryGetValue("_FaceMapTex", out var fm))
                        mat.SetTexture("_FaceMap", Texture(fm.File, linear: true));
                }
                else
                {
                    mat.SetFloat("_GenshinMode", pm.Textures.ContainsKey("_LightMapTex") ? 1f : 0f);
                    if (pm.Textures.TryGetValue("_PackedShadowRampTex", out var ramp))
                    {
                        mat.SetTexture("_Ramp", Texture(ramp.File, linear: false));
                        mat.SetFloat("_HasRamp", 1f);
                    }
                    if (pm.Textures.TryGetValue("_MTMap", out var mtMap))
                    {
                        mat.SetTexture("_MTMap", Texture(mtMap.File, linear: false));
                        mat.SetFloat("_HasMTMap", 1f);
                    }
                }

                if (pm.BlendMode == "Transparent")
                {
                    mat.SetOverrideTag("RenderType", "Transparent");
                    mat.SetFloat("_Transparent", 1f);
                    mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                    mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    mat.SetFloat("_ZWrite", 0f);
                    mat.renderQueue = (int)RenderQueue.Transparent;
                }
                else if (masked)
                {
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                    mat.renderQueue = (int)RenderQueue.AlphaTest;
                }
                else
                {
                    mat.renderQueue = (int)RenderQueue.Geometry;
                }
            }

            void BindStageMaterial(ParsedMat pm, bool masked)
            {
                var mat = pm.UnityMaterial;
                if (pm.ShaderClass == "character_eye") mat.SetFloat("_Flat", 1f);
                string mode = pm.BlendMode;
                switch (game)
                {
                    case "starrail": mode = BindStarRail(pm); break;
                    case "wutheringwaves": BindWuWa(pm); break;
                    case "silverpalace": BindSilverPalace(pm); break;
                }

                bool additive = mode == "Additive" || mode == "BLEND_Additive";
                bool modulate = mode == "Modulate" || mode == "BLEND_Modulate";
                bool transparent = additive || modulate || mode == "Transparent" || mode == "BLEND_Translucent" || mode == "BLEND_AlphaComposite";
                if (transparent)
                {
                    mat.SetOverrideTag("RenderType", "Transparent");
                    mat.SetFloat("_Transparent", 1f);
                    mat.SetFloat("_ZWrite", pm.Floats.TryGetValue("_ZWrite", out var write) && write == 1f ? 1f : 0f);
                    mat.SetFloat("_SrcBlend", (float)(modulate ? BlendMode.DstColor : BlendMode.One));
                    mat.SetFloat("_DstBlend", (float)(modulate ? BlendMode.Zero : additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
                    if (modulate) mat.SetFloat("_Modulate", 1f);
                    if (modulate || additive) mat.SetFloat("_ColorMask", (float)(ColorWriteMask.All & ~ColorWriteMask.Alpha));
                }
                else if (masked)
                {
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                }

                int queue = pm.RenderQueue;
                if (queue < 0 || queue > 5000 || transparent != (queue > (int)RenderQueue.GeometryLast) ||
                    (masked && queue == (int)RenderQueue.Geometry))
                    queue = (int)(transparent ? RenderQueue.Transparent : masked ? RenderQueue.AlphaTest : RenderQueue.Geometry);
                mat.renderQueue = queue;
            }

            string BindStarRail(ParsedMat pm)
            {
                var mat = pm.UnityMaterial;
                if (pm.ShaderClass == "character_stencil_mask")
                {
                    mat.SetFloat("_ColorMask", 0f);
                    mat.SetFloat("_ZWrite", 0f);
                    return pm.BlendMode;
                }
                if (pm.GameShader.EndsWith("/CharacterEyeShadow", StringComparison.Ordinal) &&
                    pm.Vectors.TryGetValue("_EyeShadowColor", out var eye))
                {
                    mat.SetColor("_Color", eye);
                    mat.SetFloat("_ShadowOverlay", 1f);
                    return "Transparent";
                }
                if (pm.Floats.TryGetValue("_AlphaTestThreshold", out var cutoff) || pm.Floats.TryGetValue("_AlphaCutoff", out cutoff))
                    pm.AlphaCutoff = cutoff;
                if (pm.Floats.TryGetValue("_Opaqueness", out var opacity) || pm.Floats.TryGetValue("_Alpha", out opacity))
                    mat.SetFloat("_Opacity", Mathf.Clamp01(opacity));
                if (pm.Vectors.TryGetValue("_Color", out var tint) || pm.Vectors.TryGetValue("_MainColor", out tint))
                    mat.SetColor("_Color", tint);
                if (pm.Vectors.TryGetValue("_BackColor", out var back)) mat.SetColor("_BackColor", back);
                if (pm.Vectors.TryGetValue("_ShadowColor", out var shade) || pm.Vectors.TryGetValue("_DarkColor", out shade))
                    mat.SetColor("_ShadowColor", shade);
                if (pm.Floats.TryGetValue("_ShadowThreshold", out var width)) mat.SetFloat("_HalfWidth", Mathf.Max(0f, width));
                if (pm.Floats.TryGetValue("_ShadowRamp", out var step)) mat.SetFloat("_Threshold", Mathf.Clamp01(step));
                if (pm.ShaderClass == "character_face" && pm.Textures.TryGetValue("_FaceMap", out var face))
                    mat.SetTexture("_EyeMask", Texture(face.File, linear: true));

                if (pm.Textures.TryGetValue("_DiffuseRampMultiTex", out var ramp) || pm.Textures.TryGetValue("_DiffuseRampTex", out ramp))
                {
                    var lut = Texture(ramp.File, !ramp.Srgb);
                    mat.SetTexture("_Ramp", lut);
                    mat.SetFloat("_RampStrength", 1f);
                    mat.SetFloat("_RampBands", Mathf.Max(1, lut.height / 2));
                    if (pm.Textures.TryGetValue("_LightMap", out var light))
                        mat.SetTexture("_LightMap", Texture(light.File, linear: true));
                }
                return pm.BlendMode;
            }

            void BindWuWa(ParsedMat pm)
            {
                var mat = pm.UnityMaterial;
                if (pm.Vectors.TryGetValue("BaseColorTint", out var tint) || pm.Vectors.TryGetValue("BaseColor", out tint))
                    mat.SetColor("_Color", tint);
                if (pm.Floats.TryGetValue("OpacityIntensity", out var opacity) || pm.Floats.TryGetValue("Opacity", out opacity))
                    mat.SetFloat("_Opacity", Mathf.Max(0f, opacity));
                if (pm.ShaderClass == "character_eye") return;

                bool Enabled(string key) => pm.Switches.TryGetValue(key, out var on) && on;
                // WuWa UE4 hair materials can export ShadowProcess up to 0.9 expecting an unexported
                // hair-shadow bias map; clamping prevents artificial spotlight blobs on top of the head.
                if (pm.Floats.TryGetValue("ShadowProcess", out var step))
                    mat.SetFloat("_Threshold", pm.ShaderClass == "character_hair" ? Mathf.Clamp(step, 0.25f, 0.60f) : Mathf.Clamp(step, 0.15f, 0.72f));
                if (pm.Floats.TryGetValue("ShadowWidth", out var width))
                    mat.SetFloat("_HalfWidth", pm.ShaderClass == "character_hair" ? Mathf.Max(0.08f, width) : Mathf.Max(0.02f, width));
                if (Enabled("UseExtraShadowColor") && pm.Vectors.TryGetValue("ExtraShadowColor", out var extra))
                    mat.SetColor("_ShadowColor", extra);
                else if (pm.Vectors.TryGetValue("ShadowColor", out var shade))
                    mat.SetColor("_ShadowColor", shade);

                if (!Enabled("UseRampColor") || (Enabled("UseOnlySkinRampColor") && pm.ShaderClass != "character_face") ||
                    !pm.Textures.TryGetValue("Ramp", out var ramp) || !pm.Floats.TryGetValue("RampInt", out var strength) || strength <= 0f ||
                    !(pm.Floats.TryGetValue("Param", out var band) || pm.Floats.TryGetValue("RampIndex", out band)))
                    return;

                mat.SetTexture("_Ramp", Texture(ramp.File, !ramp.Srgb));
                mat.SetFloat("_RampRow", 1f - (Mathf.Clamp(Mathf.Floor(band + 0.5f), 0f, 4f) + 0.5f) / 5f);
                mat.SetFloat("_RampStrength", strength);
                if (pm.Floats.TryGetValue("RampPosition", out var position))
                    mat.SetFloat("_RampOffset", position - 0.5f);
            }

            void BindSilverPalace(ParsedMat pm)
            {
                var mat = pm.UnityMaterial;
                if (pm.Vectors.TryGetValue("BaseMap Color", out var tint)) mat.SetColor("_Color", tint);
                if (pm.Vectors.TryGetValue("BaseMap Color_Backface", out var back)) mat.SetColor("_BackColor", back);
                string opacityKey = pm.BlendMode == "BLEND_Masked" ? "Opacity Masked Value" : "Opacity Translucent Value";
                if (pm.Floats.TryGetValue("Opacity", out var opacity) || pm.Floats.TryGetValue(opacityKey, out opacity))
                    mat.SetFloat("_Opacity", Mathf.Clamp01(opacity));

                if (pm.ShaderClass == "character_eye" && pm.BlendMode == "BLEND_Translucent" &&
                    pm.Textures.TryGetValue("MatcapMap", out var gloss))
                {
                    mat.SetTexture("_BaseMap", Texture(gloss.File, !gloss.Srgb));
                    mat.SetFloat("_ViewUV", 1f);
                    if (pm.Vectors.TryGetValue("Matcap Color", out var color)) mat.SetColor("_Color", color);
                    if (pm.Floats.TryGetValue("Matcap Intensity Light", out var intensity)) mat.SetFloat("_Intensity", intensity);
                }
                if (pm.Floats.TryGetValue("DividingLine Offset", out var step)) mat.SetFloat("_Threshold", step);
                if (pm.Floats.TryGetValue("DividingLine Width", out var width) ||
                    pm.Floats.TryGetValue("DividingLine Width Hard", out width) ||
                    pm.Floats.TryGetValue("DividingLine Smooth", out width))
                    mat.SetFloat("_HalfWidth", Mathf.Max(0f, width) * 0.5f);
                if (pm.Floats.TryGetValue("Shadow Intensity", out var strength))
                    mat.SetFloat("_Shadows", Mathf.Clamp01(strength));
                if (pm.Vectors.TryGetValue("ShadowMap Color", out var shade) && shade.w > 0f)
                    mat.SetColor("_ShadowColor", shade);
            }

            Texture2D Texture(string file, bool linear)
            {
                string key = linear ? "linear:" + file : file;
                if (textures.TryGetValue(key, out var cached)) return cached;
                Check(textures.Count < 160, "texture count");
                if (!rawPngs.TryGetValue(file, out var data))
                {
                    Check(rawPngs.Count < 128, "PNG file count");
                    data = Read(file, 16 << 20);
                    rawPngs.Add(file, data);
                }
                uint Big(int p) => (uint)(data[p] << 24 | data[p + 1] << 16 | data[p + 2] << 8 | data[p + 3]);
                Check(data.Length >= 57 && Big(0) == 0x89504e47 && Big(4) == 0x0d0a1a0a && Big(8) == 13 && Big(12) == 0x49484452, "PNG header");
                uint w = Big(16), h = Big(20);
                Check(w > 0 && h > 0 && w <= 16384 && h <= 16384 && w * h <= 16777216 && w * h <= pixelsLeft &&
                    data[24] == 8 && (data[25] == 0 || data[25] == 6) && data[26] == 0 && data[27] == 0 && data[28] == 0, "PNG layout");
                pixelsLeft -= (int)(w * h);
                bool image = false, end = false;
                for (int p = 33, n = 0; p <= data.Length - 12 && n < 8192; n++)
                {
                    uint size = Big(p), chunk = Big(p + 4);
                    Check(size <= data.Length - p - 12, "PNG length");
                    p += 12 + (int)size;
                    if (chunk == 0x49444154) image = true; // IDAT
                    else if (chunk == 0x49454e44) { end = image && size == 0 && p == data.Length; break; }
                    else Check(chunk == 0x73424954 && size <= 4 && n == 0, "PNG chunk"); // sBIT
                }
                Check(end, "PNG end");
                var tex = assets.Own(new Texture2D(2, 2, TextureFormat.RGBA32, true, linear));
                tex.name = Path.GetFileNameWithoutExtension(file);
                Check(tex.LoadImage(data, true) && tex.width == w && tex.height == h, "PNG data");
                textures.Add(key, tex);
                return tex;
            }

            void Part(Transform root, XElement e, int index)
            {
                string file = $"meshes/{index}.bin";
                Check(Text(e, "binFile") == file, "mesh path");
                var subs = Items(e.Element("submeshes"), 1, 64);
                using var stream = new MemoryStream(Read(file, 32 << 20), false);
                using var r = new BinaryReader(stream, Utf8);
                Check(r.ReadUInt32() == 0x4c444d47 && r.ReadUInt32() == 1, "mesh signature");
                int v = r.ReadInt32(), count = r.ReadInt32(), uv = r.ReadInt32();
                uint flags = r.ReadUInt32();
                int shapes = r.ReadInt32();
                Check(r.ReadInt32() == 0 && flags <= 15 && v > 0 && v <= verticesLeft && count > 0 && count <= indicesLeft && count % 3 == 0 &&
                    uv >= 1 && uv <= 4 && shapes >= 0 && shapes <= 256 && shapes <= shapesLeft && v * shapes <= shapeVerticesLeft, "mesh counts");
                verticesLeft -= v;
                indicesLeft -= count;
                shapesLeft -= shapes;
                shapeVerticesLeft -= v * shapes;
                bool normals = (flags & 1) != 0, tangents = (flags & 2) != 0, colors = (flags & 4) != 0, skin = (flags & 8) != 0;
                Check((int?)e.Element("vertexCount") == v && ((int?)e.Element("indexCount") ?? count) == count && (int?)e.Element("uvChannels") == uv &&
                    (bool?)e.Element("hasSkin") == skin && ((bool?)e.Element("hasNormals") ?? false) == normals &&
                    ((bool?)e.Element("hasTangents") ?? false) == tangents && ((bool?)e.Element("hasColors") ?? false) == colors, "mesh metadata");
                int rootIndex = (int?)e.Element("rootBoneIndex") ?? -1;
                Check(!skin || (uint)rootIndex < bones.Length, "skin root");
                var frames = Items(e.Element("blendShapes"), shapes, shapes);
                int stride = 12 + (normals ? 12 : 0) + (tangents ? 16 : 0) + uv * 8 + (colors ? 4 : 0) + (skin ? 24 : 0);
                Check(stream.Length >= 32 + stride * v + count * 4, "mesh length");
                var mesh = assets.Own(new Mesh());
                mesh.name = Name(e);
                if (v > 65535) mesh.indexFormat = IndexFormat.UInt32;
                Vector3[] Vectors()
                {
                    var a = new Vector3[v];
                    for (int i = 0; i < v; i++) a[i] = Vector(r);
                    return a;
                }
                mesh.vertices = Vectors();
                if (normals) mesh.normals = Vectors();
                if (tangents)
                {
                    var a = new Vector4[v];
                    for (int i = 0; i < v; i++) a[i] = new Vector4(Scalar(r), Scalar(r), Scalar(r), Scalar(r));
                    mesh.tangents = a;
                }
                for (int channel = 0; channel < uv; channel++)
                {
                    var a = new Vector2[v];
                    for (int i = 0; i < v; i++) a[i] = new Vector2(Scalar(r), Scalar(r));
                    mesh.SetUVs(channel, a);
                }
                if (colors)
                {
                    var a = new Color32[v];
                    for (int i = 0; i < v; i++) a[i] = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
                    mesh.colors32 = a;
                }
                if (skin)
                {
                    mesh.bindposes = poses;
                    mesh.boneWeights = Weights(r, v);
                }
                var indices = new int[count];
                for (int i = 0; i < count; i++) Check((uint)(indices[i] = r.ReadInt32()) < v, "triangle vertex");
                var mats = new Material[subs.Length];
                mesh.subMeshCount = subs.Length;
                int offset = 0;
                for (int i = 0; i < subs.Length; i++)
                {
                    int n = (int?)subs[i].Element("indexCount") ?? 0;
                    int m = (int?)subs[i].Element("materialIndex") ?? -1;
                    Check((uint)m < materials.Length && (int?)subs[i].Element("indexOffset") == offset && n > 0 && n % 3 == 0 && n <= count - offset, "submesh");
                    mats[i] = materials[m];
                    mesh.SetTriangles(indices, offset, n, i, false);
                    offset += n;
                }
                Check(offset == count, "index coverage");
                if (!normals) mesh.RecalculateNormals();
                if (!tangents) mesh.RecalculateTangents();
                if (shapes > 0) Shapes(r, mesh, frames, v);
                Check(stream.Position == stream.Length, "trailing mesh bytes");
                mesh.RecalculateBounds();
                var part = Child(root, mesh.name).gameObject;
                if (skin || shapes > 0)
                {
                    var renderer = part.AddComponent<SkinnedMeshRenderer>();
                    renderer.sharedMesh = mesh;
                    if (skin)
                    {
                        renderer.bones = bones;
                        renderer.rootBone = bones[rootIndex];
                    }
                    renderer.sharedMaterials = mats;
                    renderer.updateWhenOffscreen = true;
                }
                else
                {
                    part.AddComponent<MeshFilter>().sharedMesh = mesh;
                    part.AddComponent<MeshRenderer>().sharedMaterials = mats;
                }
            }

            static float Scalar(BinaryReader r)
            {
                float f = r.ReadSingle();
                Check(Math.Abs(f) <= 100000, "vertex component");
                return f;
            }

            static Vector3 Vector(BinaryReader r) => new Vector3(Scalar(r), Scalar(r), Scalar(r));

            BoneWeight[] Weights(BinaryReader r, int count)
            {
                int Index()
                {
                    int n = r.ReadUInt16();
                    Check(n < bones.Length, "bone index");
                    return n;
                }
                float Weight()
                {
                    float w = r.ReadSingle();
                    Check(w >= 0 && w <= 1, "bone weight");
                    return w;
                }
                var a = new BoneWeight[count];
                for (int i = 0; i < count; i++)
                    a[i] = new BoneWeight { boneIndex0 = Index(), boneIndex1 = Index(), boneIndex2 = Index(), boneIndex3 = Index() };
                for (int i = 0; i < count; i++)
                {
                    ref var b = ref a[i];
                    b.weight0 = Weight(); b.weight1 = Weight(); b.weight2 = Weight(); b.weight3 = Weight();
                    Check(Math.Abs(b.weight0 + b.weight1 + b.weight2 + b.weight3 - 1) < .001f, "weight sum");
                }
                return a;
            }

            void Shapes(BinaryReader r, Mesh mesh, XElement[] frames, int v)
            {
                var pos = new Vector3[v];
                var normal = new Vector3[v];
                var names = new HashSet<string>(StringComparer.Ordinal);
                var stream = r.BaseStream;
                foreach (var frame in frames)
                {
                    long start = stream.Position;
                    int length = r.ReadInt32();
                    Check(length > 0 && length <= 512, "shape name length");
                    string name = Utf8.GetString(r.ReadBytes(length));
                    int n = r.ReadInt32();
                    // Unity writers point at the name prefix; Unreal writers point at the first delta.
                    long offset = game == "starrail" || game == "zzz" || game == "genshin" ? start : stream.Position;
                    Check(name == Name(frame) && names.Add(name) && n >= 0 && n <= v && n <= deltasLeft &&
                        (int?)frame.Element("deltaCount") == n && (long?)frame.Element("deltaOffset") == offset &&
                        n * 28 <= stream.Length - stream.Position, "shape data");
                    deltasLeft -= n;
                    Array.Clear(pos, 0, v);
                    Array.Clear(normal, 0, v);
                    for (int k = 0; k < n; k++)
                    {
                        int vertex = r.ReadInt32();
                        Check((uint)vertex < v, "shape vertex");
                        pos[vertex] = Vector(r);
                        normal[vertex] = Vector(r);
                    }
                    mesh.AddBlendShapeFrame(name, 100, pos, normal, null);
                }
            }
        }
    }
}
