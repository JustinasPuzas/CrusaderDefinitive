# Crusader Game UI & Screenshot Testing MCP Server (`Tools/CrusaderGuiMcp`)

An allowlist-scoped, zero-dependency Python 3 Windows MCP server that lets AI agents (`qa:ui`, `qa:code`, `dev:mods`, `dev:native-trials`) inspect running **Stronghold Crusader Definitive Edition** and **Crusader Mod Loader** windows, capture lossless PNG visual evidence, click/drag/scroll in DPI-aware window-client coordinates, and send keyboard shortcuts safely.

## Key Properties

- **Zero third-party dependencies**: Pure Python 3.10+ standard library on Windows (`ctypes` Win32 APIs, pure-Python lossless PNG encoder, JSON-RPC 2.0 MCP stdio server). Runs directly via `py -3 -B`.
- **Strict, immutable HWND allowlist**: Never allows arbitrary desktop control. Every window lookup, capture, and input re-verifies the live HWND, PID, process executable, window class, and title before acting:
  - `crusader_de`: `Stronghold Crusader Definitive Edition.exe` (`UnityWndClass`, title `Stronghold Crusader Definitive Edition` / `Stronghold Crusader: Definitive Edition`)
  - `crusader_mod_loader`: exact title `Crusader Mod Loader` on standalone Edge/Chrome app (`Chrome_WidgetWin_1`) or native Python (`TkTopLevel`, `#32770`)
  - `test_harness`: explicit test harness windows (`[CrusaderGuiMcpTest]` / `[CrusaderGuiMcp-Test]` / `CrusaderGuiMcpTest:` / `CrusaderGuiMcp Test Harness` on `TkTopLevel` / `CrusaderGuiMcpTestWindow` from Python)
  - Hard-denies shell/desktop classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, etc.) and rejects recycled HWNDs when a window's PID changes.
- **Non-intrusive screenshot capture**: Prefers `PrintWindow` with `PW_CLIENTONLY | PW_RENDERFULLCONTENT` (falling back to full-window `PrintWindow` cropped to the client area) so captures do not hijack desktop focus. Detects all-black Direct3D/Unity frames and clearly reports `foreground_required: true` instead of silently returning corrupt captures or stealing focus.
- **Safety guardrails**:
  - Explicit `focus_policy`: `verify_allowlisted` (default: requires window foreground and unobstructed point), `activate_allowlisted` (opt-in focus activation with TOCTOU re-check), or `background_message_only` (`PostMessageW` without changing focus).
  - Overlapping-window guard (`WindowFromPoint` + `GetAncestor(..., GA_ROOT)`) prevents clicking into unrelated windows covering the target.
  - OS-escape shortcut denylist blocks `Alt+Tab`, `Alt+Escape`, `Ctrl+Escape`, `Ctrl+Alt+Delete`, `Ctrl+Shift+Escape`, and `Win+*`.
  - Sliding-window rate limit (default `30` input actions / `10s`) and fail-closed kill-switch (`CRUSADER_GUI_MCP_KILL_SWITCH=1` or sentinel file `%TEMP%\crusader_gui_mcp.kill`).
  - Screenshot writes are strictly confined to `--screenshot-dir` with `.png` extension enforcement.

## MCP Client Configuration

Configure your MCP client (Antigravity, Codex, Claude Desktop, Cursor, etc.) to launch the stdio server directly:

```json
{
  "mcpServers": {
    "crusader-gui-mcp": {
      "command": "py",
      "args": [
        "-3",
        "-B",
        "Tools/CrusaderGuiMcp/server.py",
        "--screenshot-dir",
        "dist/gui-mcp-screenshots",
        "--max-actions-per-window",
        "30",
        "--rate-window-seconds",
        "10"
      ]
    }
  }
}
```

You can also invoke it as a module from the repository root:

```powershell
py -3 -B -m Tools.CrusaderGuiMcp --screenshot-dir dist/gui-mcp-screenshots
```

### CLI Options

| Flag | Default | Purpose |
| --- | --- | --- |
| `--screenshot-dir` | `%TEMP%\crusader-gui-mcp-screenshots` | Confined output directory for PNG captures (also supports `CRUSADER_GUI_MCP_SCREENSHOT_DIR`). |
| `--max-actions-per-window` | `30` | Maximum mutating input calls allowed per sliding window. |
| `--rate-window-seconds` | `10.0` | Sliding rate-limit window duration in seconds. |
| `--max-session-actions` | unlimited | Optional hard cap on total input actions per server process. |
| `--kill-switch-file` | `%TEMP%\crusader_gui_mcp.kill` | Creating this file immediately halts all input actions. |
| `--allow-test-title-prefix` | none | Operator-only startup flag adding an extra test harness title prefix (immutable after startup). |
| `--allow-test-class` | none | Operator-only startup flag pairing a window class with `--allow-test-title-prefix`. |

## Exposed MCP Tools

| Tool | Purpose |
| --- | --- |
| `list_game_windows` | Enumerate only allowlisted windows with `window_id` (`hwnd:0x...:pid:...`), PID, process, title, client/window rects, DPI scale, foreground/minimized state, and monitor metadata. |
| `get_window_info` | Return live metadata for a single allowlisted window; hard-rejects non-allowlisted HWNDs (`ALLOWLIST_DENIED`). |
| `capture_screenshot` | Capture full client area or cropped `region` (`client_px`, `logical_px`, or `normalized`) to a PNG file with width/height, DPI scale, `capture_method`, `foreground_required`, SHA-256, and UTC timestamp. |
| `click` | Click (`left`/`right`/`middle`) at window-client coordinates (`client_px`, `logical_px`, or `normalized`) with configurable `hold_ms` and `focus_policy`. |
| `double_click` | Double-click at window-client coordinates with configurable `interval_ms` and `hold_ms`. |
| `right_click` | Convenience right-click at window-client coordinates. |
| `move_mouse` | Move pointer to window-client coordinates inside an allowlisted window. |
| `drag` | Smooth multi-step drag between two client points; checks kill-switch and foreground focus on every step and releases the mouse button safely on abort. |
| `scroll` | Mouse wheel scroll (vertical or horizontal detents) at optional client coordinates or window center. |
| `press_key` | Press/release a key (`F8`, `Escape`, `Enter`, `Up`, `1`, `a`, etc.) with `hold_ms`, `repeat`, and `interval_ms`. |
| `hotkey` | Send a modifier chord (`"Ctrl+S"`, `"Alt+Enter"`, `["Ctrl", "Shift", "F8"]`) with `hold_ms` and `step_delay_ms`; releases keys in reverse order in `finally`. |
| `type_text` | Type Unicode text (up to 1000 characters) with `interval_ms` and optional `press_enter`. |
| `get_safety_status` | Inspect kill-switch state, remaining rate-limit budget, active allowlist rules, and screenshot directory. |

## Direct3D / Unity Capture Notes

`capture_screenshot` tries non-intrusive `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` first, then full-window `PrintWindow(PW_RENDERFULLCONTENT)` cropped to the client area. Borderless-windowed and DWM-composed windows (including Crusader Mod Loader and standard Win32/Tk windows) capture cleanly even when unfocused.

For exclusive/flip-model Direct3D Unity frames where `PrintWindow` returns an all-black buffer:
- If the target window is already foreground, `capture_mode="auto"` falls back to `foreground_bitblt` without changing focus and reports `capture_method: "foreground_bitblt"`, `foreground_required: true`, `focus_changed: false`.
- If the target window is not foreground and `allow_foreground_fallback=false` (default), `capture_screenshot` fails cleanly with `foreground_required: true` rather than stealing focus. Pass `allow_foreground_fallback: true` only when focus activation is acceptable.

## Emergency Kill-Switch

To immediately stop all input actions from any running server instance:

```powershell
# File kill-switch (checked before every input action and drag/type step):
New-Item -ItemType File -Path "$env:TEMP\crusader_gui_mcp.kill" -Force

# Or set environment variable before launching the server:
$env:CRUSADER_GUI_MCP_KILL_SWITCH = "1"
```

## Verification & Local Harness

Run all unit tests (no game launch required):

```powershell
py -3 -B -m unittest discover -s ModLoader -v
py -3 -B -m unittest discover -s Tests -v
```

Run the live local smoke verification against synthetic Windows test windows (spawns `server.py` with `CREATE_NO_WINDOW`, captures real full + cropped PNGs, verifies background click delivery, verifies blocked OS-escape shortcuts, and verifies live `ALLOWLIST_DENIED` rejection on a real non-allowlisted window):

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py smoke --screenshot-dir dist/gui-mcp-smoke
```

Inspect tools or invoke a single tool over stdio from the terminal:

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py tools
py -3 -B Tools/CrusaderGuiMcp/harness.py call list_game_windows "{}"
```
