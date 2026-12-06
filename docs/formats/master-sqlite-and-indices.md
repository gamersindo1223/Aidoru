# Master SQLite Database, `.bdb` Blobs, and Binary Viewer Indices

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`)
- **IL2CPP references:** `MasterDataManager` (`TypeDefIndex: 6774`), `Cute.AES256Crypt` (`TypeDefIndex: 5552`, `Encrypt` RVA `0x5074DA8`, `Decrypt` RVA `0x5075448`).

## 1. Aggregated Master SQLite Database
- **Magic:** `SQLite format 3\0` (first 16 bytes).
- **Discovery rule (no hardcoded hash):** scan candidate files by magic, open read-only (`?mode=ro`), count user tables in `sqlite_master`, select the database with the highest table count (`908` tables, `1,530,796` total rows, `116,477,952` bytes, SHA-256 `4937a7f4f24f5ab18fd5b3f0497703966e2eb8881cc59473ea0feaff64e3409c`).
- Key tables used via schema discovery:
  - Character names & profiles (`chara_id`, `name`, `kana`, ... — 259 rows)
  - Song metadata (`id`, `name`, `bpm`, `composer`, `lyricist`, ... — 532 rows)
  - Card definitions (`id`, `name`, `chara_id`, `rarity`, `attribute`, `hp_max`, `vocal_max`, `dance_max`, `visual_max`, ... — 4,314 rows)
  - 2D sprite face offsets (`chara_face_position` — 1,284 rows)

## 2. Per-Category `.bdb` Databases (`musicscores_m###.bdb`, `master_*.bdb`)
- Plain SQLite 3 files containing a single table:
  ```sql
  CREATE TABLE blobs (name TEXT PRIMARY KEY, data BLOB);
  ```
- Example payloads in `musicscores_m101.bdb`: note charts (`101_1.csv`..`101_5.csv`), lyrics (`m101_lyrics.csv`), 2D motion cues (`m101_2dchara.csv`), cyalume cues (`m101_cyalume.csv`).

## 3. `LocalData.db` (Device Save Store)
- Plain SQLite 3 container (`17` tables) where each table has `(save_key BLOB PRIMARY KEY, save_value BLOB)` encrypted via `Cute.AES256Crypt` (keys belong strictly in `.env` `CGSS_LOCALDATA_AES_KEY` / `CGSS_LOCALDATA_AES_IV`, never in source). Not required for asset viewing.

## 4. Viewer Binary Bundle Index (`bundles.bin` — `CGBI` v1)
Compact dictionary index mapping manifest asset names to content hashes:

```text
Offset  Type    Field
0x00    char[4] magic        "CGBI"
0x04    u16le   version      1
0x06    u32le   entry_count  N (220,866)
Repeated N times:
        u16le   name_len
        u8[]    name_utf8
        u16le   hash_len     (32)
        u8[]    hash_ascii
        u64le   size_bytes
        u8      present      (1 if cached on disk, 0 otherwise)
```

## 5. Viewer Binary Label Index (`labels.bin` — `CGLB` v1)
Fast startup index (`~120 ms` vs `~72 s` JSON parse) over all `(table, numeric_id, name)` pairs:

```text
Offset  Type    Field
0x00    char[4] magic        "CGLB"
0x04    u32le   version      1
0x08    u32le   table_count  T (143)
Repeated T times:
        u32le   table_name_len
        u8[]    table_name_utf8
Then:
        u32le   entry_count  M (497,894)
Repeated M times:
        u32le   table_index  (< T)
        i64le   entity_id
        u32le   name_len
        u8[]    name_utf8
```

Schema-driven table selection: `MasterLabels` counts how many requested IDs each table covers and picks highest coverage (smallest total row count breaks ties), resolving character and song tables with zero hardcoded SQLite table names.
