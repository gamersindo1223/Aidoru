"""Tests for Phase 6 update detection, staging, and schema diff (PLAN.md §7)."""
from __future__ import annotations

import shutil
import sys
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[1]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.re.check_update import check_for_update, diff_schemas  # noqa: E402


class TestUpdateHandling(unittest.TestCase):
    def test_no_update_when_version_matches(self) -> None:
        res = check_for_update(game_id="cgss")
        self.assertFalse(res["update_detected"])

    def test_simulated_version_bump_stages_and_writes_report(self) -> None:
        if not (REPO_ROOT / "work" / "dump" / "dump.cs").is_file():
            self.skipTest("work/dump/dump.cs not present")
        with tempfile.TemporaryDirectory(prefix="cgss_upd_rep_") as tmp:
            res = check_for_update(
                game_id="cgss",
                simulate_version="11.8.0-sim",
                report_dir=Path(tmp),
            )
            self.assertTrue(res["update_detected"])
            self.assertEqual(res["incoming_version"], "11.8.0-sim")
            self.assertTrue(Path(res["report_path"]).is_file())
            self.assertTrue((Path(res["staging_dir"]) / "cgss_schema.json").is_file())
            # Clean up simulated staging directory
            shutil.rmtree(res["staging_dir"], ignore_errors=True)

    def test_schema_diff_detects_field_enum_and_offset_changes(self) -> None:
        old_doc = {
            "schema": {
                "classes": {"Foo": {"fields": [{"name": "a", "type": "int", "offset": "0x10"}], "const_strings": {"X": "1"}}},
                "enums": {"E": {"values": {"A": 0}}},
            }
        }
        new_doc = {
            "schema": {
                "classes": {"Foo": {"fields": [{"name": "a", "type": "int", "offset": "0x14"}, {"name": "b", "type": "bool", "offset": "0x18"}], "const_strings": {"X": "2"}}},
                "enums": {"E": {"values": {"A": 0, "B": 1}}},
            }
        }
        d = diff_schemas(old_doc, new_doc)
        self.assertEqual(len(d["added_fields"]), 1)
        self.assertEqual(len(d["changed_offsets_or_types"]), 1)
        self.assertEqual(len(d["changed_enums"]), 1)
        self.assertEqual(len(d["changed_consts"]), 1)


if __name__ == "__main__":
    unittest.main()
