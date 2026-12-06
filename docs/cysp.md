# cysp — Cygames Spine container (CGSS)

`.cysp` = custom Spine **2.1.27C** container used by THE iDOLM@STER Cinderella Girls
Starlight Stage (`jp.co.bandainamcoent.BNEI0242`). Reverse-engineered from the
`Spine/SkeletonBinary` fork in `libil2cpp.so` (`ReadSkeletonDevisionCyspSkeleton` /
`ReadSkeletonDevisionCyspAnimation`, RVA `0x4FF2134` / `0x4FF2CD8`).

**No encryption** — the payload is a plain Spine binary; the container only adds a
chunk table so the game can stream animations lazily.

## Layout

```
0x00  magic "cysp"
0x04  u32 = 0                       (unused)
0x08  u32 = 1                       (container version)
0x0C  u32 count                     (number of table records)
0x10  16 bytes reserved (zero)
0x20  count × 32-byte records:  u64 start | u64 size | u64 flag | u64 pad
        record 0, flag == 0  ->  skeleton blob, `size` bytes
        records, flag == 1   ->  animation chunks, `size` bytes each
0x20 + count*32 .. EOF     payload: [skeleton blob] + animation chunks,
                           strictly contiguous, in table order
```

- Each animation chunk = `varint strlen` + name + Spine 2.1 timeline data.
- The table's `start` fields are **unreliable** (absolute offsets of a pre-split
  stream in some files, off-by-one in others). Chunk *sizes* are authoritative:
  chunks tile the payload back-to-back in table order.
- Verified on all 17 shipped `.cysp` files: sum of sizes == payload length exactly.

## Two file kinds

| rec0 flag | contents | example |
|---|---|---|
| 0 | skeleton blob + N animation chunks | `SPSkeletonN.cysp` (23 anims), `SPBusSkeletonN.cysp` (5) |
| 1 | animation pack only (no skeleton) | `SPCate0008N.cysp`, `SPCharaUnique101N.cysp` |

Animation packs are played on the shared room skeleton (`SPSkeletonN/S`, or
`SPBusSkeletonN/S` for SPBus files) at runtime — the game calls
`CreateSkeltonCysp(skeleton)` then `AddAnimationCysp(pack)`.

## Converting

`tools/cysp2skel.py` unpacks to a standard Spine-binary `.skel`:

```
.skel = skeleton blob + varint(nAnimations) + animation chunks
```

(the varint is needed because the standard format stores the animation count
between skeleton and animation sections; the container keeps it in the table
header instead — `count - 1`).

```bash
# CLI
python tools/cysp2skel.py work/export/text            # -> work/export/skel/
python tools/cysp2skel.py file.cysp -o outdir
  --no-merge   keep animation packs as .anim instead of merging onto the base skeleton
  --raw        emit payload verbatim (no animation-count varint)

# drag & drop
DRAG_DROP_convert.bat   <- drop .cysp files / folders onto it (Windows)
```

Merged packs are written as `<name>.skel` next to the input. A standalone
animation pack with no base skeleton present is written as `.anim`.

## Pairing assets

Spine needs three things, all present in the game data:

- `<name>.skel` — from this converter
- `<name>.atlas` — plain text, exported to `work/export/text/`
- `<name>.png` — texture, exported to `work/export/textures/`

Preview them in `preview/index.html` (browser, drag & drop).

## Reader code in the game (for reference)

- `SkeletonDataAsset.CreateSkeltonCysp` — TextAsset.bytes → MemoryStream →
  `SkeletonBinary.ReadSkeletonDevisionCyspSkeleton` (Spine 2.1 fork, RVA 0x4FF2134)
- `AddAnimationCysp` / `AddAnimationCyspCoroutine` — per-chunk lazy load,
  `ReadSkeletonDevisionCyspAnimation` (RVA 0x4FF2CD8)
- Header seek logic: reads a 32-byte header, `Seek(header.count * 32, Current)`,
  then parses hash/version strings (`2.1.27C`) and the skeleton body.
