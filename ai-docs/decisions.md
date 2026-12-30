# Architectural & Plan-Alignment Decisions

## 2026-12-06 — Phase 0 Bootstrap & Plan Alignment

### D1. Keep the Unity 2022.3.62f3 standalone player stack + Python RE/codegen pipeline
- **Context:** `PLAN.md` §2 states *"Use the stack already present in the project. Do not switch engines or frameworks unless the existing one is impossible for the MVP"*. The project already has a working Unity 2022.3.62f3 standalone Windows player (`viewer/CGSSViewer`, matching the game client's Unity `2022.3.62f2` serialization line) and Python 3 offline RE/decode/export scripts (`tools/`, `decode/`).
- **Decision:** Keep Unity 2022.3.62f3 (C#) as the runtime viewer and Python 3 (`python -I`) for the reproducible RE pipeline (`tools/re/`), codegen (`tools/codegen/`), offline exporters, and automated golden/smoke/lint test suite (`tests/`).
- **Consequence:** Codegen emits both `/generated/cgss_schema.py` and `/generated/CgssGenerated.cs` from the same dump snapshot + `games/cgss.yaml`, keeping Python tools and the Unity player locked to identical constants, enums, and struct metadata.

### D2. Repository root is `G:\R\Aidoru`; game caches and dumps remain in-place and gitignored
- **Context:** `G:\R\Aidoru` holds both the canonical Unity viewer (`viewer/CGSSViewer`), the 75.4 GB content-addressed asset cache (`cache/`), the pinned client dump (`work/`), and the tools/docs.
- **Decision:** Initialize git at `G:\R\Aidoru`, freeze `broken` at `10ba8bf`, develop on `dev`, and gitignore `cache/`, `work/`, `decoded_cgss/`, `viewer/Data/`, `viewer/Build/`, `viewer/CGSSViewer-build/`, and third-party tool binaries (`tools/frida/`, `tools/Il2CppDumper/`).

### D3. Adapt layout without destructive moves (`PLAN.md` §3)
- **Context:** `PLAN.md` §3 explicitly says *"adapt to the existing structure, do not rewrite it for its own sake"*. Moving `viewer/CGSSViewer/Assets/Scripts` would invalidate Unity `.meta` paths and scene/build scripts.
- **Decision:** Keep `viewer/CGSSViewer/Assets/Scripts/{Assets,Audio,App}` as the viewer core/adapter tree alongside `/games/cgss.yaml`, `/tools/re/`, `/tools/codegen/`, `/generated/`, `/tests/`, `/docs/formats/`, `/PLAN.md`, `/PROGRESS.md`, and `/STATUS.md`.

### D4. Drop undelivered `SpineViewer` references and `UnityEngine.PhysicsModule` dependency
- **Context:** On audit, `broken` (`10ba8bf`) failed to compile for two reasons: (1) `ViewerApp.cs` referenced `SpineViewer`, whose `.cs` file was never created before an earlier session terminated; (2) `LiveEffects.cs` called `GameObject.CreatePrimitive(PrimitiveType.Quad)` and `GetComponent<Collider>()`, pulling in `UnityEngine.PhysicsModule` which is intentionally excluded from `Packages/manifest.json`.
- **Decision:** Remove the dangling `SpineViewer` references until post-MVP Spine support passes RE + parser + tests (Phase 7), and construct the unit quad mesh directly in `LiveEffects.UnitQuad()`. Both changes were committed atomically on `dev` (`aa27a5f`, `61d6275`) so the audit could execute the real binary.
