# PLAN.md: Game Asset Viewer (UmaViewer-style)

Target game: **THE iDOLM@STER CINDERELLA GIRLS Starlight Stage** (`cgss`).
Goal: load the game's official assets and let the user view models, textures, animations, and audio, then export them.

## 1. Non-negotiable rules

### 1.1 Git
- `broken` branch holds the frozen initial snapshot (`10ba8bf`) and is never modified, rebased, or deleted.
- Active development happens on `dev`, branched from `broken`.
- Small, logical, imperative commits; milestone tags (`v0.1-re-done`, `v0.2-pipeline`, `v0.3-mvp`).
- Never force-push or rewrite history on `dev`.
- `.gitignore` excludes raw game files, dumps, extracted assets, caches, keys, `.env`, and build output.

### 1.2 No hardcoding
- Game paths, install locations, CDN/manifest URLs, app/client versions, bundle names, file extensions, magic bytes, XOR/AES keys, IVs, offsets, struct layouts, enum values, bone/skeleton mappings, shader names, and platform strings live in `games/cgss.yaml`, `.env`, or `/generated/`.
- Secrets live in `.env` (gitignored) with variable names documented in `.env.example`.
- Offsets, field layouts, and type definitions are generated from the IL2CPP dump into `/generated/`.
- A hardcode lint (`tests/test_hardcode_lint.py`) fails if forbidden literals (URLs, key-like hex strings, machine-specific absolute paths, package IDs) appear outside config/generated/test-fixture declarations.

### 1.3 Reverse engineering first
- Derived from the pinned official client (`11.7.0`, versionCode `439`) and its IL2CPP dump (`libil2cpp.so` + `global-metadata.dat` v31).
- Client version and SHA-256 hashes are pinned in `games/cgss.yaml` and verified by the pipeline.

## 2. Working protocol
- `PROGRESS.md`: chronological session log (date, done, learned, next, blockers).
- `docs/formats/`: one document per asset/container format with layout, header, compression/encryption, versioning, quirks, and verification.
- `docs/decisions.md`: architectural and plan-alignment decisions.
- `STATUS.md`: single-row tracker table + MVP/post-MVP checklist.
- Fail loudly with file, offset, expected vs actual context.

## 3. Repository layout (adapted to existing structure)
- `/games/cgss.yaml` — per-game configuration (no secrets)
- `/.env`, `/.env.example` — local paths/secrets and template
- `/tools/re/` — reproducible RE pipeline (`run.py`: `fetch -> dump -> decrypt -> codegen`) + update detector
- `/tools/codegen/` — generators producing `/generated/` C# and Python definitions from IL2CPP dump
- `/generated/` — deterministic generated definitions (committed with provenance header)
- `/viewer/CGSSViewer/` — Unity 2022.3.62f3 standalone Windows viewer (`Assets/Scripts/Assets`, `Assets/Scripts/Audio`, `Assets/Scripts/App`)
- `/decode/` & `/tools/` — Python offline decoders, exporters (glTF/FBX), and index builders
- `/tests/` & `/tests/golden/` — hardcode lint, golden-file parser tests, round-trip tests, exporter re-import tests, end-to-end smoke test
- `/docs/formats/`, `/docs/decisions.md`, `/PLAN.md`, `/PROGRESS.md`, `/STATUS.md`

## 4. Phases
- **Phase 0: Bootstrap** — Git `broken`/`dev`, build & runtime audit, `PROGRESS.md`, `STATUS.md`, `docs/decisions.md`, `games/cgss.yaml`, `.env.example`, `.gitignore`.
- **Phase 1: Reverse engineering** — Pin client `11.7.0` hashes, verify dump outputs, map full delivery/load path, document every format in `docs/formats/`.
- **Phase 2: Reproducible RE pipeline** — `python -I tools/re/run.py --game cgss` running `fetch -> dump -> decrypt -> codegen` (individually or chained) with deterministic outputs and run manifest.
- **Phase 3: Parsers and tests** — Config/codegen-driven parsers, hardcode lint passing, golden-file tests for every parser, and real-asset end-to-end smoke test.
- **Phase 4: Viewer MVP** — 3D models, all CGSS texture formats (including Unity 2022.3.40f1 SerializedFile v22 Texture2D + ETC1/ETC2/RGBA32/RGB565), animations (play/pause/scrub/loop/speed/clip select), audio (ACB/HCA + OGG transport), camera & lighting (orbit/pan/zoom/reset/light intensity & dir/bg color), glTF + FBX export (mesh, skeleton, skin weights, materials, textures, animations, verified on re-import), and manifest-driven asset browser with search and type/category filters.
- **Phase 5: Performance** — Lazy metadata-first loading, disk cache keyed by `(bundle_hash, pipeline_version)` + in-memory LRU, chunked/streaming reads for large archives, off-UI-thread decoding, progress + cancel UI, benchmark report in `reports/perf.md`.
- **Phase 6: Update handling** — Version check, staging run, schema diff on `/generated/`, format signal diff, test execution, `reports/update-<version>.md` without auto-promotion.
- **Phase 7: Post-MVP** — Scenes (3D live stages + rooms), UI elements (cards, 2D sprites, comics, story staging), and effects (UV movies, cyalume), each gated by RE + parser + tests + viewer support.
