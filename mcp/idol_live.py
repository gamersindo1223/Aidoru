"""Live layer for idolmaster MCP: root adb + frida (x86_64 server).

The game is arm64-only on an x86_64 MuMu image: libil2cpp runs under Houdini
(libhoudini.so), so frida sees an x64 process and cannot hook arm64 functions.
What does work: raw memory read/write/scan over the translated image, maps/module
addresses, and root file access.
"""
import json
import os
import re
import time

import frida


def register(mcp, root, package, adb, serial):
    server_bin = os.path.join(root, "tools", "frida", "frida-server-x64")
    remote_bin = "/data/local/tmp/frida-server64"
    state = {"sess": None, "script": None, "pid": 0}

    def root(cmd, timeout=120):
        safe = cmd.replace("'", "'\''")
        return adb("shell", f"su -c '{safe}'", timeout=timeout)

    def ensure_server():
        alive = bool(root("pgrep -f frida-server64")["out"].strip())
        if alive:
            return True
        if not os.path.exists(server_bin):
            return False
        adb("push", server_bin, remote_bin, timeout=1800)
        root(f"chmod 755 {remote_bin}; setsid {remote_bin} -l 0.0.0.0:27042 "
             f">/data/local/tmp/fs64.log 2>&1 </dev/null & sleep 2; pgrep -f frida-server64")
        time.sleep(1)
        return bool(root("pgrep -f frida-server64")["out"].strip())

    def pid_of(pkg=package):
        out = root(f"pidof {pkg}")["out"].split()
        return int(out[0]) if out else 0

    def attach(pkg=package):
        if state["script"] is not None and state["pid"]:
            return {"attached": True, "pid": state["pid"], "cached": True}
        if not ensure_server():
            return {"error": "frida-server missing", "hint": "tools/frida/frida-server-x64"}
        pid = pid_of(pkg)
        if not pid:
            adb("shell", "monkey", "-p", pkg, "-c", "android.intent.category.LAUNCHER", "1")
            for _ in range(20):
                time.sleep(1)
                pid = pid_of(pkg)
                if pid:
                    break
        if not pid:
            return {"error": f"process not running: {pkg}"}
        try:
            dev = frida.get_usb_device(timeout=5)
        except Exception as e:
            return {"error": f"frida device: {e}"}
        try:
            sess = dev.attach(pid)
        except Exception as e:
            adb("shell", "monkey", "-p", pkg, "-c", "android.intent.category.LAUNCHER", "1")
            time.sleep(3)
            pid = pid_of(pkg) or pid
            try:
                sess = dev.attach(pid)
            except Exception as e2:
                return {"error": f"attach failed: {e2}", "pid": pid}
        script = sess.create_script(JS)
        script.load()
        state.update(sess=sess, script=script, pid=pid)
        return {"attached": True, "pid": pid, "arch": "x64", "note": "libil2cpp is arm64 under Houdini"}

    def detach():
        try:
            if state["sess"]:
                state["sess"].detach()
        except Exception:
            pass
        state.update(sess=None, script=None, pid=0)
        return {"detached": True}

    def script():
        if state["script"] is None:
            r = attach()
            if "error" in r:
                return None, r
        return state["script"], None

    # ---------------------------------------------------------------- tools
    @mcp.tool()
    def live_status() -> dict:
        """Frida server + attach state for the game process."""
        return {"server": bool(root("pgrep -f frida-server64")["out"].strip()),
                "pid": state["pid"], "attached": state["script"] is not None,
                "package": package}

    @mcp.tool()
    def live_attach(pkg: str = package) -> dict:
        """Start frida-server if needed, wake the game, attach. Returns pid."""
        return attach(pkg)

    @mcp.tool()
    def live_detach() -> dict:
        """Detach the frida session."""
        return detach()

    @mcp.tool()
    def live_maps(filter: str = "", pid: int = 0) -> dict:
        """Parse /proc/<pid>/maps as root. filter is a case-insensitive path substring
        (e.g. 'il2cpp', 'libunity', 'live')."""
        p = pid or state["pid"] or pid_of()
        if not p:
            return {"error": "no pid"}
        r = root(f"cat /proc/{p}/maps")
        lines = [l for l in r["out"].splitlines() if filter.lower() in l.lower()]
        return {"pid": p, "count": len(lines), "maps": lines[:500]}

    @mcp.tool()
    def live_modules(filter: str = "") -> dict:
        """Modules frida can see (x64 world; arm64 libs under Houdini are absent)."""
        s, err = script()
        if err:
            return err
        mods = s.exports_sync.modules()
        if filter:
            mods = [m for m in mods if filter.lower() in m["n"].lower()]
        return {"count": len(mods), "modules": mods[:200]}

    @mcp.tool()
    def live_read(addr: str, size: int = 64) -> dict:
        """Read process memory (hex). Works on Houdini-mapped arm64 images too."""
        if size < 1 or size > 1048576:
            return {"error": "size must be 1..1048576"}
        s, err = script()
        if err:
            return err
        try:
            data = s.exports_sync.read(addr, size)
        except Exception as e:
            return {"error": str(e), "addr": addr}
        return {"addr": addr, "size": len(data), "hex": data.hex()}

    @mcp.tool()
    def live_write(addr: str, hex: str) -> dict:
        """Write bytes (hex string) into process memory. DANGEROUS: can crash the game."""
        s, err = script()
        if err:
            return err
        try:
            n = s.exports_sync.write(addr, hex)
        except Exception as e:
            return {"error": str(e), "addr": addr}
        return {"addr": addr, "bytes": n}

    @mcp.tool()
    def live_scan(pattern: str, max_hits: int = 32, file_filter: str = "",
                  max_mb: int = 512) -> dict:
        """Scan readable memory for a frida pattern ('AA BB ?? CC' or 'hello').
        file_filter restricts to mappings whose path contains it (e.g. 'il2cpp')."""
        s, err = script()
        if err:
            return err
        try:
            hits = s.exports_sync.scan(pattern, max_hits, file_filter, max_mb)
        except Exception as e:
            return {"error": str(e)}
        return {"pattern": pattern, "hits": hits, "count": len(hits)}

    @mcp.tool()
    def live_eval(code: str) -> dict:
        """Run arbitrary JS in the game process (frida). `send(x)` to return values."""
        s, err = script()
        if err:
            return err
        got = []
        tmp = state["sess"].create_script(f"send((function(){{ {code} }})());")
        tmp.on("message", lambda m, d: got.append(m))
        try:
            tmp.load()
            time.sleep(0.8)
        except Exception as e:
            return {"error": str(e)}
        return {"messages": got[:20]}

    @mcp.tool()
    def pull_root(path: str, name: str = "") -> dict:
        """Pull a root-only path (/data/data/<pkg>/...) by staging it in /data/local/tmp."""
        if not path:
            return {"error": "path required"}
        base = name or os.path.basename(path.rstrip("/")) or "root_pull"
        stage = f"/data/local/tmp/{base}"
        src = "'" + path.replace("'", "'\''") + "'"
        r = root(f"cp -r {src} {stage} && chmod -R 755 {stage}")
        if not r["ok"]:
            return {"error": r["err"] or r["out"], "stage": stage}
        dest = os.path.join(root, "work", "device", base)
        pr = adb("pull", stage, dest, timeout=1800)
        pr["dest"] = dest
        return pr


JS = """
rpc.exports = {
  modules: () => Process.enumerateModules().map(m => ({n: m.name, b: m.base.toString(), s: m.size, p: m.path})),
  read: (a, n) => ptr(a).readByteArray(n),
  write: (a, hex) => {
    const b = new Uint8Array(hex.length / 2);
    for (let i = 0; i < b.length; i++) b[i] = parseInt(hex.substr(i * 2, 2), 16);
    ptr(a).writeByteArray(b);
    return b.length;
  },
  scan: (pat, max, filter, maxMb) => {
    const out = [], limit = maxMb * 1024 * 1024;
    let scanned = 0;
    for (const r of Process.enumerateRanges('r--')) {
      const f = r.file ? r.file.path : '';
      if (filter && f.toLowerCase().indexOf(filter.toLowerCase()) < 0) continue;
      try {
        const m = Memory.scanSync(r.base, r.size, pat);
        for (const h of m) {
          out.push({addr: h.address.toString(), file: f});
          if (out.length >= max) return out;
        }
      } catch (e) {}
      scanned += r.size;
      if (scanned > limit) break;
    }
    return out;
  }
};
"""
