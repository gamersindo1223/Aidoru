"""Standalone local HTTP server & launcher for the CGSS External FBX / GLB Parity Viewer.

Serves preview/fbx_viewer.html with Three.js URLs sourced from generated/cgss_generated.py
(zero hardcoded URLs or machine paths) and exposes all exported models under
work/export_viewer/ (FBX, GLB, glTF, textures, .cgss.json metadata, and ingame_ref.png).

Usage:
    python tools/fbx_viewer.py [--port 8765] [--no-browser] [--model 0234_3201/0234.fbx]
"""
from __future__ import annotations

import os
import sys

# Avoid tools/re shadowing stdlib 're' when invoked as `python tools/fbx_viewer.py`
_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
_REPO_ROOT_STR = os.path.dirname(_SCRIPT_DIR)
sys.path = [p for p in sys.path if os.path.abspath(p or ".") != _SCRIPT_DIR]
if _REPO_ROOT_STR not in sys.path:
    sys.path.insert(0, _REPO_ROOT_STR)

import argparse
import functools
import http.server
import json
import mimetypes
import socketserver
import urllib.parse
import webbrowser
from pathlib import Path
from typing import Any, Dict, List

REPO_ROOT = Path(_REPO_ROOT_STR)

from generated import cgss_generated as gen  # noqa: E402
from tools.re.config import load_game_config  # noqa: E402


def discover_exports(export_root: Path) -> List[Dict[str, Any]]:
    items: List[Dict[str, Any]] = []
    if not export_root.is_dir():
        return items

    for sub in sorted(export_root.iterdir()):
        if not sub.is_dir():
            continue
        ref_png = sub / "ingame_ref.png"
        pngs = sorted(p.name for p in sub.glob("*.png") if p.name != "ingame_ref.png")
        for model_file in sorted(
            list(sub.glob("*.fbx")) + list(sub.glob("*.glb")) + list(sub.glob("*.gltf"))
        ):
            size_bytes = model_file.stat().st_size
            if size_bytes < 4096:
                continue
            sidecar = model_file.with_suffix(".cgss.json")
            rel = f"{sub.name}/{model_file.name}"
            items.append(
                {
                    "id": rel,
                    "folder": sub.name,
                    "name": model_file.name,
                    "format": model_file.suffix.lstrip(".").lower(),
                    "sizeBytes": size_bytes,
                    "modelUrl": f"/exports/{urllib.parse.quote(rel)}",
                    "baseUrl": f"/exports/{urllib.parse.quote(sub.name)}/",
                    "sidecarUrl": (
                        f"/exports/{urllib.parse.quote(sub.name + '/' + sidecar.name)}"
                        if sidecar.is_file()
                        else None
                    ),
                    "refImageUrl": (
                        f"/exports/{urllib.parse.quote(sub.name + '/ingame_ref.png')}"
                        if ref_png.is_file()
                        else None
                    ),
                    "textures": pngs,
                }
            )
    return items


class ViewerHandler(http.server.BaseHTTPRequestHandler):
    def __init__(
        self,
        *args: Any,
        html_path: Path,
        export_root: Path,
        three_module_url: str,
        three_addons_url: str,
        **kwargs: Any,
    ) -> None:
        self._html_path = html_path
        self._export_root = export_root
        self._three_module_url = three_module_url
        self._three_addons_url = three_addons_url
        super().__init__(*args, **kwargs)

    def log_message(self, fmt: str, *args: Any) -> None:
        # Quiet request logs except errors
        pass

    def _send_bytes(self, code: int, content_type: str, payload: bytes) -> None:
        self.send_response(code)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self) -> None:
        parsed = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(parsed.path)

        if path == "/favicon.ico":
            self._send_bytes(204, "image/x-icon", b"")
            return

        if path in ("/", "/index.html", "/fbx_viewer.html"):
            if not self._html_path.is_file():
                self._send_bytes(404, "text/plain; charset=utf-8", b"fbx_viewer.html not found")
                return
            html = self._html_path.read_text(encoding="utf-8")
            html = html.replace("{{THREE_MODULE_URL}}", self._three_module_url)
            html = html.replace("{{THREE_ADDONS_URL}}", self._three_addons_url)
            self._send_bytes(200, "text/html; charset=utf-8", html.encode("utf-8"))
            return

        if path == "/api/exports":
            body = json.dumps({"exports": discover_exports(self._export_root)}, indent=2).encode("utf-8")
            self._send_bytes(200, "application/json; charset=utf-8", body)
            return

        if path.startswith("/exports/"):
            rel = path[len("/exports/") :].lstrip("/")
            try:
                target = (self._export_root / rel).resolve()
                root_res = self._export_root.resolve()
                if not str(target).startswith(str(root_res)):
                    self._send_bytes(403, "text/plain; charset=utf-8", b"forbidden")
                    return
                if not target.is_file():
                    self._send_bytes(404, "text/plain; charset=utf-8", b"not found")
                    return
                ctype, _ = mimetypes.guess_type(str(target))
                if target.suffix.lower() == ".fbx":
                    ctype = "application/octet-stream"
                elif target.suffix.lower() == ".glb":
                    ctype = "model/gltf-binary"
                elif target.suffix.lower() == ".gltf":
                    ctype = "model/gltf+json"
                elif target.suffix.lower() == ".json":
                    ctype = "application/json; charset=utf-8"
                self._send_bytes(200, ctype or "application/octet-stream", target.read_bytes())
                return
            except Exception as exc:
                self._send_bytes(500, "text/plain; charset=utf-8", str(exc).encode("utf-8"))
                return

        self._send_bytes(404, "text/plain; charset=utf-8", b"not found")


class ReusableTcpServer(socketserver.ThreadingMixIn, socketserver.TCPServer):
    allow_reuse_address = True
    daemon_threads = True


def main() -> int:
    ap = argparse.ArgumentParser(description="CGSS External FBX / GLB Parity Viewer")
    ap.add_argument("--port", type=int, default=8765, help="Local HTTP port (default 8765)")
    ap.add_argument("--host", default="127.0.0.1", help="Bind host (default 127.0.0.1)")
    ap.add_argument("--no-browser", action="store_true", help="Do not launch default browser")
    ap.add_argument("--model", default="", help="Optional initial model id (e.g. 0234_3201/0234.fbx)")
    args = ap.parse_args()

    cfg = load_game_config("cgss")
    export_root = cfg.root_dir / "work" / "export_viewer"
    html_path = cfg.root_dir / "preview" / "fbx_viewer.html"

    three_module = gen.WEB_PREVIEW["three_module_url"]
    three_addons = gen.WEB_PREVIEW["three_addons_url"]

    handler = functools.partial(
        ViewerHandler,
        html_path=html_path,
        export_root=export_root,
        three_module_url=three_module,
        three_addons_url=three_addons,
    )

    with ReusableTcpServer((args.host, args.port), handler) as httpd:
        query = ("model=" + urllib.parse.quote(args.model)) if args.model else ""
        url = urllib.parse.urlunsplit(("http", f"{args.host}:{args.port}", "/", query, ""))
        exports = discover_exports(export_root)
        print(f"CGSS External FBX/GLB Parity Viewer running at {url}", flush=True)
        print(f"Discovered {len(exports)} exported model(s) under {export_root}", flush=True)
        if not args.no_browser:
            webbrowser.open(url)
        try:
            httpd.serve_forever()
        except KeyboardInterrupt:
            pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
