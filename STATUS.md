# STATUS.md

| Game | Engine | Client version | Asset format | Encryption | RE status | Pipeline | Parsers | Tests | Viewer status | Export | Last update |
|---|---|---|---|---|---|---|---|---|---|---|---|
| cgss (`jp.co.bandainamcoent.BNEI0242`) | Unity 2022.3.62f2 | 11.7.0 (439) | 16B LZ4 container -> UnityFS (v7/v8) + SQLite master + CRI ACB/AWB (HCA) + cysp + storydata | None on bundles/HCA (subkey 0); story args stride-3 XOR `0xFF` + Base64; LocalData AES-256 | in progress | not started | in progress | not started | in progress | in progress | 2026-12-06 |

## Feature Checklist

- [x] Git: broken frozen, dev active
- [ ] Config-driven, hardcode lint passing
- [ ] RE complete and documented
- [ ] One-command pipeline
- [ ] Parsers with golden tests
- [ ] Smoke test
- [ ] Model viewer
- [ ] Textures
- [ ] Animation playback
- [ ] Audio
- [ ] Camera and lighting
- [ ] glTF export
- [ ] FBX export
- [ ] Asset browser
- [ ] Lazy loading and cache
- [ ] Streaming for large files
- [ ] Update detection and schema diff
