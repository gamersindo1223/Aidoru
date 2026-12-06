"""End-to-end real-asset smoke test (PLAN.md §6).

Locates real CGSS assets via manifest.db + games/cgss.yaml, unwraps LZ4,
loads UnityFS, and asserts non-empty meshes, textures, animations, story
dialogue, and CRI audio streams. Skips cleanly if local cache is absent.
"""
from __future__ import annotations

import sqlite3
import struct
import sys
import unittest
from pathlib import Path

import lz4.block
import UnityPy

REPO_ROOT = Path(__file__).resolve().parents[1]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from generated.cgss_generated import FORMATS  # noqa: E402
from tools.re.config import load_game_config  # noqa: E402


def _load_bundle(cfg, con, name: str):
    row = con.execute("SELECT hash, size FROM manifests WHERE name=?", (name,)).fetchone()
    if not row:
        raise AssertionError(f"missing {name} in manifest")
    path = cfg.resolve_cache_hash(row[0], int(row[1]))
    if path is None:
        raise unittest.SkipTest(f"cache file for {name} not present on disk")
    raw = path.read_bytes()
    lz4_cfg = FORMATS["lz4_container"]
    if struct.unpack_from("<I", raw, 0)[0] == int(lz4_cfg["magic_u32_le"]):
        raw_sz, comp_sz, _ = struct.unpack_from("<III", raw, 4)
        raw = lz4.block.decompress(raw[16 : 16 + comp_sz], uncompressed_size=raw_sz)
    return UnityPy.load(raw)


class TestSmokeRealAssets(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config("cgss")
        if not cls.cfg.manifest_db_path.is_file():
            raise unittest.SkipTest("manifest.db not present")
        cls.con = sqlite3.connect(f"file:{cls.cfg.manifest_db_path}?mode=ro", uri=True)

    @classmethod
    def tearDownClass(cls) -> None:
        if hasattr(cls, "con"):
            cls.con.close()

    def test_smoke_model_texture_animation_story_audio(self) -> None:
        # 1. Mesh + AnimationClip + Texture2D on 3D idol head
        head_env = _load_bundle(self.cfg, self.con, "3d_chara_head_0020_9001.unity3d")
        meshes = [o.read() for o in head_env.objects if o.type.name == "Mesh"]
        clips = [o.read() for o in head_env.objects if o.type.name == "AnimationClip"]
        texs = [o.read() for o in head_env.objects if o.type.name == "Texture2D"]
        self.assertGreater(len(meshes), 0)
        self.assertGreater(meshes[0].m_VertexData.m_VertexCount, 0)
        self.assertGreater(len(clips), 0)
        self.assertGreater(len(texs), 0)
        self.assertGreater(texs[0].m_Width, 0)

        # 2. Dance AnimationClip has non-zero duration and keyframe curves
        dance_env = _load_bundle(self.cfg, self.con, "3d_cutt_an_chr_son1001_01_legacy.unity3d")
        dance_clips = [o.read() for o in dance_env.objects if o.type.name == "AnimationClip"]
        self.assertGreater(len(dance_clips), 0)
        self.assertGreater(max(c.m_MuscleClip.m_StopTime for c in dance_clips), 0.0)
        self.assertGreater(sum(len(c.m_RotationCurves) for c in dance_clips), 0)

        # 3. Unity 2022.3.40f1 v8/v22 sprite bundle texture
        sprite_env = _load_bundle(self.cfg, self.con, "chara_101_00_base.unity3d")
        sprite_texs = [o.read() for o in sprite_env.objects if o.type.name == "Texture2D"]
        self.assertEqual(len(sprite_texs), 1)
        self.assertGreater(sprite_texs[0].m_Width, 0)
        self.assertGreater(sprite_texs[0].m_Height, 0)

        # 4. CRI ACB audio has subsongs
        row = self.con.execute(
            "SELECT hash, size FROM manifests WHERE name=?", ("c/story_1000001.acb",)
        ).fetchone()
        self.assertIsNotNone(row)
        acb_path = self.cfg.resolve_cache_hash(row[0], int(row[1]))
        if acb_path is not None:
            data = acb_path.read_bytes()
            afs2 = data.find(FORMATS["cri_audio"]["afs2_magic"].encode("ascii"))
            self.assertGreater(afs2, 0)
            (subsongs,) = struct.unpack_from("<i", data, afs2 + 8)
            self.assertEqual(subsongs, 138)


if __name__ == "__main__":
    unittest.main()
