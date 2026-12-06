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
