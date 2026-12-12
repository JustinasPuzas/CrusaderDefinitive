# Crusader Game UI & Screenshot Testing MCP Server (`Tools/CrusaderGuiMcp`)

An allowlist-scoped, zero-dependency Python 3 Windows MCP server that lets AI agents (`qa:ui`, `qa:code`, `dev:mods`, `dev:native-trials`) inspect running **Stronghold Crusader Definitive Edition** and **Crusader Mod Loader** windows (including native import/folder pickers), capture lossless PNG visual evidence, click/drag/scroll in DPI-aware window-client coordinates, and send keyboard shortcuts safely.

## Key Properties

- **Zero third-party dependencies**: Pure Python 3.8+ compatible standard library on Windows (`ctypes` Win32/WinRT/D3D11/IPHLPAPI APIs, pure-Python lossless PNG encoder, JSON-RPC 2.0 MCP stdio server). Runs directly via `py -3 -B` (or `pyw -3 -B` / `pythonw.exe` when launched by clients that do not pass `CREATE_NO_WINDOW`).
- **Strict executable-hash & live launcher-attested HWND allowlist**: Never allows arbitrary desktop control. Every window lookup, capture, and input re-verifies the live HWND, PID, process creation time, executable path, live OS command line, window class, and title before acting:
  - `crusader_de`: `Stronghold Crusader Definitive Edition.exe` (`UnityWndClass`, title `Stronghold Crusader Definitive Edition` / `Stronghold Crusader: Definitive Edition`). In default mode, verifies **all three**: (1) canonical path matches the Steam-registered install directory from `Shared/game.py:find_game()`, (2) the running `.exe` itself matches the verified SHA-256 digest (`GAME_EXE_SHA256`), and (3) companion `CrusaderDE.dll` matches `Shared/game.py:NATIVE_SHA256`. Operators can explicitly pin custom builds with `--game-exe` (and optional `--game-exe-sha256`).
  - `crusader_mod_loader`: Exact title `Crusader Mod Loader` (`Chrome_WidgetWin_1`, `msedge.exe`/`chrome.exe`) carrying `--app=http://127.0.0.1:<port>/<secret>/` and `--user-data-dir=...`. Verified via **kernel TCP socket ownership** (`iphlpapi.GetExtendedTcpTable`) confirming a live Python process running this repository's `ModLoader/app.py` owns `127.0.0.1:<port>`, followed by a live loopback query to that loader's in-memory `GET /<secret>/api/automation-session` attestation confirming exact `browser.pid`, `browser.creation_time`, `browser.exe`, `browser.user_data_dir`, and `browser.app_url` (immune to forged receipt files and `PROC_THREAD_ATTRIBUTE_PARENT_PROCESS` spoofing).
  - `crusader_mod_loader_picker`: Native Mod Loader folder/file picker dialogs (`Choose your Crusader Definitive Edition installation`, `Import a Crusader mod`, and in-process `Crusader Mod Loader` dialogs on `#32770` / `TkTopLevel`) verified directly against the live TCP-verified `ModLoader/app.py` server's in-memory `active_pickers` registrations.
  - `test_harness`: Dedicated test harness windows (`CrusaderGuiMcpTestWindow` or `TkTopLevel` owned by Python, with harness title prefix **and** explicit Win32 window property `CrusaderGuiMcp.TestHarness`).
  - Operator test rules require **all three** flags (`--allow-test-title-prefix`, `--allow-test-class`, and `--allow-test-process`), plus optional `--allow-test-pid` (and require the harness marker unless pinned by PID).
  - Hard-denies shell/desktop classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, etc.), rejects recycled HWNDs when PID changes, and fails closed if process or TCP listener lookups are unbound.
- **Strictly window-scoped, bounded screenshot capture & kernel-pinned atomic writes**:
  - Uses **zero desktop-DC `BitBlt` reads**, so overlapping always-on-top desktop windows can never leak unrelated pixels into screenshots.
  - Tries bounded `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` / `PrintWindow(PW_RENDERFULLCONTENT)` first (preflighted with `SendMessageTimeoutW(WM_NULL, SMTO_ABORTIFHUNG)` and executed under a hard `--print-window-timeout` deadline so hung target UI threads never stall stdio or block WGC fallback).
  - Falls back to window-scoped **Windows Graphics Capture (`WGC`)** (`IGraphicsCaptureItemInterop::CreateForWindow` + D3D11 hardware/WARP staging copy), reading `IDirect3D11CaptureFrame::get_ContentSize` to prevent cropping undefined padding pixels during resize, balancing `RoInitialize`/`RoUninitialize` on `S_OK`/`S_FALSE`, and using SDK-verified interface IDs (`IGraphicsCaptureSession3`).
  - Fails closed (`ISOLATED_CAPTURE_UNAVAILABLE` / `CAPTURE_TIMEOUT`, `foreground_required: true`) without changing focus when neither window-scoped path can produce a valid frame.
  - Re-authorizes the live window immediately after capture and verifies `client_rect` and `dpi` invariance (`WINDOW_STATE_CHANGED`) before cropping or writing.
  - All screenshot paths (`filename`, `output_path`, and auto-generated) validate path syntax before resolution and write inside `--screenshot-dir` with NTFS kernel-pinned directory handles (`CreateFileW` omitting `FILE_SHARE_DELETE` + `FILE_FLAG_OPEN_REPARSE_POINT` + `GetFileInformationByHandle` + fail-closed `GetFinalPathNameByHandleW`), exclusive `O_CREAT | O_EXCL` temp files, and atomic replacement while directories remain pinned.
- **Window-bound input by default & explicit foreground opt-in**:
  - `focus_policy` defaults to strictly window-bound **`background_message_only`** (`PostMessageW` to verified same-PID HWND / focused descendant). Global desktop-stream `SendInput` policies (`verify_allowlisted`, `activate_allowlisted`) are **disabled by default** (`FOREGROUND_INPUT_DISABLED`) and require explicit operator startup opt-in (`--allow-foreground-sendinput`) for interactive Direct3D/Unity sessions.
  - Every step of multi-step input (`type_text`, `press_key` repeats, `hotkey` chords, `double_click`, `drag`) revalidates live allowlist/PID/title/launcher identity, kill-switch, same-PID child ownership (`IsChild` + `GA_ROOT` + PID match), and — for background keyboard input — re-checks live `GetGUIThreadInfo(tid).hwndFocus` on every step, aborting immediately (`BACKGROUND_FOCUS_CHANGED`) if focus moves to another control.
  - When `--allow-foreground-sendinput` is enabled: indeterminate `GetGUIThreadInfo(0)` queries fail closed (`CAPTURE_STATE_INDETERMINATE`); active capture/menu/move-size conflicts fail closed; `hold_ms=0` clicks batch `MOVE + DOWN + UP` into one atomic `SendInput(3, ...)` syscall; `double_click` validates `hold_ms + interval_ms <= GetDoubleClickTime()`; live `GetAsyncKeyState` blocks effective physical+injected OS-escape chords; and `hotkey` cleanup attempts independent release of every pressed key even if one call fails.
  - Sliding-window rate limit (default `30` input actions / `10s`) and fail-closed kill-switch (`CRUSADER_GUI_MCP_KILL_SWITCH=1` or sentinel file `%TEMP%\crusader_gui_mcp.kill`).
  - Strict JSON-RPC 2.0 MCP envelope, bounded numeric coordinate conversion (guarding `OverflowError`), explicit `null` argument rejection (`region: null`), `scroll.delta != 0`, lone UTF-16 surrogate rejection, and ASCII-safe stdio serialization (`ensure_ascii=True`).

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

Add `"--allow-foreground-sendinput"` to `args` only when you explicitly want global foreground `SendInput` enabled for interactive Direct3D/Unity game testing. If your MCP host does not pass `CREATE_NO_WINDOW` when spawning stdio servers on Windows, substitute `"command": "pyw"` (or full path to `pythonw.exe`). All subprocesses launched by `Tools/CrusaderGuiMcp/harness.py` set `CREATE_NO_WINDOW`.

You can also invoke it as a module from the repository root:

```powershell
py -3 -B -m Tools.CrusaderGuiMcp --screenshot-dir dist/gui-mcp-screenshots
```

### CLI Options

| Flag | Default | Purpose |
| --- | --- | --- |
| `--screenshot-dir` | `%TEMP%\crusader-gui-mcp-screenshots` | Confined output directory for PNG captures (also supports `CRUSADER_GUI_MCP_SCREENSHOT_DIR`). |
| `--game-exe` | Steam-registered install | Optional explicit `Stronghold Crusader Definitive Edition.exe` path to pin for `crusader_de`. |
| `--game-exe-sha256` | Verified Crusader DE EXE SHA-256 | Optional explicit SHA-256 hex digest required for the running game executable. |
| `--allow-foreground-sendinput` | `false` | Opt-in flag enabling foreground desktop-stream `SendInput` (`verify_allowlisted` / `activate_allowlisted`). |
| `--print-window-timeout` | `1.5` | Maximum seconds for synchronous `PrintWindow` before falling back or failing with `CAPTURE_TIMEOUT`. |
| `--loader-sessions-dir` | `%LOCALAPPDATA%\CrusaderModLoader\sessions` | Optional override directory for per-session `ModLoader/app.py` hints. |
| `--loader-app-script` | `ModLoader/app.py` | Optional explicit path to `ModLoader/app.py` for live listener verification. |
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
| `list_game_windows` | Enumerate only allowlisted windows with `window_id` (`hwnd:0x...:pid:...`), PID, process, title, client/window rects, DPI scale, foreground/minimized state, monitor metadata, and any live `loader_automation_notices`. |
| `get_window_info` | Return live metadata for a single allowlisted window; hard-rejects non-allowlisted HWNDs (`ALLOWLIST_DENIED`). |
| `capture_screenshot` | Capture full client area or cropped `region` (`client_px`, `logical_px`, or `normalized`) via bounded window-scoped `PrintWindow` / `WGC` to a kernel-pinned PNG file with width/height, DPI scale, `capture_method`, `foreground_required`, SHA-256, and UTC timestamp. |
| `click` | Click (`left`/`right`/`middle`) at window-client coordinates (defaults to window-bound `background_message_only`). |
| `double_click` | Double-click at window-client coordinates; validates foreground timing against Windows `GetDoubleClickTime()` and revalidates live target on both clicks. |
| `right_click` | Convenience right-click at window-client coordinates. |
| `move_mouse` | Move pointer to window-client coordinates inside an allowlisted window. |
| `drag` | Multi-step drag between two client points preserving the initial same-PID child recipient and `MK_*` held-button flags in background mode, or revalidating live target on every step in opt-in foreground mode. |
| `scroll` | Mouse wheel scroll (non-zero vertical or horizontal detents, `-50..-1` or `1..50`) at optional client coordinates or window center, targeting the child control under the point in background mode. |
| `press_key` | Press/release a key (`F8`, `Escape`, `Enter`, `Up`, `1`, `a`, etc.) with `hold_ms`, `repeat`, and `interval_ms`, rechecking live authorization and focused child on every repeat. |
| `hotkey` | Send a modifier chord (`"Ctrl+S"`, `"Alt+Enter"`, `["Ctrl", "Shift", "F8"]`) with `hold_ms` and `step_delay_ms`; attempts independent release of every held key in `finally`. |
| `type_text` | Type valid Unicode text (including supplementary UTF-16 characters, up to 1000 characters, rejecting lone surrogates), rechecking live authorization and focused child on every character. |
| `get_safety_status` | Inspect kill-switch state, remaining rate-limit budget, `wgc_available`, `default_focus_policy`, `foreground_sendinput_enabled`, `loader_automation_notices`, active allowlist rules, and screenshot directory. |

## Direct3D / Unity & Mod Loader Notes

- **Window-scoped capture**: `capture_screenshot` tries bounded `PrintWindow` first, then falls back to window-scoped **Windows Graphics Capture (`WGC`)** under `capture_mode="auto"` or `"wgc"`. Neither mode steals focus or reads the desktop DC. On locked/headless desktops or exclusive-fullscreen swapchains where neither window-scoped path can produce a non-blank frame, `capture_screenshot` fails closed with `ISOLATED_CAPTURE_UNAVAILABLE` (`foreground_required: true`).
- **Mod Loader default-browser fallback**: When neither Edge nor Chrome is installed and `ModLoader/app.py` falls back to `webbrowser.open(...)`, the unsupported fallback status is surfaced at runtime in four places: (1) the Mod Loader UI issues banner and `/api/state["automation"]`, (2) `/api/automation-session`, (3) a startup notice on `stderr`, and (4) `loader_automation_notices` returned by MCP `list_game_windows` and `get_safety_status`.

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

Run the live local smoke verification against real native Win32 Unicode multi-child windows (`CrusaderGuiMcpTestWindow`), verifying:
- Allowlisted discovery + hard `ALLOWLIST_DENIED` rejection on a spoofed `"Crusader Mod Loader"` window
- Default fail-closed rejection of global `SendInput` (`FOREGROUND_INPUT_DISABLED`) when `--allow-foreground-sendinput` is not set
- Real native Win32 background `click`, cross-child `drag` (`MK_LBUTTON` preserved), and `scroll` on Child 1 with zero leaks to Child 2
- Real native Win32 background keyboard routing on **two** unmodified standard Win32 `EDIT` controls (`edit1`, `edit2`) with zero parent forwarding: unfocused fail-closed (`BACKGROUND_FOCUS_UNAVAILABLE`), direct UTF-16 `type_text("OK\U0001F3F0X")` + `press_key("Backspace")` -> `"OK\U0001F3F0"`, and mid-typing focus switch from `edit1` to `edit2` aborting cleanly with `BACKGROUND_FOCUS_CHANGED` and zero leaked characters in `edit2`
- Always-on-top (`WS_EX_TOPMOST`) magenta (`#EC4899`) overlay isolation under `PrintWindow` + unique per-run `WGC` probe
- Bounded `PrintWindow` timeout recovery (`CAPTURE_TIMEOUT`) against a deliberately stalled synthetic UI thread, confirming the very next MCP request succeeds immediately

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py smoke --screenshot-dir dist/gui-mcp-smoke
```

Inspect tools or invoke a single tool over stdio from the terminal:

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py tools
py -3 -B Tools/CrusaderGuiMcp/harness.py call list_game_windows "{}"
```
