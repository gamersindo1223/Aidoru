# STATUS.md

| Game | Engine | Client version | Asset format | Encryption | RE status | Pipeline | Parsers | Tests | Viewer status | Export | Last update |
|---|---|---|---|---|---|---|---|---|---|---|---|
| cgss (`jp.co.bandainamcoent.BNEI0242`) | Unity 2022.3.62f2 | 11.7.0 (439) | 16B LZ4 container -> UnityFS (v6/v7/v8) + SQLite master + CRI ACB/AWB (HCA) + cysp + storydata | None on bundles; CRI HCA cipher 56 (client key via `CgssFormat.CriHcaKey`); story args stride-3 XOR `0xFF` + Base64; LocalData AES-256 | done | done | done | done | done | done | 2026-12-28 |

## Feature Checklist

- [x] Git: broken frozen, dev active
- [x] Config-driven, hardcode lint passing
- [x] RE complete and documented
- [x] One-command pipeline
- [x] Parsers with golden tests
- [x] Smoke test
- [x] Model viewer
- [x] Textures
- [x] Animation playback
- [x] Audio
- [x] Camera and lighting
- [x] glTF export
- [x] FBX export
- [x] Asset browser
- [x] Lazy loading and cache
- [x] Streaming for large files
- [x] Update detection and schema diff
