# CGSSViewer — the playable viewer

`viewer/CGSSViewer` is a **Unity player application**, not an EditorWindow. It reads
the downloaded CGSS cache directly: there is no unpack, convert or patch step
between "assets are on disk" and "the app shows them".

Built with Unity **2022.3.62f3**. Player output: `viewer/Build/CGSSViewer.exe`.
The canonical project is `viewer/CGSSViewer`; `viewer/CGSSViewer-build` is a
timestamp-preserving copy used for batch builds while the Editor holds the
canonical project open.

For reinstall/rebuild-from-scratch steps, see
[cgss-viewer-reproduce.md](cgss-viewer-reproduce.md).

## Run

```
CGSSViewer.exe                              # idol viewer, first idol
CGSSViewer.exe --chara 0020 --costume 9001  # a specific idol/costume
CGSSViewer.exe --face smile --acc 0003      # expression + accessory
CGSSViewer.exe --song 1                     # MV playback
CGSSViewer.exe --comic comic_002            # 4-koma reader
CGSSViewer.exe --story 1000001               # story reader (decoded dialogue)
CGSSViewer.exe --story 1000001 --stories     # print the script and quit
CGSSViewer.exe --jukebox                     # song player with the MV running
CGSSViewer.exe --shot out.png               # one full-body screenshot, then quit
CGSSViewer.exe --faces DIR / --accs DIR / --lives DIR / --comics DIR
CGSSViewer.exe --songs                      # print the song table, then quit
CGSSViewer.exe --root G:/R/Aidoru           # override the asset root
```

Asset discovery order: `--root`, then `Data/bundles.bin` beside the exe, then
`viewer-root.txt` beside the exe or in the project, then `G:/R/Aidoru`.
The cache needs `viewer/Data/bundles.bin` (manifest) and `cache/<2 hex>/<hash>`
(content-addressed bundles) — nothing else. Song audio, when exported, lives in
`viewer/Data/audio/song_<music id>.ogg`; the viewer marks those songs with ♪ in
the list and plays them with the MV.

## Controls

| key | action |
|---|---|
| right-drag / wheel | orbit / zoom (hands over the game camera) |
| ← / → | previous / next idol (or comic panel in comic mode) |
| ↑ / ↓ | costume |
| F / G | cycle facial expression |
| A / Z | cycle accessory |
| `[` / `]` | cycle attachment bone (head, temple, hands) |
| L | song list |
| N / B | next / previous song |
| space, `,`, `.` | play-pause, scrub back, scrub forward |
| C | try the stage camera rig instead of the orbit camera |
| M | toggle the comic reader |
| Y | enter/leave the story reader |
| space / → (story) | next dialogue line; ← goes back |
| R / Tab / Esc | reframe / hide panels / quit |

## How the assets work in a Windows player

Three format problems are solved in memory, at load time:

1. **Container** — each cached file is `[u32 100][u32 rawSize][u32 compressedSize][u32 method=1]`
   followed by a raw LZ4 block. `BundleHost.Unwrap` expands it to UnityFS.
2. **Platform** — CGSS bundles are Android (build target 13); a player refuses them.
   `BundlePlatform.Retarget` rewrites the serialized files' target-platform int to
   StandaloneWindows64 (19) and emits the archive with uncompressed blocks. It
   understands archive v7 and the v8 `0x200` block-alignment flag. On any surprise
   it returns null and the original bytes are used (still fine in the Editor).
3. **Textures** — the player refuses ETC textures outright ("ETC1 compressed
   textures are not supported when publishing to Standalone"), so they arrive
   blank. `SerializedFile` + `BundleTextures` pull the image bytes out of the
   archive and decode ETC1 and RGB565 into RGBA32. The ETC1 decoder was checked
   pixel-for-pixel against the Editor's own decode of five textures in two
   bundles (0 differing pixels in every one).

Older bundles (SerializedFile v17, e.g. comic panels) lack three Texture2D fields
present in v22; the reader handles both layouts.

## What is implemented

- **Idol assembly** — head prefab + body mesh + body texture, head hung on the
  body's `Neck` by a rigid alignment of the two `Head` bones. Works across the
  roster; 243 idols, 927 costumes, 62 bodies in the current cache.
- **Expressions** — the head bundle's `AnimatorController` exposes 58 one-frame
  clips (eye L/R and mouth shapes). `FaceSet` plays a triple through a
  `PlayableGraph`; 14 presets, including smile, wink, laugh, surprised and the
  game's numbered face sets.
- **Accessories** — `3d_md_acc*` meshes with their `3d_tx_acc*` atlases, hung on
  `Head_Attach` (or the other attach bones). 30 of 33 panels in the cache render;
  `0043`, `0044` and `0046` are empty placeholders in the game data.
- **Live / MV** — `3d_live.unity3d` is itself the song table: 610 rows giving the
  choreography (`cutt`), camera, dance clip and stage. The app plays the game's
  dance clip on the body, loads the stage geometry and formation rig, and offers
  transport controls. Verified on song 1 (`an_chr_son1001_01_legacy`, 131.87 s).
- **Comics** — 383 `_m` panels, decoded from inline RGB565 textures and shown in
  a dedicated reader.
- **Story scenes** — 6,743 `story_storydata_*` scripts. The TextAsset is a stream
  of big-endian command rows whose arguments are Base64 UTF-8 with every third
  byte inverted; `StoryScript.cs` decodes it offline, converts the script's
  literal `\n` escapes to line breaks, selects speaker/text rows by shape, and
  the reader shows dialogue one line at a time. Verified on
  story 1000001: 1,856 commands, 528 dialogue lines, zero trailing bytes.
- **Song audio** — `tools/export_song_audio.py` converts the game's CRI ACB/HCA
  files to OGG Vorbis once, offline (vgmstream + ffmpeg). The player streams
  those files, syncs them with the dance transport, and marks available songs
  with ♪. Verified on song 1: `song_1001.ogg`, 126.17 s.

## Known gaps

- **Game camera** — some `3d_cutt_ac_*` clips do not animate nodes in the
  matching `3d_cutt_*` rig; the app's orbit camera is the default for that reason.
- **Master data** — the aggregated master DB was found offline as a 116 MB
  SQLite file in `work/assets/_raw` (908 tables) and is dumped to
  `viewer/Data/master` by `tools/dump_master.py`. The viewer reads
  `labels.bin` (20 MB flat index, sub-second) with `labels.json` as fallback,
  and shows real idol and song names in the lists, status line and `--songs`
  output. Table choice is schema-driven: among the tables containing the
  requested ids, the loader picks the best coverage, so no table name is
  hardcoded. See [cgss-viewer-reproduce.md](cgss-viewer-reproduce.md).

Verification images: `viewer/preview/app_0020.png` (full idol), `viewer/preview/face2/`
(expressions), `viewer/preview/acc/sheet.png` (accessories), `viewer/preview/live/`
(MV frames), `viewer/preview/comics/` (4-koma panels).
