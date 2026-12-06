"""Shared configuration and .env loader for the CGSS RE pipeline and tools.

Reads games/<game>.yaml and optional repo-root .env without any hardcoded
machine paths, URLs, keys, or game constants in code.
"""
from __future__ import annotations

import os
import shutil
from pathlib import Path
from typing import Any, Dict, List, Optional

import yaml

REPO_ROOT = Path(__file__).resolve().parents[2]


def load_dotenv(dotenv_path: Optional[Path] = None) -> Dict[str, str]:
    """Parse key=value lines from .env without overwriting existing os.environ."""
    path = dotenv_path or (REPO_ROOT / ".env")
    values: Dict[str, str] = {}
    if not path.is_file():
        return values
    for lineno, raw in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if "=" not in line:
            raise ValueError(f"{path}:{lineno}: expected KEY=VALUE, got {raw!r}")
        key, val = line.split("=", 1)
        key = key.strip()
        val = val.strip().strip('"').strip("'")
        values[key] = val
        if key not in os.environ and val != "":
            os.environ[key] = val
    return values


class GameConfig:
    """Resolved per-game configuration + local environment paths."""

    def __init__(self, game_id: str = "cgss", config_path: Optional[Path] = None) -> None:
        load_dotenv()
        self.game_id = game_id
        self.config_path = config_path or (REPO_ROOT / "games" / f"{game_id}.yaml")
        if not self.config_path.is_file():
            raise FileNotFoundError(
                f"game config missing at {self.config_path} (expected games/{game_id}.yaml)"
            )
        with self.config_path.open("r", encoding="utf-8") as handle:
            data = yaml.safe_load(handle)
        if not isinstance(data, dict) or "game" not in data:
            raise ValueError(f"{self.config_path}: invalid game config root")
        self.raw: Dict[str, Any] = data

    @property
    def root_dir(self) -> Path:
        env = os.environ.get("CGSS_ROOT", "").strip()
        return Path(env) if env else REPO_ROOT

    @property
    def work_dir(self) -> Path:
        env = os.environ.get("CGSS_WORK_DIR", "").strip()
        return Path(env) if env else (self.root_dir / "work")

    @property
    def data_dir(self) -> Path:
        return self.root_dir / "viewer" / "Data"

    @property
    def primary_cache_dir(self) -> Path:
        return self.root_dir / "cache"

    @property
    def cache_dirs(self) -> List[Path]:
        dirs: List[Path] = [self.primary_cache_dir]
        extra = os.environ.get("CGSS_EXTRA_CACHES", "").strip()
        if extra:
            for item in extra.split(";"):
                cleaned = item.strip()
                if cleaned:
                    p = Path(cleaned)
                    if p not in dirs:
                        dirs.append(p)
        return dirs

    @property
    def manifest_db_path(self) -> Path:
        rel = self.raw["client"]["artifacts"]["manifest_db"]["relpath"]
        return self.work_dir / rel

    @property
    def generated_dir(self) -> Path:
        return REPO_ROOT / "generated"

    @property
    def unity_generated_cs_path(self) -> Path:
        return (
            REPO_ROOT
            / "viewer"
            / "CGSSViewer"
            / "Assets"
            / "Scripts"
            / "Generated"
            / "CgssGenerated.cs"
        )

    def tool_path(self, env_var: str, fallback_names: List[str], default_rel: Optional[str] = None) -> Optional[Path]:
        env_val = os.environ.get(env_var, "").strip()
        if env_val:
            p = Path(env_val)
            if p.is_file():
                return p
        if default_rel:
            p = self.root_dir / default_rel
            if p.is_file():
                return p
        for name in fallback_names:
            found = shutil.which(name)
            if found:
                return Path(found)
        return None

    def resolve_cache_hash(self, md5_hash: str, expected_size: int = 0) -> Optional[Path]:
        prefix = md5_hash[:2]
        for base in self.cache_dirs:
            candidate = base / prefix / md5_hash
            if candidate.is_file():
                if expected_size <= 0 or candidate.stat().st_size == expected_size:
                    return candidate
        return None


def load_game_config(game_id: str = "cgss", config_path: Optional[Path] = None) -> GameConfig:
    return GameConfig(game_id=game_id, config_path=config_path)
