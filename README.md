# Aidoru — CGSS Viewer & Asset Toolkit

Offline **desktop viewer**, **3D model exporter (FBX / GLB / glTF / OBJ)**, and
**reverse-engineering / asset toolkit** for **THE iDOLM@STER CINDERELLA GIRLS
Starlight Stage** (デレステ, `jp.co.bandainamcoent.BNEI0242`).

> **Note:** No game assets, APKs, databases, or audio are included in this
> repository (`cache/`, `work/`, `viewer/Data/`, and `viewer/Build/` are
> gitignored). Follow the steps below to download the assets yourself.

Full documentation index: **[ai-docs/README.md](ai-docs/README.md)** ·
Quick-start status: **[ai-docs/STATUS.md](ai-docs/STATUS.md)**

---

## Prerequisites

- **Python 3.10+**:
  ```bash
  pip install pyyaml lz4 UnityPy pillow numpy
  ```
  > Run scripts from the repository root with **`python -I`** (isolated mode) so
  > `tools/re/` does not shadow Python's built-in `re` module. If your packages
  > are installed in user site-packages (`--user`), use `python -P` instead.
- **Unity `2022.3.62f3`** — only needed to build `viewer/CGSSViewer` into
  `viewer/Build/CGSSViewer.exe`.
- **Android Platform-Tools (`adb`)** — to pull `manifest.db` (and the master DB)
  from your own Android device or emulator.
- **Optional** (set paths in `.env` or add to `PATH`):
  - `vgmstream-cli` + `ffmpeg` — to export Live MV song tracks to `.ogg`
    (`ffmpeg` is also used for in-app MP4 recording). Story voice, BGM, and SE
    are decoded natively by the viewer at runtime with no extra tools.
- **Disk space & filesystem**:
  - Full CDN cache: **~98 GB** (~220,000 files; **~70 GB** without `.usm` movies).
  - Store `cache/` on **NTFS (4 KB clusters)** or **exFAT with 32–64 KB
    allocation units**. Avoid Windows' default **1 MB** exFAT cluster size on
    large drives — because most bundles are well under 1 MB, a 1 MB cluster size
    wastes ~180+ GB in slack space.

Copy `.env.example` to `.env` and set `CGSS_ROOT` to your repo path (plus any
tool paths not on `PATH`):

```bash
cp .env.example .env
```

---

## How to Download the Assets

### 1. Pull `manifest.db` (and the Master DB) from Your Device

The asset CDN serves files by their **MD5 hash**, not by filename, so you first
need the game's `manifest.db` index (and the master SQLite database for idol,
song, card, and story names — the master DB is delivered via the game API and is
not on the CDN).

1. Install and launch CGSS (`jp.co.bandainamcoent.BNEI0242`) on an Android
   device or emulator at least once past the initial download so it populates
   `/sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files/`.
2. Connect via `adb` and pull the manifest and initial cache (in Git Bash on
   Windows, set `export MSYS_NO_PATHCONV=1` first):

   ```bash
   # On Android, files/manifest/ contains a single 40-hex plain SQLite file (~30 MB).
   mkdir -p work/device/cache work/device/dump/sdcard
   adb pull /sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files/manifest work/device/dump/sdcard/
   cp work/device/dump/sdcard/manifest/* work/device/cache/manifest.db

   # Pull the initial files/a/ cache (~1 GB) to grab the ~116 MB plain SQLite master DB
   adb pull /sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files/a work/device/dump/sdcard/
   ```

   *(Optional)* If you plan to re-run the IL2CPP dump / codegen pipeline
   (`python -I tools/re/run.py --game cgss`), also place `base.apk` and
   `split_arm64.apk` under `work/apk/` (`adb shell pm path jp.co.bandainamcoent.BNEI0242`).
   Pre-generated schema outputs under `generated/` are already committed.

### 2. Download Bundles & Audio from the CDN

`tools/cdn_pull.py` reads `work/device/cache/manifest.db`, downloads files in
parallel using the URL template and `X-Unity-Version` header defined in
[games/cgss.yaml](games/cgss.yaml), verifies every file's **MD5** against
`manifests.hash`, and stores them at `cache/<hash[0:2]>/<hash>`.

**Option A — Download everything (~98 GB, recommended for full offline use):**

```bash
python -I tools/cdn_pull.py --out cache --workers 48 --min-free-gb 12
```

**Option B — Download only specific asset categories (smaller footprint):**

Use `--only-prefix` with comma-separated prefixes (`/` is matched as `_`):

```bash
# 3D idols/stages/MVs, 3D rooms, 2D sprites/BGs, cards, comics, stories, and audio (skips large movies/extra)
python -I tools/cdn_pull.py --out cache --workers 48 --min-free-gb 12 \
  --only-prefix 3d,sector3d,room,chara,bg,card,comic,story,l_,b_,c_,s_
```

Common prefixes:

| Prefix | Content |
|---|---|
| `3d` | 3D idol heads, bodies, textures, accessories, stages, choreography (`cutt`), UV movies |
| `sector3d`, `room` | 3D room locations & furniture |
| `l_` | Live MV song audio (`l/song_*.acb`) |
| `b_`, `c_`, `s_`, `v_` | BGM, story voice, sound effects, and card/idol voice (`.acb`) |
| `story` | Story scripts, titles, and thumbnails |
| `chara`, `bg` | 2D character portraits/expressions and scene backgrounds |
| `card`, `comic` | Card illustrations and 4-koma comics |
| `spine` | Spine 2D animations (`.cysp`) |
| `m_` | Large `.usm` video files (~22 GB) |

You can also add `--limit N` for a small test run or `--priority` to control
download order (default: `3d,spine,room_spine,live,song,bgm,chara,bg,story`).
The downloader automatically stops if free disk space drops below
`--min-free-gb`.

**Option C — Resume or retry missing/failed files:**

`tools/missing_bundles.py` scans `cache/` against `manifest.db` and writes a
JSON list of every fetchable file still missing (excluding `.bdb`, `.mdb`, and
`.usm`):

```bash
python -I tools/missing_bundles.py --cache cache --out work/missing.json
rm -f cache/_state.json   # cdn_pull.py skips valid on-disk files by size automatically
python -I tools/cdn_pull.py --out cache --list work/missing.json --workers 48 --min-free-gb 12
```

> About ~826 API-only signed-session entries (`master.mdb`, `master_*.bdb`,
> `musicscores_m*.bdb`) are never hosted on the CDN and will return `403`. That
> is expected; master data comes from Step 1 instead.

**Alternative — In-game bulk download:**
You can also download inside the game (**メニュー → ダウンロード管理**, switch
the top-right toggle from **データクリア** to **ダウンロード**, select tabs,
and tap **ダウンロード**, ~41 GB) and pull the cache over `adb`. See
[ai-docs/download-and-dump.md](ai-docs/download-and-dump.md) for details.

### 3. Build the Viewer Index & Master Data

Generate the binary bundle index (`viewer/Data/bundles.bin`), extract master
tables/labels (idol, song, card, and story names), and index story art:

```bash
# 1. Build name -> cache-hash index (uses CGSS_ROOT from .env or repo root)
python -I tools/build_bundle_index.py

# 2. Discover the plain SQLite master DB and dump all tables + labels.bin
#    (If you already unpacked the cache, use --root work/assets/_raw instead.)
python -I tools/dump_master.py --root work/device/dump/sdcard/a --out viewer/Data/master

# 3. Export card catalog and story background/title index
python -I tools/export_card_data.py --db viewer/Data/master/master.sqlite
python -I tools/export_story_art.py
```

*(Optional)* **Export Live MV song audio** (`viewer/Data/audio/song_<id>.ogg`,
requires `vgmstream-cli` and `ffmpeg`):

```bash
python -I tools/export_song_audio.py --all --jobs 8 --skip-existing
```

*(Optional)* **Unpack raw bundles & Spine assets** for offline inspection outside
the viewer (not required to run `CGSSViewer.exe`, which unwraps and decodes
directly from `cache/` in memory):

```bash
python -I tools/unpack_cache.py work/device/dump/sdcard/a work/assets --manifest work/device/cache/manifest.db
python -I tools/export_assets.py work/assets work/export
python -I tools/cysp2skel.py work/export/text -o work/export/skel   # .cysp -> .skel
```

---

## Running the Viewers

- **Desktop Unity Viewer (`viewer/CGSSViewer` → `viewer/Build/CGSSViewer.exe`):**
  Open `viewer/CGSSViewer` in Unity `2022.3.62f3` to run or build, then launch:
  ```bash
  CGSSViewer.exe                               # 3D idol viewer
  CGSSViewer.exe --chara 0234 --costume 3201   # specific idol & costume
  CGSSViewer.exe --song 1                      # Live MV playback
  CGSSViewer.exe --story 1000001               # Story reader + browser
  CGSSViewer.exe --root /path/to/Aidoru        # override asset root
  ```
  Exports (**GLB / glTF / Binary FBX 7.4 / OBJ**) are written to
  `work/export_viewer/` along with all CGSS maps (`_ControlMap`, `_SpecTex`,
  `_GlobalEnvTex`, cheek blush), outline normals, vertex colors, and facial
  presets (`.cgss.json`).
- **External WebGL2 FBX / GLB Parity Viewer:**
  ```bash
  python tools/fbx_viewer.py
  ```
  Opens [preview/fbx_viewer.html](preview/fbx_viewer.html) in your browser to
  inspect exported `.fbx` / `.glb` models with CGSS Rich shading, lightmap
  channel inspection, outlines, facial presets, bone posing, and side-by-side
  in-game reference screenshots.
- **Asset Drop Preview:** Open [preview/index.html](preview/index.html) and drag
  in PNG / WAV / atlas / `.cysp` / `.skel` files (or drop `.cysp` files onto
  `DRAG_DROP_convert.bat`).

---

## Layout

```text
cache/<xx>/<hash>          # content-addressed asset cache (downloaded, gitignored)
games/cgss.yaml            # per-game CDN, format, and pinned client config
generated/                 # codegen outputs (Python & C# constants/enums)
tools/
  cdn_pull.py              # parallel MD5-verified CDN asset downloader
  missing_bundles.py       # lists missing fetchable manifest entries for cdn_pull.py
  build_bundle_index.py    # builds viewer/Data/bundles.{bin,json}
  dump_master.py           # extracts master SQLite DB, tables/*.json, labels.{bin,json}
  export_card_data.py      # writes viewer/Data/master/cards.json
  export_story_art.py      # writes viewer/Data/master/story_art.json
  export_song_audio.py     # converts l/song_*.acb -> viewer/Data/audio/*.ogg
  unpack_cache.py          # unwraps LZ4 container -> plain UnityFS bundles
  export_assets.py         # exports textures/text from unpacked bundles
  cysp2skel.py             # converts Spine .cysp -> .skel
  fbx_viewer.py            # launches external WebGL2 FBX/GLB parity viewer
  validate_export.py       # strict validator for exported GLB/glTF/FBX/OBJ
  re/                      # reproducible fetch -> dump -> decrypt -> codegen pipeline
viewer/
  CGSSViewer/              # Unity 2022.3.62f3 project
  Data/                    # generated index, master tables, audio, decoded cache (gitignored)
  Build/                   # compiled CGSSViewer.exe (gitignored)
preview/                   # fbx_viewer.html (3D parity viewer) & index.html (asset preview)
tests/                     # unit, golden parser, exporter, smoke, and hardcode-lint tests
ai-docs/                   # detailed format specs, reproduction, dump guides & status
work/                      # local APKs, manifest.db, dumps, exports, recordings (gitignored)
```

---

## Documentation

- [ai-docs/download-and-dump.md](ai-docs/download-and-dump.md) — device dump, in-game bulk download, and CDN details
- [ai-docs/cgss-viewer.md](ai-docs/cgss-viewer.md) — desktop viewer controls, CLI flags, and architecture
- [ai-docs/cgss-viewer-reproduce.md](ai-docs/cgss-viewer-reproduce.md) — full rebuild/recovery guide
- [ai-docs/asset-cache.md](ai-docs/asset-cache.md) — 16-byte LZ4 container & `manifest.db` layout
- [ai-docs/cysp.md](ai-docs/cysp.md) — Spine `.cysp` container format
- [ai-docs/formats/](ai-docs/formats/) — binary format specifications (CRI audio, UnityFS, etc.)
- [ai-docs/scripts.md](ai-docs/scripts.md) — CLI reference for helper scripts
- [ai-docs/mcp.md](ai-docs/mcp.md) — local MCP server (`mcp/idolmaster_mcp.py`)
- [ai-docs/PLAN.md](ai-docs/PLAN.md) — architecture rules and workflow
- [ai-docs/STATUS.md](ai-docs/STATUS.md) — feature status summary
- [ai-docs/PROGRESS.md](ai-docs/PROGRESS.md) — full engineering changelog
