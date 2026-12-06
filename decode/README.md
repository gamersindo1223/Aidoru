# decode/ — CGSS asset decode toolkit

Python tools that turn `E:\IdolMaster\cache` (raw CDN files, md5-named) into usable
content. Everything auto-resolves names through `manifest.db` and **auto-fetches**
missing bundles from the CDN (`X-Unity-Version: 2020.3.8f1`), so you never deal with
md5 filenames. Outputs land in `decode/out/`.

Run from the repo root: `python -I decode/<tool>.py <manifest asset name ...>`

## Tools

| tool | what it does | example output |
|---|---|---|
| `common.py` | shared: name→md5→cache resolver, LZ4 container opener, CDN fetcher | — |
| `01_unpack.py` | asset name → plain `.unity3d` (UnityFS) | `out/unpacked/3d_stage_1001_hq.unity3d` |
| `02_textures.py` | Texture2D/Sprite → PNG | `out/textures/3d_stage_1001_hq/tx_stg_1001.png` (1024², +6 MirrorScanLights) |
| `03_textassets.py` | TextAsset → file (live data CSVs, chara data) | `out/textassets/3d_live_data_season_001.csv` |
| `04_shaders.py` | Shader objects → JSON (names, subshaders, property list) | `out/shaders/Cygames_3DLive_Chara_CharaDefaultRich.json` (43 shaders in `3d_shader01`) |
| `05_model.py` | **3d_md_* rigged model → glTF 2.0** (bone hierarchy, skin weights, bindposes, texture, animations) | `out/models/3d_md_body3108_hq.gltf` (89 bones, 7230 verts, 57 anim channels) |
| `06_live_show.py` | music_id → whole 3D live show assembly | see below |
| `07_audio.py` | `.acb/.awb` → WAV via vgmstream (if installed), else header info | `l/song_1001.acb` = ACB @UTF table, 3.7 MB |

Companion tools already in the repo: `tools/cysp2skel.py` (2D spine `.cysp` → `.skel`),
`tools/export_assets.py`, `docs/decode-playbook.md` (background for all of this).

## Live show assembly (06)

`python -I decode/06_live_show.py 1001` reads `3d_live_data_season_001.csv` and maps
the row for music_id 1001:

```
bg            4003                     -> 3d_stage_4003.unity3d
camera        camera_1001              -> 3d_cutt_ac_camera_1001.unity3d
chara_motion  an_chr_son1001_01_legacy -> 3d_cutt_an_chr_son1001_01_legacy.unity3d
cutt          Cutt_oneshin             -> 3d_cutt_oneshin.unity3d
uvmovie00..07 uv_movie_...             -> 3d_uvm_uv_movie_*.unity3d  (8 slots)
chara models  son1001                  -> 3d_md_body1001 / 3d_md_face1001* / 3d_md_hair1001*
```

Add `--fetch` to download any missing show bundles on the spot. A full show = stage +
camera + motion + chara body/face/hair models + cyalume + uv-movie screens + the song
(`l/song_<id>.acb`).

## Model export notes (05)

- Bone names are the real rig: `Root, Waist, Chest, Neck, Head, Shoulder_L, Arm_L, Elbow_L…`
  — a standard humanoid hierarchy (89 joints), so Blender retargeting works.
- Animations come from `3d_cutt_an_chr_*` (dance) bundles as raw keyframe curves
  (rotation/position/scale) — mapped onto bones by path name.
- Materials export as basic PBR (base color + `_MainTex`); the game's custom
  `Cygames/3DLive/Chara/*` lighting shaders (see `04_shaders.py` dump) won't transfer —
  accept flat shading or rebuild them in Blender.
- Skinning data: Unity 2020 packed-vertex weights, parsed by UnityPy's MeshHandler
  (JOINTS_0/WEIGHTS_0 with variable 2–4 influences padded to 4).

## Audio

Songs/BGM/voices are CRI **ACB(+AWB)** with HCA streams. Install
[vgmstream](https://vgmstream.org/) and put `vgmstream-cli` on PATH, then:

```
python -I decode/07_audio.py l/song_1001.acb --fetch
```

If the HCA stream is keyed and vgmstream outputs noise, the key needs to be recovered
from the runtime — procedure in `docs/decode-playbook.md`.

## Verified example run (2026-11-15)

```
01  3d_stage_1001_hq.unity3d -> UnityFS 1,672,440 B
02  3d_md_body3108_hq: tx_body3108 1024x1024 ; 3d_stage_1001_hq: 7 PNGs
03  3d_chara_data 20,634 B CSV ; 3d_live_data_season_001 13,554 B CSV
04  43+5 shader JSONs (Cygames/3DLive/Stage|Chara|Props|Particle families)
05  3d_md_body3108_hq.gltf: 89 bones, 7230 verts, 3 primitives, 57 anim channels
06  music 1001: stage+camera+motion+cutt+6 uvmovies resolved, chara models hinted
07  l/song_1001.acb: ACB @UTF table 3,710,496 B
```

## Coverage caveats

- The CDN copy is 220,040/220,866 manifest assets (99.63%). The 826 gaps are
  API-delivered signed-session files (`master.mdb`, `master_*.bdb`,
  `musicscores_*.bdb`) — see `docs/download-and-dump.md`.
- `3d_live_data` is per-season; other seasons exist (`3d_live_data_season_*`).
- Some live-data rows reference content that has since been delisted from the
  manifest (`post_effect: test1` etc.) — the tool reports manifest-name fallbacks.
