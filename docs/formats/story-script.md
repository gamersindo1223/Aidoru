# CGSS Story Script Binary Format (`story_storydata_*`)

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`)
- **IL2CPP references:** `Plat.PlatAssetBundleName.STORY_DATA = "story_storydata_{0:D7}.unity3d"`, `Stage.StoryResourceController` (`TypeDefIndex: 16738`), `Stage.StoryScene` (`TypeDefIndex: 16748`).

## 1. Container & Binary Stream Layout
Inside `story_storydata_<7-digit-id>.unity3d` (after 16-byte LZ4 unwrap) sits a single Unity `TextAsset` (`storydata_<id>`). Its raw `m_Script` bytes form a contiguous stream of big-endian command records with **no file header and zero trailing padding**:

```text
Repeated until EOF:
  u16be  command_id
  Repeated until arg_len == 0:
    u32be  arg_len
    u8[]   obfuscated_arg   (arg_len bytes; omitted when arg_len == 0)
```

An exact parse must consume `at == data.Length`; any overrun or trailing byte indicates corruption and raises a parse error.

## 2. Argument Obfuscation & Text Encoding
Every non-empty argument (`arg_len > 0`) is Base64-encoded UTF-8 text whose **every 3rd byte (indices `0, 3, 6, ...`) is bitwise-inverted (`^ 0xFF`)**:

```python
raw = bytearray(payload)
for i in range(0, len(raw), 3):
    raw[i] ^= 0xFF
text = base64.b64decode(bytes(raw)).decode("utf-8").replace("\\n", "\n")
```

Line breaks inside dialogue strings are stored as literal two-character `\n` sequences and normalized to LF after UTF-8 decoding.

## 3. Command Semantics (Verified on `1000001`, `1000002`, `4000001`)
| `command_id` | Typical `args` | Meaning |
|---:|---|---|
| `0` | `[title]` | Episode title |
| `1` | `[outline]` | Synopsis / log summary |
| `2` | `[chara_id, slot, face, pose]` | Character sprite slot staging (`L`, `C`, `R`) |
| `8` / prose | `[speaker, text]` or `[narration]` | Dialogue / monologue line |
| `11` | `["bgm/bgm_commu_regular"]` | Start BGM (`bgm/<stem>` -> `b/<stem>.acb`) |
| `14` | `["voice_1"]` | Voice cue (`voice_<N>` -> 1-based stream `N-1` in `c/story_<id>.acb`) |
| `36` | `["事務所"]` | Background scene label |

## 4. Verification
- `story_storydata_1000001.unity3d`: `1,856` commands, `528` dialogue lines, `138` `voice_N` cues matching the exact `138` HCA streams in `c/story_1000001.acb`, `0` trailing bytes.
- Verified across `6,743` cached scripts (`1000002`: 414 lines, `4000001`: 63 lines).
