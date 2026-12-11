# Crusader Game UI & Screenshot Testing MCP Server (`Tools/CrusaderGuiMcp`)

An allowlist-scoped, zero-dependency Python 3 Windows MCP server that lets AI agents (`qa:ui`, `qa:code`, `dev:mods`, `dev:native-trials`) inspect running **Stronghold Crusader Definitive Edition** and **Crusader Mod Loader** windows, capture lossless PNG visual evidence, click/drag/scroll in DPI-aware window-client coordinates, and send keyboard shortcuts safely.

## Key Properties

- **Zero third-party dependencies**: Pure Python 3.10+ standard library on Windows (`ctypes` Win32 APIs, pure-Python lossless PNG encoder, JSON-RPC 2.0 MCP stdio server). Runs directly via `py -3 -B` (or `pyw -3 -B` / `pythonw.exe` when launched by clients that do not pass `CREATE_NO_WINDOW`).
- **Strict launch-identity HWND allowlist**: Never allows arbitrary desktop control. Every window lookup, capture, and input re-verifies the live HWND, PID, process creation time, executable path, window class, and title before acting:
  - `crusader_de`: `Stronghold Crusader Definitive Edition.exe` (`UnityWndClass`, title `Stronghold Crusader Definitive Edition` / `Stronghold Crusader: Definitive Edition`) verified against a real game install directory (`_Data\Plugins\x86_64\CrusaderDE.dll` or `_Data\Managed\Assembly-CSharp.dll`, or operator `--game-exe`).
  - `crusader_mod_loader`: Exact title `Crusader Mod Loader` **strictly bound to an active `ModLoader/app.py` launch receipt** (`%LOCALAPPDATA%\CrusaderModLoader\active-window.json`, written when `ModLoader/app.py` launches an isolated `--user-data-dir` Edge/Chrome app process and removed on exit). Verifies live `loader_pid`, `browser_pid`, executable paths, and Win32 process creation times so ordinary Edge/Chrome windows sharing the same title and class are hard-rejected (`ALLOWLIST_DENIED`).
  - `test_harness`: Dedicated test harness windows (`CrusaderGuiMcpTestWindow` or `TkTopLevel` owned by Python, with harness title prefix **and** explicit Win32 window property `CrusaderGuiMcp.TestHarness`).
  - Operator test rules require **all three** flags (`--allow-test-title-prefix`, `--allow-test-class`, and `--allow-test-process`), plus optional `--allow-test-pid` (and require the harness marker unless pinned by PID).
  - Hard-denies shell/desktop classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, etc.) and rejects recycled HWNDs when a window's PID changes.
- **Window-isolated screenshot capture & confined atomic writes**:
  - Prefers window-scoped `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` with full-window `PrintWindow` fallback so captures never steal focus or include overlapping desktop windows.
  - Under default `capture_mode="auto"` (`allow_foreground_fallback=false`), never falls back to desktop `BitBlt`; fails closed with `foreground_required: true` if `PrintWindow` cannot isolate a non-blank frame.
  - Opt-in `allow_foreground_fallback=true` / `capture_mode="foreground_bitblt"` enforces the safety rate-limit & kill-switch before any focus activation, walks Z-order above the target (`GW_HWNDPREV` including `WS_EX_TOPMOST`) before and after `BitBlt`, and discards frames failing closed (`WINDOW_OCCLUDED` / `WINDOW_GEOMETRY_CHANGED`) if any always-on-top overlay overlaps the client area or the window moves/resizes.
  - All screenshot paths (`filename`, `output_path`, and auto-generated) are confined inside `--screenshot-dir`, reject symlinks and NTFS junctions/reparse points, open an exclusive `O_CREAT | O_EXCL` temp file, verify the kernel-resolved open handle path via `GetFinalPathNameByHandleW`, and atomically replace the destination.
- **Safety guardrails**:
  - Explicit `focus_policy`: `verify_allowlisted` (default), `activate_allowlisted`, or `background_message_only`.
  - Foreground pointer actions batch move + button/wheel into atomic `SendInput` calls and revalidate live allowlist, client geometry, foreground HWND, and unobstructed `WindowFromPoint` at every delivery point (including the delayed second press of `double_click` and every intermediate step of `drag`).
  - Background gestures preserve the original child HWND recipient and `MK_*` held-button flags across drag steps and wrap button releases in `finally`; background `type_text` delivers valid UTF-16 code units (including surrogate pairs for non-BMP Unicode characters).
  - OS-escape shortcut denylist blocks `Alt+Tab`, `Alt+Escape`, `Ctrl+Escape`, `Ctrl+Alt+Delete`, `Ctrl+Shift+Escape`, and `Win+*`.
  - Sliding-window rate limit (default `30` input actions / `10s`) and fail-closed kill-switch (`CRUSADER_GUI_MCP_KILL_SWITCH=1` or sentinel file `%TEMP%\crusader_gui_mcp.kill`).
  - Strict JSON-RPC 2.0 MCP envelope enforcement: ID-less or `id: null` `tools/call` messages are rejected without executing any tool side effects.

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

If your MCP host does not pass `CREATE_NO_WINDOW` when spawning stdio servers on Windows, substitute `"command": "pyw"` (or full path to `pythonw.exe`) to avoid a console window. All subprocesses launched by `Tools/CrusaderGuiMcp/harness.py` set `CREATE_NO_WINDOW`.

You can also invoke it as a module from the repository root:

```powershell
py -3 -B -m Tools.CrusaderGuiMcp --screenshot-dir dist/gui-mcp-screenshots
```

### CLI Options

| Flag | Default | Purpose |
| --- | --- | --- |
| `--screenshot-dir` | `%TEMP%\crusader-gui-mcp-screenshots` | Confined output directory for PNG captures (also supports `CRUSADER_GUI_MCP_SCREENSHOT_DIR`). |
| `--game-exe` | auto-verified install | Optional explicit `Stronghold Crusader Definitive Edition.exe` path to pin for `crusader_de`. |
| `--loader-session-file` | `%LOCALAPPDATA%\CrusaderModLoader\active-window.json` | Override path for the `ModLoader/app.py` active launch receipt. |
| `--max-actions-per-window` | `30` | Maximum mutating input calls (including opt-in capture focus activations) allowed per sliding window. |
| `--rate-window-seconds` | `10.0` | Sliding rate-limit window duration in seconds. |
| `--max-session-actions` | unlimited | Optional hard cap on total input actions per server process. |
| `--kill-switch-file` | `%TEMP%\crusader_gui_mcp.kill` | Creating this file immediately halts all input actions. |
| `--allow-test-title-prefix` | none | Operator-only startup flag adding a test harness title prefix (must be paired with `--allow-test-class` and `--allow-test-process`). |
| `--allow-test-class` | none | Operator-only startup flag adding a test harness window class (must be paired with `--allow-test-title-prefix` and `--allow-test-process`). |
| `--allow-test-process` | none | Operator-only startup flag adding a test harness process executable basename (must be paired with `--allow-test-title-prefix` and `--allow-test-class`). |
| `--allow-test-pid` | none | Optional PID pin for the operator test harness rule. |

## Exposed MCP Tools

| Tool | Purpose |
| --- | --- |
| `list_game_windows` | Enumerate only allowlisted windows with `window_id` (`hwnd:0x...:pid:...`), PID, process, title, client/window rects, DPI scale, foreground/minimized state, and monitor metadata. |
| `get_window_info` | Return live metadata for a single allowlisted window; hard-rejects non-allowlisted HWNDs (`ALLOWLIST_DENIED`). |
| `capture_screenshot` | Capture full client area or cropped `region` (`client_px`, `logical_px`, or `normalized`) to a confined PNG file with width/height, DPI scale, `capture_method`, `foreground_required`, SHA-256, and UTC timestamp. |
| `click` | Click (`left`/`right`/`middle`) at window-client coordinates with atomic foreground delivery, configurable `hold_ms`, and `focus_policy`. |
| `double_click` | Double-click at window-client coordinates revalidating live target geometry and focus on both clicks. |
| `right_click` | Convenience right-click at window-client coordinates. |
| `move_mouse` | Move pointer to window-client coordinates inside an allowlisted window. |
| `drag` | Multi-step drag between two client points; foreground mode revalidates live client geometry, focus, and hit-target on every step; background mode preserves the initial child recipient and `MK_*` held-button flags. |
| `scroll` | Mouse wheel scroll (vertical or horizontal detents) at optional client coordinates or window center. |
| `press_key` | Press/release a key (`F8`, `Escape`, `Enter`, `Up`, `1`, `a`, etc.) with `hold_ms`, `repeat`, and `interval_ms`. |
| `hotkey` | Send a modifier chord (`"Ctrl+S"`, `"Alt+Enter"`, `["Ctrl", "Shift", "F8"]`) with `hold_ms` and `step_delay_ms`; releases keys in reverse order in `finally`. |
| `type_text` | Type Unicode text (including supplementary UTF-16 characters, up to 1000 characters) with `interval_ms` and optional `press_enter`. |
| `get_safety_status` | Inspect kill-switch state, remaining rate-limit budget, active allowlist rules, and screenshot directory. |

## Direct3D / Unity Capture Notes

`capture_screenshot` tries window-scoped `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` first, then full-window `PrintWindow(PW_RENDERFULLCONTENT)` cropped to the client area. Borderless-windowed and DWM-composed windows capture cleanly even when unfocused or overlapped by other windows.

Windows Graphics Capture (WGC) is not bundled in this zero-dependency stdlib server (`wgc_available: false`). For exclusive Direct3D/Unity frames where `PrintWindow` returns an all-black buffer:
- Under default `capture_mode="auto"` (`allow_foreground_fallback=false`), `capture_screenshot` fails closed with `foreground_required: true` rather than reading the desktop DC.
- With explicit `allow_foreground_fallback=true` (or `capture_mode="foreground_bitblt"`), the server enforces the safety budget before any focus change and checks Z-order occlusion and live geometry before and after `BitBlt`, failing closed (`WINDOW_OCCLUDED` / `WINDOW_GEOMETRY_CHANGED`) if any overlapping window or movement occurs.

## Emergency Kill-Switch

To immediately stop all input actions from any running server instance:

```powershell
# File kill-switch (checked before every input action, focus activation, and drag/type step):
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

Run the live local smoke verification against a real native Win32 Unicode multi-child test window (`CrusaderGuiMcpTestWindow`), verifying:
- Allowlisted discovery + hard `ALLOWLIST_DENIED` rejection on a non-allowlisted window (including one sharing the `"Crusader Mod Loader"` title without a trusted loader receipt)
- Real native Win32 background `click` receipt on child control #1
- Real native Win32 background `drag` starting in child #1 and crossing into sibling child #2, verifying `MK_LBUTTON` flags and release delivered to child #1
- Real native Win32 background `press_key("F8")` and `type_text("OK\U0001F3F0")` supplementary Unicode surrogate-pair receipt in a Win32 Unicode `EDIT` control
- Always-on-top (`WS_EX_TOPMOST`) overlapping window regression: `PrintWindow` isolates only the allowlisted window while `foreground_bitblt` fails closed with `WINDOW_OCCLUDED`
- Full and cropped lossless PNG captures verified via CRC/IHDR decode

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py smoke --screenshot-dir dist/gui-mcp-smoke
```

Inspect tools or invoke a single tool over stdio from the terminal:

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py tools
py -3 -B Tools/CrusaderGuiMcp/harness.py call list_game_windows "{}"
```
