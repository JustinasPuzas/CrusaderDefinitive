# Crusader Game UI & Screenshot Testing MCP Server (`Tools/CrusaderGuiMcp`)

An allowlist-scoped, zero-dependency Python 3.10+ Windows MCP server that lets AI agents (`qa:ui`, `qa:code`, `dev:mods`, `dev:native-trials`) inspect running **Stronghold Crusader Definitive Edition** and **Crusader Mod Loader** windows (including native import/folder pickers), capture lossless PNG visual evidence, click/drag/scroll in DPI-aware window-client coordinates, and send strictly HWND-bound keyboard shortcuts safely.

## Key Properties

- **Zero third-party dependencies**: Pure **Python 3.10+** standard library on Windows (`ctypes` Win32/WinRT/D3D11/IPHLPAPI APIs, pure-Python lossless PNG encoder, JSON-RPC 2.0 MCP stdio server; verified on Python 3.13 while keeping `Tests/test_crusader_gui_mcp.py` syntactically Python 3.8-discoverable). Runs directly via `py -3 -B` (or `pyw -3 -B` / `pythonw.exe` when launched by clients that do not pass `CREATE_NO_WINDOW`).
- **Strict executable-hash & read-only live launcher-attested HWND allowlist**: Never allows arbitrary desktop control. Every window lookup, capture, and input re-verifies the live HWND, PID, process creation time, executable path, live OS command line, window class, and title before acting:
  - `crusader_de`: `Stronghold Crusader Definitive Edition.exe` (`UnityWndClass`, title `Stronghold Crusader Definitive Edition` / `Stronghold Crusader: Definitive Edition`). In default mode, verifies **all three**: (1) canonical path matches the Steam-registered install directory from `Shared/game.py:find_game()`, (2) the running `.exe` itself matches the verified SHA-256 digest (`GAME_EXE_SHA256`), and (3) companion `CrusaderDE.dll` matches `Shared/game.py:NATIVE_SHA256`. Operators can explicitly pin custom builds with `--game-exe` (and optional `--game-exe-sha256`).
  - `crusader_mod_loader`: Exact title `Crusader Mod Loader` (`Chrome_WidgetWin_1`, `msedge.exe`/`chrome.exe`) carrying `--app=http://127.0.0.1:<port>/<secret>/` and `--user-data-dir=...`. Verified via **kernel TCP socket ownership** (`iphlpapi.GetExtendedTcpTable`) confirming a live Python process running this repository's `ModLoader/app.py` owns `127.0.0.1:<port>`, followed by a live proxy-free query to that loader's separate **read-only attestation endpoint** (`GET /attestation/<attestation_token>`, which never shares the loader's action capability and never refreshes the browser idle shutdown timer). Action URL binding is verified via `app_url_sha256` alongside exact `browser.pid`, `browser.creation_time`, `browser.exe`, and `browser.user_data_dir` (immune to forged receipt files and `PROC_THREAD_ATTRIBUTE_PARENT_PROCESS` spoofing).
  - `crusader_mod_loader_picker`: Native Mod Loader folder/file picker dialogs (shared `PICKER_TITLES` in `Shared/loader_session.py` plus in-process `Crusader Mod Loader` dialogs on `#32770` / `TkTopLevel`) verified directly against the live TCP-verified `ModLoader/app.py` server's in-memory `active_pickers` registrations — working in both normal browser mode and `--no-browser` mode via lifecycle-bound read-only session hints.
  - `test_harness`: Dedicated test harness windows (`CrusaderGuiMcpTestWindow` or `TkTopLevel` owned by Python, with harness title prefix **and** explicit Win32 window property `CrusaderGuiMcp.TestHarness`).
  - Operator test rules require **all three** flags (`--allow-test-title-prefix`, `--allow-test-class`, and `--allow-test-process`), optional `--allow-test-pid`, and **always** enforce the dedicated harness marker (`require_harness_marker=True`).
  - Hard-denies shell/desktop classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, etc.), rejects recycled HWNDs when PID changes, and fails closed if process or TCP listener lookups are unbound.
- **Strictly window-scoped, Job-Object-bound screenshot capture & operator-anchored atomic writes**:
  - Uses **zero desktop-DC `BitBlt` reads**, so overlapping always-on-top desktop windows can never leak unrelated pixels into screenshots.
  - Tries `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` / `PrintWindow(PW_RENDERFULLCONTENT)` first: preflighted with `SendMessageTimeoutW(WM_NULL, SMTO_ABORTIFHUNG)` and executed inside a **single-slot, Job-Object-bound (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) terminable isolated helper subprocess** (`_print_window_helper.py`, `CREATE_NO_WINDOW`) under `--print-window-timeout`. If a target stalls inside `PrintWindow`, the helper process is immediately killed and tracked until OS exit is observed (`proc.poll() is not None`), and abrupt MCP server termination automatically kills any child helper via the Windows Job Object.
  - Falls back to window-scoped **Windows Graphics Capture (`WGC`)** (`IGraphicsCaptureItemInterop::CreateForWindow` + D3D11 hardware/WARP staging copy), reading `IDirect3D11CaptureFrame::get_ContentSize` to prevent cropping undefined padding pixels during resize, balancing `RoInitialize`/`RoUninitialize` on `S_OK`/`S_FALSE`, and using SDK-verified interface IDs (`IGraphicsCaptureSession3`).
  - Fails closed (`ISOLATED_CAPTURE_UNAVAILABLE` / `CAPTURE_TIMEOUT`, `foreground_required: true`) without changing focus when neither window-scoped path can produce a valid frame.
  - Re-authorizes the live window immediately after capture and verifies `client_rect` and `dpi` invariance (`WINDOW_STATE_CHANGED`) before cropping or writing.
  - Operator-configured `--screenshot-dir` is anchored at startup/creation by verifying zero symlink/reparse ancestors, pinning its canonical kernel path (`GetFinalPathNameByHandleW`) and NTFS `(dwVolumeSerialNumber, file_index)` File ID (`GetFileInformationByHandle`), holding non-`FILE_SHARE_DELETE` directory handles from root down to the leaf parent, writing to an exclusive `O_CREAT | O_EXCL` temp file, re-verifying kernel paths right before atomic replacement, and rejecting any ancestor redirection or File ID swap.
- **Strictly HWND-bound input & receiver-confirmed Edit commands (zero global `SendInput`, zero `AttachThreadInput`)**:
  - **Global `SendInput`, `AttachThreadInput`/`SetKeyboardState`, and focus-stealing (`SetForegroundWindow`) are completely absent** from this MCP server so neither input nor cleanup can ever cross the verified HWND boundary or mutate keyboard state on unrelated windows.
  - Both `focus_policy` modes deliver strictly HWND-bound Win32 messages to verified same-PID HWNDs / descendants:
    - `background_message_only` (default): delivers directly without requiring the target window to be foreground.
    - `verify_allowlisted`: additionally requires the allowlisted window to currently be foreground, verifies fail-closed `GetGUIThreadInfo(0)` state (blocking indeterminate state or foreign capture/menu/move-size loops), verifies unobstructed pointer hit-target HWND + PID via `WindowFromPoint` (always targeting the **latest** verified hit HWND and failing closed with `CHILD_TARGET_LOST` rather than falling back if hit-target ownership fails), verifies focused keyboard descendant, and blocks physically held OS-escape modifiers (`GetAsyncKeyState`).
  - `move_mouse` delivers a window-scoped `WM_MOUSEMOVE` hover message directly to the verified target HWND (`system_cursor_moved: false`; does not move the global OS cursor reported by `GetCursorPos`).
  - `double_click` enforces Windows `GetDoubleClickTime()` up front **and** right at second-tap delivery after live revalidation, aborting before the second tap if the timing window expired (`DOUBLE_CLICK_TIMEOUT_EXCEEDED`) or if the target control changed (`DOUBLE_CLICK_TARGET_CHANGED`), while `drag` preserves the initial authorized child control across all intermediate steps and `finally` release.
  - Every step of multi-step input (`type_text`, `press_key` repeats, `hotkey`, `double_click`, `drag`) revalidates live allowlist/PID/title/launcher identity, kill-switch, same-PID child ownership (`IsChild` + `GA_ROOT` + PID match), and — for keyboard input — re-checks live `GetGUIThreadInfo(tid).hwndFocus` on every step, aborting immediately (`BACKGROUND_FOCUS_CHANGED`) if focus moves to another control.
  - `hotkey` blocks OS-escape chords (`Alt+Tab`, `Ctrl+Alt+Delete`, `Win+*`, etc.) with `SHORTCUT_BLOCKED`, rejects modifier-only inputs (`"Alt"`, `"Ctrl"`) with `MODIFIER_ONLY_HOTKEY_UNSUPPORTED`, delivers single non-modifier keys (`F8`, `Escape`) via HWND-bound `PostMessageW`, and delivers zero-clipboard, receiver-confirmed Win32 `Edit` control commands (`Ctrl+A` -> `EM_SETSEL`, `Ctrl+Z` -> `EM_UNDO` via bounded `SendMessageTimeoutW`, rejecting explicit `hold_ms`/`step_delay_ms`). Arbitrary external-process modifier chords (`Ctrl+S`, `Alt+...`, etc.) fail closed with `MODIFIER_CHORD_UNSUPPORTED` rather than weakening the HWND-only boundary via global `SendInput` or `AttachThreadInput`.
  - Sliding-window rate limit (default `30` input actions / `10s`) and fail-closed kill-switch (`CRUSADER_GUI_MCP_KILL_SWITCH=1` or sentinel file `%TEMP%\crusader_gui_mcp.kill`).
  - Bounded stdio framing (`MAX_MESSAGE_BYTES`, `MAX_HEADER_LINE_BYTES`, `MAX_HEADER_COUNT`), product-side JSON integer/float token length limits (`MAX_JSON_INT_DIGITS = 1000`, independent of CPython's `int_max_str_digits` setting), and parser-limit recovery (catching `UnicodeDecodeError`, `JSONDecodeError`, `ValueError`, and `RecursionError` without killing stdio), explicit `null` argument rejection (`region: null`), `scroll.delta != 0`, numeric overflow guards, lone UTF-16 surrogate rejection, and ASCII-safe stdio serialization (`ensure_ascii=True`).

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

If your MCP host does not pass `CREATE_NO_WINDOW` when spawning stdio servers on Windows, substitute `"command": "pyw"` (or full path to `pythonw.exe`). All subprocesses launched by `Tools/CrusaderGuiMcp/` (`_print_window_helper.py` and `harness.py`) set `CREATE_NO_WINDOW`.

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
| `--print-window-timeout` | `1.5` | Maximum seconds for the isolated `PrintWindow` worker before terminating it and falling back or failing with `CAPTURE_TIMEOUT`. |
| `--loader-sessions-dir` | `%LOCALAPPDATA%\CrusaderModLoader\sessions` | Optional override directory for per-session read-only `ModLoader/app.py` discovery hints. |
| `--loader-app-script` | `ModLoader/app.py` | Optional explicit path to `ModLoader/app.py` for live listener verification. |
| `--max-actions-per-window` | `30` | Maximum mutating input calls allowed per sliding window. |
| `--rate-window-seconds` | `10.0` | Sliding rate-limit window duration in seconds. |
| `--max-session-actions` | unlimited | Optional hard cap on total input actions per server process. |
| `--kill-switch-file` | `%TEMP%\crusader_gui_mcp.kill` | Creating this file immediately halts all input actions. |
| `--allow-test-title-prefix` | none | Operator-only startup flag adding a test harness title prefix (must be paired with `--allow-test-class` and `--allow-test-process`; always requires harness property marker). |
| `--allow-test-class` | none | Operator-only startup flag adding a test harness window class (must be paired with `--allow-test-title-prefix` and `--allow-test-process`). |
| `--allow-test-process` | none | Operator-only startup flag adding a test harness process executable basename (must be paired with `--allow-test-title-prefix` and `--allow-test-class`). |
| `--allow-test-pid` | none | Optional PID pin tightening the operator test harness rule (preserves harness property marker requirement). |

## Exposed MCP Tools

| Tool | Purpose |
| --- | --- |
| `list_game_windows` | Enumerate only allowlisted windows with `window_id` (`hwnd:0x...:pid:...`), PID, process, title, client/window rects, DPI scale, foreground/minimized state, monitor metadata, and any live `loader_automation_notices`. |
| `get_window_info` | Return live metadata for a single allowlisted window; hard-rejects non-allowlisted HWNDs (`ALLOWLIST_DENIED`). |
| `capture_screenshot` | Capture full client area or cropped `region` (`client_px`, `logical_px`, or `normalized`) via bounded isolated `PrintWindow` / `WGC` to a kernel-pinned PNG file with width/height, DPI scale, `capture_method`, `foreground_required`, SHA-256, and UTC timestamp. |
| `click` | Strictly HWND-bound click (`left`/`right`/`middle`) at window-client coordinates (`background_message_only` or `verify_allowlisted`). |
| `double_click` | Strictly HWND-bound double-click at window-client coordinates; validates `GetDoubleClickTime()` up front and right before the second tap, failing cleanly (`DOUBLE_CLICK_TIMEOUT_EXCEEDED`) if expired. |
| `right_click` | Convenience right-click at window-client coordinates. |
| `move_mouse` | Deliver a strictly HWND-bound window-scoped `WM_MOUSEMOVE` hover event at window-client coordinates (`system_cursor_moved: false`; does not move the global OS cursor). |
| `drag` | Multi-step drag between two client points preserving the initial same-PID child recipient and `MK_*` held-button flags while revalidating live target on every step. |
| `scroll` | Strictly HWND-bound mouse wheel scroll (non-zero vertical or horizontal detents, `-50..-1` or `1..50`) at optional client coordinates or window center. |
| `press_key` | Strictly HWND-bound key press/release (`F8`, `Escape`, `Enter`, `Up`, `1`, `a`, etc.) with `hold_ms`, `repeat`, and `interval_ms`, rechecking live authorization and focused child on every repeat. |
| `hotkey` | Strictly HWND-bound non-modifier keys (`"F8"`, `"Escape"`) via `PostMessageW` and zero-clipboard, receiver-confirmed Win32 `Edit` control commands (`"Ctrl+A"` -> `EM_SETSEL`, `"Ctrl+Z"` -> `EM_UNDO` via bounded `SendMessageTimeoutW`, omitting `hold_ms`/`step_delay_ms`); rejects modifier-only inputs (`MODIFIER_ONLY_HOTKEY_UNSUPPORTED`), fails closed on unsupported modifier chords (`MODIFIER_CHORD_UNSUPPORTED`), and blocks OS-escape chords (`SHORTCUT_BLOCKED`). |
| `type_text` | Type valid Unicode text (including supplementary UTF-16 characters, up to 1000 characters, rejecting lone surrogates), rechecking live authorization and focused child on every character. |
| `get_safety_status` | Inspect kill-switch state, remaining rate-limit budget, `wgc_available`, `active_print_window_workers`, `global_sendinput_enabled` (`false`), `attach_thread_input_enabled` (`false`), `input_delivery_capabilities`, `loader_automation_notices`, active allowlist rules, and screenshot directory. |

## Direct3D / Unity & Mod Loader Notes

- **Window-scoped capture**: `capture_screenshot` tries isolated bounded `PrintWindow` first, then falls back to window-scoped **Windows Graphics Capture (`WGC`)** under `capture_mode="auto"` or `"wgc"`. Neither mode steals focus or reads the desktop DC. On locked/headless desktops or exclusive-fullscreen swapchains where neither window-scoped path can produce a non-blank frame, `capture_screenshot` fails closed with `ISOLATED_CAPTURE_UNAVAILABLE` (`foreground_required: true`).
- **Mod Loader read-only attestation, `--no-browser` pickers, & fallback surfacing**:
  - `ModLoader/app.py` exposes a separate read-only `GET /attestation/<attestation_token>` endpoint that never shares the loader action capability (`/<prefix>/`) and never refreshes the browser idle shutdown timer.
  - Lifecycle-bound read-only session hints (containing `attestation_url`, never the action URL) are published in both browser mode and `--no-browser` mode so registered native pickers are discoverable independently of automatic browser launch.
  - Default-browser fallback (`automation_supported: false`) is surfaced in the Mod Loader UI issues banner, `/api/state["automation"]`, `GET /attestation/<token>`, `stderr`, and MCP `loader_automation_notices` (when the read-only discovery hint was published).
  - Hint-publishing failures (`hint_published: false`, `hint_error`) cannot be discovered via MCP `loader_automation_notices` because MCP relies on published read-only hints; they are surfaced directly by the Mod Loader in its UI issues banner, `/api/state["automation"]`, `GET /attestation/<token>`, and `stderr`.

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
- Allowlisted discovery + hard `ALLOWLIST_DENIED` rejection on a separate-thread spoofed `"Crusader Mod Loader"` window
- Fail-closed rejection of non-foreground `verify_allowlisted` (`FOCUS_POLICY_VIOLATION`) and removed `activate_allowlisted` (`INVALID_ARGUMENT`), plus `global_sendinput_enabled: false` and `attach_thread_input_enabled: false`
- Real native Win32 HWND-bound `move_mouse` hover receipt (`system_cursor_moved: false`), `click`, cross-child `drag` (`MK_LBUTTON` preserved), and `scroll` on Child 1 with zero leaks to Child 2
- Real native Win32 HWND-bound keyboard routing on **two** unmodified standard Win32 `EDIT` controls (`edit1`, `edit2`) with zero parent forwarding: unfocused fail-closed (`BACKGROUND_FOCUS_UNAVAILABLE`), direct UTF-16 `type_text("OK\U0001F3F0X")` + `press_key("Backspace")` -> `"OK\U0001F3F0"`, fail-closed rejection of modifier-only `"Alt"` (`MODIFIER_ONLY_HOTKEY_UNSUPPORTED`) and unsupported modifier chords `"Ctrl+S"` / `"Alt+A"` (`MODIFIER_CHORD_UNSUPPORTED`) with zero stray text in `edit1`, receiver-confirmed `Ctrl+A` (`hwnd_edit_control_message_sync`, `receiver_confirmed: true`, `EM_GETSEL` verified, `timing_applied: false`) + rejecting explicit timing options on Edit commands (`INVALID_ARGUMENT`) + `Backspace` + receiver-confirmed `Ctrl+Z` (`EM_UNDO` verified), and deterministic observed-edit mid-typing focus switch from `edit1` to `edit2` aborting cleanly with `BACKGROUND_FOCUS_CHANGED` and zero leaked characters in `edit2`
- Always-on-top (`WS_EX_TOPMOST`) magenta (`#EC4899`) overlay isolation under `PrintWindow` verifying **both** expected non-blank target pixels and zero overlay magenta + unique per-run `WGC` probe verifying expected target pixels if WGC succeeds
- Real post-preflight stalled `PrintWindow` timeout uniquely attributed via `InSendMessageEx(ISMEX_SEND)` (ordinary `WM_PAINT` paints normally; `WM_NULL` preflight succeeds; synchronous `PrintWindow` stalls; Job-Object-bound helper subprocess is immediately terminated with `active_print_window_workers: 0` and `foreground_required: true`, and immediate stdio `ping` + subsequent screenshot capture recover cleanly)

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py smoke --screenshot-dir dist/gui-mcp-smoke
```

Inspect tools or invoke a single tool over stdio from the terminal:

```powershell
py -3 -B Tools/CrusaderGuiMcp/harness.py tools
py -3 -B Tools/CrusaderGuiMcp/harness.py call list_game_windows "{}"
```
