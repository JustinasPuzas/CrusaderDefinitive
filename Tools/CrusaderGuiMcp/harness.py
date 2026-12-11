"""Headless JSON-RPC stdio client harness and live synthetic-window smoke verifier."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
from typing import Any

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
    from Tools.CrusaderGuiMcp.png_codec import decode_png_rgb, inspect_png, is_blank_black_rgb
else:
    from .png_codec import decode_png_rgb, inspect_png, is_blank_black_rgb

NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
SERVER_SCRIPT = Path(__file__).resolve().with_name("server.py")


class McpStdioClient:
    """Minimal JSON-RPC 2.0 client driving server.py over stdio with CREATE_NO_WINDOW."""

    def __init__(
        self,
        *,
        server_args: list[str] | None = None,
        framing: str = "jsonl",
        env: dict[str, str] | None = None,
    ) -> None:
        self._framing = framing
        self._next_id = 1
        cmd = [sys.executable, "-B", str(SERVER_SCRIPT), *(server_args or [])]
        merged_env = dict(os.environ)
        if env:
            merged_env.update(env)
        self._proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            creationflags=NO_WINDOW,
            env=merged_env,
        )

    def __enter__(self) -> "McpStdioClient":
        return self

    def __exit__(self, *_exc: object) -> None:
        self.close()

    def close(self) -> None:
        if self._proc.poll() is None:
            if self._proc.stdin:
                try:
                    self._proc.stdin.close()
                except OSError:
                    pass
            try:
                self._proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self._proc.kill()
                self._proc.wait(timeout=5)

    def _send(self, payload: dict[str, Any]) -> None:
        assert self._proc.stdin is not None
        body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
        if self._framing == "content-length":
            raw = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii") + body
        else:
            raw = body + b"\n"
        self._proc.stdin.write(raw)
        self._proc.stdin.flush()

    def _recv(self) -> dict[str, Any]:
        assert self._proc.stdout is not None
        if self._framing == "content-length":
            headers: dict[str, str] = {}
            while True:
                line = self._proc.stdout.readline()
                if not line:
                    stderr = self._proc.stderr.read().decode("utf-8", errors="replace") if self._proc.stderr else ""
                    raise RuntimeError(f"MCP server closed stdout unexpectedly. stderr={stderr}")
                if not line.strip():
                    break
                k, v = line.decode("ascii").split(":", 1)
                headers[k.strip().lower()] = v.strip()
            body = self._proc.stdout.read(int(headers["content-length"]))
            return json.loads(body.decode("utf-8"))
        line = self._proc.stdout.readline()
        if not line:
            stderr = self._proc.stderr.read().decode("utf-8", errors="replace") if self._proc.stderr else ""
            raise RuntimeError(f"MCP server closed stdout unexpectedly. stderr={stderr}")
        return json.loads(line.decode("utf-8"))

    def request(self, method: str, params: dict[str, Any] | None = None) -> dict[str, Any]:
        req_id = self._next_id
        self._next_id += 1
        msg: dict[str, Any] = {"jsonrpc": "2.0", "id": req_id, "method": method}
        if params is not None:
            msg["params"] = params
        self._send(msg)
        return self._recv()

    def notify(self, method: str, params: dict[str, Any] | None = None) -> None:
        msg: dict[str, Any] = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            msg["params"] = params
        self._send(msg)

    def initialize(self) -> dict[str, Any]:
        resp = self.request(
            "initialize",
            {
                "protocolVersion": "2025-03-26",
                "capabilities": {},
                "clientInfo": {"name": "crusader-gui-mcp-harness", "version": "1.0.0"},
            },
        )
        self.notify("notifications/initialized")
        return resp

    def call_tool(self, name: str, arguments: dict[str, Any] | None = None) -> tuple[bool, dict[str, Any]]:
        resp = self.request("tools/call", {"name": name, "arguments": arguments or {}})
        if "error" in resp:
            raise RuntimeError(f"JSON-RPC error calling {name}: {resp['error']}")
        result = resp["result"]
        is_error = bool(result.get("isError", False))
        payload = json.loads(result["content"][0]["text"])
        return is_error, payload


def run_live_smoke(screenshot_dir: Path | None = None) -> dict[str, Any]:
    """Run live end-to-end smoke verification against real synthetic Win32 windows via stdio MCP."""
    if os.name != "nt":
        raise RuntimeError("Live smoke verification requires Windows.")

    import ctypes
    import tkinter as tk

    out_dir = (screenshot_dir or Path(tempfile.mkdtemp(prefix="crusader-gui-mcp-smoke-"))).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    ready = threading.Event()
    done = threading.Event()
    state: dict[str, Any] = {
        "allowlisted_hwnd": 0,
        "denied_hwnd": 0,
        "clicks": [],
        "keys": [],
        "chars": [],
        "error": None,
    }

    def _window_thread() -> None:
        try:
            root = tk.Tk()
            root.title("[CrusaderGuiMcpTest] Live Smoke Harness")
            root.geometry("480x320+120+120")
            root.configure(bg="#1E293B")

            canvas = tk.Canvas(root, width=480, height=320, highlightthickness=0, bg="#1E293B")
            canvas.pack(fill="both", expand=True)
            # Four distinct colored quadrants for unambiguous visual/pixel verification.
            canvas.create_rectangle(0, 0, 240, 160, fill="#C0392B", outline="")
            canvas.create_rectangle(240, 0, 480, 160, fill="#27AE60", outline="")
            canvas.create_rectangle(0, 160, 240, 320, fill="#2980B9", outline="")
            canvas.create_rectangle(240, 160, 480, 320, fill="#F39C12", outline="")
            canvas.create_rectangle(52, 48, 428, 272, fill="#0F172A", outline="#E2E8F0", width=3)
            canvas.create_text(
                240, 102, text="CrusaderGuiMcp Live Smoke", fill="#F8FAFC", font=("Segoe UI", 16, "bold")
            )
            status_text = canvas.create_text(
                240, 158, text="Keys: (none) | Typed: (none)", fill="#38BDF8", font=("Segoe UI", 12, "bold")
            )
            canvas.create_text(
                240, 212, text="Allowlisted Test Window (PrintWindow + PostMessageW)", fill="#CBD5E1", font=("Segoe UI", 10)
            )

            def _refresh_status() -> None:
                keys_str = ",".join(state["keys"]) or "(none)"
                chars_str = "".join(state["chars"]) or "(none)"
                canvas.itemconfigure(status_text, text=f"Keys: {keys_str} | Typed: {chars_str}")

            def _on_click(event) -> None:
                state["clicks"].append((int(event.x), int(event.y)))
                _refresh_status()

            def _on_key(event) -> None:
                if event.char and event.char.isprintable():
                    state["chars"].append(event.char)
                elif event.keysym and event.keysym != "??":
                    state["keys"].append(str(event.keysym))
                _refresh_status()

            canvas.bind("<Button-1>", _on_click)
            root.bind_all("<Key>", _on_key)

            # Second real window with a non-allowlisted title to prove live HWND allowlist rejection.
            denied = tk.Toplevel(root)
            denied.title("Private Desktop Notepad Mock - Do Not Allow")
            denied.geometry("260x140+640+120")
            tk.Label(denied, text="Non-allowlisted window").pack(padx=20, pady=40)

            root.update_idletasks()
            root.update()
            denied.update_idletasks()
            denied.update()

            user32 = ctypes.windll.user32
            state["allowlisted_hwnd"] = int(user32.GetParent(root.winfo_id()) or root.winfo_id())
            state["denied_hwnd"] = int(user32.GetParent(denied.winfo_id()) or denied.winfo_id())
            ready.set()

            while not done.is_set():
                root.update()
                time.sleep(0.02)

            denied.destroy()
            root.destroy()
        except Exception as exc:  # pragma: no cover - diagnostic capture
            state["error"] = repr(exc)
            ready.set()

    thread = threading.Thread(target=_window_thread, daemon=True)
    thread.start()
    if not ready.wait(timeout=10.0):
        done.set()
        raise RuntimeError("Timed out starting synthetic Tkinter smoke windows")
    if state["error"]:
        done.set()
        raise RuntimeError(f"Synthetic window setup failed: {state['error']}")

    report: dict[str, Any] = {}
    try:
        with McpStdioClient(server_args=["--screenshot-dir", str(out_dir)]) as client:
            init_resp = client.initialize()
            tools_resp = client.request("tools/list")
            tool_names = [t["name"] for t in tools_resp["result"]["tools"]]

            err, listed = client.call_tool("list_game_windows", {})
            assert not err, listed
            hwnds_listed = [w["hwnd"] for w in listed["windows"]]
            assert state["allowlisted_hwnd"] in hwnds_listed, (
                f"Allowlisted window 0x{state['allowlisted_hwnd']:08X} missing from {hwnds_listed}"
            )
            assert state["denied_hwnd"] not in hwnds_listed, (
                f"Non-allowlisted window 0x{state['denied_hwnd']:08X} leaked into list_game_windows!"
            )

            target_win = next(w for w in listed["windows"] if w["hwnd"] == state["allowlisted_hwnd"])
            window_id = target_win["window_id"]

            err, info = client.call_tool("get_window_info", {"window_id": window_id})
            assert not err and info["window"]["matched_rule"] == "test_harness", info

            # Verify hard-rejection of real non-allowlisted HWND across info, screenshot, and input.
            err_info, denied_info = client.call_tool("get_window_info", {"window_id": state["denied_hwnd"]})
            assert err_info and denied_info["error"]["code"] == "ALLOWLIST_DENIED", denied_info

            err_shot, denied_shot = client.call_tool("capture_screenshot", {"window_id": state["denied_hwnd"]})
            assert err_shot and denied_shot["error"]["code"] == "ALLOWLIST_DENIED", denied_shot

            err_click, denied_click = client.call_tool(
                "click",
                {"window_id": state["denied_hwnd"], "x": 10, "y": 10, "focus_policy": "background_message_only"},
            )
            assert err_click and denied_click["error"]["code"] == "ALLOWLIST_DENIED", denied_click

            # Exercise non-intrusive background keyboard & mouse input on allowlisted test window.
            err_key, bg_key = client.call_tool(
                "press_key",
                {"window_id": window_id, "key": "F8", "focus_policy": "background_message_only"},
            )
            assert not err_key and bg_key["delivery_method"] == "background_post_message", bg_key

            err_type, bg_type = client.call_tool(
                "type_text",
                {"window_id": window_id, "text": "OK", "interval_ms": 10, "focus_policy": "background_message_only"},
            )
            assert not err_type and bg_type["characters_typed"] == 2, bg_type

            err_bg, bg_click = client.call_tool(
                "click",
                {
                    "window_id": window_id,
                    "x": 0.5,
                    "y": 0.5,
                    "coordinate_space": "normalized",
                    "focus_policy": "background_message_only",
                },
            )
            assert not err_bg and bg_click["delivery_method"] == "background_post_message", bg_click
            time.sleep(0.2)
            assert "F8" in state["keys"], f"Expected F8 key event in test window, got {state['keys']}"
            assert "".join(state["chars"]) == "OK", f"Expected typed 'OK' in test window, got {state['chars']}"

            # Verify OS-escape hotkey rejection.
            err_hk, blocked_hk = client.call_tool(
                "hotkey",
                {"window_id": window_id, "keys": "Alt+Tab", "focus_policy": "background_message_only"},
            )
            assert err_hk and blocked_hk["error"]["code"] == "SHORTCUT_BLOCKED", blocked_hk

            # Verify get_safety_status reflects recorded actions.
            err_safety, safety_status = client.call_tool("get_safety_status", {})
            assert not err_safety and safety_status["safety"]["total_session_actions"] >= 3, safety_status

            # Capture full PNG and cropped PNG via non-intrusive PrintWindow.
            err_full, full_shot = client.call_tool(
                "capture_screenshot",
                {"window_id": window_id, "filename": "smoke_full.png"},
            )
            assert not err_full, full_shot
            full_path = Path(full_shot["path"])
            full_bytes = full_path.read_bytes()
            full_meta = inspect_png(full_bytes)
            fw, fh, frgb = decode_png_rgb(full_bytes)
            assert fw == full_shot["width"] and fh == full_shot["height"]
            assert not is_blank_black_rgb(frgb), "Full smoke screenshot should not be blank black"

            err_crop, crop_shot = client.call_tool(
                "capture_screenshot",
                {
                    "window_id": window_id,
                    "filename": "smoke_crop.png",
                    "coordinate_space": "normalized",
                    "region": {"x": 0.0, "y": 0.0, "width": 0.5, "height": 0.5},
                },
            )
            assert not err_crop, crop_shot
            crop_bytes = Path(crop_shot["path"]).read_bytes()
            crop_meta = inspect_png(crop_bytes)
            assert crop_meta["width"] == crop_shot["width"] and crop_meta["height"] == crop_shot["height"]

            report = {
                "ok": True,
                "protocol_version": init_resp["result"]["protocolVersion"],
                "tool_count": len(tool_names),
                "tools": tool_names,
                "allowlisted_window": {
                    "window_id": window_id,
                    "title": target_win["title"],
                    "dpi_scale": target_win["dpi_scale"],
                    "client_size": target_win["client_size"],
                },
                "denied_window_hwnd_hex": f"0x{state['denied_hwnd']:08X}",
                "allowlist_rejections_verified": {
                    "get_window_info": denied_info["error"]["code"],
                    "capture_screenshot": denied_shot["error"]["code"],
                    "click": denied_click["error"]["code"],
                },
                "blocked_hotkey_verified": blocked_hk["error"]["code"],
                "background_keys_observed": list(state["keys"]),
                "background_chars_observed": "".join(state["chars"]),
                "safety_actions_recorded": safety_status["safety"]["total_session_actions"],
                "full_screenshot": {
                    "path": full_shot["path"],
                    "width": full_shot["width"],
                    "height": full_shot["height"],
                    "capture_method": full_shot["capture_method"],
                    "foreground_required": full_shot["foreground_required"],
                    "focus_changed": full_shot["focus_changed"],
                    "is_blank_frame": full_shot["is_blank_frame"],
                    "bytes": full_shot["bytes"],
                    "png_ihdr": full_meta,
                },
                "cropped_screenshot": {
                    "path": crop_shot["path"],
                    "width": crop_shot["width"],
                    "height": crop_shot["height"],
                    "crop_region": crop_shot["crop_region"],
                    "bytes": crop_shot["bytes"],
                },
            }
    finally:
        done.set()
        thread.join(timeout=5.0)

    return report


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Local JSON-RPC stdio harness for CrusaderGuiMcp.")
    sub = parser.add_subparsers(dest="command", required=True)

    smoke_p = sub.add_parser("smoke", help="Run live synthetic-window smoke verification.")
    smoke_p.add_argument("--screenshot-dir", type=Path, default=None)

    call_p = sub.add_parser("call", help="Send a single MCP tools/call over stdio.")
    call_p.add_argument("tool_name")
    call_p.add_argument("arguments_json", nargs="?", default="{}")
    call_p.add_argument("--screenshot-dir", type=Path, default=None)

    list_p = sub.add_parser("tools", help="List exposed MCP tools from the stdio server.")
    list_p.add_argument("--framing", choices=["jsonl", "content-length"], default="jsonl")

    args = parser.parse_args(argv)
    if args.command == "smoke":
        report = run_live_smoke(args.screenshot_dir)
        print(json.dumps(report, indent=2))
        return 0
    if args.command == "tools":
        with McpStdioClient(framing=args.framing) as client:
            client.initialize()
            resp = client.request("tools/list")
            print(json.dumps(resp["result"], indent=2))
        return 0
    if args.command == "call":
        server_args = ["--screenshot-dir", str(args.screenshot_dir)] if args.screenshot_dir else []
        with McpStdioClient(server_args=server_args) as client:
            client.initialize()
            is_err, payload = client.call_tool(args.tool_name, json.loads(args.arguments_json))
            print(json.dumps(payload, indent=2))
            return 1 if is_err else 0
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
