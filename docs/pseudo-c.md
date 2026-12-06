# Pseudo-C decompilation pipeline (CGSS)

Two independent backends turn `libil2cpp.so` + `dump.cs` into readable per-subsystem
C files. Run from the repo root.

## 1. Method index (required by both)

```bash
python -I tools/parse_dumpcs.py work/dump/dump.cs E:/IdolMaster/dump_kit/CGSS/il2cpp_index.json
# -> 207,990 methods indexed (rva, va, ns, type, name, sig, dump.cs line)
```

`dump.cs` has one `// RVA: 0x…` comment per method; the index maps RVA → fully
qualified name so every call site can be annotated.

## 2. Offline lifter (no IDA, whole binary)

```bash
python -I tools/il2cpp_decomp.py lift --filter "^Spine\." --out OUTDIR
python -I tools/il2cpp_decomp.py lift --out E:/IdolMaster/dump_kit/CGSS/pseudo
```

Per method it emits a C-shaped body: call targets named from the index, `goto`
labels for local branches, string literals resolved through `adrp`+`ldr`, and
loads/stores shown as pointer derefs. It is a **linear annotation**, not SSA/CFG
reconstruction — good for reading intent and control flow, not for recompiling.

Subsystem split (37,707 methods total):

| file | methods |
|---|---|
| `Master.c` | 17,227 |
| `Live.c` | 11,498 |
| `Spine.c` | 2,206 |
| `Room.c` | 1,785 |
| `UI.c` | 1,543 |
| `Character3D.c` | 1,496 |
| `Story.c` | 996 |
| `Asset.c` | 615 |
| `Audio.c` | 282 |
| `Network.c` | 59 |

## 3. IDA / Hex-Rays (true decompilation)

The harness kills tool calls at 30 s, so IDA MCP cannot open a 141 MB binary
interactively. Instead run IDA **batch** (no timeout) to build the database:

```bash
cd "D:/coding-essentials/apps/IDA Professional 9.1"
idat.exe -B -oE:\\IdolMaster\\dump_kit\\CGSS\\libil2cpp.i64 E:\\IdolMaster\\dump_kit\\CGSS\\libil2cpp.so
```

Takes 10–25 min and leaves `libil2cpp.i64` (+ `.id0/.nam/.til` loose files). Then,
with the database built, the IDA MCP tools work per-function in seconds:

```
idb_open(mode="prefer_headless", run_auto_analysis=false, input_path="…/libil2cpp.i64")
decompile(addr="0x4FEF764")            # Spine.SkeletonBinary.ReadSkeletonData
set_type / rename / declare_stack      # apply dump.cs signatures first
```

Notes:
- `dump.cs` RVA == IDA address (ELF load base is 0; the `Offset` column is RVA−0x4000).
- Batch naming pass: for a subsystem, iterate the index and call
  `define_func` + `rename` with the fully-qualified name before decompiling, so
  call sites resolve nicely.
- `idalib` needs the loose `.id0/.id1/.id2/.nam/.til` to stay next to the `.i64`;
  never delete them while a session is open.
