"""Run from the checkout root with py -3 -B -m unittest discover -s Tests -v."""
import ast
import ctypes
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared.catalog import custom_lords, lord_files, map_files
from Shared import game as shared_game
from Shared.game import GAME_NAME, MANAGED, NO_WINDOW, ROOT, api_sources, find_game, framework_dir


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


def _run_in_conpty(script_path):
    """Run a Python script attached to a real Windows ConPTY so stdout/stderr report isatty=True."""
    import ctypes.wintypes as w

    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    proc_thread_attr_pseudoconsole = 0x00020016
    extended_startupinfo_present = 0x00080000
    startf_usestdhandles = 0x00000100

    class COORD(ctypes.Structure):
        _fields_ = [("X", ctypes.c_short), ("Y", ctypes.c_short)]

    class STARTUPINFOW(ctypes.Structure):
        _fields_ = [
            ("cb", w.DWORD), ("lpReserved", w.LPWSTR), ("lpDesktop", w.LPWSTR),
            ("lpTitle", w.LPWSTR), ("dwX", w.DWORD), ("dwY", w.DWORD),
            ("dwXSize", w.DWORD), ("dwYSize", w.DWORD), ("dwXCountChars", w.DWORD),
            ("dwYCountChars", w.DWORD), ("dwFillAttribute", w.DWORD), ("dwFlags", w.DWORD),
            ("wShowWindow", w.WORD), ("cbReserved2", w.WORD), ("lpReserved2", ctypes.c_void_p),
            ("hStdInput", w.HANDLE), ("hStdOutput", w.HANDLE), ("hStdError", w.HANDLE),
        ]

    class STARTUPINFOEXW(ctypes.Structure):
        _fields_ = [("StartupInfo", STARTUPINFOW), ("lpAttributeList", ctypes.c_void_p)]

    class PROCESS_INFORMATION(ctypes.Structure):
        _fields_ = [
            ("hProcess", w.HANDLE), ("hThread", w.HANDLE),
            ("dwProcessId", w.DWORD), ("dwThreadId", w.DWORD),
        ]

    k32.CreatePseudoConsole.argtypes = [COORD, w.HANDLE, w.HANDLE, w.DWORD, ctypes.POINTER(w.HANDLE)]
    k32.CreatePseudoConsole.restype = ctypes.c_long
    k32.UpdateProcThreadAttribute.argtypes = [
        ctypes.c_void_p, w.DWORD, ctypes.c_size_t, ctypes.c_void_p,
        ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p,
    ]
    k32.UpdateProcThreadAttribute.restype = w.BOOL

    in_r, in_w = w.HANDLE(), w.HANDLE()
    out_r, out_w = w.HANDLE(), w.HANDLE()
    if not k32.CreatePipe(ctypes.byref(in_r), ctypes.byref(in_w), None, 0):
        raise ctypes.WinError(ctypes.get_last_error())
    if not k32.CreatePipe(ctypes.byref(out_r), ctypes.byref(out_w), None, 0):
        k32.CloseHandle(in_r)
        k32.CloseHandle(in_w)
        raise ctypes.WinError(ctypes.get_last_error())
    hpc = w.HANDLE()
    hr = k32.CreatePseudoConsole(COORD(120, 40), in_r, out_w, 0, ctypes.byref(hpc))
    k32.CloseHandle(in_r)
    k32.CloseHandle(out_w)
    if hr != 0:
        k32.CloseHandle(in_w)
        k32.CloseHandle(out_r)
        raise OSError(f"CreatePseudoConsole failed: 0x{hr & 0xffffffff:08x}")

    chunks = []

    def drain():
        buf = ctypes.create_string_buffer(4096)
        read = w.DWORD()
        while k32.ReadFile(out_r, buf, 4096, ctypes.byref(read), None) and read.value:
            chunks.append(buf.raw[:read.value])

    reader = threading.Thread(target=drain, daemon=True)
    reader.start()

    size = ctypes.c_size_t(0)
    k32.InitializeProcThreadAttributeList(None, 1, 0, ctypes.byref(size))
    attr_buf = ctypes.create_string_buffer(size.value)
    if not k32.InitializeProcThreadAttributeList(attr_buf, 1, 0, ctypes.byref(size)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if not k32.UpdateProcThreadAttribute(
            attr_buf, 0, proc_thread_attr_pseudoconsole,
            hpc, ctypes.sizeof(w.HANDLE), None, None,
        ):
            raise ctypes.WinError(ctypes.get_last_error())
        si = STARTUPINFOEXW()
        si.StartupInfo.cb = ctypes.sizeof(STARTUPINFOEXW)
        si.StartupInfo.dwFlags = startf_usestdhandles
        si.lpAttributeList = ctypes.cast(attr_buf, ctypes.c_void_p)
        pi = PROCESS_INFORMATION()
        cmd_buf = ctypes.create_unicode_buffer(f'"{sys.executable}" -B "{script_path}"')
        if not k32.CreateProcessW(
            None, cmd_buf, None, None, False, extended_startupinfo_present,
            None, None, ctypes.byref(si), ctypes.byref(pi),
        ):
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            wait = k32.WaitForSingleObject(pi.hProcess, 15000)
            if wait != 0:
                k32.TerminateProcess(pi.hProcess, 1)
                raise TimeoutError("ConPTY child timed out")
            exit_code = w.DWORD()
            k32.GetExitCodeProcess(pi.hProcess, ctypes.byref(exit_code))
        finally:
            k32.CloseHandle(pi.hThread)
            k32.CloseHandle(pi.hProcess)
    finally:
        k32.DeleteProcThreadAttributeList(attr_buf)
        k32.ClosePseudoConsole(hpc)
        k32.CloseHandle(in_w)
        reader.join(timeout=5)
        k32.CloseHandle(out_r)
    return exit_code.value, b"".join(chunks).decode("utf-8", errors="replace")


class GameApiTest(unittest.TestCase):
    def test_catalog_preserves_map_sources_and_grouped_lords(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            game, profile = root / "game", root / "profile"
            for folder in (game / (GAME_NAME + "_Data") / "StreamingAssets/Maps", profile / "Maps"):
                folder.mkdir(parents=True)
                (folder / "Border Patrol.map").touch()
            self.assertEqual([m.source for m in map_files(game, profile)], ["stock", "user"])
            lord = root / "CustomLords/Group/Example"
            lord.mkdir(parents=True)
            (lord / "Example.lordjson").write_text('{"lord":{"strength":4}}', encoding="utf-8-sig")
            (lord / "Keep.aivjson").touch()
            asset, = custom_lords(root / "CustomLords")
            self.assertEqual(asset.read_profile(), {"strength": 4})
            self.assertEqual(asset.castles, (lord / "Keep.aivjson",))
            (lord / "Duplicate.lordjson").touch()
            with self.assertRaises(ValueError):
                lord_files(lord)

    def test_no_window_helper_and_zero_flash_subprocess_sweep(self):
        expected_flag = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        self.assertEqual(shared_game.NO_WINDOW, expected_flag)
        if os.name == "nt":
            self.assertEqual(shared_game.NO_WINDOW, subprocess.CREATE_NO_WINDOW)
            self.assertNotEqual(shared_game.NO_WINDOW, 0)

        swept_files = [
            "Mods/PlayerSkirmish/adviser.py",
            "Mods/PlayerSkirmish/play.py",
            "Mods/CaptainDuel/setup.py",
            "Mods/LargeMaps/editor_plugin.py",
            "Mods/LargeMaps/play_wide.py",
            "Mods/LargeMaps/probe.py",
            "Mods/LargeMaps/steam_build.py",
            "Mods/LargeMaps/twinwall_build.py",
            "Mods/LargeMaps/check_coop.py",
            "Mods/MarchMarshal/marshal.py",
            "Tests/compile_castle_layers.py",
            "Tests/FrontierMatchProbe.py",
        ]
        def string_constants(node):
            return {n.value for n in ast.walk(node) if isinstance(n, ast.Constant) and isinstance(n.value, str)}

        def enclosing_scope(node, parent_map):
            cursor = parent_map.get(node)
            while cursor is not None:
                if isinstance(cursor, (ast.FunctionDef, ast.AsyncFunctionDef, ast.Module)):
                    return cursor
                cursor = parent_map.get(cursor)
            return None

        def resolve_command_strings(cmd_node, scope):
            found = set(string_constants(cmd_node))
            seen_names = set()
            pending = [n.id for n in ast.walk(cmd_node) if isinstance(n, ast.Name)]
            if scope is None:
                return found
            while pending:
                name = pending.pop()
                if name in seen_names:
                    continue
                seen_names.add(name)
                for stmt in ast.walk(scope):
                    if isinstance(stmt, ast.Assign):
                        targets = [t.id for t in stmt.targets if isinstance(t, ast.Name)]
                        if name in targets:
                            found.update(string_constants(stmt.value))
                            pending.extend(n.id for n in ast.walk(stmt.value) if isinstance(n, ast.Name))
                    elif isinstance(stmt, ast.AugAssign) and isinstance(stmt.target, ast.Name) and stmt.target.id == name:
                        found.update(string_constants(stmt.value))
                        pending.extend(n.id for n in ast.walk(stmt.value) if isinstance(n, ast.Name))
                    elif (isinstance(stmt, ast.Call) and isinstance(stmt.func, ast.Attribute)
                          and isinstance(stmt.func.value, ast.Name) and stmt.func.value.id == name
                          and stmt.func.attr in ("append", "extend")):
                        found.update(string_constants(stmt))
            return found

        for rel in swept_files:
            path = ROOT / rel
            source_text = path.read_text(encoding="utf-8")
            tree = ast.parse(source_text, filename=str(path))
            calls = []
            for node in ast.walk(tree):
                if (isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute)
                        and isinstance(node.func.value, ast.Name) and node.func.value.id == "subprocess"
                        and node.func.attr in ("run", "Popen")):
                    calls.append(node)
            self.assertTrue(calls, f"Expected subprocess call(s) in {rel}")
            parent_map = {child: node for node in ast.walk(tree) for child in ast.iter_child_nodes(node)}
            for call in calls:
                kw = next((k for k in call.keywords if k.arg == "creationflags"), None)
                self.assertIsNotNone(kw, f"{rel}:{call.lineno} subprocess.{call.func.attr} missing creationflags")
                names = {n.id for n in ast.walk(kw.value) if isinstance(n, ast.Name)}
                self.assertIn("NO_WINDOW", names, f"{rel}:{call.lineno} creationflags must use NO_WINDOW")
                kw_names = {k.arg for k in call.keywords if k.arg is not None}
                unpacked_vars = {
                    k.value.id for k in call.keywords
                    if k.arg is None and isinstance(k.value, ast.Name)
                }
                hidden_stdio_calls = []
                cursor = parent_map.get(call)
                while cursor is not None:
                    if isinstance(cursor, ast.With):
                        for item in cursor.items:
                            if isinstance(item.optional_vars, ast.Name) and item.optional_vars.id in unpacked_vars:
                                for sub in ast.walk(item.context_expr):
                                    if (isinstance(sub, ast.Call) and isinstance(sub.func, ast.Name)
                                            and sub.func.id == "hidden_stdio"):
                                        hidden_stdio_calls.append(sub)
                    cursor = parent_map.get(cursor)
                routes_streams = (
                    "capture_output" in kw_names
                    or ("stdout" in kw_names and "stderr" in kw_names)
                    or bool(hidden_stdio_calls)
                )
                self.assertTrue(
                    routes_streams,
                    f"{rel}:{call.lineno} subprocess.{call.func.attr} must route stdout/stderr via explicit pipes or with hidden_stdio()",
                )
                if call.args:
                    cmd_strings = resolve_command_strings(call.args[0], enclosing_scope(call, parent_map))
                    if any("csc.exe" in s for s in cmd_strings):
                        self.assertIn(
                            "/utf8output", cmd_strings,
                            f"{rel}:{call.lineno} invokes csc.exe without /utf8output",
                        )
                        self.assertTrue(
                            hidden_stdio_calls and all(
                                any(k.arg == "encoding" and isinstance(k.value, ast.Constant) and k.value.value == "utf-8"
                                    for k in hs.keywords)
                                for hs in hidden_stdio_calls
                            ),
                            f"{rel}:{call.lineno} must pair csc.exe /utf8output with hidden_stdio(encoding='utf-8') at the call boundary",
                        )

    def test_hidden_stdio_preserves_nested_piped_stdout_and_stderr(self):
        launcher = (
            "import subprocess, sys\n"
            f"sys.path.insert(0, {str(ROOT)!r})\n"
            "from Shared.game import NO_WINDOW, hidden_stdio\n"
            "with hidden_stdio() as stdio:\n"
            "    r = subprocess.run([sys.executable, '-c', "
            "'import sys; print(\"CHILD_STDOUT_DIAG\"); print(\"CHILD_STDERR_DIAG\", file=sys.stderr)'], "
            "creationflags=NO_WINDOW, **stdio)\n"
            "sys.exit(r.returncode)\n"
        )
        separate = subprocess.run(
            [sys.executable, "-B", "-c", launcher],
            capture_output=True, text=True, creationflags=NO_WINDOW,
        )
        self.assertEqual(separate.returncode, 0, separate.stderr)
        self.assertIn("CHILD_STDOUT_DIAG", separate.stdout)
        self.assertIn("CHILD_STDERR_DIAG", separate.stderr)

        merged = subprocess.run(
            [sys.executable, "-B", "-c", launcher],
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, creationflags=NO_WINDOW,
        )
        self.assertEqual(merged.returncode, 0, merged.stdout)
        self.assertIn("CHILD_STDOUT_DIAG", merged.stdout)
        self.assertIn("CHILD_STDERR_DIAG", merged.stdout)

        # pythonw.exe (None streams) maps cleanly to DEVNULL without error.
        with mock.patch.object(sys, "stdout", None), mock.patch.object(sys, "stderr", None):
            with shared_game.hidden_stdio() as routed:
                self.assertEqual(routed, {"stdout": subprocess.DEVNULL, "stderr": subprocess.DEVNULL})

        # In-memory streams (e.g. unittest redirect_stdout/StringIO) receive relayed diagnostics.
        buf_out, buf_err = io.StringIO(), io.StringIO()
        with mock.patch.object(sys, "stdout", buf_out), mock.patch.object(sys, "stderr", buf_err):
            with shared_game.hidden_stdio() as routed:
                r = subprocess.run(
                    [sys.executable, "-c", "import sys; print('MEM_OUT'); print('MEM_ERR', file=sys.stderr)"],
                    creationflags=NO_WINDOW, **routed,
                )
        self.assertEqual(r.returncode, 0)
        self.assertIn("MEM_OUT", buf_out.getvalue())
        self.assertIn("MEM_ERR", buf_err.getvalue())

        if os.name == "nt" and (framework_dir() / "csc.exe").is_file():
            with tempfile.TemporaryDirectory(prefix="hidden-stdio-conpty-") as temp:
                work = Path(temp)
                # Real Windows ConPTY (isatty=True): csc.exe missing-source diagnostics must be preserved.
                conpty_script = work / "conpty_csc.py"
                conpty_script.write_text(
                    "import subprocess, sys\n"
                    f"sys.path.insert(0, {str(ROOT)!r})\n"
                    "from Shared.game import NO_WINDOW, hidden_stdio\n"
                    "print('TTY:', sys.stdout.isatty(), sys.stderr.isatty(), flush=True)\n"
                    "with hidden_stdio() as stdio:\n"
                    f"    r = subprocess.run([{str(framework_dir() / 'csc.exe')!r}, '/nologo', 'missing_conpty_probe.cs'], "
                    "creationflags=NO_WINDOW, **stdio)\n"
                    "print('CSC_RC:', r.returncode, flush=True)\n",
                    encoding="utf-8",
                )
                rc, conpty_out = _run_in_conpty(conpty_script)
                self.assertEqual(rc, 0, conpty_out)
                self.assertIn("TTY: True True", conpty_out)
                self.assertIn("CS2001", conpty_out)
                self.assertIn("CS2008", conpty_out)
                self.assertIn("CSC_RC: 1", conpty_out)

                # Piped play_wide.py launcher exercising Mods/LargeMaps/play_wide.py:163-166.
                src = work / "FakeWide.cs"
                exe = work / "FakeWide.exe"
                src.write_text(
                    'using System; class P { static void Main() { '
                    'Console.WriteLine("WIDE_PIPE_OUT"); Console.Error.WriteLine("WIDE_PIPE_ERR"); } }\n',
                    encoding="utf-8",
                )
                _run([str(framework_dir() / "csc.exe"), "/nologo", "/out:" + str(exe), str(src)])
                game_dir = work / "game"
                (game_dir / (GAME_NAME + "_Data")).mkdir(parents=True)
                out_dir = work / "out"
                map_dir = out_dir / "1600/42"
                map_dir.mkdir(parents=True)
                (map_dir / "six-keeps.map").write_bytes(b"map")
                driver = (
                    "from pathlib import Path\n"
                    "from types import SimpleNamespace\n"
                    "from unittest import mock\n"
                    "import sys\n"
                    f"sys.path.insert(0, {str(ROOT)!r})\n"
                    f"sys.path.insert(0, {str(ROOT / 'Mods/LargeMaps')!r})\n"
                    "import play_wide\n"
                    "args = SimpleNamespace(seed=42, landscape='classic', size=1600, "
                    f"game=Path({str(game_dir)!r}), output=Path({str(out_dir)!r}), "
                    "prepare=False, check=False, opening=True, edit=False, edit_check=False, "
                    "host=False, join=None, port=37842, bind='127.0.0.1', resume=False, coop_check=False)\n"
                    f"with mock.patch.object(play_wide, 'compile_engine', return_value=Path({str(exe)!r})), "
                    "mock.patch.object(play_wide, 'prepare_lords'), "
                    "mock.patch.object(play_wide, 'write_plan'):\n"
                    "    play_wide.play(args)\n"
                )
                piped = subprocess.run(
                    [sys.executable, "-B", "-c", driver],
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, creationflags=NO_WINDOW,
                )
                self.assertEqual(piped.returncode, 0, piped.stdout)
                self.assertIn("WIDE_PIPE_OUT", piped.stdout)
                self.assertIn("WIDE_PIPE_ERR", piped.stdout)

    def test_hidden_stdio_preserves_non_ascii_terminal_and_streaming_utf8(self):
        # 1. Force exact read boundaries mid-character (no sleeps) to prove streaming incremental decoding.
        expected = "café_€_😀"
        forced_chunks = [b"caf\xc3", b"\xa9_\xe2", b"\x82", b"\xac_\xf0\x9f", b"\x98", b"\x80", b""]
        buf = io.StringIO()
        read_fd, write_fd = os.pipe()
        os.close(write_fd)
        remaining = iter(forced_chunks)
        real_read = os.read
        read_calls = 0

        def split_read(fd, size):
            nonlocal read_calls
            if fd == read_fd:
                read_calls += 1
                return next(remaining, b"")
            return real_read(fd, size)

        with mock.patch.object(shared_game.os, "read", side_effect=split_read):
            shared_game._pump_pipe(read_fd, buf, encoding="utf-8")
        self.assertEqual(read_calls, len(forced_chunks))
        self.assertEqual(buf.getvalue(), expected)
        self.assertNotIn("\ufffd", buf.getvalue())

        # 2. Deterministic ambiguous CP437 byte-pair fixture (portable across all host OEM code pages):
        #    bytes C2 A9 are U+252C U+2310 in CP437 and must not be misdecoded as U+00A9 via UTF-8 guessing.
        oem_buf = io.StringIO()
        oem_read_fd, oem_write_fd = os.pipe()
        os.close(oem_write_fd)
        oem_chunks = iter([b"miss_caf\x82_\xc2", b"\xa9_test.cs", b""])

        def oem_split_read(fd, size):
            if fd == oem_read_fd:
                return next(oem_chunks, b"")
            return real_read(fd, size)

        with mock.patch.object(shared_game.os, "read", side_effect=oem_split_read):
            shared_game._pump_pipe(oem_read_fd, oem_buf, encoding="cp437")
        self.assertEqual(oem_buf.getvalue(), "miss_caf\u00e9_\u252c\u2310_test.cs")
        self.assertNotIn("\u00a9", oem_buf.getvalue())

        # 2b. Preserve redirected destination encoder state (no duplicate BOMs on UTF-8-SIG / UTF-16
        #     after an existing parent message and across fragmented child chunks).
        for dest_enc in ("utf-8-sig", "utf-16"):
            raw_dest = io.BytesIO()
            dest_wrapper = io.TextIOWrapper(raw_dest, encoding=dest_enc, errors="strict")
            dest_wrapper.write("PARENT_BEFORE\n")
            dest_wrapper.flush()
            st_read_fd, st_write_fd = os.pipe()
            os.close(st_write_fd)
            st_chunks = iter([b"CHUNK1_miss_\xe2\x82\xac_\xe6\xbc\xa2\r", b"\nCHUNK2_done\r\n", b""])

            def stateful_read(fd, size, _rfd=st_read_fd, _it=st_chunks):
                if fd == _rfd:
                    return next(_it, b"")
                return real_read(fd, size)

            with mock.patch.object(shared_game.os, "read", side_effect=stateful_read):
                shared_game._pump_pipe(st_read_fd, dest_wrapper, encoding="utf-8")
            dest_wrapper.flush()
            dest_wrapper.detach()
            raw_bytes = raw_dest.getvalue()
            decoded_dest = raw_bytes.decode(dest_enc)
            self.assertEqual(decoded_dest.count("\ufeff"), 0, f"Extra BOM injected for {dest_enc}: {decoded_dest!r}")
            self.assertNotIn("\r\r\n", decoded_dest)
            self.assertIn("PARENT_BEFORE", decoded_dest)
            self.assertIn("CHUNK1_miss_\u20ac_\u6f22", decoded_dest)
            self.assertIn("CHUNK2_done", decoded_dest)

        if os.name == "nt" and (framework_dir() / "csc.exe").is_file():
            with tempfile.TemporaryDirectory(prefix="hidden-stdio-nonascii-") as temp:
                work = Path(temp)
                # 3. Real Windows ConPTY + redirected pipes: framework csc.exe /utf8output on filename outside OEM repertoire.
                csc_script = work / "conpty_csc_utf8.py"
                csc_script.write_text(
                    "import subprocess, sys\n"
                    f"sys.path.insert(0, {str(ROOT)!r})\n"
                    "from Shared.game import NO_WINDOW, hidden_stdio\n"
                    "print('TTY:', sys.stdout.isatty(), sys.stderr.isatty(), flush=True)\n"
                    "with hidden_stdio(encoding='utf-8') as stdio:\n"
                    f"    r = subprocess.run([{str(framework_dir() / 'csc.exe')!r}, '/nologo', '/utf8output', 'miss_\\u20ac_\\u6f22_test.cs'], "
                    "creationflags=NO_WINDOW, **stdio)\n"
                    "print('CSC_RC:', r.returncode, flush=True)\n",
                    encoding="utf-8",
                )
                rc, csc_out = _run_in_conpty(csc_script)
                self.assertEqual(rc, 0, csc_out)
                self.assertIn("TTY: True True", csc_out)
                self.assertIn("CS2001", csc_out)
                self.assertIn("CS2008", csc_out)
                self.assertIn("miss_\u20ac_\u6f22_test.cs", csc_out)
                self.assertNotIn("\ufffd", csc_out)
                self.assertIn("CSC_RC: 1", csc_out)

                # Redirected UTF-8 pipe stays aligned end-to-end with /utf8output.
                utf8_pipe = subprocess.run(
                    [sys.executable, "-X", "utf8", "-B", str(csc_script)],
                    capture_output=True, text=True, encoding="utf-8",
                    env=dict(os.environ, PYTHONUTF8="1", PYTHONIOENCODING="utf-8"),
                    creationflags=NO_WINDOW,
                )
                self.assertEqual(utf8_pipe.returncode, 0, utf8_pipe.stderr)
                self.assertIn("miss_\u20ac_\u6f22_test.cs", utf8_pipe.stdout)
                self.assertIn("CS2001", utf8_pipe.stdout)

                # Redirected CP1252 pipe transcodes UTF-8 cleanly (preserving € without UTF-8-as-CP1252 mojibake).
                cp1252_pipe = subprocess.run(
                    [sys.executable, "-X", "utf8=0", "-B", str(csc_script)],
                    capture_output=True, text=True, encoding="cp1252",
                    env=dict(os.environ, PYTHONUTF8="0", PYTHONIOENCODING="cp1252"),
                    creationflags=NO_WINDOW,
                )
                self.assertEqual(cp1252_pipe.returncode, 0, cp1252_pipe.stderr)
                self.assertIn("miss_\u20ac_?_test.cs", cp1252_pipe.stdout)
                self.assertNotIn("\u00e2\u201a\u00ac", cp1252_pipe.stdout)
                self.assertIn("CS2001", cp1252_pipe.stdout)

                # Redirected stateful/BOM pipes (utf-8-sig & utf-16) after a parent message must emit zero extra BOMs.
                for bom_enc in ("utf-8-sig", "utf-16"):
                    bom_pipe = subprocess.run(
                        [sys.executable, "-X", "utf8=0", "-B", str(csc_script)],
                        capture_output=True,
                        env=dict(os.environ, PYTHONUTF8="0", PYTHONIOENCODING=bom_enc),
                        creationflags=NO_WINDOW,
                    )
                    self.assertEqual(bom_pipe.returncode, 0, bom_pipe.stderr)
                    bom_text = bom_pipe.stdout.decode(bom_enc)
                    self.assertEqual(bom_text.count("\ufeff"), 0, f"Extra BOM in redirected {bom_enc}: {bom_text!r}")
                    self.assertNotIn("\r\r\n", bom_text)
                    self.assertIn("TTY: False False", bom_text)
                    self.assertIn("miss_\u20ac_\u6f22_test.cs", bom_text)
                    self.assertIn("CS2001", bom_text)
                    self.assertIn("CSC_RC: 1", bom_text)

                # 4. Real Windows ConPTY: explicit UTF-8 .NET stdout/stderr, explicit UTF-8 & CP1252 Python,
                #    plus host-OEM .NET using a character representable in the actual host OEM code page.
                dotnet_utf8_src = work / "Utf8DotNet.cs"
                dotnet_utf8_exe = work / "Utf8DotNet.exe"
                dotnet_utf8_src.write_text(
                    'using System; using System.Text; class P { static void Main() { '
                    'Console.OutputEncoding = new UTF8Encoding(false); '
                    'Console.WriteLine("DOTNET_UTF8_OUT_\\u20ac_\\u6f22"); '
                    'Console.Error.WriteLine("DOTNET_UTF8_ERR_\\u20ac_\\u6f22"); } }\n',
                    encoding="utf-8",
                )
                _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001",
                      "/out:" + str(dotnet_utf8_exe), str(dotnet_utf8_src)])

                host_oem = shared_game._resolve_child_encoding(io.StringIO(), None)
                oem_char = None
                for candidate in ("\u00e9", "\u00fc", "\u00e4", "\u00f1", "\u0416", "\u3042"):
                    try:
                        if candidate.encode(host_oem).decode(host_oem) == candidate:
                            oem_char = candidate
                            break
                    except UnicodeError:
                        continue

                dotnet_oem_exe = None
                if oem_char is not None:
                    dotnet_oem_src = work / "OemDotNet.cs"
                    dotnet_oem_exe = work / "OemDotNet.exe"
                    escaped = f"\\u{ord(oem_char):04x}"
                    dotnet_oem_src.write_text(
                        'using System; class P { static void Main() { '
                        f'Console.WriteLine("DOTNET_OEM_OUT_{escaped}"); '
                        f'Console.Error.WriteLine("DOTNET_OEM_ERR_{escaped}"); }} }}\n',
                        encoding="utf-8",
                    )
                    _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001",
                          "/out:" + str(dotnet_oem_exe), str(dotnet_oem_src)])

                mixed_script = work / "conpty_mixed_nonascii.py"
                oem_lines = (
                    "with hidden_stdio() as stdio:\n"
                    f"    r0 = subprocess.run([{str(dotnet_oem_exe)!r}], creationflags=NO_WINDOW, **stdio)\n"
                    if dotnet_oem_exe is not None else "r0 = type('R', (), {'returncode': 0})()\n"
                )
                mixed_script.write_text(
                    "import os, subprocess, sys\n"
                    f"sys.path.insert(0, {str(ROOT)!r})\n"
                    "from Shared.game import NO_WINDOW, hidden_stdio\n"
                    + oem_lines +
                    "with hidden_stdio(encoding='utf-8') as stdio:\n"
                    f"    r1 = subprocess.run([{str(dotnet_utf8_exe)!r}], creationflags=NO_WINDOW, **stdio)\n"
                    "utf8_env = dict(os.environ, PYTHONUTF8='1', PYTHONIOENCODING='utf-8')\n"
                    "with hidden_stdio(encoding='utf-8') as stdio:\n"
                    "    r2 = subprocess.run([sys.executable, '-X', 'utf8', '-B', '-c', "
                    "'import sys; print(\"PY_OUT_caf\\u00e9_\\u20ac_\\u6f22\"); print(\"PY_ERR_caf\\u00e9_\\u20ac_\\u6f22\", file=sys.stderr)'], "
                    "env=utf8_env, creationflags=NO_WINDOW, **stdio)\n"
                    "cp1252_env = dict(os.environ, PYTHONUTF8='0', PYTHONIOENCODING='cp1252')\n"
                    "with hidden_stdio(encoding='cp1252') as stdio:\n"
                    "    r3 = subprocess.run([sys.executable, '-X', 'utf8=0', '-B', '-c', "
                    "'import sys; print(\"CP1252_OUT_caf\\u00e9_\\u20ac\"); print(\"CP1252_ERR_caf\\u00e9_\\u20ac\", file=sys.stderr)'], "
                    "env=cp1252_env, creationflags=NO_WINDOW, **stdio)\n"
                    "print('MIXED_RC:', r0.returncode, r1.returncode, r2.returncode, r3.returncode, flush=True)\n",
                    encoding="utf-8",
                )
                rc, mixed_out = _run_in_conpty(mixed_script)
                self.assertEqual(rc, 0, mixed_out)
                if oem_char is not None:
                    self.assertIn("DOTNET_OEM_OUT_" + oem_char, mixed_out)
                    self.assertIn("DOTNET_OEM_ERR_" + oem_char, mixed_out)
                self.assertIn("DOTNET_UTF8_OUT_\u20ac_\u6f22", mixed_out)
                self.assertIn("DOTNET_UTF8_ERR_\u20ac_\u6f22", mixed_out)
                self.assertIn("PY_OUT_caf\u00e9_\u20ac_\u6f22", mixed_out)
                self.assertIn("PY_ERR_caf\u00e9_\u20ac_\u6f22", mixed_out)
                self.assertIn("CP1252_OUT_caf\u00e9_\u20ac", mixed_out)
                self.assertIn("CP1252_ERR_caf\u00e9_\u20ac", mixed_out)
                self.assertNotIn("\ufffd", mixed_out)
                self.assertIn("MIXED_RC: 0 0 0 0", mixed_out)

    def test_find_game_prioritizes_steam_registry_and_vdf_over_legacy_fallback(self):
        def make_install(library, native_bytes=b"native"):
            game_dir = library / "steamapps/common" / GAME_NAME
            data = game_dir / (GAME_NAME + "_Data")
            (data / "Managed").mkdir(parents=True, exist_ok=True)
            (data / "Plugins/x86_64").mkdir(parents=True, exist_ok=True)
            (game_dir / (GAME_NAME + ".exe")).write_bytes(b"")
            (data / "Managed/Assembly-CSharp.dll").write_bytes(b"")
            if native_bytes is not None:
                (data / "Plugins/x86_64/CrusaderDE.dll").write_bytes(native_bytes)
            return game_dir

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            steam_root = root / "Steam"
            vdf_library = root / "ExtraLibrary"
            default_steam = root / "DefaultSteam"
            legacy_library = root / "LegacyF"
            missing_legacy = root / "MissingF"

            (steam_root / "steamapps").mkdir(parents=True)
            escaped = str(vdf_library).replace("\\", "\\\\")
            (steam_root / "steamapps/libraryfolders.vdf").write_text(
                f'"libraryfolders"\n{{\n  "0"\n  {{\n    "path" "{escaped}"\n  }}\n}}\n',
                encoding="utf-8",
            )
            expected_vdf = make_install(vdf_library)
            expected_legacy = make_install(legacy_library)

            # 1. Steam registry + libraryfolders.vdf takes precedence over legacy F: fallback.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_vdf)

            # 2. Direct Steam registry root also takes precedence over legacy fallback.
            expected_steam = make_install(steam_root)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_steam)

            # 3. Invalid UTF-8 in default-root or registry manifest must not break discovery.
            corrupt_default = root / "CorruptDefaultSteam"
            (corrupt_default / "steamapps").mkdir(parents=True)
            (corrupt_default / "steamapps/libraryfolders.vdf").write_bytes(b"\xff\xfe\x80\x81")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_root]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=corrupt_default), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), expected_steam)

            corrupt_registry = root / "CorruptRegistrySteam"
            (corrupt_registry / "steamapps").mkdir(parents=True)
            (corrupt_registry / "steamapps/libraryfolders.vdf").write_bytes(b"\xff\xfe\x80\x81")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[corrupt_registry]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=corrupt_default), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 4. Incomplete registry install (data dir only, or exe without managed assembly) is skipped.
            incomplete_data_only = root / "IncompleteDataOnly"
            (incomplete_data_only / "steamapps/common" / GAME_NAME / (GAME_NAME + "_Data")).mkdir(parents=True)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_data_only]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            incomplete_no_managed = root / "IncompleteNoManaged"
            bad_game = incomplete_no_managed / "steamapps/common" / GAME_NAME
            (bad_game / (GAME_NAME + "_Data")).mkdir(parents=True)
            (bad_game / (GAME_NAME + ".exe")).write_bytes(b"")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_no_managed]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 4c. Partial registry install with EXE + managed assembly but missing Plugins/x86_64/CrusaderDE.dll
            #     must fall back to a complete legacy install; when no complete install exists, partial is still returned.
            incomplete_no_native = root / "IncompleteNoNative"
            partial_game = make_install(incomplete_no_native, native_bytes=None)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_no_native]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_no_native]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), partial_game)

            # 4d. A preferred install WITH CrusaderDE.dll (even an unsupported build fingerprint) is still selected
            #     so callers' supported-build SHA256 fingerprint checks run rather than silently hiding it.
            other_build_steam = root / "OtherBuildSteam"
            other_build_game = make_install(other_build_steam, native_bytes=b"different-build-bytes")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[other_build_steam]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), other_build_game)

            # 5. Legacy fallback is still used if present and Steam registry lacks the game.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), expected_legacy)

            # 6. Missing legacy fallback does not fail or assume F: on other PCs.
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), default_steam / "steamapps/common" / GAME_NAME)

            # 7. Registry root without installed game returns registry default path, not F:.
            empty_steam = root / "EmptySteam"
            empty_steam.mkdir()
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[empty_steam]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                self.assertEqual(shared_game.find_game(), empty_steam / "steamapps/common" / GAME_NAME)

            # 8. OSError on inaccessible/unready legacy drive does not crash find_game().
            class BrokenPath(type(Path())):
                def is_dir(self):
                    raise OSError("Device not ready")

            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", BrokenPath(missing_legacy)):
                self.assertEqual(shared_game.find_game(), default_steam / "steamapps/common" / GAME_NAME)

            # 9. Exercise Windows registry discovery end-to-end, including non-string DWORD/binary values.
            if os.name == "nt":
                import winreg

                def make_fake_reg(entries):
                    def fake_open(hive, subkey):
                        if (hive, subkey) not in entries:
                            raise OSError("missing key")
                        cm = mock.MagicMock()
                        cm.__enter__.return_value = (hive, subkey)
                        return cm

                    def fake_query(key, value_name):
                        row = entries.get(key)
                        if not row or value_name not in row:
                            raise OSError("missing value")
                        return row[value_name]

                    return fake_open, fake_query

                # 9a. Valid HKCU SteamPath + non-string DWORD in HKLM must not raise TypeError.
                f_open, f_query = make_fake_reg({
                    (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"): {"SteamPath": (str(steam_root), winreg.REG_SZ)},
                    (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"): {"InstallPath": (42, winreg.REG_DWORD)},
                })
                with mock.patch.object(winreg, "OpenKey", side_effect=f_open), \
                        mock.patch.object(winreg, "QueryValueEx", side_effect=f_query), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                    self.assertEqual(shared_game.find_game(), expected_steam)

                # 9b. Malformed DWORD in HKCU is skipped so valid HKLM InstallPath still succeeds.
                f_open, f_query = make_fake_reg({
                    (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"): {"SteamPath": (12345, winreg.REG_DWORD)},
                    (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"): {"InstallPath": (str(steam_root), winreg.REG_SZ)},
                })
                with mock.patch.object(winreg, "OpenKey", side_effect=f_open), \
                        mock.patch.object(winreg, "QueryValueEx", side_effect=f_query), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                    self.assertEqual(shared_game.find_game(), expected_steam)

                # 9c. Malformed binary/DWORD across all registry entries falls back cleanly to legacy fallback.
                f_open, f_query = make_fake_reg({
                    (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"): {"SteamPath": (b"\x01\x02", winreg.REG_BINARY)},
                    (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"): {"InstallPath": (7, winreg.REG_DWORD)},
                })
                with mock.patch.object(winreg, "OpenKey", side_effect=f_open), \
                        mock.patch.object(winreg, "QueryValueEx", side_effect=f_query), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                    self.assertEqual(shared_game.find_game(), expected_legacy)

    def test_independent_native_consumer(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        fw = framework_dir()
        with tempfile.TemporaryDirectory(prefix="game-api-probe-") as temp:
            work = Path(temp)
            exe = work / "GameApiProbe.exe"
            refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
            sources = api_sources(offline=True, online=True) + [Path(__file__).with_name("GameApiProbe.cs")]
            sources += [path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs"]
            sources.append(Path(__file__).with_name("AllyReliefProbe.cs"))
            _run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
                 + ["/r:" + str(p) for p in refs] + [str(p) for p in sources])
            _run([str(exe), str(data), str(work), str(ROOT / "CustomLords/Hard Lords/The Iron Warden")],
                 cwd=work, timeout=120)
            recruit_work = work / "recruit"
            recruit_work.mkdir()
            _run([str(exe), str(data), str(recruit_work), str(ROOT / "CustomLords/Hard Lords/The Iron Warden"), "recruit"],
                 cwd=recruit_work, timeout=120)
