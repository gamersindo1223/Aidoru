# PROGRESS.md

## 2026-12-06 — Phase 0: Bootstrap & Full Audit

### What was done
1. **Git initialization & snapshot freeze (`PLAN.md` §1.1):**
   - Created comprehensive `.gitignore` excluding raw game files (`cache/`, `work/`), decompiled outputs (`decoded_cgss/`, `decode/out/`), derived viewer data (`viewer/Data/`), builds (`viewer/Build/`, `viewer/CGSSViewer-build/`), Unity caches (`Library/`, `Temp/`, `Logs/`), third-party binaries (`tools/frida/`, `tools/Il2CppDumper/`, `tools/vgmstream*/`), and `.env` / credential files.
   - Scanned all 172 candidate tracked files for secrets/tokens before staging; confirmed clean.
   - Initialized repository on `broken`, committed frozen snapshot `10ba8bf` (`snapshot: previous state (broken)`), and branched `dev`.
2. **Build & runtime audit of existing codebase:**
   - Synced `viewer/CGSSViewer` to `viewer/CGSSViewer-build` and ran Unity `2022.3.62f3` batch build (`CGSSViewer.EditorTools.BuildApp.BuildWindows`).
   - Found and fixed two compile blockers inherited from `broken`:
     1. `ViewerApp.cs` referenced `SpineViewer`, which had never been created (`aa27a5f`).
     2. `LiveEffects.cs` called `GameObject.CreatePrimitive(PrimitiveType.Quad)` + `GetComponent<Collider>()` without `UnityEngine.PhysicsModule`; replaced with an explicit `UnitQuad()` mesh (`61d6275`).
   - Rebuilt standalone Windows player cleanly: `70.7 MB, 0 errors -> G:/R/Aidoru/viewer/Build/CGSSViewer.exe`.
   - Executed 8 runtime modes against the real 75.4 GB CGSS asset cache and inspected logs/outputs.
3. **Pinned official client artifacts (`PLAN.md` §1.3):**
   - Parsed binary `AndroidManifest.xml` and `globalgamemanagers` from `work/apk/base.apk`:
     - Package: `jp.co.bandainamcoent.BNEI0242`
     - Client version: `11.7.0` (`versionCode=439`)
     - Engine: Unity `2022.3.62f2` (`global-metadata.dat` v31, `libil2cpp.so` arm64-v8a)
   - Recorded SHA-256 prefixes and byte sizes in `games/cgss.yaml`.
4. **Created Phase 0 skeleton files:** `PLAN.md`, `games/cgss.yaml`, `.env.example`, `docs/decisions.md`, `PROGRESS.md`, `STATUS.md`.

### Audit findings: what works, what is broken, what is missing

#### Works on real assets (verified in `work/audit/*.log`)
- **In-memory LZ4 container unwrap & Android->Win64 UnityFS retargeting** (`Lz4Block.cs`, `BundleHost.cs`, `BundlePlatform.cs`).
- **3D Idol assembly** (`--shot`): 243 idols, 927 costumes, 62 bodies; head/neck rigid alignment, ETC1/RGB565 texture decoding, PNG render output (`work/audit/shot.png`).
- **Facial expressions & accessories**: 58 face clips / 14 presets (`FaceSet.cs`), 30/33 accessories on attach bones.
- **Live / MV playback** (`--song 1`, `--songs`): 610 songs from `3d_live.unity3d`, dance clip (`131.87s`), 3D stage (`3d_stage_4032`), UV movie flipbook (`60 frames @ 12 fps`), jacket (`jacket_1001`), 120 cyalume quads, and synced OGG song audio (`song_1001.ogg`, 541 songs exported).
- **Master data & schema-driven labels**: 908 SQLite tables dumped; `labels.bin` (`CGLB` v1, 497,894 entries) loads in ~120–200 ms (`chara_data` 243/243, `music_data` 389/389).
- **Story script & runtime CRI ACB/HCA decoder**: 6,743 scripts indexed; `story_storydata_1000001` decodes 1,856 commands / 528 lines cleanly; pure-C# `ClHcaSharp` + `CriWareFormats` decodes both mono voice (`c/story_1000001.acb`) and stereo BGM (`b/bgm_commu_regular.acb`).
- **Card gallery (`--card 0`)**: 4,314 cards (`4,142` with art), decodes `_xl` (`272x340`) and `_l` thumbnails.
- **Room viewer (`--room 0`)**: 99 rooms/props; `location 10000001` loads 1 prefab, 11 renderers, 5 textures.
- **4-koma comic reader**: 383 `_m` panels decoded.
- **Offline glTF 2.0 model exporter** (`decode/05_model.py`): exports mesh, 89 bones, skin weights, bindposes, textures, and animation channels.

#### Broken / bugs found during audit
1. **2D Sprite textures fail to decode on Unity 2022.3.40f1 v22 bundles**: `chara_101_00_base.unity3d` (Unity `2022.3.40f1`, SerializedFile v22, `TypeTreeEnabled=true`, RGBA32 format 4) returns `0 texture(s) decoded` because `SerializedFile.TryReadTexture` uses a fixed positional layout that misses the 2022.3.40f1 Texture2D field offset (or type-tree walk).
2. **Built-in shader stripping in standalone player**: player logs `ERROR: Shader Unlit/Texture shader is not supported on this GPU` because `Unlit/Texture` and `Unlit/Transparent` are looked up via `Shader.Find` without being in `GraphicsSettings.m_AlwaysIncludedShaders`.
3. **`--story <id>` CLI launch skips `EnterStory()`**: `ViewerApp.Start` sets `_storyMode = true` directly instead of calling `EnterStory()`, leaving `StoryAudio` and `StoryVisuals` idle when launched from CLI.
4. **Hardcoding violations (`PLAN.md` §1.2)**: 51 machine-specific absolute path literals across 22 files, 5 CDN/external URLs in 3 Python scripts, 2 package ID literals in `mcp/idolmaster_mcp.py`, and format/skeleton constants embedded directly in C#/Python instead of reading `games/cgss.yaml` + `/generated/`.

#### Phase-by-phase comparison against `PLAN.md`
| Phase | Status | Reason against exit criteria |
|---|---|---|
| Phase 0: Bootstrap | **done** | `broken` frozen (`10ba8bf`), `dev` active, build & runtime audit recorded, `PLAN.md`/`PROGRESS.md`/`STATUS.md`/`docs/decisions.md`/`games/cgss.yaml`/`.env.example`/`.gitignore` in place. |
| Phase 1: Reverse engineering | **partial** | Client `11.7.0` pinned and formats reversed in code/ad-hoc docs, but `docs/formats/` per-format specs do not exist yet and `2022.3.40f1` `SerializedFile` Texture2D type-tree layout needs exact spec + fix. |
| Phase 2: Reproducible RE pipeline | **not started** | Individual scripts exist, but no single `python tools/re/run.py --game cgss` (`fetch -> dump -> decrypt -> codegen`) writing `/generated/` + deterministic run manifest. |
| Phase 3: Parsers and tests | **not started** | Parsers exist, but zero `/tests/golden/` tests, no end-to-end automated smoke test, and hardcode lint not yet enforced/green. |
| Phase 4: Viewer MVP | **partial** | Model/anim/audio/basic orbit work, but missing: 2022.3.40f1 Texture2D decode + ETC2/alpha coverage, anim loop/speed/clip-selector controls, camera pan + adjustable light + bg color UI, in-viewer glTF + FBX export (with re-import test), and manifest-driven asset browser with search + type/category filters. |
| Phase 5: Performance | **not started** | Startup eagerly scans 220k entries across multiple modules; no `(hash, pipeline_version)` disk cache + LRU, no chunked streaming reader, no background-thread decode + progress/cancel UI, no `reports/perf.md`. |
| Phase 6: Update handling | **not started** | No automated version bump detector, staging run, schema diff, or `reports/update-<version>.md`. |
| Phase 7: Post-MVP | **partial** | Scenes (`LiveStage`, `RoomViewer`), UI (`CardGallery`, `SpriteViewer`, comics, story), and effects (`LiveEffects`) exist as code, need gating tests + sprite texture fix. |

### What was learned
- Client APK is `11.7.0` (`439`) built on Unity `2022.3.62f2`, while newer 2D sprite bundles (`chara_101_00_base.unity3d`) carry embedded type trees (`TypeTreeEnabled=true`, `2022.3.40f1`) — reading the embedded TypeTree solves Texture2D field drift across all Unity versions without guessing offsets.

### What is next
- Commit Phase 0 bootstrap artifacts on `dev`, then immediately execute **Phase 1** (`docs/formats/*.md` + TypeTree-backed Texture2D spec) -> **Phase 2** (`tools/re/run.py` + `tools/codegen/` -> `/generated/` + refactor hardcoded literals) -> **Phase 3** (`tests/` hardcode lint, golden parser tests, smoke test).

### Blockers
- None.

## 2026-12-06 — Phase 1: Reverse Engineering & Format Specifications (`v0.1-re-done`)

### What was done
1. Computed full 64-hex SHA-256 hashes and exact byte sizes for all pinned `11.7.0` (`439`) client artifacts (`base.apk`, `split_arm64.apk`, `libil2cpp.so`, `global-metadata.dat`, `manifest.db`) and pinned them in `games/cgss.yaml` alongside official IL2CPP codegen target types (`Plat.PlatAssetBundleName`, `Stage.StageAssetBundleName`, `UnityEngine.TextureFormat`, `Cutt.LiveTimelineKeyDataType`, `StageSceneDefine.eBgId`, `LZ4Plugin`, `Cute.AES256Crypt`, `Cute.SoundManager`).
2. Ran an 800-bundle stratified texture census (`1,339` `Texture2D` assets) and dumped embedded `TypeTree` layouts across Unity `2017.4.2f2` (`sfv=17`), `2018.3.8f1` (`sfv=17`), `2020.3.8f1` (`sfv=22`), and `2022.3.40f1` (`sfv=22`, UnityFS v8).
3. Root-caused both remaining texture issues:
   - `BundleArchive` lacked UnityFS v8 `0x200` (`BlockInfoNeedPaddingAtStart`) and `0x80` (`BlocksInfoAtTheEnd`) handling.
   - `Texture2D` layouts vary within the same `SerializedFile` version (`2018.3.8f1` adds `m_StreamingMipmapsPriority` at `sfv=17`; `2022.3.40f1` adds `string m_MipmapLimitGroupName` at `sfv=22`), and CGSS uses `RGBA4444` (`13`), `ETC2_RGB` (`45`), `Alpha8` (`1`), and `ASTC_8x8` (`51`) in addition to `ETC_RGB4`/`RGB565`/`RGBA32`/`RGB24`.
4. Wrote complete per-format specifications in `docs/formats/`:
   - `lz4-container.md`, `unityfs-and-textures.md`, `master-sqlite-and-indices.md`, `cri-audio.md`, `story-script.md`, `cysp-spine.md`, `models-and-live.md`.

### What was learned
- `RGBA4444` (`TextureFormat = 13`) accounts for ~67% of sampled UI/story/room textures (`895 / 1,339`), while `ETC2_RGB` (`45`) appears on 60 newer stage/model textures. Walking the embedded `SerializedFile` `TypeTree` + adding `RGBA4444`, `ARGB4444`, `Alpha8`, `BGRA32`, `ETC2_RGB`/`RGBA1`/`RGBA8`, and `ASTC` LDR block decoding achieves 100% format coverage.

### What is next
- **Phase 2: Reproducible RE pipeline (`tools/re/run.py` + `tools/codegen/`)** producing deterministic `/generated/cgss_schema.py` and `/generated/CgssGenerated.cs` + run manifest, and refactoring hardcoded paths/URLs/constants across Python and C# to pass hardcode lint.

### Blockers
- None.

## 2026-12-06 — Phase 2: Reproducible RE Pipeline & Config-Driven Refactor (`v0.2-pipeline`)

### What was done
1. Implemented `tools/re/config.py`, `tools/codegen/generate.py`, and `tools/re/run.py`:
   - Single command `python -I tools/re/run.py --game cgss` runs `fetch -> dump -> decrypt -> codegen` (each runnable standalone via `--stage <name>`, and stagable via `--out-dir`).
   - `fetch` verifies APK binary `AndroidManifest.xml` (`package`, `versionName=11.7.0`, `versionCode=439`), `globalgamemanagers` (`2022.3.62f2`), `global-metadata.dat` (`0xFAB11BAF`, v31), and full 64-hex SHA-256 + byte lengths of all pinned artifacts, idempotently extracting `libil2cpp.so` and `global-metadata.dat` from the pinned APKs if absent.
   - `dump` isolates `Il2CppDumper` in a temp working directory when needed and validates `dump.cs`.
   - `decrypt` checks `manifest.db` key columns and validates real cached bundles across UnityFS v17/v22/v8, story scripts, and CRI `@UTF`/`AFS2` audio.
   - `codegen` extracts configured classes, const templates, field offsets, method RVAs, and enums from `dump.cs` into `/generated/cgss_schema.json`, `/generated/cgss_generated.py`, and `/generated/CgssGenerated.cs` (also synced to `viewer/CGSSViewer/Assets/Scripts/Generated/CgssGenerated.cs`), plus `generated/run_manifest.json`.
   - Verified byte-for-byte determinism across consecutive full pipeline runs.
2. Refactored all 58 hardcoded path/URL/package violations across 22 Python, PowerShell, and C# files to read from `games/cgss.yaml`, `.env`, `ViewerPaths`, and `CGSSViewer.Generated`.
3. Added `EnsureAlwaysIncludedShaders` in `BuildApp.cs` so built-in fallback shaders (`Unlit/Texture`, `Unlit/Transparent`, `Sprites/Default`) are retained in standalone player builds.
4. Added `tests/test_hardcode_lint.py` and verified `0` violations (`OK` in `0.21s`).

### What was learned
- Walking ancestor directories for `.env` / `viewer-root.txt` / `games/cgss.yaml` / `viewer/Data/bundles.bin` lets both Unity Editor and standalone builds locate the workspace root cleanly without any compiled-in drive letter.

### What is next
- **Phase 3: Parsers and tests** — upgrade `BundleArchive`, `SerializedFile` (embedded `TypeTree` reader), and `TextureDecoder` (`RGBA4444`, `ARGB4444`, `Alpha8`, `BGRA32`, `ETC2_RGB`/`RGBA1`/`RGBA8`, `ASTC` LDR), build clean generated-config-driven Python parsers in `tools/parsers.py`, write golden-file tests in `tests/golden/` (`--update-golden` gated), and write the real-asset end-to-end smoke test (`tests/test_smoke.py`).

### Blockers
- None.

## 2026-12-06 — Phase 3: Parsers & Automated Tests (`v0.3-parsers-tests`)

### What was done
1. Fixed `tools/codegen/generate.py` Python identifier escaping for `None` -> `None_` (`StageSceneDefine.eBgId`) and regenerated `/generated/`.
2. Upgraded the viewer binary parsers to full CGSS format coverage:
   - `BundleArchive.cs` & `BundlePlatform.cs`: added UnityFS v8 `0x200` (`BlockInfoNeedPaddingAtStart`) and `0x80` (`BlocksInfoAtTheEnd`) support.
   - `SerializedFile.cs`: implemented embedded `TypeTree` blob parser + dynamic `Texture2D` walker (covering `2017.4`, `2018.3`, `2020.3`, and `2022.3.40f1` `m_MipmapLimitGroupName`) with positional fallback.
   - `TextureDecoder.cs` & `BundleTextures.cs`: added `Alpha8`, `R8`, `ARGB4444`, `RGBA4444`, `BGRA32`, `DXT1`, `DXT5`, `ETC2_RGB`, `ETC2_RGBA1`, `ETC2_RGBA8`, and `ASTC` LDR decoders driven by generated `CgssTextureFormat`, preserving mip chains.
   - Fixed `ViewerApp.cs` `--story` CLI path to invoke `EnterStory()` so story audio and backdrop initialize from CLI.
3. Rebuilt `CGSSViewer.exe` (`73.9 MB, 0 errors`) and verified `--sprite 101` decodes `chara_101_00_base.unity3d` (`512x512 RGBA32`) and `chara_101_00_face_01.unity3d` (`128x128 RGBA32`).
4. Added and verified automated test suites:
   - `tests/test_parsers_golden.py` (5/5 golden + round-trip tests in `tests/golden/`, gated by `--update-golden`).
   - `tests/test_smoke.py` (end-to-end real-asset smoke test: mesh vertices, texture dims, animation duration/curves, sprite v22 texture, CRI ACB subsongs).
   - `tests/test_hardcode_lint.py` (0 violations).

### What is next
- **Phase 4: Viewer MVP (`PLAN.md` §8)** — complete remaining MVP requirements:
  1. Animation playback: loop toggle, speed control (`0.25x`–`2x`), and clip selector UI.
  2. Camera & lighting: middle/alt-drag pan, adjustable directional light intensity/elevation/azimuth, and background color presets/sliders.
  3. Export: in-viewer glTF 2.0 + FBX (ASCII) export (mesh, skeleton, skin weights, materials, textures, animations) plus automated exporter re-import verification test.
  4. Manifest-driven Asset Browser with live search and type/category filters.

### Blockers
- None.

## 2026-12-06 — Phase 4: Viewer MVP (`v0.4-mvp`)

### What was done
1. **Animation playback (`LiveStage.cs`, `ViewerApp.cs`):** added `Loop` (`loop`/`once` toggle) and `Speed` (`0.25x`–`2x` cycle) controls alongside play, pause, scrub, and song/clip selection.
2. **Camera & lighting (`ViewerApp.cs`):** added middle-mouse / Shift+right-drag pan alongside orbit/zoom/reset (`R`) and stage camera (`C`), plus `Scene` panel with directional key-light intensity, elevation, azimuth, and background color presets.
3. **In-viewer glTF 2.0 & FBX ASCII 7.4 export (`ModelExporter.cs`):** exports assembled 3D models (meshes, skeleton hierarchy, skin weights, inverse bindposes, materials, PNG textures) via UI buttons (`glTF` / `FBX`) or `--export-gltf` / `--export-fbx` CLI flags.
4. **Manifest-driven Asset Browser (`AssetBrowser.cs`):** live search, category filters (`All`, `3D`, `Cards`, `Sprites`, `Stories`, `Comics`, `Audio`, `Room`, `Other`), cached-only toggle, decoded texture preview, and PNG export.
5. **Verified all tests (`10.8s` exporter re-import + golden + smoke + hardcode lint):** `CGSSViewer.exe` exports valid `0020.gltf` + `.bin` + `.png` (>1k verts, >50 joints) and `0020.fbx` (`FBXVersion: 7400`).

### What is next
- **Phase 5: Performance** — lazy metadata-first loading, disk cache keyed by `(bundle_hash, pipeline_version)` + LRU, chunked streaming reads, background-thread decode + progress/cancel UI, and `reports/perf.md` benchmark report.

### Blockers
- None.

## 2026-12-06 — Phase 5: Performance (`v0.5-perf`)

### What was done
1. Implemented `BundleDiskCache.cs`: two-tier cache (in-memory LRU bounded by `CgssCacheConfig.MemoryLruEntries=64` + disk cache under `viewer/Data/decoded_cache` keyed by `<hash>_v<PipelineVersion>.bin`, bounded by `2048 MB`).
2. Added chunked streaming file reads (`BundleHost.ReadFileStreaming` for files `>= StreamThresholdBytes=4 MB`) and off-UI-thread `PrepareAsync(name, CancellationToken)` via `Task.Run`.
3. Converted `CardGallery`, `SpriteViewer`, `RoomViewer`, `AssetBrowser`, and `StoryVisuals` in `ViewerApp.cs` to lazy on-demand initialization.
4. Added `--bench <path>` CLI mode and recorded measured metrics in `reports/perf.md`:
   - Warm model load: **109 ms** (target `< 3,000 ms`)
   - Interactive FPS (60 frames): **140.3 FPS** (target `>= 30 FPS`)
   - Total allocated memory: **58 MB**

### What is next
- **Phase 6: Update handling** (`tools/re/check_update.py` + `tests/test_update_handling.py`) and **Phase 7: Post-MVP** verification.

### Blockers
- None.

## 2026-12-06 — Phase 6: Update Handling (`v0.6-update-handling`) & Phase 7 Post-MVP Status

### What was done
1. Implemented `tools/re/check_update.py`:
   - Compares incoming version/config against `generated/run_manifest.json`.
   - On version bump, runs `codegen` into `staging/update-<version>/` (never overwriting `/generated/`), computes `diff_schemas` (added/removed fields, changed offsets/types, changed enums, changed consts) + `diff_format_signals`, and writes `reports/update-<version>.md` without auto-promoting.
2. Added `tests/test_update_handling.py` (3/3 passing: no-op on matching version, simulated version bump `11.8.0-sim`, and schema diff unit test).
3. Verified all 5 test suites pass after final edits (`test_update_handling.py`, `test_exporters.py`, `test_parsers_golden.py`, `test_smoke.py`, `test_hardcode_lint.py`).
4. Post-MVP (Phase 7) modes already verified on real assets in `CGSSViewer.exe`:
   - **Scenes:** `LiveStage` (3D stages + dance + camera) and `RoomViewer` (`location 10000001`).
   - **UI elements:** `CardGallery` (`4,314` cards), `SpriteViewer` (`581` idols, `2022.3.40f1` `RGBA32` fixed), `StoryScript` + `StoryVisuals` (`RGBA4444` titles + `story_art.json` + `ClHcaSharp` voice/BGM), `ComicViewer` (`383` panels).
   - **Effects:** `LiveEffects` (UV movie flipbook screens, jackets, 120 cyalume quads).

### Blockers
- None.


## 2026-12-07 — UI Overhaul, 100% Full-Body Catalog & Game-Accurate 5-Idol Live MV Scene

### What was done
1. **Hierarchical `Esc` & Window UX (`ViewerApp.cs`, `CardGallery.cs`, `SpriteViewer.cs`, `RoomViewer.cs`):**
   - Removed all `if (Input.GetKeyDown(KeyCode.Escape)) Application.Quit()` calls so pressing `Esc` never terminates the desktop app.
   - Implemented hierarchical `Esc` navigation: closes active modal overlays (`Cards`, `2D Sprites`, `3D Room`, `Assets`, `Story`, `Comics`), dismisses unit-slot pickers, or toggles clean borderless UI-hidden viewport mode (`Tab` / `Esc`), with explicit `← Back (Esc)` header buttons on every overlay.
2. **100% Full-Body Costume Resolution + Rich `_hq` Assets (`BodyCatalog.cs`, `CharacterBuilder.cs`):**
   - Built `BodyCatalog` indexing all `1,068` body dress meshes/textures (`3d_md_body*` & `3d_tx_body*`, preferring Rich `_hq` variants and excluding `_multi`/`_spec` masks) paired with `chara_data.json` `(height, weight, bust, skin)` and `live_data_position.json` performer lineups.
   - Resolved `(charaId, dressId)` directly from `3d_chara_head_<chara>_<dress>.unity3d` (fixing the bug where `0083_9005` Kirarin Robo and 865 other costumes loaded as `head only`).
3. **CGSS Toon, Alpha-Cutout & Stage Additive Shaders (`CGSSOpaque.shader`, `CGSSTransparent.shader`, `CGSSAdditive.shader`, `BuildApp.cs`):**
   - Upgraded `CGSS/Opaque` to soft half-Lambert anime ramp shading with warm shadow floor, rim highlight, double-sided skirt/ribbon normal flip, and `ZWrite On` alpha cutout (`_Cutoff`) so hair, eyes, lashes, and outfits depth-sort cleanly and respond to the directional key light.
   - Added `CGSS/Additive` (`Blend SrcAlpha One`, luminance-weighted alpha) for concert stage spotlights, footlights, washlights, and mirror-scan beams, and registered all three shaders in `EnsureAlwaysIncludedShaders`.
4. **Game-Accurate 5-Idol Live MV & 60fps `Cutt` Director Camera (`CuttTimeline.cs`, `LiveStage.cs`, `LiveEffects.cs`, `SerializedFile.cs`):**
   - Extended `SerializedFile` TypeTree parsing to `Material` (`21`), `Shader` (`48`), and `MonoBehaviour` (`114`).
   - Implemented `CuttTimeline` reading `cameraPosKeys`, `cameraLookAtKeys`, `cameraFovKeys`, and `cameraRollKeys` directly from `3d_cutt_*.unity3d` at 60fps using Cygames's destination-key interpolation rules (`Step`, `Linear`, `Hermite Curve`, `Bezier`) and live character bone tracking (`Face`, `Chest`, `Waist`, `Foot`, `Wrists`, `ConstHeight*`).
   - Upgraded `LiveStage` to drive up to **5 formation idols** (`Center`, `Left1`, `Right1`, `Left2`, `Right2`) in lockstep, added `string.Format` support for multi-slot `an_chr_sonXXXX_{0:D2}_legacy` choreography (unlocking 235 multi-motion songs), and rebuilt `3d_stage_*` per-material textures/shaders instead of applying a single texture across the entire stage.
5. **Non-Overlapping Studio UI (`UiTheme.cs`, `ViewerApp.cs`):**
   - Created `UiTheme` with crisp dark-slate panels, explicit white/slate typography, hover/active states, and UI pointer hit-testing (`IsPointerOverUi`) so scrolling lists never drags the 3D camera.
   - Reorganized `ViewerApp` into non-overlapping Top Header + Tabbed Left Dock (`Idols & Outfits` with search + costume list | `Songs & Cast` with 5-slot unit editor + song search) + Tabbed Right Inspector (`Face & Gear` | `Light & Cam`) + Bottom Live Transport Bar.


## 2026-12-07 — Authentic Cygames Character & Stage Shaders, HQ Head/Wrap Fixes & Multi-Monitor Cutt Live Scene

### What was done
1. **Rich (`_hq`) Head Loader & Serialized `GLTextureSettings` Wrap Modes (`ViewerApp.cs`, `CharacterBuilder.cs`, `SerializedFile.cs`, `BundleTextures.cs`):**
   - Indexed both `3d_chara_head_<chara>_<dress>.unity3d` and `3d_chara_head_<chara>_<dress>_hq.unity3d` (including 7-digit unit/anniversary dress IDs, `1,103` total costumes), preferring Rich `_hq` bundles and selecting the `SkinnedMeshRenderer` model prefab (`md_chr*`) rather than auxiliary `pf_chr*_sweatlocator_hq` prefabs — resolving all `266` Rich-only head bundles (such as `0102_1014` Yuka Nakano) that previously failed with `no GameObject inside`.
   - Kept head textures matched to the instantiated head mesh bundle so SD and HQ UV layouts never mix, and parsed `GLTextureSettings` (`m_WrapU`, `m_WrapV`, `m_WrapMode`) in `SerializedFile.cs` / `BundleTextures.cs` instead of hardcoding `TextureWrapMode.Clamp` — fixing UDIM-offset eyeball UVs (`0123_1633` Michiru Ohara) and tiled stage textures/LED reticulation grids.
2. **Authentic Cygames Character Shader Suite (`CGSSOpaque.shader`, `CGSSCheek.shader`, `CharacterBuilder.cs`):**
   - Implemented Cygames `CharaDefaultRich` shading in `CGSS/Opaque`: non-clipping `<= 1.0` anime shading (preserving folds and lace on white outfits like `0013`), `_ControlMap` (`_multi` `R`=specular, `B`=rim mask preventing face/eye washout), `_SpecTex` (`_spec` `lerp` highlights), `_obj` hat/crown submesh texture binding, `CharaMayuRich` outline suppression on eyebrows, and a `Cull Front` vertex-color-weighted (`v.color.r`) view-space anime cel outline pass.
   - Added `CGSS/Cheek` (`Transparent2Tex` split-alpha `cheek_C` + `cheek_A`).
3. **Complete Stage Shader Suite, LED Reticulation & 60fps `Cutt` Lighting/Monitors (`CGSSStageOpaque.shader`, `CGSSStageMonitor.shader`, `CGSSStageMultiply.shader`, `CGSSStageSplitAlpha.shader`, `CGSSAdditive.shader`, `CuttTimeline.cs`, `LiveStage.cs`, `LiveEffects.cs`):**
   - Added vertex-color + `BgBL` ambient `CGSS/StageOpaque`, LED dot-matrix reticulated `CGSS/StageMonitor` (`_FilterTex` + `m_Scale` + `_MonitorColorPower`), `Blend DstColor Zero` `CGSS/StageMultiply` stage shadows, `CGSS/StageSplitAlpha`, and dual-color `StageAddLight1`/`StageAddLightV` `CGSS/Additive`.
   - Stopped assigning fallback stage atlases to untextured `ParticleSystemRenderer`s (`light_01..05`), `StageVertexAlphaAdditiveUVNoAmbient` (`Light_001` / `Movie_D`), and UV monitor meshes (`movie_A`, `movie_B`, `movie_C`).
   - Extended `CuttTimeline` to merge `bgColor1List` (`BgBL`, `CharaCenter`, `CharaOther`), `bgColor2List` (`BgWashA..F`, `BgFootA`), and `monitorControlList` (`MonitorA`, `MonitorB`, `MonitorC` 1-based `dispID` switching across `uvmovie00..uvmovie15`) across all `LiveTimelineWorkSheet` objects in `3d_cutt_*.unity3d`, and bound all stage monitors in-place in `LiveEffects`.


## 2026-12-07 — Authentic 3D Stadium Audience Cyalume, Stage Material/Movie Fixes & Song-Switch Playback Fix

### What was done
1. **Song-Switch Playback Freeze Fix (`ViewerApp.cs`, `LiveStage.cs`):**
   - Root-caused the `00:00` freeze when switching between songs with different center idols (e.g. Song `1` -> Song `203` `ステップ！`): `StartSong` previously called `LoadIdol` before `_live.Stop()`, causing `Load()` to recursively re-enter `StartSong(oldSong)` and attach an `Animation` component that outer `StopDancers()` then scheduled for deferred `Object.Destroy(d.Anim)` in the same frame.
   - Stopped `_liveEffects`, `_live`, and unit followers at the start of `StartSong` before `LoadIdol`, removed `Object.Destroy(d.Anim)` from `StopDancers()`, added `PlayableGraph` fallback for non-legacy clips, and drove `LiveStage.Time` deterministically in `Tick(float delta)` with explicit lockstep `SampleAllDancers(Time)` across all 5 dancers.
2. **Exact Cygames Stage Shader Uniforms, Pillar `MovieColor*` Tracks & Multi-Sheet UV Movies (`LiveStage.cs`, `LiveEffects.cs`, `CuttTimeline.cs`, `CGSSStageOpaque.shader`):**
   - Verified from `Cygames/3DLive/Stage/StageDefault` GLSL that `StageDefault` has no `_Color` uniform (Unity leaves an unused serialized `_Color=(0.5,0.5,0.5)` on materials like `mt_stg_3012_Default_A`/`_B`), and stopped multiplying non-`_MulColor0` stage materials by `info.Tint` — restoring full brightness on `3d_stage_3012_hq` and similar stages.
   - Restricted `CGSS/StageMonitor` classification strictly to materials with no static `_MainTex` (`Movie_A`, `Movie_B`, `Movie_C`), keeping static-textured `StageDefaultUVColorNoAmbient` props (`Movie_F`, `Movie_G`, `Movie_H` candy-striped pillars on Stage `3012`) on `CGSS/StageOpaque` animated by `Cutt` `bgColor1List` tracks `MovieColorA..Z` (`half4 _Color` for HDR multipliers), and hiding unbound additive/crossfade overlays (`Movie_A_2`, `Movie_E`, `Movie_I`, `Movie_J`).
   - Preserved `speed = 0.0` keyframes in `CuttTimeline.EvaluateMonitor` and added multi-sheet (`ImageCount > 1`, `tex_00`/`tex_01`) UV movie indexing in `LiveEffects` without distorting `8x8` cell row counts.
3. **Full Import of Real CGSS 3D Stadium Audience Cyalume (`CGSSCyalume.shader`, `LiveEffects.cs`, `CuttTimeline.cs`, `BuildApp.cs`):**
   - Removed the procedural `BuildCyalumeMesh` quads that floated at `Z = 7.8..10.2` in front of the idols during wide shots.
   - Imported CGSS's actual 3D stadium audience cyalume prefabs (`pf_stg_cyalume_r_001_hq` / `pf_stg_cyalume_r_002_hq` for round stages, `2,432` vertices) from `3d_stage_common_hq.unity3d` / `3d_stage_common.unity3d` at each stage's `StageController._cyalumeOffsetPosition`, paired with each song's Rich pre-colored `3d_cyalume_m<id>_hq.unity3d` 16-frame wave texture sheets (`tx_stg_cyalume_m*`).
   - Ported `Cygames/3DLive/Cyalume/CyalumeDefault_hq` to `CGSS/Cyalume` (`Blend OneMinusDstColor One` soft additive, 16-frame `_MainTex_ST` wave animation, and camera-to-stage hemisphere + `_AudienceZposMargin` culling so audience rows never occlude wide front shots while illuminating the entire stadium seating bowl on reverse/arena shots).


## 2026-12-07 — GLSL-Faithful Cygames Character/Stage Shaders, Companion Body/Accessory Masks & `AccParam` Attachment System

### What was done
1. **GLSL-Faithful Character & Stage Shader Port (`CGSSOpaque.shader`, `CGSSCheek.shader`, `CGSSAdditive.shader`, `CGSSStageOpaque.shader`, `CGSSStageSplitAlpha.shader`, `LiveStage.cs`):**
   - Extracted and audited all 213 compiled shaders across `3d_shader.unity3d`..`3d_shader06.unity3d` (`CharaDefaultRich`, `CharaDefault`, `CharaMayuRich`, `Hidden/CharaOutline`, `Transparent2TexRich`, `StageAddLight1`/`V`, `StageLaser`, `StageUVScroll`).
   - Rewrote `CGSS/Opaque` as a line-by-line port of `Cygames/3DLive/Chara/CharaDefaultRich` + `Hidden/CharaOutline`:
     - Uses `v.tangent.xyz` (`in_TANGENT0`) as the sharp Rich surface lighting normal while preserving unnormalized `v.normal` (`in_NORMAL0`) for welded outline extrusion (`0.0028` clip-space scale modulated by dynamic `_CGSSCameraFov`).
     - Fixed the D3D11 Reversed-Z outline depth-bias bug: replaced `Offset 2, 2` (which pushed backface outline pleats *toward* the camera through hat brims) with Reversed-Z clip-space `-_outlineZOffset * zScale` (`Cull Back` on `CHARA_MAIN`, `Cull Front` on `CHARA_OUTLINE`).
     - Removed `Offset -1, -1` on `CGSS/Cheek` and `CGSS/Additive` (which pushed blush/beams behind surfaces in Reversed-Z), added `StageLaser` soft-additive (`Blend OneMinusDstColor One`) without `v.color.a` attenuation, and wired `_ScrollSpeed` (`_diffuseScroll` / `_alphaScroll`) for `StageUVScroll`.
     - Stopped passing leftover Unity Standard `_Cutoff = 0.5` values into `CharaDefaultRich` opaque passes so `a=0` face skin textures (e.g. `0123_1633`) never clip.
2. **Global Sphere-Map Matcap (`tx_stg_env_common_hq`) & Companion Mask Bundles (`CharacterBuilder.cs`, `BodyCatalog.cs`, `CuttTimeline.cs`):**
   - Loaded `tx_stg_env_common_hq` from `3d_stage_common_hq.unity3d` onto `_GlobalEnvTex` (masked by `_ControlMap.g * _EnvRate` with `_EnvBias = 1.5`) and `_RimSpecRate = 0` (`specTex`-tinted rim light).
   - Updated `LoadBodyTexture` and `AccessoryTextures` to load companion Rich mask bundles (`3d_tx_body*_{multi,cthq,spec,sphq}.unity3d`, including `skin=0` shared `_multi` bundles on parameterized dresses, and `3d_tx_acc*_{multi,cthq,spec,sphq}.unity3d`) so every dress body and accessory receives its full `_ControlMap` and `_SpecTex`.
3. **Authentic `3d_prm_acc*` (`AccParam`) Placement, Base-Head Locators & Paired `sub01` Sub-Accessories (`CuttTimeline.cs`, `CharacterBuilder.cs`, `ViewerApp.cs`):**
   - Added `CuttTimeline.ReadAccParam` reading `_attachmentNode` and per-character `_arrInfo` (`attachMain`, `offsetMain`, `rotateMain`, `scaleMain`, and `idxSub` / `attachSub` / `offsetSub` / `rotateSub` / `scaleSub`) from `3d_prm_acc*.unity3d`.
   - Synthesized missing `Head_Attach_L01` / `Head_Attach_R01` locators on SSR solo heads from each idol's base head bundle (`EnsureHeadAttachLocators`), spawned paired `3d_md_accXXXX_sub01_hq.unity3d` sub-accessories automatically, and defaulted the UI to `Attach: Auto (AccParam)` while allowing manual bone cycling.


## 2026-12-07 — Exhaustive 16,225-Material Deep-Scan Shader Port, Multi-Prefab `StageController` Assembly & 3D Room Shader Pipeline

### What was done
1. **Exhaustive Cache-Wide Shader Census (`10` shader bundles, `213` shaders, `16,225` materials across `2,204` 3D bundles):**
   - Scanned `100%` of cached `3d_stage_*` (`504` bundles), `sector3d_*` (`191` 3D rooms & furniture), `3d_props_*` (`313`), `3d_md_acc*` (`169`), `3d_mirrorscan*` (`134`), `3d_charaeffect*` (`7`), plus `1,075` sampled heads & bodies.
   - Confirmed `100%` (`16,224 / 16,225`) of materials embed local `ClassID 48` `Shader` objects (`m_FileID == 0`), and extracted compiled GLSL for every uncovered shader family.
2. **Ported All Remaining Stage, Terrain, Ocean, Prop & Character Special Shaders (`CGSSStageSplat.shader`, `CGSSStageWater.shader`, `CGSSStageOpaque.shader`, `CGSSAdditive.shader`, `CGSSStageSplitAlpha.shader`, `CharacterBuilder.cs`, `BuildApp.cs`):**
   - **`StageBeamLight` (`460` materials), `StageBlinkLight` (`12`), `StageNeonBack` (`9`), `StageCircuitLight` (`4`)**: routed to `CGSS/Additive` with `Cull Off`, cone UV-Y & view-normal Fresnel softening, scrolling `_NoiseTex`, and `_BaseColor` neon tinting.
   - **`StageSubTexAdditive` / `NoAmbient` (`156` materials)**: excluded from transparent additive classification and implemented opaque `_MainTex` + UV1/UV2 (`_UseUV2` / `USE_SUBTEX_UV2`) `_SubTexture * _MulColor0 * _ColorPower` glow in `CGSS/StageOpaque`.
   - **`StageMirrorBall` / `StageMirrorGlass` / `StageCubemap` (`124` materials) & `StageNeonLight` (`9`)**: added view-normal `_DiscoTex` sphere-map reflection (`_Bias`, `_CubemapBlendAlpha`), untextured dark-slate `FX/MirrorReflection` (`273` floor/wall mirrors), and `lerp(_BaseColor, _BrightColor, v.color.r)` neon tube shading.
   - **`CGSS/StageSplat` (`64` materials) & `CGSS/StageWater` (`179` materials)**: ported `StageSplatting` (`_CtrlTex` + `_TileTexR/G/B`), `StageSplatTexture` (`_SplatMap` at `v.color.xy`), `StageSeaLite*` / `StageSeaSunrise*` / `StageUnderSea` (`_BumpMap` dual waves + `_ColorMapSea` Fresnel reflection), `StageCaustics*` (`Blend DstColor SrcColor`), and `StageSeaSurf` (`Blend One SrcAlpha` shoreline foam).
   - **`StageWaterfall` (`20`), `StageTraceparentUV` (`10`), `StageAlphaTestNoCull`, `PropsTransparent`, & `CharaTex*` (`51` character materials)**: added configurable `[_Cull]`/`[_SrcBlend]`/`[_DstBlend]` on `CGSS/StageSplitAlpha`, hid unbound `StageProjector*` (`38`) & `StageSilhouette` (`4`) quads, and suppressed non-existent outline passes on `CharaTexAnim` / `CharaTexDistortion` / `CharaTexColorBlend` / `CharaTexLuminous` / `CharaTexScroll` (with additive/alpha-scroll routing when flagged).
3. **Multi-Prefab `StageController._stageObjects` Assembly & 3D Room Pipeline (`CuttTimeline.cs`, `LiveStage.cs`, `RoomViewer.cs`):**
   - Parsed local `GameObject` names from `StageController._stageObjects` so multi-prefab modern stages (`1040`, `1023`, `1026`, `2043`, `3012`) instantiate their full architectural/landscape prefab sets instead of only `.FirstOrDefault()`.
   - Selected the longest `AnimationClip` in multi-clip motion bundles (`LoadMotionClipForSlot`), shared `LiveStage.RemapSceneGeometry` with `RoomViewer` (`92` `StageShadow` multiply drop shadows, `26` `_MainTexAlpha` cutouts, `15` additive window sunbeams), and framed `sector3d_location_*` cameras inside the room opening.



## 2026-12-08 — UV Movie Bottom-to-Top Atlas Fix, Planar Stage Mirror, Jumbotron `MonitorCamera` & `PostBlit_Rich` Concert Post-Effects (`Song 203` `ステップ！`)

### What was done
1. **Eliminated Screen & Runway Black-Flash Flickering (`LiveEffects.cs`, `CuttTimeline.cs`, `CGSSStageMonitor.shader`):**
   - Root-caused the periodic black flashes on LED screens (`movie_A`, `movie_B`) and the back archway / center runway (`movie_C`) against decompiled `UVMovieResourceFrameAnim.GetUVByTime`: CGSS packs UV movie atlases **bottom-to-top (`row * cellH`)**, leaving unused black padding cells in the top rows (`V = [0.75..1.00]`), whereas `ApplyClipToMaterial` previously indexed top-to-bottom (`1 - (row + 1) * cellH`) with zero texel inset (`uv_movie_3012_001` `Count=15/16` flashed black every `1.0s`; `uv_movie_music3203_008` `Count=48/64` flashed black for `0.53s` every `1.6s`).
   - Switched `ApplyClipToMaterial` to bottom-to-top `row * cellH` with `0.5`-texel border inset, computed `playStartOffsetFrame / clip.Fps` at each clip's native frame rate (`UVMoviePlayer.SetOffsetFrame`), mapped `StageController._movieMaterialInfos` channels directly, removed the `1.18` clamp on `CGSS/StageMonitor` (`_MonitorColorPower = 2.0`), and applied `v.color * BgBL` ambient + `Offset -1, -1` (`rq > 2000`) to `StageDefaultUV` (`movie_C`).
2. **Eliminated Stage Floor & Footlight Z-Fighting + Added Planar Floor Mirror (`CGSSStageMirror.shader`, `CGSSAdditive.shader`, `LiveStage.cs`):**
   - Replaced the opaque dark-gray `CGSS/StageOpaque` fallback on `FX/MirrorReflection` / `PuppetMirrorReflection` (`md_stg_3012_Mirror` & `floor_hq_Mirror_*`, coplanar with the `Y = 0.0000` stage/room floor) with `CGSS/StageMirror` (`ZWrite Off`, `Offset -1, -1`, `Blend SrcAlpha OneMinusSrcAlpha`) driven by a `512x512` oblique planar reflection camera (`UpdatePlanarMirror`) gated by `Cutt` `environmentDataLists` (`mirror`, `mirrorReflectionRate`).
   - Added `Offset -1, -1` to `CGSS/Additive` (matching compiled `StageAddLight1` / `StageAdditiveUV`), stopped forcing `StageAddLightV` dual-color mode onto `StageAddLight1` washlights/footlights, and reset unused serialized `_Color=(0.5,0.5,0.5)` to `Color.white`.
3. **Live Jumbotron `MonitorCamera` (`dispID == 0`), `BillboardController`, `GlobalFog`, `PostBlit_Rich` / `PostBloom_Rich` & Solo MV Fixes (`LiveEffects.cs`, `LiveStage.cs`, `LivePostEffects.cs`, `CGSSLivePost.shader`, `CuttTimeline.cs`, `ViewerApp.cs`):**
   - Implemented live Jumbotron `MonitorCamera` (`512x288` `RenderTexture`, `monitorCameraPosKeys` + `monitorLookAtPosKeys` with skeleton-measured `ConstHeightFace`) bound whenever `monitorControlList` selects `dispID == 0` (preventing `dispID == 0` from indexing `uvmovie00`).
   - Removed the `ReadNodeValue` early exit after `monitorControlList` in `CuttTimeline` so tracks serialized later in `LiveTimelineWorkSheet` parse completely: `objectList` (`TopLight_A_01`/`B_02` `renderEnable=0`), `animationList` (`AnimeObjA` -> `StageController._animationObjects`), `environmentDataLists`, `globalLightDataLists`, `globalFogDataLists` (with `#pragma multi_compile_fog` across all character/stage/cyalume shaders), `postEffectKeys` (`_bloomDofWeight`), `postFilmKeys` / `postFilm2Keys` (`_PostFilmOffsetParam` 4-corner gradient), `facial1Set`, and `ripSyncKeys`.
   - Parsed per-track `flags` bitmasks in `bgColor1List` (`CharaColor` slot bitmasks separated from `FollowSpotLightController` floor decals), unclamped `BgBL` and `MovieColor*` (`0.0` dark intro, `0.05` bridge spotlight solo, `1.30x` HDR chorus), implemented `BillboardController` (`LockYAxis` / `LockZAxis` / `Free`), and kept `1`-motion solo MVs (`CharaMotionNum == 1`, e.g. Song `203` `ステップ！`) as `1` solo performer while preserving user-selected costumes.


## 2026-12-09 — Authentic Facial State Machine, `5-Idol / Solo` Toggle & `formationOffsetSet` / `cameraLayerKeys` / Height-Scale Camera Alignment (`Song 203` `ステップ！`)

### What was done
1. **Facial Expression State Machine, Crossfade `PlayableGraph`, `SpecialFace` Wink & `M_Cheek` Blush (`FaceSet.cs`, `CuttTimeline.cs`, `ViewerApp.cs`, `CharacterBuilder.cs`):**
   - Rewrote `FaceSet` around one persistent 3-layer (`mouth`, `eyeR`, `eyeL`) `PlayableGraph` with 2-input `AnimationMixerPlayable` smooth crossfades driven by `eyeSpeed`/`mouthSpeed`, frozen 1-frame pose clips (`SetTime(0.0); SetSpeed(0.0)`), `AnimatorCullingMode.AlwaysAnimate`, and instant seek-snap on timeline jumps.
   - Replaced inverted eye/mouth clip mappings in `ViewerApp` with the exact `ac_chr*` `AnimatorController` state table (`EyeL/RFlag`, `MouthFlag`, `MouthSizeFlag`, `LipSyncKey.IsSmall`), matched `LipSyncController.AlterUpdateFacialNew` mouth priority (latest non-Nop mouth key overrides rip-sync; Nop returns mouth to `ripSyncKeys`), and wired `3d_chara_data.unity3d` `"SpecialFace"` + `"Cheek"` tables so Mio's signature wink (`faceFlag = 234 -> face01` at `f2426..2484` and `f2634..2758`) and `M_Cheek` blush render cleanly without face stacking.
2. **Working `5-Idol Unit` / `Solo Idol` Live Toggle (`ViewerApp.cs`, `LiveStage.cs`):**
   - Fixed `StartSong(songId, keepPlayback)` so solo MVs (`CharaMotionNum <= 1` with 1-idol lineup) default to `Solo Idol` when first selected, while toggling `5-Idol Unit` / `Solo Idol` preserves the user's choice and current playback time (and keeps forced follower slots on-stage when solo-MV backup tracks park off-stage at `posY = 1000`). Added `--unit 0|1` CLI override and `Application.runInBackground = true`.
3. **Exact 30 s Camera Framing, `formationOffsetSet`, `cameraLayerKeys`, `Character3DBase.SetScale` & Bezier Curves (`CuttTimeline.cs`, `LiveStage.cs`, `CharacterBuilder.cs`, `BodyCatalog.cs`):**
   - Parsed and evaluated `formationOffsetSet` (`centerKeys`, `left1Keys`, `right1Keys`, `left2Keys`, `right2Keys`) onto each dancer's stage anchor (`Step!` moves Mio to `(+0.95, +1.00)` at `30.3 s`, `(-0.68, +0.50)` at `31.0 s`, and `(+4.80, +2.00)` at `32.4 s`) while keeping `ConstHeight*` anchored to static `_liveCharaInitialPosition`.
   - Parsed and applied `cameraLayerKeys` (`layerOffset * (heightCm - 127) / 55`, matching `LiveTimelineControl.GetPositionWithCharacters`), implemented `Character3DBase.SetScale()` (`(heightCm + 8) / charaHeight` from `chara_data.json` `height` and T-pose `Head_Height`/`Neck`), captured T-pose `InitialHeadHeight`/`Chest`/`Waist` after scaling, fixed `Foot` (`floorY`) and `Face` (`+0.10f`), and fixed de Casteljau Bezier camera segments (`endPos + bezierPoints[i]`, including 1-point quadratic `InterpolateType == 2` segments).
   - Verified `0` build errors (`CGSSViewer.exe`), pixel-matched `Step!` frames (`f0600`, `f1240`, `f1840`, `f1870`, `f1894`, `f1960`, `f2450`, `f2660`, `f2800`), 5-idol toggle (`unit5_f1894`), `Song 1` regression (`song1_25s`), and `11/11` tests in `tests/`.


## 2026-12-13 — True Hide UI, HUD-Free Video Recording (+Audio Mux) & Validated 4-Format 3D Model Export (`GLB` / `glTF` / `FBX` / `OBJ`)

### What was done
1. **True Hide UI (`ViewerApp.cs`, `UiTheme.cs`):**
   - Added `H` / `Tab` / `Esc` toggle + top-bar `Hide UI (H)` button + `--hide-ui` CLI flag.
   - Hides 100% of HUD pixels when active (verified via `--hide-ui --shot-gui`); shows subtle `Show UI (H / Tab)` (and `■ REC` when recording) only while hovering the top-right corner or for 2.5 s immediately after hiding, while keeping playback, camera, and recording hotkeys active.
2. **HUD-Free Video Recording with Synced Song Audio (`VideoRecorder.cs`, `ViewerApp.cs`):**
   - Implemented `VideoRecorder` rendering directly from the 3D camera (`DefaultHDR -> ARGB32` blit matching `LivePostEffects` / `SavePng`), streaming raw RGB24 frames into `ffmpeg` (discovered dynamically on `PATH` / `FFMPEG_PATH` with zero hardcoded paths, or PNG sequence fallback) to write `1280x720` / `1920x1080` `30`/`60 fps` H.264 `yuv420p` (`+faststart`) `.mp4` under `work/recordings/`.
   - Uses fixed-timestep `Time.captureFramerate` for zero dropped frames and muxes the active song's OGG audio track at the exact recorded start offset (`AAC 192k stereo`).
   - Exposed via top-bar `● Rec (F9)` / `■ REC`, `Cam & Export` inspector (`720p`/`1080p`, `30`/`60 fps`, `Folder`), `F9` hotkey, and CLI `--record <path> --record-secs <sec> --record-fps <fps> --record-res <WxH>`.
   - Verified end-to-end on Song `203` (`ステップ！` @ `30.0s`, `2.5s @ 30fps`): `ffprobe` confirmed `h264 1280x720 yuv420p 75 frames (2.500s)` + `aac 44100Hz stereo`, and extracted frames confirmed clean HUD-free concert footage.
3. **Overhauled 4-Format 3D Model Export & Strict Validator (`ModelExporter.cs`, `SerializedFile.cs`, `BundlePlatform.cs`, `BundleDiskCache.cs`, `tools/validate_export.py`, `tests/test_exporters.py`):**
   - Added **GLB** (self-contained binary glTF 2.0 with embedded PNG bufferViews), upgraded **glTF 2.0** (`.gltf` + `.bin` + `.png`), upgraded **ASCII FBX 7.4** (`GlobalSettings`, `Definitions`, `LayerElementNormal`, `LayerElementUV`, `LayerElementMaterial`, `Layer`, `Material`/`Texture`/`Video`), and added **Wavefront OBJ + MTL** (`.obj` + `.mtl` + `.png`), exposed via top bar (`GLB`, `glTF`, `FBX`, `OBJ`, `Folder`), `Cam & Export` tab, and CLI (`--export-glb`, `--export-gltf`, `--export-fbx`, `--export-obj`).
   - Fixed all geometry/rigging/material defects caught during validation:
     - Patched `m_IsReadable` / `m_KeepVertices` / `m_KeepIndices` in `SerializedFile.PatchMeshesReadable` during `BundlePlatform.RetargetCore` (with disk-cache key bump `v1r` and `BakeMesh` fallback) so `_hq` non-readable bundles (e.g. `0234_3201_hq`) export with full skinning (`104` joints on Mio Honda body + facial rig).
     - Full Unity LH -> glTF/FBX/OBJ RH conversion ($S = \operatorname{diag}(-1, 1, 1)$), flipped triangle winding, glTF V-coordinate flip `(u, 1-v)`, per-`SkinnedMeshRenderer` glTF skins on scene-root identity nodes (§5.22), exact `G9` float32 `POSITION` `min`/`max`, unit normals, normalized `WEIGHTS_0`, visible-only filtering (excluding disabled `M_Cheek`), unique material names (`CGSS_Opaque_<tex>`, fixing OBJ/MTL material name collisions), and `BakeMesh(baked, true)` * `smr.transform.localToWorldMatrix` (fixing height-scale neck gap in FBX/OBJ).
   - Built `tools/validate_export.py` (strict schema, alignment, unit-normal, weight-sum, PNG decode, full FK skinning round-trip `M_world(joint) * IBM * v`, and textured orthographic software renderer) and verified pixel-perfect 0.0000 m bounding agreement across GLB/glTF/FBX/OBJ for both Mio Honda (`0234_3201_hq`, `1.6894 m`, `104` joints) and Chihiro (`0020_9001`, `1.6198 m`, `75` joints).
   - **Upgraded to Unified Single-Armature Rig + Full Rigged Binary FBX 7.4 (`ModelExporter.cs`, `tools/validate_export.py`, `tests/test_exporters.py`):**
     - Replaced static ASCII FBX with full **Binary FBX 7.4** (`Kaydara FBX Binary`, v7400) exporting `NodeAttribute::LimbNode` + `Model::LimbNode` bone hierarchy (`Lcl Translation` / `Lcl Rotation` XYZ Euler), `Deformer::Skin` + per-bone `Deformer::Cluster` (`Indexes`, `Weights`, bone-space `Transform = W_bone^-1 * W_mesh`, `TransformLink = W_bone`, `TransformAssociateModel`), `Pose::BindPose`, `ByPolygonVertex` UV layers, embedded `Video.Content` + side-by-side PNGs, and Autodesk-valid `FileId`/`CreationTime`/`FooterId` 16-byte aligned footer.
     - Unified the body & head skeletons across GLB, glTF, and Binary FBX 7.4 by merging duplicate head `Neck`/`Head` bones onto body `Neck`/`Head` (zero duplicate bone names, unit scale `(1,1,1)`, single glTF `skin` with `"skeleton": 0`, `178` bones on Mio Honda `0234_3201`).
     - Verified `0234.fbx` directly against **Unity 2022.3.62f3's official Autodesk FBX SDK (`ModelImporter`)**: `0` errors, `178` bones (`Hip`/`Neck`/`Head`/`Eye_L`), `2` `SkinnedMeshRenderer`s (`82` + `53` active bone clusters), exact `worldPos + bindpose == (0,0,0)`, exact `0.000..1.689 m` bounds, and all 4 materials + 3 PNG textures auto-linked; verified posed `+30°` `Head` rotation deforms `M_Head` identically (`0.1031 m`) in both Binary FBX and GLB.
   - Passed `12/12` tests in `tests/` (including expanded `test_exporters.py` and `test_hardcode_lint.py`).

4. **Exact `PostBlit_Rich` Rational Vignette / `InverseVignette` & `PostBloom_Rich` Overexposure Fix (`CuttTimeline.cs`, `LivePostEffects.cs`, `CGSSLivePost.shader`):**
   - Root-caused blown-out pure-white faces in Live MVs (e.g. Song `1` `お願い！シンデレラ` @ `00:24` / frame `1454`, where `postFilm2Keys` activates `filmMode=5` `VignetteAdd` + `InverseVignette` with `filmOffsetParam=(-0.62, -0.44)`, `filmOptionParam=(0.34, 0.23)`, `filmPower=0.58`): `CGSSLivePost.shader` previously ignored `_PostFilmOffsetParam` and `_PostFilmOptionParam` in vignette modes and added `+0.58` pure white straight onto screen center instead of radiating from the off-center top-right corner (`uv=(1.12, 0.94)`).
   - Extracted and ported Cygames' exact compiled GLES3 `Cygames/ImageEffects/Rich/PostBlit_Rich` shader math from `3d_shader03.unity3d`: parsed & interpolated `PostFilmKey.FilmOption` (`filmOptionParam`) in `CuttTimeline.cs`, wired `_Film1Option`/`_Film2Option` in `LivePostEffects.cs`, implemented the exact rational vignette falloff `t = saturate(dot((uv + offset - 0.5)*2, ...) * opt.x); vig = t / (t + (1 - t) * opt.y)` (plus `InverseVignette`, exact `Mode 3` `Mul` without `grad.a`, `Mode 7` `Monochrome` weighted by `color0.a`, and `Mode 8` `Noise`), and removed the bogus `0.05` floor on `_BloomWeight` so `bloomDofWeight == 0` disables bloom cleanly.
   - Rebuilt `CGSSViewer.exe` (`74.3 MB`, `0` errors), visually verified Song `1` (`t = 0.5s, 5.0s, 24.0s, 24.3s, 24.5s, 25.5s`) and Song `203` `Step!` (`t = 30.0s, 40.8s`), and verified `12/12` tests in `tests/` pass.
5. **Depth of Field (`PostDofBloom_Rich`), Ground Shadows (`Chara/Shadow`) + Follow-Spot Floor Decals & SSR Costume Shaders (`CharaTexFlake` / `CharaTexLuminous`):**
   - **Depth of Field (`CuttTimeline.cs`, `LivePostEffects.cs`, `CGSSLivePost.shader`, `ViewerApp.cs` + `ShadowCaster` depth passes on `CGSSOpaque`, `CGSSStageOpaque`, `CGSSStageMonitor`, `CGSSStageSplat`, `CGSSStageWater`):**
     - Ported Cygames' exact `PostEffectLive3D.PrepareDofParam` (`focalDist01`, `_dofSmoothness = 0.5`, `_CurveParams = (1/curve, 1/curve, focalDist01 + 0.5 * forcalSize / range)`), Pass 7/8 background & `dofQuality == 5` foreground CoC from `_CameraDepthTexture`, half-res CoC-weighted separable 7-tap `WeightedBlur` (zero halo bleeding on foreground silhouettes), full-res depth edge composite, and exact `PostDofBloom_Rich` CoC-modulated bloom (`lerp(_bloomDofWeight, 1.0, coc)`).
     - Parsed full `PostEffectKey` DoF fields (`forcalSize`, `blurSpread`, `charactor`, `dofQuality`, `dofForegroundSize`, `dofFocalPoint`, `kAttrUseFocalPoint`, `kAttrDisableDOFBlur`) and tracked the focused dancer's `Chest`/`Head` bone in `ViewerApp`.
   - **Character Ground Shadows & Follow-Spot Floor Decals (`CGSSCharaShadow.shader`, `CuttTimeline.cs`, `LiveEffects.cs`, `ViewerApp.cs`):**
     - Created `CGSSCharaShadow.shader` porting `Cygames/3DLive/Chara/Shadow` (`Blend DstColor Zero`, `1 - tex * (1 - _ShadowColor) * _ShadowIntensity`), loading official `pf_stg_shadow_0001` (`3d_charaeffect_shadow_0001.unity3d`) and `tx_stg_spotlight_0001` (`3d_charaeffect_spotlight_0001.unity3d`) from cache with procedural radial disk fallback.
     - Added per-dancer height-faded ground shadows (`fakeShadow` tracking `Hip`/`Waist` XZ over each dancer's stage floor `root.position.y`, climbing risers automatically) and Cutt-animated `3.4m` additive follow-spot light pools (`FollowSpotLightController` driven by `CuttTimeline.EvaluateFollowSpot`).
   - **SSR Dress Shaders (`CGSSOpaque.shader`, `CuttTimeline.cs`, `CharacterBuilder.cs`, `CharaLuminousAnimator.cs`):**
     - Ported `Cygames/3DLive/Chara/CharaTexFlake` (view-dependent micro-facet sequin sparkle reflection via `_SpecTex`, `_flakePower`, `_flakeDecrease`, `_flakeColor * _flakeIntensity` masked by `_ControlMap.g`).
     - Ported `Cygames/3DLive/Chara/CharaTexLuminous` (rational scanline glow along `uv.y` or `SCROLL_X` `uv.x` blending `_lumBaseColor` / `_lumChGColor` via `_ControlMap.g`, driven at runtime by `CharaLuminousAnimator` evaluating `_lumCurveCtrlPt1..4`, `_lumScrSpd`, and `_lumScrRev`).
   - Rebuilt `CGSSViewer.exe` (`74.4 MB`, `0` errors), visually verified Song 1 (`5.0s, 6.0s, 22.0s, 24.3s, 25.5s`), Song 203 `Step!` (`30.0s, 30.5s, 40.8s`), `CharaTexFlake` (`0270_3606` across yaw angles), and `CharaTexLuminous` (`0150_1906`, `0124_1634`), and verified `12/12` tests in `tests/` pass.
6. **Complete Story / Commu Overhaul — CRI HCA Cipher-56 Audio Decryption, Exact Command Script Parser, 2D Layered Portraits/Backgrounds & 6,743-Story Browser (`games/cgss.yaml`, `tools/codegen/generate.py`, `AcbAudio.cs`, `StoryAudio.cs`, `StoryScript.cs`, `StoryCatalog.cs`, `StoryVisuals.cs`, `UiTheme.cs`, `ViewerApp.cs`, `docs/formats/cri-audio.md`):**
   - **Fixed Broken Story Audio (CRI HCA Cipher-56 Decryption + BGM/Voice/SE Channels):**
     - Root-caused static/noise playback in all story voice, BGM, and SE ACBs (`c/story_*.acb`, `b/bgm_*.acb`, `s/se_*.acb`): every HCA stream uses `ciph_type = 56`, while `AcbAudio` previously passed `HcaKey = 0` (bypassing decryption in `ClHcaSharp`).
     - Extracted CGSS's exact CRI HCA key from pinned `work/apk/base.apk :: assets/bin/Data/level0` (`CriWareInitializer.decrypterConfig.key = 59751358413602` / `0x00003657F27E3B22`, verified bit-for-bit against `vgmstream-cli` r2168), added it to `games/cgss.yaml` -> codegen `CgssFormat.CriHcaKey`, and wired it into `AcbAudio.cs` (with optional `CGSS_HCA_KEY` env override).
     - Upgraded `StoryAudio.cs`: honored `cmd=61` voice bank ID, fixed BGM bundle-name comparison and `cmd=11 ["stop"]`, added dedicated SE `AudioSource` + cached cue playback for `cmd=30` (`s/se_commu.acb`), stopped stale voices on unvoiced lines, and added voice replay (`R`) and mute toggle (`M`). Verified clean PCM dynamics (`b/bgm_commu_regular.acb`: `peak=0.905 rms=0.172`, `story_1000001_001`: `peak=0.890 rms=0.175`, `se_commu_door_1`: `peak=0.242 rms=0.011`).
   - **Fixed Broken Story Text & Command State Machine (`StoryScript.cs`):**
     - Replaced heuristic `IsProse` row dumping with CGSS's exact command ID state machine (`cmd=0` Title, `cmd=1` Synopsis, `cmd=2` Chara Disp `[id, slot, costume, face]`, `cmd=4` Costume Change, `cmd=5` Face Change, `cmd=6` Active Speaker Focus, `cmd=7` Background ID, `cmd=8` Print chunks merged cleanly until `cmd=12` WaitTouch, `cmd=9` Label, `cmd=10` Branch Jump, `cmd=11` BGM/Stop, `cmd=13` Interactive Choices, `cmd=14` Voice Cue, `cmd=20/21` Chara Show/Hide, `cmd=30` SE, `cmd=36` Location Caption, `cmd=61` Voice Bank ID), plus `{0}P`/`{0}` Producer placeholder replacement (`story_1000001` cleanly consolidates from `528` broken fragments to `141` exact spoken bubbles aligned 1-to-1 with `138` voice cues).
   - **Added 6,743-Story Browser & Full Visual Novel Stage (`StoryCatalog.cs`, `StoryVisuals.cs`, `UiTheme.cs`, `ViewerApp.cs`):**
     - Built `StoryCatalog.cs` indexing all `6,743` cached stories against `story_detail.json` and `story_category.json` (`Main: 83`, `Event: 2,463`, `Idol: 2,071`, `Mem: 950`, `Extra: 1,176`) with category tabs, instant title/idol/ID search, voiced-only filter, and collapsible virtualized left panel.
     - Upgraded `StoryVisuals.cs` to render exact `cmd=7` backgrounds (`bg_c<id>.unity3d` via `story_art.json`, `1,635` mappings) and layered 2D character portraits (`chara_<id>_<costume>_base` + `_hair` + `_face_<nn>` positioned via `chara_face_position.json`) across `LL/L/LC/C/RC/R/RR` slots with active-speaker spotlighting, strictly clipped below the top navigation bar (fixing the header-overlap bug).
     - Added interactive choice buttons with real label/jump branching, Prev/Next history stack, Replay (`R`), Auto-advance (`A`), scrollable Dialogue Backlog (`L`), Mute (`M`), Backdrop cycle (`B`), Hide UI (`H`), and `--story-line <n>` / `--story-hide-browser` CLI flags.
     - Rebuilt `CGSSViewer.exe` (`74.4 MB`, `0` errors), visually verified Main `1000001` (lines `0`, `1`, and interactive choices `フリフリ`/`セクシー`), Event `5100101` (`アタシポンコツアンドロイド`), and Idol Training `2100001` (`cmd=4` dress transformation), and verified `12/12` tests in `tests/` pass.

## 2026-12-16 — 100% In-Game Parity FBX/GLB Export (Lightmaps, Control/Spec/Env Maps, Outline Normals, Vertex Colors, Cheek Blush, Facial Presets) & Standalone External WebGL2 FBX/GLB Viewer

### What was done
1. **Full In-Game Parity 3D Model Export (`ModelExporter.cs`, `FaceSet.cs`, `CharaLuminousAnimator.cs`, `ViewerApp.cs`, `tools/validate_export.py`, `tests/test_exporters.py`):**
   - Audited exported FBX/GLB against live in-game CGSS `CharaDefaultRich` / `Hidden/CharaOutline` / `CGSS/Cheek` / `FaceSet` and closed every missing feature gap:
     - **Companion Maps (embedded inside FBX `Video.Content` + GLB + side-by-side PNGs):** `_ControlMap` CGSS lightmaps (`R:Spec, G:Env/Flake/Luminous, B:Rim`, linked via FBX `Maya|TEX_ao_map`), `_SpecTex` specular/hair-highlight/flake-normal maps (`SpecularColor`), `_GlobalEnvTex` `tx_stg_env_common_hq` sphere-map matcap (`ReflectionColor`), `_OutlineTex` (`EmissiveColor`), and composited split-alpha RGBA cheek blush (`M_Cheek`, `_MainTex` + `_MainTexAlpha`).
     - **True Surface Normals + Preserved Welded Outline Normals + Vertex Colors:** Exported true sharp Rich surface lighting normals (`v.tangent.xyz`) into `NORMAL` / `LayerElementNormal`, exact unnormalized Cygames welded outline extrusion vectors (`v.normal`, baked crease-weight length preserved) into FBX `LayerElementTangent` (`CGSS_OutlineNormal`) & glTF `_CGSS_OUTLINE_NORMAL`, and per-vertex outline weight / Z-offset masks (`mesh.colors32`) into FBX `LayerElementColor` (`CGSS_OutlineMask`) & glTF `COLOR_0`.
     - **Toggleable `M_Cheek` Blush Mesh:** Included `M_Cheek` skinned to `Head` with FBX `Visibility = 0` (when neutral) / `1` (when blushing) and glTF `extras.cgssCheek`.
     - **Full Shader Uniforms + 14 In-Game Facial Presets:** Embedded `CGSS_*` user properties on FBX Materials, glTF `extras.cgss`, and `<stem>.cgss.json` sidecar capturing all Rich/Rim/Spec/Env/Outline/`CharaTexFlake`/`CharaTexLuminous` parameters (plus luminous scroll curves) and exact non-destructively snapshotted bone TRS deltas for all 14 `FaceSet` expressions (`normal`, `smile`, `laugh`, `wink`, `surprised`, `sad`, `shout`, `blink`, `serious`, `face01..12`).
2. **Standalone External FBX / GLB Parity Viewer (`tools/fbx_viewer.py`, `preview/fbx_viewer.html`):**
   - Built a zero-install local WebGL2 Three.js r160 viewer (`python tools/fbx_viewer.py`) loading actual exported `.fbx` & `.glb` files (plus drag-and-drop) outside Unity, with a raw Binary FBX `LayerElementTangent` parser and a full GPU-skinned WebGL2 GLSL port of `CGSSOpaque.shader` (`CHARA_MAIN` + `CHARA_OUTLINE` backface pass, `CharaTexFlake`, live-animated `CharaTexLuminous`) and `CGSSCheek`.
   - Includes Lightmap / ControlMap channel inspection modes (`CGSS Rich`, `Standard Phong`, `Diffuse`, `ControlMap RGB / R / G / B`, `SpecTex`, `Surface Normals`, `Outline Normals`, `Vertex Colors`), individual shader/outline/cheek/skeleton/wireframe toggles, all 14 live in-game facial presets, interactive bone poser sliders, live Export Parity Audit card, and Side-by-Side In-Game `CGSSViewer.exe` reference comparison.
   - Re-exported and visually verified `0234_3201` (Mio Honda, `178` bones, `11` textures, `4` lightmaps, `14` facial presets), `0270_3606` (`CharaTexFlake` SSR dress), and `0150_1906` (`CharaTexLuminous` SSR dress) in headless Chrome WebGL2 with `0` console errors/warnings, and passed `12/12` tests in `tests/`.
