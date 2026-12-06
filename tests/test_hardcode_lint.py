"""Hardcode lint (PLAN.md §1.2).

Scans all git-tracked code files (*.py, *.cs, *.ps1, *.bat) outside /generated/
and fails if any forbidden literal appears:
  - Machine-specific absolute Windows/POSIX paths (C:/Users/..., G:/R/..., E:/IdolMaster/..., etc.)
  - Hardcoded HTTP(S) URLs (must live in games/<game>.yaml)
  - 32+ hex-character key/hash literals (must live in games/<game>.yaml or .env)
  - Game package identifiers (must come from games/<game>.yaml or generated code)
"""
from __future__ import annotations

import re
import subprocess
import unittest
from pathlib import Path
from typing import List, Tuple

REPO_ROOT = Path(__file__).resolve().parents[1]

CODE_EXTENSIONS = (".py", ".cs", ".ps1", ".bat")
EXEMPT_PATHS = {
    "generated/cgss_generated.py",
    "generated/CgssGenerated.cs",
    "viewer/CGSSViewer/Assets/Scripts/Generated/CgssGenerated.cs",
    "tests/test_hardcode_lint.py",
}

FORBIDDEN_PATTERNS: List[Tuple[str, re.Pattern[str]]] = [
    (
        "machine_abs_path",
        re.compile(
            r"(?<![A-Za-z0-9_])[A-Za-z]:[\\/](?:R|IdolMaster|IdolMaster_cache|Users|Program Files|coding-essentials|MuMu)[\\/A-Za-z0-9_.\- ]*"
        ),
    ),
    (
        "url_literal",
        re.compile(r"https?://[^\s\"')>\]]+"),
    ),
    (
        "hex_key_or_hash",
        re.compile(r"\b[0-9a-fA-F]{32,}\b"),
    ),
    (
        "package_id_literal",
        re.compile(r"\b(?:BNEI0242|jp\.co\.bandainamcoent)\b"),
    ),
]


def scan_tracked_code_for_hardcodes() -> List[str]:
    proc = subprocess.run(
        ["git", f"-c", f"safe.directory={REPO_ROOT.as_posix()}", "ls-files"],
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
        check=True,
    )
    tracked = [p.strip().replace("\\", "/") for p in proc.stdout.splitlines() if p.strip()]
    violations: List[str] = []

    for rel in tracked:
        if rel in EXEMPT_PATHS or rel.startswith("generated/"):
            continue
        if not rel.endswith(CODE_EXTENSIONS):
            continue
        full = REPO_ROOT / rel
        if not full.is_file():
            continue
        text = full.read_text(encoding="utf-8", errors="replace")
        for lineno, line in enumerate(text.splitlines(), 1):
            for rule_name, rx in FORBIDDEN_PATTERNS:
                match = rx.search(line)
                if match:
                    violations.append(
                        f"{rel}:{lineno} [{rule_name}] {match.group(0)!r} :: {line.strip()[:110]}"
                    )
    return violations


class TestHardcodeLint(unittest.TestCase):
    def test_no_forbidden_hardcoded_literals(self) -> None:
        violations = scan_tracked_code_for_hardcodes()
        if violations:
            preview = "\n  ".join(violations[:80])
            self.fail(
                f"Found {len(violations)} hardcoded literal violation(s):\n  {preview}"
            )


if __name__ == "__main__":
    unittest.main()
