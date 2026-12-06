# Decode playbook — every CGSS asset category, offline

Self-contained recipe book for decoding **every asset category** of
**THE iDOLM@STER CINDERELLA GIRLS Starlight Stage** (`jp.co.bandainamcoent.BNEI0242`,
Unity 2022 arm64 on x86_64 MuMu) from a local dump, with no device attached.
Written for a fresh session: every command is copy-paste-able from the repo root
(`C:\Users\Lenovo\Downloads\idolMaster`) and was verified against the real data.
Background on the cache container itself: [asset-cache.md](asset-cache.md);
tool CLI reference: [scripts.md](scripts.md); cysp format: [cysp.md](cysp.md).

## 0. Prerequisites

* Python 3 with `lz4`, `UnityPy` (1.25.0), `pillow` — `pip install lz4 UnityPy pillow`.
  Always run repo scripts with `python -I` (isolated mode).
* SQLite is built into Python (`sqlite3`).
* `capstone` is installed (for any arm64 disassembly of `libil2cpp.so`).
* External downloads (not in this repo — grab once, use offline):
  * **vgmstream** (`test.exe` / `vgmstream123`) — ACB/HCA audio → WAV.
  * **AssetStudioMod** (GUI or `AssetStudioModCLI`) — meshes/skins/animations → FBX/glTF.
  * **VGMToolbox** or any CRI `.usm` demuxer — Sofdec movies.
  * **spirv-cross** — only if you want compiled shader blobs back to GLSL/HLSL.
* Local artifacts (already in the repo):
  * `work/device/cache/manifest.db` — 220,866 asset names (`name, hash, attr, category, size, decrypt_key`),
    categories `every | common | tutorial_g1..g3`. `hash` = md5 of the *cached* file.
  * `work/assets/` — 2.6 GB of unpacked bundles with real names (only ~3.4 % of the manifest was
    cached at dump time; force-download the rest in-game, see [download-and-dump.md](download-and-dump.md)).
  * `work/dump/dump.cs` (21,891 types) + `index.json` — Il2CppDumper output.
  * `work/lib/lib/arm64-v8a/libil2cpp.so` (141 MB) and
    `work/metadata/assets/bin/Data/Managed/Metadata/global-metadata.dat` (29 MB, metadata v31).
    arm64 RVA → file offset = **RVA − 0x4000** (dump.cs prints both).

## 1. Pipeline at a glance

```
device cache files  ──unpack_cache.py──►  work/assets/<category>/<name>.unity3d   (LZ4 -> UnityFS)
 (16B hdr + LZ4)          (md5 join)  ──►  work/assets/_raw/{b,l,r,s,v}/name.acb   (CRI audio, copied)
                                      ──►  work/assets/_raw/*.bin                  (SQLite .bdb, copied)
work/assets/*.unity3d ──export_assets.py──►  work/export/textures/*.png, text/*, skel/
        .cysp (in text/) ──cysp2skel.py──►   work/export/skel/*.skel  (+ atlas + png = spine rig)
```

No layer is *encrypted* — the cache header is compression only, bundles are stock UnityFS,
audio/DB are stock CRI/SQLite. `manifests.decrypt_key` is the literal text `'null'` on every row.

## 2. Master table: category → container → decode → status

Counts are manifest rows (220,866 total). Status: **DONE** = tool in repo + verified;
**RECIPE** = documented path with an external tool; **UNKNOWN** = needs RE (recipe given).

| # | manifest name pattern | content | container | decode | output | status |
|---|---|---|---|---|---|---|
| 1 | `card_*_l/_m/_s/_xl/_sm`, `card_bg_*`, `emblem_*`, `banner_bnr_*`, `jacket_*`, `stamp_*`, `item_*`, `bg_c#` | card/CD/emblem/banner art, stamps | UnityFS | `tools/export_assets.py` | PNG | DONE |
| 2 | `chara_#_#_base`, `chara_#_#_face_#` (13 k rows) | 2D character textures/parts | UnityFS | `tools/export_assets.py` | PNG | DONE |
| 3 | `story_thumbnail_#`, `story_title_#`, `gachaselect_#`, `skill_#`, `room_icon_#`, `room_thumbnail_#` | UI art | UnityFS | `tools/export_assets.py` | PNG | DONE |
| 4 | `card_spine_XXXXXX.unity3d` | 2D card spine: `SPC*.atlas` TextAsset + Texture2D + 2 Spine MonoBehaviours | UnityFS | export_assets + see 4.4 | atlas + PNG (+ skeleton, see note) | DONE (skeleton asset not in cached bundles) |
| 5 | `room_spine_common`, `room_spine_anim_spcate*`, `room_spine_item_*` (5.2 k) | room/bus Spine skeletons + animation packs as `.cysp` TextAssets | UnityFS | `tools/export_assets.py` → `tools/cysp2skel.py` | .skel/.atlas/.png | DONE |
| 6 | `live_dresspetit_#_#`, `spine_dresspetit_#_#`, `spine_loginbonus_dress_*` | chibi/dress spine variants | UnityFS | same as 5 | .skel | DONE (per cached files) |
| 7 | `story_storydata_#.unity3d` | story script blob: big-endian command rows, Base64 UTF-8 args with every 3rd byte inverted | UnityFS TextAsset | `StoryScript.cs` in the viewer / `tools/dump_story.py` | dialogue lines | DONE |
| 8 | `3d_md_body*`, `3d_tx_body*/head*` | 3D body mesh + skin + materials + shaders | UnityFS | AssetStudioMod → FBX; UnityPy for listing | FBX + PNG | RECIPE |
| 9 | `3d_chara_head_#_#`, `3d_chara_body_#` | head/body rig, 58 face AnimationClips, Avatar | UnityFS | AssetStudioMod → FBX | FBX + clips | RECIPE |
| 10 | `3d_stage_#`, `3d_stage_#_hq/_variable`, `3d_props_*`, `3d_particle_*`, `3d_cabinet` | stage meshes/materials/ShaderParamController | UnityFS | AssetStudioMod or UnityPy | FBX/glTF | RECIPE |
| 11 | `3d_cutt_<Show>`, `3d_cutt_<Show>_[solo/grand/ap]` | show choreography/cut bundle (not yet cached) | UnityFS | AssetStudioMod (AnimationClips) | clips | RECIPE |
| 12 | `3d_cutt_ac_camera_####` | camera choreography: AnimatorController + clip `Take 001` | UnityFS | UnityPy read / AssetStudioMod | clip | RECIPE |
| 13 | `3d_cutt_an_chr_son#_#_legacy`, `..._pose_ch#_legacy`, `..._ch#_legacy` | one legacy AnimationClip per bundle (chara motion) | UnityFS | UnityPy read / AssetStudioMod | clip | RECIPE |
| 14 | `3d_cyalume_m#` | cyalume (penlight) 3D assets | UnityFS | export_assets / AssetStudioMod | PNG/FBX | RECIPE |
| 15 | `3d_uvm_uv_movie_*`, `vr_live_uv_movie_*` | UV flipbook "movie": JSON `FrameInfo` TextAsset + Texture2D sheet | UnityFS | export_assets (text+PNG) | JSON + PNG | DONE |
| 16 | `3d_live.unity3d` | `3d_live_data` CSV = per-song show assembly table (611 rows) | UnityFS TextAsset | any CSV reader | CSV | DONE |
| 17 | `3d_chara_data.unity3d` | `3d_chara_data` CSV = facial/motion mapping (704 rows) | UnityFS TextAsset | any CSV reader | CSV | DONE |
| 18 | `live_*` misc (`live_cutin_*`, `live_bg#d_*`, `live_formation_*`, `live_lyrics_images_m#`, atlas_*) | 2D live UI/BG/lyrics | UnityFS | `tools/export_assets.py` | PNG | DONE |
| 19 | `vr_*` (1,242), `gallery_*` (1,234), `paper_idol_*`, `anime_fl_*`, `atlas_scene_*` | VR/gallery/paper-doll/flash-anim UI assets | UnityFS | `tools/export_assets.py` (+ 5 for spines) | PNG/skel | DONE/RECIPE |
| 20 | `l/song_####.acb`, `l/song_####[_another/_call/_se/_collab].acb`, `l/song_#_part/*.acb|.awb` | songs, inst stems, solo VO | CRI ACB/AWB | vgmstream | WAV | RECIPE |
| 21 | `b/bgm_*.acb`, `s/se_*.acb`, `r/se_*.acb` | BGM / SE | CRI ACB | vgmstream | WAV | RECIPE |
| 22 | `v/card_#.acb` (2,687), `v/chara_*.acb`, `v/event_*.acb`, `v/sp_login_*.acb`, `v/voice_*.acb` | voice banks | CRI ACB/AWB | vgmstream | WAV | RECIPE |
| 23 | `c/story_#.acb` (4,145) | story voice + character sound | CRI ACB | vgmstream | WAV | RECIPE |
| 24 | `m/AnivCount/###/movie_####.usm` (+`_alt`), `m/bgm_anivcount_###_movie_###.acb` | anniversary MV movies | CRI Sofdec USM (plain file, no bundle) | usm demuxer (4.9) | mp4/h264 | RECIPE |
| 25 | `m/live/high/2drich####.usm` (75), `m/live/high/movie####.usm` (8) | 2D-rich live movies | CRI Sofdec USM | usm demuxer | mp4 | RECIPE |
| 26 | `musicscores_m###.bdb` | note charts (5 diffs), lyrics, cyalume, 2D-chara motion CSVs | **SQLite** `blobs(name,data)` | python sqlite3 | CSVs | DONE |
| 27 | `master_*.bdb` (~90 tables) + 116 MB aggregated master DB (no manifest row) | all game master data | SQLite | python sqlite3 | rows | DONE |
| 28 | `LocalData.db` (device, `/data/data/.../files/d`) | save data | SQLite; `save_key`/`save_value` BLOBs AES-encrypted | see 4.12 | JSON | RECIPE (key hunt) |
| 29 | any unknown blob | — | sniff (see 8) | — | — | triage recipe |

## 3. Getting assets (cache → named bundles)

```bash
# unpack the whole pulled cache (docs/asset-cache.md container: u32 100 | raw | comp | method=1 + LZ4)
python -I tools/unpack_cache.py work/device/cache/raw work/assets \
       --manifest work/device/cache/manifest.db
# single file (also verifies UnityFS)
python -I tools/decrypt.py work/device/cache/raw/a/00096fa0… out.unity3d
```

Find what to pull by name (read-only):

```bash
python -I -c "import sqlite3; c=sqlite3.connect('work/device/cache/manifest.db'); \
print(c.execute(\"select name from manifests where name like '%live%' limit 20\").fetchall())"
```

Device filenames are 40-hex sha1-shaped; the join is **md5(cached file) == manifests.hash**
(verified on 7,570/7,570 bundles). Bulk-download the remaining ~40 GB in-game once
([download-and-dump.md](download-and-dump.md)); afterwards re-run `unpack_cache.py`.

## 4. Per-category sections

### 4.1 List the objects in any bundle (always start here)

```bash
python -I -c "
import UnityPy, collections, sys
env = UnityPy.load(sys.argv[1])
print(dict(collections.Counter(o.type.name for o in env.objects)))
" work/assets/every/3d_stage_3025.unity3d
```

Verified contents of representative bundles:

* `3d_md_body0001_0_0_0_hq` → `Mesh`(M_Body, 5,684 verts, 1 submesh), `SkinnedMeshRenderer`,
  `Avatar`, `Animator`, `Material`(mt_body0001_hq), 3× `Shader`, 108 GameObjects/Transforms.
* `3d_chara_head_0101` → 2 `Mesh`, `SkinnedMeshRenderer`×2, `Avatar`, `Animator`+`AnimatorController`,
  **58 face AnimationClips** (`an_chr0101_face00_eyeR_halfDeep` style), 2 Texture2D, 5 Shader.
* `3d_stage_3025` → 37 `Mesh` + `MeshRenderer`/`MeshFilter`, 15 `Material`, 8 `Shader`,
  MonoScripts `StageController`, `ShaderParamController`, `RendererController`.
* `card_spine_100002` → TextAsset `SPC100002.atlas` + Texture2D + 2 MonoBehaviours
  (`SPC100002_SkeletonData`, `SPC100002_Atlas`).
* `room_spine_common` → TextAssets `SPSkeletonN.cysp`, `SPSkeletonS.cysp`;
  `room_spine_anim_spcate0008` → `SPCate0008N.cysp` + `SPCate0008S.cysp`.

Release builds strip MonoBeh typetrees: `obj.read()` gives little; use `obj.get_raw_data()`
for the raw field bytes, and identify the script via the bundle's `MonoScript` objects.

### 4.2 Textures / sprites / card art (categories 1-3, 18)

```bash
python -I tools/export_assets.py work/assets work/export        # everything, dedup by name
python -I tools/export_assets.py work/assets/every/card_100001_l.unity3d out_single
```

Output `work/export/textures/<m_Name>.png`. ASTC/ETC2/PVRTC decode is handled by UnityPy.
Missing textures referenced by materials usually live in a *sibling* bundle
(`3d_tx_body*_hq`, `3d_uvm_texture`, …) — check that bundle, not the model bundle.

### 4.3 TextAssets / data CSVs

`tools/export_assets.py` writes them verbatim to `work/export/text/` (note: no extension is
added; UnityPy hands back `m_Script` as a surrogateescape str, the exporter re-encodes byte-safe).
Known CSV payloads already exported:

* `3d_live_data` — the per-song 3D live assembly table. Header:
  `id, debug_music_data_id, cutt, bg, delay, autolip, camera, chara_motion, post_effect,
  uvmovie00..15, live_light_cap, live_bottom_m/s, Image0x, MirrorScanMat00..07,
  CharaMotionNum, OverrideMotionNum, CharaHeightMotionNum, MobCyalume3DResourceID, MobCyalume3DMotionID`.
  Row 1 = music 1001 → `Cutt_oneshin`, bg `4032`, camera `camera_1001`, motion
  `an_chr_son1001_01_legacy`, uvmovies `uv_movie_4000_008` etc. Every column value is itself an
  asset name — this is the index that turns a `music_id` into a bundle list (see 5).
* `3d_chara_data` — `data_type,data0..data7` rows ("Cheek",101,…): facial/motion mapping per chara id.

### 4.4 2D spines — card, room, dresspetit (categories 4-6)

Container format is fully reversed — see [cysp.md](cysp.md): magic `cysp`, u32 count at 0x0C,
table at 0x20 = count×32-byte records (u64 start,size,flag,pad; record flag=0 = skeleton blob,
flag=1 = animation chunk), payload at 0x20+count*32, chunks contiguous (sizes authoritative).

```bash
python -I tools/export_assets.py work/assets work/export          # gets *.cysp + *.atlas into text/
python -I tools/cysp2skel.py work/export/text -o work/export/skel # merges anim packs onto skeletons
python -I tools/cysp2skel.py <file.cysp> -o outdir [--no-merge] [--raw]
```

* `.skel` output = skeleton blob + varint(nAnimations) + chunks → standard Spine **2.1.27C** binary.
* Pair with `<name>.atlas` (plain text, in `work/export/text/`) and the matching PNG
  (in `work/export/textures/`); preview all three by dropping them on `preview/index.html`.
* Windows drag & drop: `DRAG_DROP_convert.bat` (calls `tools/drop_convert.py`, writes `.skel`
  next to each `.cysp`).
* **Card spines**: `card_spine_XXXXXX.unity3d` ships the atlas (`SPCXXXXXX.atlas`) + texture +
  `SPCXXXXXX_SkeletonData/_Atlas` MonoBehaviours, but the skeleton TextAsset itself was **not**
  present in the 2026-11-05 cache (the SkeletonDataAsset's PPtr likely points to an external /
  not-yet-downloaded file). After the bulk download, re-scan TextAssets for the `cysp` magic
  (one-liner below) and route any hit through `cysp2skel.py`:

```bash
python -I -c "
import UnityPy, glob
for f in glob.glob('work/assets/**/*.unity3d', recursive=True):
    for o in UnityPy.load(f).objects:
        if o.type.name == 'TextAsset':
            b = o.read(check_read=False).m_Script
            if isinstance(b, str): b = b.encode('utf-8','surrogateescape')
            if b[:4] == b'cysp': print(f, o.read().m_Name)
"
```

### 4.5 3D characters and stages (categories 8-10, 14)

Recommended path — **AssetStudioMod** (external):

```bash
# GUI: File > Load folder = work/assets/every, filter type "Mesh, SkinnedMeshRenderer, AnimationClip",
#      select model GameObjects, Export > Model (.fbx) with "Export all UVs" and bones.
# CLI equivalent:
AssetStudioModCLI work/assets/every -t fbx -o work/export/fbx -g containerImagemeshAnimation
```

It resolves the bone hierarchy, skin weights, bindposes, blendshapes and AnimationClips into
one FBX; import into Blender/Unity with textures exported from 4.2. Manual notes:

* Body meshes live in `3d_md_body####_A_B_C[_hq].unity3d` (A/B/C = outfit/costume indices);
  head+face rig in `3d_chara_head_####[_hq]`; the shared skeleton/Avatar is inside the same bundle.
* `_hq` suffixes = high-poly/texture variants; `_variable` stage variants swap materials by rank.
* SkinnedMeshRenderer bones + Avatar are serialized per bundle, so single-bundle FBX export works.
* UnityPy can *list* meshes (`d.m_VertexData.m_VertexCount`, `m_SubMeshes`, `m_Skin` for weights,
  `m_Shapes` for blendshapes, `m_BindPose`) but has no ready mesh→FBX path — use it for triage,
  AssetStudioMod for output.

### 4.6 AnimationClips (categories 11-13)

* `3d_cutt_an_chr_son####_##_legacy` bundles contain exactly one **legacy** AnimationClip each
  (`m_Legacy`, `m_RotationCurves/m_PositionCurves/m_ScaleCurves/m_FloatCurves` all readable in
  UnityPy 1.25); `3d_cutt_ac_camera_####` = AnimatorController + clip `Take 001` (camera).
* `3d_cutt_<ShowName>*` bundles (one per show, e.g. `Cutt_oneshin`) hold the full cut/choreography
  set; `_solo/_grand/_grand_call/_ap` are formation variants. Not in the 11-05 cache — pull first.
* Export clips together with their rig via AssetStudioMod (FBX embeds them), or read curve data
  in UnityPy (`d.m_Name`, `d.m_SampleRate`, `d.m_PositionCurves`, …) and bake to BVH/JSON yourself.

### 4.7 Shaders and materials (all 3D categories)

Unity 2022 arm64 Android: bundles carry compiled `Shader` objects. What survives and what to do:

* **ShaderLab source is stripped** (`d.m_Script` is empty) but the **parsed form is fully
  readable**: name + every property. Verified: `Cygames/3DLive/Chara/CharaDefaultRich`
  exposes 23 props (`_MainTex`, `_ControlMap`, `_RimPower`, `_SpecTex`, `_bSpecular`,
  `KeywordEnum(Original, Accessory, Head, Object, Body)` `_TexturePack`, …).
  `d.compressedBlob` holds the compiled variant blobs (7.5 KB for that shader).
* **Material parameters are readable** — this is the practical goal; do not bother reconstructing
  the programs unless you need pixel-exact parity:

```bash
python -I -c "
import UnityPy
env = UnityPy.load('work/assets/every/3d_md_body0001_0_0_0_hq.unity3d')
for o in env.objects:
    if o.type.name == 'Shader':
        d = o.read(); pf = d.m_ParsedForm
        print('Shader', pf.m_Name, len(pf.m_PropInfo.m_Props), 'props')
    if o.type.name == 'Material':
        d = o.read(); sp = d.m_SavedProperties
        # UnityPy 1.25: every list element is a (name, value) tuple
        print('Material', d.m_Name, [n for n, t in sp.m_TexEnvs],
              [n for n, v in sp.m_Floats], [n for n, c in sp.m_Colors])
"
```

* If you need the programs: blob → detect GLES (GLSL) vs Vulkan (SPIR-V, magic `07 23 02 03`)
  → `spirv-cross <blob>.spv` for GLSL/HLSL. Adreno/Mali native blobs are not worth touching.
* Game-side shader machinery to grep in `work/dump/dump.cs`: `ShaderBank`, `ShaderLodManager`,
  `SharedShaderParam`, `ShaderParamObject`/`ShaderParamController` (global params, e.g. cyalume
  light state), `SpineShaderSelector`, and `GlobalShaderLightParameter`.

### 4.8 Audio — ACB/AWB/HCA (categories 20-23)

`.acb`/`.awb` are stock CRI AFS2 containers (`@UTF` magic); `unpack_cache.py` already copies them
to `work/assets/_raw/{b,l,r,s,v}/<name>.acb` (device cache dirs map to manifest names like
`l/song_1101.acb`). Decode:

```bash
vgmstream123 work/assets/_raw/l/song_1101.acb          # or: test.exe -o out.wav <file>
test.exe -o wav work/assets/_raw/v/card_1001001.acb
```

* AWB pairs (`l/song_#_part/*.acb` + `.awb`) — point vgmstream at the `.acb`; it finds the `.awb`
  next to it (keep them side by side).
* **HCA encryption**: the container is unencrypted, but cue HCA streams may still carry a cipher.
  Try plain vgmstream first. If output is noise, find the 64-bit key:
  1. scan `work/metadata/assets/bin/Data/Managed/Metadata/global-metadata.dat` string literals for
     candidate keys (properly parse the metadata header's string-literal table, not a raw grep), and
  2. memory-scan the running game (read-only works under Houdini, see 7) for the constant the game
     passes to CRI's decoder, and
  3. cross-check with the community-documented CGSS keys in the vgmstream/uta repos — always
     validate a candidate by decoding one known track and checking for sane waveforms.
* Clip names/durations can be listed without decoding via the ACB cue table
  (`mcp/idolmaster_mcp.py` has no ACB tool; use any acb parser, e.g. `pyacb`/cri-tools).
* **Verified, CGSS-specific:** `vgmstream-cli` r2168 decodes `l/song_1001.acb` directly
  (`CRI HCA`, 44.1 kHz stereo, 2:06.171, no key needed). Its CLI refuses a file without an
  extension, and cache files are extensionless hashes, so copy each to a temporary
  `song_<id>.acb` first — `tools/export_song_audio.py` does exactly that, then ffmpeg
  (`libvorbis`) compresses the WAV to `viewer/Data/audio/song_<id>.ogg` for the viewer.
  The viewer streams OGG at runtime; no CRI decoder ships with it.

### 4.9 Movies — `.usm` (categories 24-25)

Real manifest names (there is no `ulatek` pattern): `m/AnivCount/###/movie_####.usm` +
`movie_####_alt.usm` (201+201), `m/live/high/2drich####.usm` (75), `m/live/high/movie####.usm` (8);
each AnivCount movie also has `m/bgm_anivcount_###_movie_###.acb` (its own audio) and
`m/AnivCount/###` has no `.unity3d` — these are **raw files**, not bundles. Sniff before decoding:

```bash
python -I -c "print(open(r'work/device/cache/raw/…','rb').read(16))"   # expect b'CRID' + version
```

Decode with a CRI Sofdec demuxer (VGMToolbox "CRI SFV/SFA", `usmtool`, or `demux` tools from the
cri-tools family) → elementary h264 video + audio; demuxed audio is CRI HCA — see 4.8 for the key.
Movie bundles under `anime_fl_*` are ordinary UnityFS (Texture2D flipbook UI anims, export via 4.2).

### 4.10 UV movies — 3D flipbook video (category 15)

`3d_uvm_uv_movie_1000_003.unity3d` = TextAsset (JSON, 215 B) + Texture2D (512×512 sheet):

```json
{"FrameInfo":{"Count":60,"EndOffsetSec":0,"Fps":30,"IsLoop":true,"Size":{"x":0.1,"y":…}}}
```

The game scrolls UVs across the sheet on a live-stage quad (that's why there are 1,917+1,895
`_low` variants). Export both with `tools/export_assets.py`; rebuild the animation in Blender/Unity
by animating UV offset at the JSON's Fps for Count frames. The per-song assignment is in the
`uvmovie00..15` columns of `3d_live_data` (4.3).

### 4.11 Master DBs and music scores (categories 26-27)

`.bdb` is **plain SQLite** — verified on every cached one (15 musicscores `.bdb` landed in
`work/assets/_raw/*.bin`):

* `musicscores_m###.bdb` → single table `blobs(name TEXT PRIMARY KEY, data BLOB)`, each row one CSV:
  `musicscores/m101/m101_2dchara.csv` (2D-MV motion events: `time,MOT_*,seat/param`),
  `m101_lyrics.csv` (`time,lyrics,size`), `m101_cyalume.csv` (penlight patterns),
  `101_1.csv … 101_5.csv` (**note charts**, `id,sec,type,startPos,finishPos,status,sync,groupId`,
  one per difficulty).

```bash
python -I -c "
import sqlite3
db = sqlite3.connect('work/assets/_raw/1ed908ef2681cd6d6f50adaf5b732d5c.bin')  # musicscores_m101
for n,l in db.execute('select name,length(data) from blobs'): print(n,l)
print(db.execute(\"select data from blobs where name like '%/101_1.csv'\").fetchone()[0][:200])
"
```

* `master_*.bdb` (90+ manifest rows, per-table) use the same `blobs(name,data)` layout; the
  **aggregated master DB** (116 MB, `work/assets/_raw/b6edb9c1144262cb….bin`, no manifest row —
  it ships through a separate channel) is a normal SQLite with real tables
  (`card_data`, `card_grow`, `available_time_type`, …). Open both read-only with `sqlite3`.
* Loader classes for RE: `MasterDataManager` (TypeDefIndex 6777, `.bdb` constants),
  `StageAssetBundleName` (holds the canonical path formats: `MUSICSCORE = "musicscores_m{0:D3}.bdb"`,
  `MUSIC = "l/song_{0:D4}.acb"`, `MUSIC_ANOTHER/_CALL/_SE/_COLLAB`, `MUSIC_INST/_AWB/_INST_SOLO`, …).

### 4.12 LocalData.db — encrypted save (category 28)

Plain SQLite, 17 tables (`user_local_data`, `local_screen_data`, `live_option_local_data`,
`room_local_data`, `asset_hash_local_data`, …), each `save_key BLOB PRIMARY KEY, save_value BLOB`.
Both key and value are AES-encrypted (verified: both are high-entropy blobs).

* Cipher classes in `work/dump/dump.cs`: `AES256Crypt` (static `KEYSTR` field; `Encrypt(message, IVString)`
  RVA `0x5074DA8`, `Decrypt` RVA `0x5075448`, `.cctor` `0x5075B94`), `CryptAES`, `Cryptographer`,
  plus `CryptoBlobIO` / `generateKeyString` literals in metadata.
* Key hunt (no runtime call possible under Houdini — see 7):
  1. Parse global-metadata's string-literal table properly (header `stringLiteralOffset/Count`,
     `stringLiteralDataOffset` for metadata v31) and list 16/32-char printable candidates —
     `KEYSTR` is a C# string literal and must be in there.
  2. Test candidates offline: AES-256 (likely CBC, key from literal, IV from the same .cctor or
     a derived string) against a `user_local_data` row; success = readable JSON/plaintext.
  3. Fallback: attach frida (7) and **memory-scan the heap for plaintext** — decrypted values are
     JSON, so scan for `{"` patterns after the game loads the save; read-only scan is enough.
  4. Note `LocalDataBase` subclasses (`LocalOptionData`, `LocalAssetHashData`, …) name every
     save key for grep'ing in dump.cs.

### 4.13 Story data (category 7) — decoded

`story_storydata_4000001.unity3d` → TextAsset `storydata_4000001`, 6.8 KB. The
head `00 00 00 00 00 1c ae 32 46 85 64 43 bd …` is row 0, not a header:

```
file := row*
row  := u16be commandId  arg*  u32be 0
arg  := u32be length  payload[length]
text := utf8(base64(invertEveryThird(payload)))   # payload[i] ^= 0xFF for i % 3 == 0
```

No magic, no offsets, no key. The first argument inverts to
`Q2FzdCBhIHNwZWxsIG9uIG1lICE=` → `Cast a spell on me !`; the next row's
`00 07 00 00 00 08 b2 7a 41 87 4d 51 c2 3d` inverts to `MzAxMQ==` → `3011`.
Dialogue uses a literal `\n` for line breaks; replace it after decoding.
Command id 8 carries `[speaker, text]`, id 1 carries narration; other ids carry
numbers, paths and stage names, which are not dialogue.

Parser in the game: `Story.Data.Parser` (TypeDefIndex 3046,
`E:\IdolMaster\dump_kit\CGSS\dump.cs:121332-121424`, methods at RVA
`0x4DB1E3C` `ConvertBinaryToCommandList`, `0x4DB1ED4` `Deserialize`,
`0x4DB31B4` `SplitCommandByteRow`, `0x4DB36C4` `ConvertStringArgs`,
`0x4DB43F4` `BitInverse`). The earlier note pointing at TypeDefIndex 2435 was
the wrong type.

Verified on 9 TextAssets / 2,428 rows with byte-exact consumption (zero slack),
including the cache bundle `story_storydata_1000001.unity3d` (49,432-byte
TextAsset, 1,856 rows). Use `tools/dump_story.py` offline or the viewer's
`--story <id> --stories` mode.

### 4.14 IL2CPP — dump.cs, RVAs, metadata

* `work/dump/dump.cs` (21,891 types) + `work/dump/index.json`; regenerate with
  `tools/Il2CppDumper` (`force` flag in the MCP `dump_il2cpp` tool).
* Query helpers (offline): `find_types/get_type/get_fields/get_methods/find_members` on the
  **Idolmaster MCP**, or grep dump.cs directly — good starting greps:
  `grep -nE "class (LiveTimeline|MusicDataItem|MasterDataManager|StageAssetBundleName)" work/dump/dump.cs`.
* arm64: `VA = base + RVA`, file offset `= RVA − 0x4000`; disassemble with capstone:
  `python -I -c "import capstone"` works. `global-metadata.dat` at
  `work/metadata/assets/bin/Data/Managed/Metadata/global-metadata.dat`.

## 5. Live show reconstruction pipeline (music_id → everything)

The game's own assembly table is the exported CSV `3d_live_data` (4.3). For a `music_id`:

1. Find the row: `id` maps to songs in the `master_live` / `music` master tables
   (`3d_live_data.debug_music_data_id` is the music id, e.g. 1001).
2. Pull/decode each column:
   * `cutt` → `3d_cutt_<Name>.unity3d` (+ `_solo/_grand/_ap` variants) — choreography/cut clips;
   * `camera` → `3d_cutt_ac_camera_<music>.unity3d` — camera AnimatorController;
   * `chara_motion` → `3d_cutt_an_chr_son<music>_<n>_legacy.unity3d` — per-member dance clips;
   * `bg` → `3d_stage_<bg>.unity3d` (+ `_hq`), plus `3d_props_*`, `3d_particle_*`;
   * `uvmovie00..15` → `3d_uvm_uv_movie_<n>.unity3d` (JSON + flipbook sheet);
   * `live_bottom_m/s`, `live_light_cap`, `Image0x`, `MirrorScanMat0x` → extra stage/mirror parts;
   * `3d_cyalume_m<music>` → penlight 3D assets; `m<music>_cyalume.csv` (from the .bdb) = patterns;
   * audio → `l/song_<music>.acb` (+ `_part/` stems), `s/se_live_*.acb`.
3. Members/outfits: card ids from the master DB → `3d_md_body####_*` / `3d_chara_head_####` /
   `3d_tx_body*_hq` textures. Facial mapping: `3d_chara_data` CSV (4.3).
4. Timeline channels the game itself uses (how to re-assemble): enum `LiveTimelineKeyDataType`
   (dump.cs, TypeDefIndex 19980) — CameraPos/LookAt/Fov/Roll, CharaMotionSequecne, BgColor1-2,
   LipSync, PostEffect, FacialFace/Mouth/Eye/EyeTrack, CharaCySpring, FormationOffset,
   TextureAnimation, Props(+Attach), VolumeLight, HdrBloom, PostFilm, Particle(Group) — mirrored by
   the `LiveTimelineKey<X>Data` classes. `LiveTimelineControl` (TypeDefIndex 20282) is the player.
5. 2D MV path instead of 3D: `m<###>/m###_<difficulty>.csv` charts + `m###_2dchara.csv` motions
   drive the 2D card spines (4.4); `m/live/high/2drich####.usm` are the pre-rendered 2D-rich MVs.

## 6. Extending `tools/export_assets.py`

Current exports: Texture2D/Sprite → PNG, TextAsset → raw, AudioClip → WAV (16-bit PCM).
To add mesh/animation/shader export, extend the `export_bundle` loop (same `obj.type.name`
dispatch pattern) with:

```python
elif obj.type.name == "Mesh":
    d = obj.read()
    # raw capture (triage): d.m_Name, d.m_VertexData.m_VertexCount, len(d.m_SubMeshes),
    # d.m_Skin (bone weights), d.m_Shapes (blendshapes), d.m_BindPose
elif obj.type.name == "AnimationClip":
    d = obj.read()
    # d.m_Name, d.m_SampleRate, d.m_RotationCurves / m_PositionCurves / m_ScaleCurves /
    # m_FloatCurves / m_EulerCurves; m_MuscleClip for humanoid data; dump as JSON
elif obj.type.name == "Shader":
    d = obj.read()
    # d.m_ParsedForm.m_Name + m_PropInfo.m_Props -> JSON; d.compressedBlob -> .bin
```

Write them under `work/export/meshes|clips|shaders/` and keep the existing skip/dedupe semantics.
Full-rig conversion still belongs in AssetStudioMod (4.5) — UnityPy has no skinning-aware exporter.

## 7. Runtime hooks (last resort)

Tooling: `mcp/idol_live.py` (MCP tools `live_attach/live_maps/live_modules/live_read/live_write/
live_scan/live_eval`) or the same code inline. It pushes `tools/frida/frida-server-x64` to
`/data/local/tmp/frida-server64`, starts it as root (KernelSU), re-launches the game via `monkey`
(Android freezes background apps) and attaches.

**The Houdini caveat rules everything**: the game is arm64 on an x86_64 image, so frida sees an
**x64 process** and `libil2cpp.so` runs translated. Consequences:

* WORKS: raw memory read/write/scan (`live_read/live_write/live_scan`), `/proc/<pid>/maps`,
  module listing, plain JS `live_eval` (send() back results), dumping materialized data from the heap.
* DOES NOT WORK: `Interceptor.attach` to arm64 RVAs from dump.cs, `NativeFunction` calls into
  libil2cpp, frida-il2cpp-bridge — the translated image has no hookable arm64 entry points.

So "hook" means **memory triage**, not function hooks:

```bash
# after the game loads the target data (e.g. opened a save, decoded an ACB):
# 1) find where the data of interest lives
live_maps(filter="il2cpp")                 # module range for reference
live_scan(pattern="7b 22 ?? ?? 22 3a", max_hits=32)   # '{"…":' — plaintext JSON in heap
# 2) read it out
live_read(addr=<hit>, size=512)
# or run JS: live_eval("send(Memory.readUtf8String(ptr('<addr>')))")
```

Use cases that remain practical: plaintext save JSON after decryption (4.12), the HCA key constant
(4.8), decoded story strings after the game parses them (4.13). For deterministic offline
extraction, prefer porting the routine from dump.cs + a disassembler over any runtime trick.

## 8. Unknown-blob triage recipe

For any file/bundle object with an unknown container:

1. **Magic sniff** (first 16 bytes): `UnityFS` (bundle), `@UTF` (CRI ACB), `CRID` (USM),
   `SQLite format 3` (bdb/LocalData), `cysp` (spine container), `100`+`method=1` header (LZ4 cache
   container — sizes at +4/+8 must match), `07 23 02 03` (SPIR-V).
2. **Entropy check**: high uniform entropy after a plausible header → compressed or encrypted.
   Try `lz4.block.decompress(data, uncompressed_size=…)`, then gzip/zlib, then UnityPy.
3. **Structure probes**: is the length `0x20 + count*32 + payload` (cysp-like table)? Are there
   repeating fixed-size records? Print the first 64 bytes (`open(<file>,'rb').read(64)`) and eyeball.
4. **String scan**: printable runs ≥ 8 chars (regex `[\x20-\x7e]{8,}`) — CSVs, JSON, atlas text
   and Spine data leak immediately.
5. **Cross-reference dump.cs**: grep the class family that consumes this asset type
   (`TextAsset` loaders, `*.bytes` fields, `BinaryReader` wrappers), get the RVA, port or trace.
6. **Fallback = runtime**: load the asset in-game, then heap-scan for the decoded form (section 7).

## 9. Verification checklist

| type | check |
|---|---|
| cache unpack | `unpack_cache.py` final line `done {"lz4": 7554, "raw": 96, ...}`; spot-check `stamp_010501.unity3d` → 110×110 PNG |
| story | `storydata_4000001`: 6,838 bytes consumed exactly, 239 rows; first line `Cast a spell on me !`, first named line `ちひろ: おはようございます ! ` |
| audio | `vgmstream-cli -m l/song_1001.acb` → `CRI HCA`, 44100 Hz, 2 ch, 5564158 samples; `tools/export_song_audio.py --ids 1001` → `song_1001.ogg` ~2.1 MB |
| textures | PNG opens; sizes match `m_Width/m_Height` |
| text/CSV | `3d_live_data` row 1 has music id 1001 and `Cutt_oneshin`; every column value resolves to a manifest name |
| spine | `.cysp` magic `cysp`; sum of table chunk sizes == payload length; `cysp2skel.py` reports 17/17; preview in `preview/index.html` |
| 3D model | AssetStudioMod export shows bones + 5,684-vert M_Body; textures map to `3d_tx_body*_hq` |
| animations | clip list of `3d_chara_head_0101` has 58 entries; camera bundle yields `Take 001` |
| shaders | `m_ParsedForm.m_Name` prints (`Cygames/3DLive/…`), props list non-empty; `m_Script` empty is expected |
| audio | vgmstream decodes; waveform not noise (else HCA key hunt 4.8) |
| movies | first bytes `CRID`; demuxed video plays; demuxed audio = HCA |
| bdb | `blobs` table exists; chart CSV has columns `id,sec,type,startPos,finishPos,status,sync,groupId` |
| master DB | `card_data` table present; row counts plausible vs manifest |
| LocalData | tables readable; values still high-entropy until key found (4.12) |
| dump | `dump.cs` grep hits: `LiveTimelineKeyDataType`, `StageAssetBundleName`, `AES256Crypt` |
