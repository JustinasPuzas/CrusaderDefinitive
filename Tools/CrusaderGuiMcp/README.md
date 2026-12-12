# Crusader Game UI & Screenshot Testing MCP Server (`Tools/CrusaderGuiMcp`)

An allowlist-scoped, zero-dependency Python 3 Windows MCP server that lets AI agents (`qa:ui`, `qa:code`, `dev:mods`, `dev:native-trials`) inspect running **Stronghold Crusader Definitive Edition** and **Crusader Mod Loader** windows (including native import/folder pickers), capture lossless PNG visual evidence, click/drag/scroll in DPI-aware window-client coordinates, and send keyboard shortcuts safely.

## Key Properties

- **Zero third-party dependencies**: Pure Python 3.10+ standard library on Windows (`ctypes` Win32/WinRT/D3D11 APIs, pure-Python lossless PNG encoder, JSON-RPC 2.0 MCP stdio server). Runs directly via `py -3 -B` (or `pyw -3 -B` / `pythonw.exe` when launched by clients that do not pass `CREATE_NO_WINDOW`).
- **Strict kernel-verified HWND allowlist**: Never allows arbitrary desktop control. Every window lookup, capture, and input re-verifies the live HWND, PID, parent PID, process creation time, live OS command line (`NtQueryInformationProcess`), executable path, window class, and title before acting:
  - `crusader_de`: `Stronghold Crusader Definitive Edition.exe` (`UnityWndClass`, title `Stronghold Crusader Definitive Edition` / `Stronghold Crusader: Definitive Edition`) verified by matching the SHA-256 digest of `CrusaderDE.dll` (`Shared/game.py:NATIVE_SHA256`) or an explicit operator-pinned `--game-exe`.
  - `crusader_mod_loader`: Exact title `Crusader Mod Loader` (`Chrome_WidgetWin_1`, `msedge.exe`/`chrome.exe`) verified directly via live OS process lineage: the browser process must carry `--app=http://127.0.0.1:...` and `--user-data-dir=...`, its live kernel `parent_pid` must be a running Python process executing this repository's `ModLoader/app.py`, and its creation time must be `>=` the parent's creation time (with optional consistency cross-checks against per-session receipts in `%LOCALAPPDATA%\CrusaderModLoader\sessions\`). Ordinary Edge/Chrome windows and forged JSON receipt files are hard-rejected (`ALLOWLIST_DENIED`).
  - `crusader_mod_loader_picker`: Native Mod Loader folder/file picker dialogs (`Choose your Crusader Definitive Edition installation`, `Import a Crusader mod`, and `Crusader Mod Loader` dialogs on `#32770` / `TkTopLevel`) owned by a live `ModLoader/app.py --pick` child process (whose live parent is `ModLoader/app.py`) or in-process `ModLoader/app.py` dialog.
  - `test_harness`: Dedicated test harness windows (`CrusaderGuiMcpTestWindow` or `TkTopLevel` owned by Python, with harness title prefix **and** explicit Win32 window property `CrusaderGuiMcp.TestHarness`).
  - Operator test rules require **all three** flags (`--allow-test-title-prefix`, `--allow-test-class`, and `--allow-test-process`), plus optional `--allow-test-pid` (and require the harness marker unless pinned by PID).
  - Hard-denies shell/desktop classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, etc.), rejects recycled HWNDs when PID changes, and fails closed if process lookup is unbound.
- **Strictly window-scoped screenshot capture & kernel-pinned atomic writes**:
  - Uses **zero desktop-DC `BitBlt` reads** (`GetDC(0)` pixel copying is intentionally absent), so overlapping always-on-top desktop windows can never leak unrelated pixels into screenshots.
  - Tries window-scoped `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` and full-window `PrintWindow(PW_RENDERFULLCONTENT)` first, then falls back to window-scoped **Windows Graphics Capture (`WGC`)** (`IGraphicsCaptureItemInterop::CreateForWindow` + D3D11 staging copy) when `capture_mode="auto"` or `"wgc"`.
  - Fails closed (`ISOLATED_CAPTURE_UNAVAILABLE`, `foreground_required: true`) without changing focus when neither `PrintWindow` nor `WGC` can isolate a non-blank frame (e.g., exclusive fullscreen or locked/headless desktop).
  - Re-authorizes the live window immediately after capture and verifies `client_rect` and `dpi` invariance before cropping or writing, discarding the frame (`WINDOW_STATE_CHANGED`) if the window moved, resized, or changed DPI mid-capture.
  - All screenshot paths (`filename`, `output_path`, and auto-generated) are confined inside `--screenshot-dir` with NTFS kernel-pinned directory handles (`CreateFileW` omitting `FILE_SHARE_DELETE` + `FILE_FLAG_OPEN_REPARSE_POINT` + `GetFileInformationByHandle` + fail-closed `GetFinalPathNameByHandleW`), exclusive `O_CREAT | O_EXCL` temp files, and atomic replacement while directories remain pinned.
- **Safety guardrails**:
  - Explicit `focus_policy`: `verify_allowlisted` (default), `activate_allowlisted`, or `background_message_only`.
  - Every step of multi-step input (`type_text`, `press_key` repeats, `hotkey` chords, `double_click`, `drag`) revalidates live allowlist/PID/title/launcher identity, kill-switch, focus, mouse capture (`GetGUIThreadInfo`), and child ownership (`IsChild` / `GA_ROOT`), releasing already-pressed inputs safely on abort.
  - Foreground pointer actions batch move + button/wheel into atomic `SendInput` calls and verify live client bounds, active mouse capture, and unobstructed `WindowFromPoint` at every delivery point.
  - Foreground keyboard actions inspect live physically held modifiers (`GetAsyncKeyState`) so injected keys/text cannot combine with physical `Alt`/`Ctrl`/`Win` into blocked OS-escape shortcuts (`Alt+Tab`, `Alt+Escape`, `Ctrl+Escape`, `Ctrl+Alt+Delete`, `Ctrl+Shift+Escape`, `Win+*`).
  - Background gestures preserve the original child HWND recipient and `MK_*` held-button flags across drag steps, resolve the target child under the point for `scroll`, resolve the authorized focused descendant via `GetGUIThreadInfo` (`hwndFocus`) for keyboard input (failing closed with `BACKGROUND_FOCUS_UNAVAILABLE` when child controls exist but none is focused), and deliver UTF-16LE code units (including surrogate pairs) for non-BMP Unicode text.
  - Sliding-window rate limit (default `30` input actions / `10s`) and fail-closed kill-switch (`CRUSADER_GUI_MCP_KILL_SWITCH=1` or sentinel file `%TEMP%\crusader_gui_mcp.kill`).
  - Strict JSON-RPC 2.0 MCP envelope and schema validation: ID-less / `id: null` `tools/call` envelopes, explicit `null` arguments (e.g., `region: null`), `scroll` `delta=0`, and lone UTF-16 surrogates are rejected cleanly with zero side effects and ASCII-safe JSON serialization (`ensure_ascii=True`).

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
| `--game-exe` | SHA-256 verified install | Optional explicit `Stronghold Crusader Definitive Edition.exe` path to pin for `crusader_de`. |
| `--loader-sessions-dir` | `%LOCALAPPDATA%\CrusaderModLoader\sessions` | Optional override directory for per-session `ModLoader/app.py` receipts. |
| `--loader-app-script` | `ModLoader/app.py` | Optional explicit path to `ModLoader/app.py` for kernel parent command-line verification. |
| `--max-actions-per-window` | `30` | Maximum mutating input calls allowed per sliding window. |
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
| `capture_screenshot` | Capture full client area or cropped `region` (`client_px`, `logical_px`, or `normalized`) via window-scoped `PrintWindow` / `WGC` to a confined PNG file with width/height, DPI scale, `capture_method`, `foreground_required`, SHA-256, and UTC timestamp. |
| `click` | Click (`left`/`right`/`middle`) at window-client coordinates with atomic foreground delivery, mouse-capture checks, configurable `hold_ms`, and `focus_policy`. |
| `double_click` | Double-click at window-client coordinates revalidating live allowlist, child ownership, geometry, capture, and focus on both clicks. |
| `right_click` | Convenience right-click at window-client coordinates. |
| `move_mouse` | Move pointer to window-client coordinates inside an allowlisted window. |
| `drag` | Multi-step drag between two client points; foreground mode revalidates live allowlist, client geometry, focus, capture, and hit-target on every step; background mode preserves the initial child recipient, live ownership, and `MK_*` held-button flags. |
| `scroll` | Mouse wheel scroll (non-zero vertical or horizontal detents, `-50..-1` or `1..50`) at optional client coordinates or window center, targeting the child control under the point in background mode. |
| `press_key` | Press/release a key (`F8`, `Escape`, `Enter`, `Up`, `1`, `a`, etc.) with `hold_ms`, `repeat`, and `interval_ms`, checking live authorization and physical modifiers on every repeat. |
| `hotkey` | Send a modifier chord (`"Ctrl+S"`, `"Alt+Enter"`, `["Ctrl", "Shift", "F8"]`) with `hold_ms` and `step_delay_ms`, checking live authorization and effective physical+requested modifiers; releases keys in reverse order in `finally`. |
| `type_text` | Type valid Unicode text (including supplementary UTF-16 characters, up to 1000 characters, rejecting lone surrogates) with `interval_ms` and optional `press_enter`, revalidating live authorization on every character. |
| `get_safety_status` | Inspect kill-switch state, remaining rate-limit budget, `wgc_available`, active allowlist rules, and screenshot directory. |

## Direct3D / Unity & Mod Loader Notes

- **Window-scoped capture**: `capture_screenshot` tries `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` and `PrintWindow(PW_RENDERFULLCONTENT)` first, then falls back to window-scoped **Windows Graphics Capture (`WGC`)** under `capture_mode="auto"` or `"wgc"`. Neither mode steals focus or reads the desktop DC. On locked/headless desktops or exclusive-fullscreen swapchains where neither window-scoped path can produce a non-blank frame, `capture_screenshot` fails closed with `ISOLATED_CAPTURE_UNAVAILABLE` (`foreground_required: true`) — switch the game to borderless/windowed mode on an active desktop for isolated WGC capture.
- **Mod Loader browser fallback**: `ModLoader/app.py` launches an isolated Edge/Chrome `--app` process with its own `--user-data-dir` and per-session receipt (`%LOCALAPPDATA%\CrusaderModLoader\sessions\loader-<pid>-<created>.json`) so multiple sessions never clobber one another and MCP automation can inspect and control the window. If neither Edge nor Chrome is installed and `ModLoader/app.py` falls back to `webbrowser.open(...)` in the user's default browser, `ModLoader/app.py` explicitly marks that fallback as unsupported for MCP automation (`automation_supported: false`) so ordinary browser tabs are never authorized.

## Emergency Kill-Switch

To immediately stop all input actions from any running server instance:

```powershell
# File kill-switch (checked before every input action and multi-step delivery):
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
- Allowlisted discovery + hard `ALLOWLIST_DENIED` rejection on a non-allowlisted spoofed `"Crusader Mod Loader"` window
- Real native Win32 background `click` receipt on child control #1 and background `scroll` receipt on child control #1
- Real native Win32 background `drag` starting in child #1 and crossing into sibling child #2, verifying `MK_LBUTTON` flags and release delivered to child #1 with zero leaks to child #2
- Real native Win32 background `type_text("OK\U0001F3F0X")` + `press_key("Backspace")` directly into an **unmodified** focused Win32 Unicode `EDIT` control via `GetGUIThreadInfo` (`hwndFocus`) with **zero parent message forwarding**, plus fail-closed `BACKGROUND_FOCUS_UNAVAILABLE` when no child control is focused
- Always-on-top (`WS_EX_TOPMOST`) magenta (`#EC4899`) overlapping window regression: `PrintWindow` isolates only the allowlisted window with zero `#EC4899` pixels, and `capture_mode="wgc"` either isolates cleanly or fails closed with `ISOLATED_CAPTURE_UNAVAILABLE`
- Full and cropped lossless PNG captures verified via CRC/IHDR decode

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py smoke --screenshot-dir dist/gui-mcp-smoke
```

Inspect tools or invoke a single tool over stdio from the terminal:

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py tools
py -3 -B Tools/CrusaderGuiMcp/harness.py call list_game_windows "{}"
```
