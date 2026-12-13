# CRI `@UTF` ACB, `AFS2` AWB, and HCA v2.0 Audio

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`)
- **IL2CPP references:** `Cute.SoundManager` (`TypeDefIndex: 5549`), `Plat.PlatAssetBundleName` (`MUSIC = "l/song_{0:D4}.acb"`, `STORY_VOICE = "c/story_{0:D7}.acb"`, `EVENT_BGM = "b/bgm_event_{0}.acb"`).

## 1. Container Hierarchy
1. **ACB (`@UTF` big-endian table):** Cue metadata table containing an embedded `StreamAwbTocWork` / `AwbFile` blob (or paired external `.awb` for `_part` multi-track stems).
2. **AWB (`AFS2` little-endian archive):** Embedded inside the ACB (at e.g. `0x3400` in `c/story_1000001.acb`, `0x0DC0` in `b/bgm_commu_regular.acb`):
   ```text
   0x00  char[4] magic            "AFS2"
   0x04  u8      version          1 or 2
   0x05  u8      offset_size      2 or 4 (bytes per wave offset entry)
   0x06  u16le   id_align         usually 2
   0x08  i32le   subsong_count    N (e.g. 138 cues in story_1000001.acb)
   0x0C  u16le   offset_align     usually 32 (0x20)
   0x0E  u16le   subkey           0 in CGSS (AWB subkey unused; HCA uses global key)
   0x10  u16le[N] wave_ids
   ...   u{16|32}le[N+1] raw_offsets (aligned up to offset_align to locate each HCA stream)
   ```

## 2. HCA v2.0 Stream Format
Big-endian chunked header (`"HCA\0"` masked with `0x7F` per byte when tag bits are set), terminated by CRC-16 (`poly 0x8005`):
- Mandatory chunks: `fmt\0` (`channelCount`, `sampleRate` u24be, `blockCount`, `encoderDelay`, `encoderPadding`), `comp` or `dec\0` (`blockSize`, quantization/band counts).
- Optional chunks: `vbr\0`, `ath\0`, `loop`, `ciph` (`cipherType = 56` on CGSS, encrypted with `CriWareInitializer.decrypterConfig.key = 59751358413602` / `0x00003657F27E3B22` from `assets/bin/Data/level0`, exposed via `CgssFormat.CriHcaKey`), `rva\0`, `comm`, `pad\0`.
- Passing key `0` to `ClHcaSharp` bypasses cipher 56 decryption and decodes encrypted bitstream bytes as full-scale noise; passing `CgssFormat.CriHcaKey` matches `vgmstream-cli` r2168 sample-for-sample (`8,000 / 8,000` identical samples on `c/story_1000001.acb`).
- Each fixed-size `blockSize` frame begins with sync word `0xFFFF` and ends with CRC-16, holding 8 subframes of 128 MDCT samples per channel (`1,024` samples/block).

### Critical BitReader Quirk (Fixed)
At exact frame boundaries, `DequantizeCoefficients` can request a `0`-bit `Peek(0)` when `currentBit == dataSize` (resolution `0` band at end of block). Indexing `data[currentBit >> 3]` without guarding `bits == 0` throws `IndexOutOfRangeException` on stereo BGMs (`b/bgm_commu_regular.acb`, `blockSize=682`, `2,559` blocks). Guarding `if (bits == 0) return 0;` resolves all stereo tracks cleanly.

## 3. Verification
- `c/story_1000001.acb`: `138` streams; stream 0 = `44,100 Hz`, mono, `182,521` samples (`4.139 s`), matches `vgmstream-cli` r2168 metadata and non-zero waveform.
- `b/bgm_commu_regular.acb`: `1` stream, `44,100 Hz`, stereo, `2,619,692` samples (`59.403 s`), all `2,559` blocks decoded with 0 CRC errors.
- `l/song_*.acb`: `541 / 541` cached songs decoded cleanly (`0` failures).
