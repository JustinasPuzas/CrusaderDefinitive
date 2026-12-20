"""Run from the checkout root with py -3 -B -m unittest discover -s Tests -v."""
import ast
import contextlib
import ctypes
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import types
import unittest
from unittest import mock
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared.catalog import custom_lords, lord_files, map_files
from Shared import game as shared_game, headless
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


_VT_SEQUENCE_RE = re.compile(
    r"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\))"
)


def _strip_vt_sequences(text):
    """Strip ANSI/VT CSI and OSC escape sequences while preserving real UTF-8 text."""
    return _VT_SEQUENCE_RE.sub("", text)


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


def _audit_swept_subprocess_source(source_text, filename):
    """Verify NO_WINDOW, stream routing, explicit text encoding, and csc.exe UTF-8 pairing in execution order."""
    tree = ast.parse(source_text, filename=filename)
    violations = []
    seen_calls = 0

    def copy_str_env(env):
        return {k: set(v) for k, v in env.items()}

    def copy_hid_env(env):
        return {k: list(v) for k, v in env.items()}

    def merge_may(env1, env2):
        merged = copy_str_env(env1)
        for k, v in env2.items():
            merged.setdefault(k, set()).update(v)
        return merged

    def merge_must(env1, env2):
        return {k: (env1[k] & env2[k]) for k in env1 if k in env2}

    def merge_hid(env1, env2):
        merged = {}
        for k in env1:
            if k in env2:
                # Preserve calls from both branches so all() checks require every path to match.
                combined = list(env1[k])
                for call_node in env2[k]:
                    if call_node not in combined:
                        combined.append(call_node)
                merged[k] = combined
        return merged

    def eval_strings(expr, env, must_mode=False):
        if expr is None:
            return set()
        if isinstance(expr, ast.Constant):
            return {expr.value} if isinstance(expr.value, str) else set()
        if isinstance(expr, ast.Name):
            return set(env.get(expr.id, ()))
        if isinstance(expr, ast.IfExp):
            body_s = eval_strings(expr.body, env, must_mode=must_mode)
            else_s = eval_strings(expr.orelse, env, must_mode=must_mode)
            return (body_s & else_s) if must_mode else (body_s | else_s)
        found = set()
        for child in ast.iter_child_nodes(expr):
            found.update(eval_strings(child, env, must_mode=must_mode))
        return found

    def hidden_stdio_calls_in(expr):
        return [
            n for n in ast.walk(expr)
            if isinstance(n, ast.Call) and isinstance(n.func, ast.Name) and n.func.id == "hidden_stdio"
        ]

    def is_subprocess_call(node):
        return (
            isinstance(node, ast.Call)
            and isinstance(node.func, ast.Attribute)
            and isinstance(node.func.value, ast.Name)
            and node.func.value.id == "subprocess"
            and node.func.attr in ("run", "Popen")
        )

    def inspect_expr_calls(expr, may_env, must_env, hid_env):
        nonlocal seen_calls
        if expr is None:
            return
        for node in ast.walk(expr):
            if not is_subprocess_call(node):
                continue
            seen_calls += 1
            loc = f"{filename}:{node.lineno}"
            def valid_creationflags(expr):
                if isinstance(expr, ast.Name) and expr.id == "NO_WINDOW":
                    return True
                return (
                    isinstance(expr, ast.IfExp)
                    and not isinstance(expr.test, ast.Constant)
                    and isinstance(expr.orelse, ast.Name)
                    and expr.orelse.id == "NO_WINDOW"
                )

            kw = next((k for k in node.keywords if k.arg == "creationflags"), None)
            if kw is None:
                violations.append(f"{loc} subprocess.{node.func.attr} missing creationflags")
            elif not valid_creationflags(kw.value):
                violations.append(f"{loc} creationflags must use NO_WINDOW")
            kw_map = {k.arg: k.value for k in node.keywords if k.arg is not None}
            unpacked_vars = [
                k.value.id for k in node.keywords
                if k.arg is None and isinstance(k.value, ast.Name)
            ]
            active_hidden = []
            for var in unpacked_vars:
                active_hidden.extend(hid_env.get(var, ()))
            capture_true = (
                isinstance(kw_map.get("capture_output"), ast.Constant)
                and kw_map["capture_output"].value is True
            )
            routes_streams = (
                capture_true
                or ("stdout" in kw_map and "stderr" in kw_map)
                or bool(active_hidden)
            )
            if not routes_streams:
                violations.append(
                    f"{loc} subprocess.{node.func.attr} must route stdout/stderr via explicit pipes or with hidden_stdio()"
                )
            for text_kw in ("text", "universal_newlines"):
                val = kw_map.get(text_kw)
                if isinstance(val, ast.Constant) and val.value is True and "encoding" not in kw_map:
                    violations.append(
                        f"{loc} subprocess.{node.func.attr} sets {text_kw}=True without an explicit encoding"
                    )
            if node.args:
                may_strings = eval_strings(node.args[0], may_env, must_mode=False)
                must_strings = eval_strings(node.args[0], must_env, must_mode=True)
                if any("csc.exe" in s for s in may_strings):
                    if "/utf8output" not in must_strings:
                        violations.append(f"{loc} invokes csc.exe without /utf8output")
                    if not active_hidden or not all(
                        any(k.arg == "encoding" and isinstance(k.value, ast.Constant) and k.value.value == "utf-8"
                            for k in hs.keywords)
                        for hs in active_hidden
                    ):
                        violations.append(
                            f"{loc} must pair csc.exe /utf8output with hidden_stdio(encoding='utf-8') at the call boundary"
                        )

    def walk_block(stmts, may_env, must_env, hid_env):
        for stmt in stmts:
            if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                fn_may = copy_str_env(may_env)
                fn_must = copy_str_env(must_env)
                fn_hid = copy_hid_env(hid_env)
                all_args = list(getattr(stmt.args, "posonlyargs", ())) + list(stmt.args.args) + list(stmt.args.kwonlyargs)
                if stmt.args.vararg:
                    all_args.append(stmt.args.vararg)
                if stmt.args.kwarg:
                    all_args.append(stmt.args.kwarg)
                for arg in all_args:
                    fn_may.pop(arg.arg, None)
                    fn_must.pop(arg.arg, None)
                    fn_hid.pop(arg.arg, None)
                walk_block(stmt.body, fn_may, fn_must, fn_hid)
            elif isinstance(stmt, ast.ClassDef):
                walk_block(stmt.body, copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env))
            elif isinstance(stmt, (ast.With, ast.AsyncWith)):
                saved_hid = {}
                for item in stmt.items:
                    inspect_expr_calls(item.context_expr, may_env, must_env, hid_env)
                    if isinstance(item.optional_vars, ast.Name):
                        name = item.optional_vars.id
                        saved_hid[name] = hid_env.get(name)
                        hs = hidden_stdio_calls_in(item.context_expr)
                        if hs:
                            hid_env[name] = hs
                        else:
                            hid_env.pop(name, None)
                may_env, must_env, hid_env = walk_block(stmt.body, may_env, must_env, hid_env)
                for name, prev in saved_hid.items():
                    if prev is None:
                        hid_env.pop(name, None)
                    else:
                        hid_env[name] = prev
            elif isinstance(stmt, ast.If):
                inspect_expr_calls(stmt.test, may_env, must_env, hid_env)
                may1, must1, hid1 = walk_block(stmt.body, copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env))
                may2, must2, hid2 = walk_block(stmt.orelse, copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env))
                may_env = merge_may(may1, may2)
                must_env = merge_must(must1, must2)
                hid_env = merge_hid(hid1, hid2)
            elif isinstance(stmt, (ast.For, ast.AsyncFor, ast.While)):
                inspect_expr_calls(stmt.iter if isinstance(stmt, (ast.For, ast.AsyncFor)) else stmt.test, may_env, must_env, hid_env)
                pre_may, pre_must, pre_hid = copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env)
                body_may, body_must, body_hid = copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env)
                if isinstance(stmt, (ast.For, ast.AsyncFor)):
                    for target_name in (n.id for n in ast.walk(stmt.target) if isinstance(n, ast.Name)):
                        body_may.pop(target_name, None)
                        body_must.pop(target_name, None)
                        body_hid.pop(target_name, None)
                may_b, must_b, hid_b = walk_block(stmt.body, body_may, body_must, body_hid)
                may_e, must_e, hid_e = walk_block(stmt.orelse, copy_str_env(pre_may), copy_str_env(pre_must), copy_hid_env(pre_hid))
                may_env = merge_may(merge_may(pre_may, may_b), may_e)
                must_env = merge_must(pre_must, must_b)
                hid_env = merge_hid(pre_hid, hid_b)
            elif isinstance(stmt, ast.Try):
                pre_may, pre_must, pre_hid = copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env)
                may_b, must_b, hid_b = walk_block(stmt.body, copy_str_env(may_env), copy_str_env(must_env), copy_hid_env(hid_env))
                may_o, must_o, hid_o = walk_block(stmt.orelse, copy_str_env(may_b), copy_str_env(must_b), copy_hid_env(hid_b))
                merged_may, merged_must, merged_hid = may_o, must_o, hid_o
                h_start_may = merge_may(pre_may, may_b)
                h_start_must = merge_must(pre_must, must_b)
                h_start_hid = merge_hid(pre_hid, hid_b)
                for handler in stmt.handlers:
                    may_h, must_h, hid_h = walk_block(
                        handler.body, copy_str_env(h_start_may), copy_str_env(h_start_must), copy_hid_env(h_start_hid),
                    )
                    merged_may = merge_may(merged_may, may_h)
                    merged_must = merge_must(merged_must, must_h)
                    merged_hid = merge_hid(merged_hid, hid_h)
                may_env, must_env, hid_env = walk_block(stmt.finalbody, merged_may, merged_must, merged_hid)
            else:
                inspect_expr_calls(stmt, may_env, must_env, hid_env)
                if isinstance(stmt, ast.Assign):
                    rhs_may = eval_strings(stmt.value, may_env, must_mode=False)
                    rhs_must = eval_strings(stmt.value, must_env, must_mode=True)
                    rhs_hs = []
                    if (isinstance(stmt.value, ast.Call) and isinstance(stmt.value.func, ast.Attribute)
                            and stmt.value.func.attr == "enter_context"):
                        rhs_hs = hidden_stdio_calls_in(stmt.value)
                    for target in stmt.targets:
                        if isinstance(target, ast.Name):
                            may_env[target.id] = set(rhs_may)
                            must_env[target.id] = set(rhs_must)
                            if rhs_hs:
                                hid_env[target.id] = list(rhs_hs)
                            else:
                                hid_env.pop(target.id, None)
                        else:
                            for n in ast.walk(target):
                                if isinstance(n, ast.Name):
                                    may_env.pop(n.id, None)
                                    must_env.pop(n.id, None)
                                    hid_env.pop(n.id, None)
                elif isinstance(stmt, ast.AnnAssign) and isinstance(stmt.target, ast.Name):
                    if stmt.value is not None:
                        may_env[stmt.target.id] = eval_strings(stmt.value, may_env, must_mode=False)
                        must_env[stmt.target.id] = eval_strings(stmt.value, must_env, must_mode=True)
                        hid_env.pop(stmt.target.id, None)
                elif isinstance(stmt, ast.AugAssign) and isinstance(stmt.target, ast.Name):
                    name = stmt.target.id
                    may_env[name] = may_env.get(name, set()) | eval_strings(stmt.value, may_env, must_mode=False)
                    must_env[name] = must_env.get(name, set()) | eval_strings(stmt.value, must_env, must_mode=True)
                elif isinstance(stmt, ast.Delete):
                    for target in stmt.targets:
                        if isinstance(target, ast.Name):
                            may_env.pop(target.id, None)
                            must_env.pop(target.id, None)
                            hid_env.pop(target.id, None)
                        elif isinstance(target, ast.Subscript) and isinstance(target.value, ast.Name):
                            must_env[target.value.id] = set()
                elif (isinstance(stmt, ast.Expr) and isinstance(stmt.value, ast.Call)
                      and isinstance(stmt.value.func, ast.Attribute)
                      and isinstance(stmt.value.func.value, ast.Name)):
                    name = stmt.value.func.value.id
                    attr = stmt.value.func.attr
                    if attr in ("append", "extend"):
                        may_env[name] = may_env.get(name, set()) | eval_strings(stmt.value, may_env, must_mode=False)
                        must_env[name] = must_env.get(name, set()) | eval_strings(stmt.value, must_env, must_mode=True)
                    elif attr == "remove":
                        removed = eval_strings(stmt.value, may_env, must_mode=False)
                        must_env[name] = must_env.get(name, set()) - removed
                    elif attr in ("pop", "clear"):
                        must_env[name] = set()
        return may_env, must_env, hid_env

    walk_block(tree.body, {}, {}, {})
    if seen_calls == 0:
        violations.append(f"{filename}: expected at least one subprocess call")
    return violations


def _capture_runtime_subprocess_invocations(targets, action, *, popen_stdout="PORT 12345\n"):
    """Execute action while capturing every actual subprocess.run and subprocess.Popen call and active hidden_stdio."""
    active_stack = []
    csc_records = []
    launch_records = []

    @contextlib.contextmanager
    def spy_hidden_stdio(*, stdout=None, stderr=None, encoding=None):
        with shared_game.hidden_stdio(stdout=stdout, stderr=stderr, encoding=encoding) as routed:
            frame = (encoding, dict(routed))
            active_stack.append(frame)
            try:
                yield routed
            finally:
                active_stack.pop()

    def record_launch(kind, argv, kwargs):
        frame = active_stack[-1] if active_stack else None
        launch_records.append({
            "kind": kind,
            "argv": argv,
            "creationflags": kwargs.get("creationflags"),
            "capture_output": kwargs.get("capture_output"),
            "stdout": kwargs.get("stdout"),
            "stderr": kwargs.get("stderr"),
            "text": kwargs.get("text"),
            "encoding": kwargs.get("encoding"),
            "env": dict(kwargs["env"]) if kwargs.get("env") is not None else None,
            "hidden_stdio": frame,
        })

    def spy_run(args, *pargs, **kwargs):
        argv = [os.fspath(a) if isinstance(a, os.PathLike) else str(a) for a in args]
        exe_name = Path(argv[0]).name.lower() if argv else ""
        if exe_name == "csc.exe":
            frame = active_stack[-1] if active_stack else None
            out_path = None
            for item in argv:
                if item.lower().startswith("/out:"):
                    out_path = Path(item[5:])
                    out_path.parent.mkdir(parents=True, exist_ok=True)
                    out_path.write_bytes(b"stub-assembly")
            csc_records.append({
                "argv": argv,
                "out": out_path,
                "bootstrapped": (
                    "/main:_CrusaderUtf8ConsoleEntry" in argv
                    and any(Path(item).name.startswith("_utf8_console_main_") and item.endswith(".cs") for item in argv)
                ),
                "creationflags": kwargs.get("creationflags"),
                "stdout": kwargs.get("stdout"),
                "stderr": kwargs.get("stderr"),
                "hidden_stdio": frame,
            })
            return subprocess.CompletedProcess(argv, 0, "", "")
        record_launch("run", argv, kwargs)
        return subprocess.CompletedProcess(argv, 0, "", "")

    class FakePopen:
        def __init__(self, args, *pargs, **kwargs):
            argv = [os.fspath(a) if isinstance(a, os.PathLike) else str(a) for a in args]
            if headless._LAUNCH in argv:
                # The Windows job gate forwards argv after the timings path.
                self._handle = 1
                argv = argv[argv.index(headless._LAUNCH) + 2:]
            record_launch("Popen", argv, kwargs)
            self.pid = 9999
            self.returncode = 0
            out_arg = kwargs.get("stdout")
            if isinstance(out_arg, int) and out_arg >= 0:
                try:
                    os.write(out_arg, (popen_stdout or "Waiting for your ally.\n").encode("utf-8"))
                except OSError:
                    pass
            elif hasattr(out_arg, "write"):
                try:
                    msg = popen_stdout or "Waiting for your ally.\n"
                    out_arg.write(msg if hasattr(out_arg, "encoding") else msg.encode("utf-8"))
                    out_arg.flush()
                except OSError:
                    pass
            if out_arg == subprocess.PIPE:
                is_text = bool(kwargs.get("text") or kwargs.get("encoding"))
                self.stdout = io.StringIO(popen_stdout) if is_text else io.BytesIO(popen_stdout.encode("utf-8"))
            else:
                self.stdout = None
            if kwargs.get("stderr") == subprocess.PIPE:
                is_text = bool(kwargs.get("text") or kwargs.get("encoding"))
                self.stderr = io.StringIO("") if is_text else io.BytesIO(b"")
            else:
                self.stderr = None
            self.stdin = io.StringIO() if kwargs.get("stdin") == subprocess.PIPE else None

        def poll(self):
            return self.returncode

        def wait(self, timeout=None):
            return self.returncode

        def communicate(self, input=None, timeout=None):
            return ("", "")

        def terminate(self):
            pass

        def kill(self):
            pass

        def __enter__(self):
            return self

        def __exit__(self, exc_type, exc, tb):
            return False

    with contextlib.ExitStack() as stack:
        # Never publish a stub assembly to the real slot cache or pass a fake handle to Win32.
        sandbox = stack.enter_context(tempfile.TemporaryDirectory(dir=headless.scratch()))
        stack.enter_context(mock.patch.object(headless, "ROOT", Path(sandbox)))
        stack.enter_context(mock.patch.object(headless, "_windows_job",
                                              return_value=contextlib.nullcontext((mock.Mock(), None))))
        stack.enter_context(mock.patch.object(headless, "_stop_members"))
        stack.enter_context(mock.patch.object(headless, "hidden_stdio", spy_hidden_stdio))
        stack.enter_context(mock.patch.object(subprocess, "run", side_effect=spy_run))
        stack.enter_context(mock.patch.object(subprocess, "Popen", FakePopen))
        for target in targets:
            if isinstance(target, dict):
                if "hidden_stdio" in target:
                    orig = target["hidden_stdio"]
                    target["hidden_stdio"] = spy_hidden_stdio
                    stack.callback(target.__setitem__, "hidden_stdio", orig)
            elif hasattr(target, "hidden_stdio"):
                stack.enter_context(mock.patch.object(target, "hidden_stdio", spy_hidden_stdio))
        action()
    return {"csc": csc_records, "launch": launch_records}


def _audit_runtime_csc_records(records, label, *, min_calls=1, require_bootstrap=False):
    violations = []
    if len(records) < min_calls:
        violations.append(f"{label}: expected at least {min_calls} csc.exe call(s), observed {len(records)}")
    for idx, rec in enumerate(records, 1):
        argv = rec["argv"]
        if rec["creationflags"] != NO_WINDOW:
            violations.append(f"{label} call #{idx}: creationflags={rec['creationflags']!r} != NO_WINDOW")
        if "/utf8output" not in argv:
            violations.append(f"{label} call #{idx}: runtime argv missing /utf8output")
        frame = rec["hidden_stdio"]
        if frame is None:
            violations.append(f"{label} call #{idx}: not executed inside hidden_stdio(encoding='utf-8')")
        else:
            enc, routed = frame
            if enc != "utf-8":
                violations.append(f"{label} call #{idx}: hidden_stdio encoding={enc!r} != 'utf-8'")
            if rec["stdout"] != routed["stdout"] or rec["stderr"] != routed["stderr"]:
                violations.append(f"{label} call #{idx}: subprocess.run did not forward active hidden_stdio streams")
        if require_bootstrap and not rec.get("bootstrapped"):
            violations.append(f"{label} call #{idx}: runtime argv missing UTF-8 bootstrap /main:_CrusaderUtf8ConsoleEntry")
    return violations


def _audit_runtime_compile_to_launch(
    captured, label, *, min_csc=0, min_launch=1, allow_interactive=False,
    expected_exe=None, expected_reader_encoding=None, expected_env=None,
    require_compiled_bootstrap=False,
):
    violations = []
    if min_csc or captured["csc"]:
        violations.extend(_audit_runtime_csc_records(captured["csc"], label + " [csc]", min_calls=min_csc))
    compiled_exes = {}
    for rec in captured["csc"]:
        out = rec.get("out")
        if out is not None and out.suffix.lower() == ".exe":
            compiled_exes[os.path.normcase(os.path.normpath(str(out.resolve())))] = bool(rec.get("bootstrapped"))

    expected_names = None
    if expected_exe is not None:
        raw_names = (expected_exe,) if isinstance(expected_exe, str) else tuple(expected_exe)
        expected_names = {name.lower() for name in raw_names}

    launches = captured["launch"]
    if len(launches) < min_launch:
        violations.append(f"{label}: expected at least {min_launch} non-compiler launch(es), observed {len(launches)}")
    for idx, rec in enumerate(launches, 1):
        expected_flags = 0 if allow_interactive else NO_WINDOW
        if rec["creationflags"] != expected_flags:
            violations.append(f"{label} launch #{idx}: creationflags={rec['creationflags']!r} != {expected_flags!r}")
        if not allow_interactive:
            frame = rec["hidden_stdio"]
            routed_hidden = (
                frame is not None
                and rec["stdout"] == frame[1]["stdout"]
                and rec["stderr"] == frame[1]["stderr"]
            )
            routed_explicit = (
                rec["capture_output"] is True
                or (rec["stdout"] is not None and rec["stderr"] is not None)
            )
            if not (routed_hidden or routed_explicit):
                violations.append(f"{label} launch #{idx}: stdout/stderr not routed at runtime")
        if rec["text"] is True and not rec["encoding"]:
            violations.append(f"{label} launch #{idx}: text=True without explicit encoding")

        exe_name = Path(rec["argv"][0]).name.lower() if rec["argv"] else ""
        if expected_names is not None and exe_name not in expected_names:
            violations.append(f"{label} launch #{idx}: executable {exe_name!r} not in expected {sorted(expected_names)!r}")

        # A relayed stream is decoded by hidden_stdio, even when Popen uses an encoding for stdin.
        reader_enc = rec["hidden_stdio"][0] if rec["hidden_stdio"] is not None else rec["encoding"]
        if expected_reader_encoding is not None and reader_enc != expected_reader_encoding:
            violations.append(
                f"{label} launch #{idx}: reader encoding={reader_enc!r} != expected {expected_reader_encoding!r}"
            )

        env = rec["env"] or {}
        if expected_env:
            for key, val in expected_env.items():
                if env.get(key) != val:
                    violations.append(
                        f"{label} launch #{idx}: env[{key!r}]={env.get(key)!r} != expected {val!r}"
                    )

        if require_compiled_bootstrap:
            if not rec["argv"]:
                violations.append(f"{label} launch #{idx}: missing executable argv")
            else:
                exe_key = os.path.normcase(os.path.normpath(str(Path(rec["argv"][0]).resolve())))
                if exe_key not in compiled_exes:
                    violations.append(
                        f"{label} launch #{idx}: executable {rec['argv'][0]} was not compiled in this flow"
                    )
                elif not compiled_exes[exe_key]:
                    violations.append(
                        f"{label} launch #{idx}: compiled exe {rec['argv'][0]} was compiled without "
                        "/main:_CrusaderUtf8ConsoleEntry"
                    )
    return violations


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
        for rel in swept_files:
            path = ROOT / rel
            violations = _audit_swept_subprocess_source(path.read_text(encoding="utf-8"), rel)
            self.assertEqual(violations, [], "\n".join(violations))

    def test_subprocess_sweep_scanner_rejects_post_call_and_unpaired_mutations(self):
        original = (ROOT / "Tests/compile_castle_layers.py").read_text(encoding="utf-8")
        self.assertEqual(_audit_swept_subprocess_source(original, "Tests/compile_castle_layers.py"), [])

        # 1. Moving /utf8output from the shared argv to an append AFTER the first subprocess.run must fail
        #    on the first call while crediting the second call after the append.
        post_append = original.replace('"/nologo", "/utf8output",', '"/nologo",', 1)
        post_append = post_append.replace(
            '                       check=True, creationflags=NO_WINDOW, **stdio)\n',
            '                       check=True, creationflags=NO_WINDOW, **stdio)\n    cmd.append("/utf8output")\n',
            1,
        )
        first_run_line = next(
            idx for idx, line in enumerate(post_append.splitlines(), 1)
            if "subprocess.run(" in line
        )
        post_violations = _audit_swept_subprocess_source(post_append, "Tests/compile_castle_layers.py")
        self.assertEqual(
            len(post_violations), 1,
            f"Expected violation only on first csc.exe call before append, got: {post_violations}",
        )
        self.assertIn(f":{first_run_line} ", post_violations[0])
        self.assertIn("invokes csc.exe without /utf8output", post_violations[0])

        # 2. Conditionally appending /utf8output in only one branch before the call must fail.
        branch_only = original.replace(
            '"/nologo", "/utf8output",', '"/nologo",', 1
        ).replace(
            '    offline =', '    if False:\n        cmd.append("/utf8output")\n    offline =', 1
        )
        branch_violations = _audit_swept_subprocess_source(branch_only, "Tests/compile_castle_layers.py")
        self.assertTrue(
            any("invokes csc.exe without /utf8output" in v for v in branch_violations),
            f"Scanner missed conditional /utf8output mutation: {branch_violations}",
        )

        # 3. Reassigning cmd without /utf8output before the second csc.exe call must fail on the second call.
        reassigned = original.replace(
            '    steam =',
            '    cmd = [str(framework_dir() / "csc.exe"), "/nologo", "/unsafe", "/platform:x64"]\n    steam =',
            1,
        )
        reassign_violations = _audit_swept_subprocess_source(reassigned, "Tests/compile_castle_layers.py")
        self.assertTrue(
            any("invokes csc.exe without /utf8output" in v for v in reassign_violations),
            f"Scanner missed reassignment without /utf8output: {reassign_violations}",
        )

        # 4. Removing encoding="utf-8" from only ONE compiler hidden_stdio block must fail.
        unpaired_first = original.replace('with hidden_stdio(encoding="utf-8") as stdio:', 'with hidden_stdio() as stdio:', 1)
        first_violations = _audit_swept_subprocess_source(unpaired_first, "Tests/compile_castle_layers.py")
        self.assertTrue(
            any("hidden_stdio(encoding='utf-8')" in v for v in first_violations),
            f"Scanner missed unpaired first hidden_stdio: {first_violations}",
        )

        marker = '    with hidden_stdio(encoding="utf-8") as stdio:\n        subprocess.run(cmd + ["/out:" + str(out / "CaptainPeer.exe")]'
        self.assertIn(marker, original)
        unpaired_second = original.replace(
            marker,
            '    with hidden_stdio() as stdio:\n        subprocess.run(cmd + ["/out:" + str(out / "CaptainPeer.exe")]',
            1,
        )
        second_violations = _audit_swept_subprocess_source(unpaired_second, "Tests/compile_castle_layers.py")
        self.assertTrue(
            any("hidden_stdio(encoding='utf-8')" in v for v in second_violations),
            f"Scanner missed unpaired second hidden_stdio: {second_violations}",
        )

        # 5. Non-compiler static sweep rejects unencoded text=True, capture_output=False, and fake NO_WINDOW expressions.
        for label_bad, snippet, expected_msg in (
            (
                "unencoded text=True",
                "import subprocess\nNO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)\n"
                "subprocess.run(['tool.exe'], capture_output=True, text=True, creationflags=NO_WINDOW)\n",
                "text=True without an explicit encoding",
            ),
            (
                "capture_output=False",
                "import subprocess\nNO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)\n"
                "subprocess.run(['tool.exe'], capture_output=False, creationflags=NO_WINDOW)\n",
                "must route stdout/stderr",
            ),
            (
                "NO_WINDOW * 0",
                "import subprocess\nNO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)\n"
                "subprocess.run(['tool.exe'], capture_output=True, creationflags=NO_WINDOW * 0)\n",
                "creationflags must use NO_WINDOW",
            ),
            (
                "0 if True else NO_WINDOW",
                "import subprocess\nNO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)\n"
                "subprocess.run(['tool.exe'], capture_output=True, creationflags=(0 if True else NO_WINDOW))\n",
                "creationflags must use NO_WINDOW",
            ),
        ):
            bad_v = _audit_swept_subprocess_source(snippet, "synthetic.py")
            self.assertTrue(any(expected_msg in v for v in bad_v), f"Scanner missed {label_bad}: {bad_v}")

        # 6. Real compile-to-launch and non-compiler runtime invocation checks across EVERY production entry point,
        #    plus negative in-memory mutations (cmd.remove, untaken IfExp, post-call append, unpaired hidden_stdio,
        #    and removing entry_type from marshal.py:private_probe).
        def load_module(name, rel):
            spec = importlib.util.spec_from_file_location(name, ROOT / rel)
            mod = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(mod)
            return mod

        with tempfile.TemporaryDirectory(prefix="runtime-csc-audit-") as temp:
            root = Path(temp)
            fake_game = root / "game"
            data = fake_game / (GAME_NAME + "_Data")
            managed = data / "Managed"
            managed.mkdir(parents=True)
            for dll in (*MANAGED, "UnityEngine", "UnityEngine.IMGUIModule", "UnityEngine.InputLegacyModule",
                        "UnityEngine.ImageConversionModule", "com.rlabrecque.steamworks.net"):
                (managed / (dll + ".dll")).write_bytes(b"")
            (data / "Plugins/x86_64").mkdir(parents=True)
            (data / "Plugins/x86_64/CrusaderDE.dll").write_bytes(b"native-stub")
            core = root / "core"
            core.mkdir()
            for dll in ("BepInEx.dll", "0Harmony.dll"):
                (core / dll).write_bytes(b"")

            sys.path.insert(0, str(ROOT / "Mods/LargeMaps"))
            try:
                play_mod = load_module("audit_play", "Mods/PlayerSkirmish/play.py")
                adviser_mod = load_module("audit_adviser", "Mods/PlayerSkirmish/adviser.py")
                setup_mod = load_module("audit_setup", "Mods/CaptainDuel/setup.py")
                ed_mod = load_module("audit_editor_plugin", "Mods/LargeMaps/editor_plugin.py")
                probe_mod = load_module("audit_probe", "Mods/LargeMaps/probe.py")
                play_wide_mod = load_module("audit_play_wide", "Mods/LargeMaps/play_wide.py")
                steam_mod = load_module("audit_steam_build", "Mods/LargeMaps/steam_build.py")
                twinwall_mod = load_module("audit_twinwall", "Mods/LargeMaps/twinwall_build.py")
                coop_mod = load_module("audit_check_coop", "Mods/LargeMaps/check_coop.py")
                marshal_mod = load_module("audit_marshal", "Mods/MarchMarshal/marshal.py")
                castle_mod = load_module("audit_castle_layers", "Tests/compile_castle_layers.py")
                fmp_mod = load_module("audit_fmp", "Tests/FrontierMatchProbe.py")
                import hashlib
                import json
                from types import SimpleNamespace
                from zipfile import ZipFile

                # 6a. play.py compile_captain -> run_match (both non-interactive and interactive).
                def run_play_flow():
                    exe = play_mod.compile_captain(data, root / "play_work")
                    play_mod.run_match([str(exe)], cwd=exe.parent, env=os.environ.copy(), interactive=False)
                cap = _capture_runtime_subprocess_invocations([play_mod], run_play_flow)
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "play.py", min_csc=1, min_launch=1,
                        expected_exe="Captain.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )
                cap_int = _capture_runtime_subprocess_invocations(
                    [play_mod],
                    lambda: play_mod.run_match(["Captain.exe"], cwd=root, env=os.environ.copy(), interactive=True),
                )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap_int, "play.py interactive", min_launch=1, allow_interactive=True,
                        expected_exe="Captain.exe",
                    ),
                    [],
                )
                self.assertNotIn("CRUSADER_CONSOLE_UTF8", cap_int["launch"][0]["env"])

                # Negative mutation: dropping encoding="utf-8" from play.py:run_match MUST FAIL independently.
                play_src = (ROOT / "Mods/PlayerSkirmish/play.py").read_text(encoding="utf-8")
                unencoded_play = play_src.replace(
                    'with (nullcontext({}) if interactive else hidden_stdio(encoding="utf-8")) as stdio:',
                    'with (nullcontext({}) if interactive else hidden_stdio()) as stdio:',
                    1,
                )
                self.assertNotEqual(unencoded_play, play_src)
                p_ns = {"__file__": str(ROOT / "Mods/PlayerSkirmish/play.py"), "__name__": "mutated_play"}
                exec(compile(unencoded_play, str(ROOT / "Mods/PlayerSkirmish/play.py"), "exec"), p_ns)
                def run_mutated_play():
                    exe = p_ns["compile_captain"](data, root / "play_mut_work")
                    p_ns["run_match"]([str(exe)], cwd=exe.parent, env=os.environ.copy(), interactive=False)
                bad_play_cap = _capture_runtime_subprocess_invocations([p_ns], run_mutated_play)
                bad_play_v = _audit_runtime_compile_to_launch(
                    bad_play_cap, "mutated play.py", min_csc=1, min_launch=1,
                    expected_exe="Captain.exe", expected_reader_encoding="utf-8",
                    expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                )
                self.assertTrue(
                    any("reader encoding=None != expected 'utf-8'" in v for v in bad_play_v),
                    f"Runtime launch audit missed dropped UTF-8 reader in play.py: {bad_play_v}",
                )

                # 6b. setup.py build (CaptainDuel.dll + UTF-8-bootstrapped CaptainPeer.exe).
                files = {
                    ("game", "BepInEx/core/BepInEx.dll"): b"",
                    ("game", "BepInEx/core/0Harmony.dll"): b"",
                }
                setup_stage = root / "setup_stage"
                setup_stage.mkdir()
                cap = _capture_runtime_subprocess_invocations(
                    [setup_mod], lambda: setup_mod.build(data, files, setup_stage),
                )
                self.assertEqual(_audit_runtime_csc_records(cap["csc"], "setup.build", min_calls=2), [])
                peer_rec = next(r for r in cap["csc"] if r["out"] and r["out"].name == "CaptainPeer.exe")
                self.assertTrue(peer_rec["bootstrapped"], "CaptainPeer.exe must be compiled with UTF-8 bootstrap")

                # 6c. editor_plugin.py & steam_build.py compiler helpers.
                cap = _capture_runtime_subprocess_invocations(
                    [ed_mod], lambda: ed_mod.compile_plugin(data, core, root / "ed/LargeTerrainEditor.dll"),
                )
                self.assertEqual(_audit_runtime_csc_records(cap["csc"], "editor_plugin.compile_plugin"), [])
                cap = _capture_runtime_subprocess_invocations(
                    [steam_mod], lambda: steam_mod.compile_plugin(data, core, root / "steam/SixKeepsSteam.dll"),
                )
                self.assertEqual(_audit_runtime_csc_records(cap["csc"], "steam_build.compile_plugin"), [])

                # 6d. probe.py real compile-to-launch (native EditorProbe.exe AND --geometry Python launch).
                py_exe_name = Path(sys.executable).name
                stub_hash = hashlib.sha256(b"native-stub").hexdigest()
                with mock.patch.object(sys, "argv", ["probe.py", "--game", str(fake_game), "--size", "800"]), \
                        mock.patch.object(probe_mod, "NATIVE_SHA256", stub_hash), \
                        mock.patch.object(sys, "stdout", io.StringIO()), mock.patch.object(sys, "stderr", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations([probe_mod], probe_mod.main)
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "probe.main(native)", min_csc=1, min_launch=1,
                        expected_exe="EditorProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )
                with mock.patch.object(sys, "argv", ["probe.py", "--game", str(fake_game), "--geometry", "--size", "800"]), \
                        mock.patch.object(probe_mod, "NATIVE_SHA256", stub_hash), \
                        mock.patch.object(sys, "stdout", io.StringIO()), mock.patch.object(sys, "stderr", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations([probe_mod], probe_mod.main)
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "probe.main(geometry)", min_launch=1,
                        expected_exe=py_exe_name, expected_reader_encoding="utf-8",
                        expected_env={"PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"},
                    ),
                    [],
                )

                # 6e. play_wide.py real compile-to-launch (probe.compile_engine -> play_wide.play).
                import wide_path as wide_path_mod
                pw_out = root / "pw_out"
                (pw_out / "1600/42").mkdir(parents=True)
                (pw_out / "1600/42/six-keeps.map").write_bytes(b"map")
                pw_args = SimpleNamespace(
                    seed=42, landscape="classic", size=1600, game=fake_game, output=pw_out,
                    prepare=False, check=False, opening=True, edit=False, edit_check=False,
                    host=False, join=None, port=37842, bind="127.0.0.1", resume=False, coop_check=False,
                )
                stub_plan = lambda native, out, width=1600, *a, **kw: Path(out).write_bytes(b"plan")
                with mock.patch.object(wide_path_mod, "build_path_plan", side_effect=stub_plan), \
                        mock.patch.object(play_wide_mod, "compile_engine", probe_mod.compile_engine), \
                        mock.patch.object(play_wide_mod, "prepare_lords"), \
                        mock.patch.object(play_wide_mod, "write_plan"), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations(
                        [play_wide_mod, probe_mod], lambda: play_wide_mod.play(pw_args),
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "play_wide.play", min_csc=1, min_launch=1,
                        expected_exe="EditorProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                # 6f. twinwall_build.py real compile-to-launch (probe.compile_engine -> castle/castle-load/castle-peer).
                tw_work = root / "tw_work"
                tw_work.mkdir()
                tw_map = tw_work / "source.map"
                tw_map.write_bytes(b"map")
                with mock.patch.object(wide_path_mod, "build_path_plan", side_effect=stub_plan), \
                        mock.patch.object(twinwall_mod, "compile_engine", probe_mod.compile_engine), \
                        mock.patch.object(twinwall_mod, "layout", return_value=[(60, 100, 100, 1, 1)]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations(
                        [twinwall_mod, probe_mod],
                        lambda: twinwall_mod.certify(fake_game, tw_work, tw_map, [(tw_work / "a.lordjson", tw_work / "a.aivjson")]),
                        popen_stdout="Waiting for your ally.\n",
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "twinwall_build.certify", min_csc=1, min_launch=4,
                        expected_exe="EditorProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                # 6g. check_coop.py & adviser.py non-compiler runtime launch checks.
                with mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations(
                        [coop_mod],
                        lambda: coop_mod.check(1600, root / "coop_out", False, "classic", 42),
                        popen_stdout="Invite: 127.0.0.1/37842/1600/42/0123456789abcdef0123456789abcdef\n",
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "check_coop.check", min_launch=2,
                        expected_exe=py_exe_name, expected_reader_encoding="utf-8",
                        expected_env={"PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"},
                    ),
                    [],
                )
                cap = _capture_runtime_subprocess_invocations(
                    [adviser_mod],
                    lambda: adviser_mod.run_codex(["codex.exe", "exec"], "hi", root, threading.Event()),
                )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "adviser.run_codex", min_launch=1,
                        expected_exe="codex.exe", expected_reader_encoding="utf-8",
                    ),
                    [],
                )

                # 6h. marshal.py REAL production caller compile-to-launch wiring for ALL 5 modes
                #     (package, duel, lord_probe, picker_probe, private_probe).
                marshal_pkg = root / "marshal_pkg"
                marshal_pkg.mkdir()
                pkg_args = SimpleNamespace(output=marshal_pkg)
                with mock.patch("Shared.bepinex.get_loader", return_value=files), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    pkg_work = root / "m_pkg_work"
                    pkg_work.mkdir()
                    cap = _capture_runtime_subprocess_invocations(
                        [marshal_mod], lambda: marshal_mod.package(pkg_args, data, pkg_work),
                    )
                self.assertEqual(_audit_runtime_csc_records(cap["csc"], "marshal.package", min_calls=2), [])
                mpeer_rec = next(r for r in cap["csc"] if r["out"] and r["out"].name == "MarchMarshalPeer.exe")
                self.assertTrue(mpeer_rec["bootstrapped"], "MarchMarshalPeer.exe must be compiled with UTF-8 bootstrap")

                duel_work = root / "m_duel_work"
                duel_work.mkdir()
                (duel_work / "result.json").write_text(json.dumps({"records": [{"clock": 1, "recruited": 0}], "audits": 1}), encoding="utf-8")
                duel_args = SimpleNamespace(captain_root=ROOT, seed=1, ticks=100, peace=0, opponent="armour", report=root / "duel_report.json")
                with mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations(
                        [marshal_mod], lambda: marshal_mod.duel(duel_args, data, duel_work),
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "marshal.duel", min_csc=1, min_launch=2,
                        expected_exe="MarshalTrial.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                lord_work = root / "m_lord_work"
                lord_work.mkdir()
                lord_args = SimpleNamespace(mode="lord-probe", report=root / "lord_report.json")
                cap = _capture_runtime_subprocess_invocations(
                    [marshal_mod], lambda: marshal_mod.lord_probe(lord_args, data, lord_work),
                )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "marshal.lord_probe", min_csc=1, min_launch=1,
                        expected_exe="LordTrial.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                pkg_zip = root / "marshal_ctrl.zip"
                with ZipFile(pkg_zip, "w") as zf:
                    zf.writestr("MarchMarshalPeer.exe", b"peer-stub")
                picker_work = root / "m_picker_work"
                picker_work.mkdir()
                picker_args = SimpleNamespace(package=pkg_zip)
                from Mods.CaptainDuel import setup as live_setup
                with mock.patch("Shared.bepinex.get_loader", return_value=files):
                    cap = _capture_runtime_subprocess_invocations(
                        [marshal_mod, live_setup], lambda: marshal_mod.picker_probe(picker_args, data, picker_work),
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "marshal.picker_probe", min_csc=3, min_launch=2,
                        expected_exe="PickerProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                priv_work = root / "m_priv_work"
                priv_work.mkdir()
                priv_args = SimpleNamespace(package=pkg_zip)
                with mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations(
                        [marshal_mod], lambda: marshal_mod.private_probe(priv_args, data, priv_work),
                    )
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "marshal.private_probe", min_csc=1, min_launch=2,
                        expected_exe="PrivateProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                # Negative compile-to-launch mutation: removing entry_type from marshal.py:private_probe MUST FAIL.
                marshal_src = (ROOT / "Mods/MarchMarshal/marshal.py").read_text(encoding="utf-8")
                unbootstrapped_private = marshal_src.replace(
                    'compile_game(data, sources, exe, [], entry_type="MarchMarshal.PrivateProbe")',
                    'compile_game(data, sources, exe, [])',
                    1,
                )
                self.assertNotEqual(unbootstrapped_private, marshal_src)
                m_ns = {"__file__": str(ROOT / "Mods/MarchMarshal/marshal.py"), "__name__": "mutated_marshal_priv"}
                exec(compile(unbootstrapped_private, str(ROOT / "Mods/MarchMarshal/marshal.py"), "exec"), m_ns)
                bad_priv_work = root / "m_bad_priv_work"
                bad_priv_work.mkdir()
                with mock.patch.object(sys, "stdout", io.StringIO()):
                    bad_cap = _capture_runtime_subprocess_invocations(
                        [m_ns], lambda: m_ns["private_probe"](priv_args, data, bad_priv_work),
                    )
                bad_priv_v = _audit_runtime_compile_to_launch(
                    bad_cap, "mutated marshal.private_probe", min_csc=1, min_launch=2,
                    expected_exe="PrivateProbe.exe", expected_reader_encoding="utf-8",
                    expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                )
                self.assertTrue(
                    any("compiled without /main:_CrusaderUtf8ConsoleEntry" in v for v in bad_priv_v),
                    f"Compile-to-launch audit missed unbootstrapped marshal.private_probe: {bad_priv_v}",
                )

                # 6i. Tests/compile_castle_layers.py & Tests/FrontierMatchProbe.py.
                castle_out = root / "castle_out"
                castle_out.mkdir()
                with mock.patch.object(castle_mod, "find_game", return_value=fake_game), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations([castle_mod], lambda: castle_mod.check(castle_out))
                self.assertEqual(_audit_runtime_csc_records(cap["csc"], "compile_castle_layers.check", min_calls=2), [])

                fmp_stage = root / "fmp_stage"
                fmp_stage.mkdir()
                def run_fmp_flow():
                    exe = fmp_mod.compile_probe(data, fmp_stage)
                    fmp_mod.run_probe_job(
                        [str(exe)], cwd=fmp_stage, env=dict(os.environ, CRUSADER_CONSOLE_UTF8="1"),
                        log_path=fmp_stage / "host.log", timeout=30,
                    )
                with mock.patch.object(sys, "stdout", io.StringIO()):
                    cap = _capture_runtime_subprocess_invocations([fmp_mod], run_fmp_flow)
                self.assertEqual(
                    _audit_runtime_compile_to_launch(
                        cap, "FrontierMatchProbe", min_csc=1, min_launch=1,
                        expected_exe="FrontierMatchProbe.exe", expected_reader_encoding="utf-8",
                        expected_env={"CRUSADER_CONSOLE_UTF8": "1"}, require_compiled_bootstrap=True,
                    ),
                    [],
                )

                # 6j. Negative mutations of Tests/compile_castle_layers.py executed at runtime AND audited statically.
                remove_before_launch = original.replace(
                    '    with hidden_stdio(encoding="utf-8") as stdio:\n        subprocess.run(cmd + ["/out:" + str(out / "PlayerMatch.exe")]',
                    '    cmd.remove("/utf8output")\n    with hidden_stdio(encoding="utf-8") as stdio:\n        subprocess.run(cmd + ["/out:" + str(out / "PlayerMatch.exe")]',
                    1,
                )
                untaken_ifexp = original.replace(
                    '"/nologo", "/utf8output",',
                    '"/nologo", ("/utf8output" if False else "/nologo"),',
                    1,
                )
                runtime_mutations = [
                    ("cmd.remove before launch", remove_before_launch, "missing /utf8output", "invokes csc.exe without /utf8output"),
                    ("untaken IfExp", untaken_ifexp, "missing /utf8output", "invokes csc.exe without /utf8output"),
                    ("post-call append", post_append, "missing /utf8output", "invokes csc.exe without /utf8output"),
                    ("unpaired first hidden_stdio", unpaired_first, "encoding=None != 'utf-8'", "hidden_stdio(encoding='utf-8')"),
                    ("unpaired second hidden_stdio", unpaired_second, "encoding=None != 'utf-8'", "hidden_stdio(encoding='utf-8')"),
                ]
                for idx, (desc, mutated_src, expected_rt, expected_ast) in enumerate(runtime_mutations):
                    ast_v = _audit_swept_subprocess_source(mutated_src, f"mutated_{idx}.py")
                    self.assertTrue(
                        any(expected_ast in v for v in ast_v),
                        f"AST audit missed {desc}: {ast_v}",
                    )
                    ns = {"__file__": str(ROOT / "Tests/compile_castle_layers.py"), "__name__": f"mutated_castle_{idx}"}
                    exec(compile(mutated_src, str(ROOT / "Tests/compile_castle_layers.py"), "exec"), ns)
                    ns["find_game"] = lambda: fake_game
                    mut_out = root / f"mut_out_{idx}"
                    mut_out.mkdir()
                    with mock.patch.object(sys, "stdout", io.StringIO()):
                        mut_cap = _capture_runtime_subprocess_invocations([ns], lambda: ns["check"](mut_out))
                    rt_v = _audit_runtime_csc_records(mut_cap["csc"], desc, min_calls=2)
                    self.assertTrue(
                        any(expected_rt in v for v in rt_v),
                        f"Runtime invocation audit missed {desc}: {rt_v}",
                    )
            finally:
                if str(ROOT / "Mods/LargeMaps") in sys.path:
                    sys.path.remove(str(ROOT / "Mods/LargeMaps"))

    def test_strip_vt_sequences_handles_conpty_midline_escapes(self):
        observed_raw = (
            "\x1b[?9001h\x1b[?1004h\x1b[?25l\x1b[2J\x1b[m\x1b[H"
            "TTY:\x1b]0;C:\\Users\\justa\\AppData\\Local\\Programs\\Python\\Python313\\python.exe\x07\x1b[?25h"
            " True True\r\n"
            "error CS2001: Source file 'miss_\u20ac_\u6f22_test.cs' could not be found\r\n"
            "warning CS2008: No source files specified\r\n"
            "\x1b[?9001l\x1b[?1004lCSC_RC: 1\r\n"
        )
        self.assertNotIn("TTY: True True", observed_raw)
        stripped = _strip_vt_sequences(observed_raw)
        self.assertEqual(
            stripped,
            "TTY: True True\r\n"
            "error CS2001: Source file 'miss_\u20ac_\u6f22_test.cs' could not be found\r\n"
            "warning CS2008: No source files specified\r\n"
            "CSC_RC: 1\r\n",
        )
        self.assertNotIn("\x1b", stripped)

        st_osc_and_csi = (
            "Map_caf\u00e9_\x1b]0;Crusader \u6f22 Title\x1b\\\x1b[1;33m\u20ac_\u6f22\x1b[0m"
            " | Restoring\u2026\r\n"
        )
        self.assertEqual(
            _strip_vt_sequences(st_osc_and_csi),
            "Map_caf\u00e9_\u20ac_\u6f22 | Restoring\u2026\r\n",
        )

        # Stripping VT sequences must never erase UTF-8 replacement characters.
        self.assertEqual(
            _strip_vt_sequences("\x1b[?25lcorrupt_\ufffd_output\x1b[?25h"),
            "corrupt_\ufffd_output",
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
                conpty_text = _strip_vt_sequences(conpty_out)
                self.assertEqual(rc, 0, conpty_out)
                self.assertIn("TTY: True True", conpty_text)
                self.assertIn("CS2001", conpty_text)
                self.assertIn("CS2008", conpty_text)
                self.assertIn("CSC_RC: 1", conpty_text)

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
                csc_text = _strip_vt_sequences(csc_out)
                self.assertEqual(rc, 0, csc_out)
                self.assertIn("TTY: True True", csc_text)
                self.assertIn("CS2001", csc_text)
                self.assertIn("CS2008", csc_text)
                self.assertIn("miss_\u20ac_\u6f22_test.cs", csc_text)
                self.assertNotIn("\ufffd", csc_out)
                self.assertIn("CSC_RC: 1", csc_text)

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
                mixed_text = _strip_vt_sequences(mixed_out)
                self.assertEqual(rc, 0, mixed_out)
                if oem_char is not None:
                    self.assertIn("DOTNET_OEM_OUT_" + oem_char, mixed_text)
                    self.assertIn("DOTNET_OEM_ERR_" + oem_char, mixed_text)
                self.assertIn("DOTNET_UTF8_OUT_\u20ac_\u6f22", mixed_text)
                self.assertIn("DOTNET_UTF8_ERR_\u20ac_\u6f22", mixed_text)
                self.assertIn("PY_OUT_caf\u00e9_\u20ac_\u6f22", mixed_text)
                self.assertIn("PY_ERR_caf\u00e9_\u20ac_\u6f22", mixed_text)
                self.assertIn("CP1252_OUT_caf\u00e9_\u20ac", mixed_text)
                self.assertIn("CP1252_ERR_caf\u00e9_\u20ac", mixed_text)
                self.assertNotIn("\ufffd", mixed_out)
                self.assertIn("MIXED_RC: 0 0 0 0", mixed_text)

    def test_captured_and_logged_native_output_aligns_encodings(self):
        native_enc = shared_game.native_encoding()
        self.assertTrue(isinstance(native_enc, str) and native_enc)
        if os.name != "nt" or not (framework_dir() / "csc.exe").is_file():
            return

        # Pick an OEM-encodable character that strict CP1252 CANNOT encode (e.g. U+252C U+2310 on CP437,
        # U+252C on CP850, U+0416 on CP866, U+3042 on CP932) plus a CP1252-encodable OEM char if available.
        oem_non_cp1252 = None
        for seq in ("\u252c\u2310", "\u252c", "\u0416", "\u3042"):
            try:
                if seq.encode(native_enc).decode(native_enc) == seq:
                    try:
                        seq.encode("cp1252", errors="strict")
                    except UnicodeEncodeError:
                        oem_non_cp1252 = seq
                        break
            except UnicodeError:
                continue

        with tempfile.TemporaryDirectory(prefix="native-enc-align-") as temp:
            work = Path(temp)
            # 1. Bootstrapped .NET Framework exe (matching play.py / probe.py / marshal.py / FrontierMatchProbe.py):
            #    emits CoopCheckpoint.cs's exact Unicode ellipsis U+2026 plus chars outside both CP437 and CP1252.
            utf8_src = work / "Utf8DiagProbe.cs"
            utf8_exe = work / "Utf8DiagProbe.exe"
            utf8_src.write_text(
                "using System; using System.IO;\n"
                "internal static class Utf8DiagTarget {\n"
                "  [STAThread]\n"
                "  public static int Main(string[] args) {\n"
                "    string mode = args.Length > 0 ? args[args.Length - 1] : \"diag\";\n"
                "    if (mode == \"pair-host\") {\n"
                "      Console.WriteLine(\"PORT 12345\");\n"
                "      Console.WriteLine(\"PAIR_HOST_OUT_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "      Console.Error.WriteLine(\"PAIR_HOST_ERR_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "      return 0;\n"
                "    }\n"
                "    if (mode == \"pair-guest\") {\n"
                "      Console.WriteLine(\"PAIR_GUEST_OUT_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "      Console.Error.WriteLine(\"PAIR_GUEST_ERR_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "      return 0;\n"
                "    }\n"
                "    if (mode == \"match-800-castle\" || mode == \"match-800-castle-load\") return 0;\n"
                "    if (mode == \"match-800-castle-peer\") {\n"
                "      string seat = File.ReadAllLines(Path.Combine(args[1], \"coop.txt\"))[0].Trim();\n"
                "      if (seat == \"1\") {\n"
                "        Console.WriteLine(\"Waiting for your ally.\");\n"
                "        Console.WriteLine(\"TWIN_HOST_OUT_Restoring\\u2026_caf\\u00e9_\\u20ac_\\u6f22_\\u252c\\u2310\");\n"
                "        Console.Error.WriteLine(\"TWIN_HOST_ERR_caf\\u00e9_\\u20ac_\\u6f22_\\u252c\\u2310\");\n"
                "      } else {\n"
                "        Console.WriteLine(\"TWIN_ALLY_OUT_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "        Console.Error.WriteLine(\"TWIN_ALLY_ERR_caf\\u00e9_\\u20ac_\\u6f22_\\u252c\\u2310\");\n"
                "      }\n"
                "      return 0;\n"
                "    }\n"
                "    if (mode == \"captain-map\") {\n"
                "      Console.WriteLine(\"Map_caf\\u00e9_\\u20ac_\\u6f22 | The Captain vs The Iron Warden\");\n"
                "      Console.Error.WriteLine(\"CAPTAIN_ERR_\\u2026_\\u6f22\");\n"
                "      return 0;\n"
                "    }\n"
                "    if (mode == \"opening\") {\n"
                "      Console.WriteLine(\"Restoring co-op match to frame 1200\\u2026 | Map_\\u20ac_\\u6f22\");\n"
                "      Console.Error.WriteLine(\"WIDE_ERR_\\u2026_\\u6f22\");\n"
                "      return 0;\n"
                "    }\n"
                "    Console.WriteLine(\"NATIVE_OUT_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "    Console.Error.WriteLine(\"NATIVE_ERR_caf\\u00e9_\\u20ac_\\u2026_\\u6f22_\\u252c\\u2310\");\n"
                "    return 0;\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            shim, main_flag = shared_game.write_utf8_bootstrap(work, "Utf8DiagTarget", sta=True)
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001",
                  main_flag, "/out:" + str(utf8_exe), str(utf8_src), str(shim)])

            # 2. Unbootstrapped OEM .NET Framework exe emitting OEM characters that strict CP1252 cannot encode.
            oem_exe = None
            if oem_non_cp1252 is not None:
                oem_src = work / "OemDiagProbe.cs"
                oem_exe = work / "OemDiagProbe.exe"
                oem_escaped = "".join(f"\\u{ord(ch):04x}" for ch in oem_non_cp1252)
                oem_src.write_text(
                    "using System;\n"
                    "class P {\n"
                    "  static int Main(string[] args) {\n"
                    "    string mode = args.Length > 0 ? args[args.Length - 1] : \"diag\";\n"
                    "    if (mode == \"pair-host\") {\n"
                    "      Console.WriteLine(\"PORT 12345\");\n"
                    f"      Console.WriteLine(\"OEM_HOST_OUT_{oem_escaped}\");\n"
                    "      return 0;\n"
                    "    }\n"
                    "    if (mode == \"pair-guest\") {\n"
                    f"      Console.WriteLine(\"OEM_GUEST_OUT_{oem_escaped}\");\n"
                    "      return 0;\n"
                    "    }\n"
                    f"    Console.WriteLine(\"OEM_OUT_{oem_escaped}\");\n"
                    f"    Console.Error.WriteLine(\"OEM_ERR_{oem_escaped}\");\n"
                    "    return 0;\n"
                    "  }\n"
                    "}\n",
                    encoding="utf-8",
                )
                _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001",
                      "/out:" + str(oem_exe), str(oem_src)])

            # 3. Exercise REAL redirected CP1252 (strict!) and UTF-8 pipes — NO io.StringIO replacement —
            #    verifying exit code 0, non-crashing destination encoding, and lossless UTF-8 logs on disk.
            driver = work / "real_pipe_driver.py"
            driver.write_text(
                "import hashlib, os, subprocess, sys\n"
                "from pathlib import Path\n"
                "from unittest import mock\n"
                f"ROOT = Path({str(ROOT)!r})\n"
                "sys.path.insert(0, str(ROOT))\n"
                "sys.path.insert(0, str(ROOT / 'Mods/LargeMaps'))\n"
                "from Shared.game import GAME_NAME, NO_WINDOW, hidden_stdio\n"
                "import probe, twinwall_build\n"
                "from Mods.MarchMarshal import marshal\n"
                "from Tests import FrontierMatchProbe\n"
                f"utf8_exe = Path({str(utf8_exe)!r})\n"
                f"oem_exe = Path({str(oem_exe)!r}) if {oem_exe is not None!r} else None\n"
                "case_root = Path(sys.argv[1])\n"
                "expected_enc = sys.argv[2]\n"
                "case_root.mkdir(parents=True, exist_ok=True)\n"
                "assert sys.stdout.encoding.lower() == expected_enc, (sys.stdout.encoding, expected_enc)\n"
                "assert sys.stdout.errors == 'strict', sys.stdout.errors\n"
                "sys.stderr.reconfigure(errors='strict')\n"
                "assert sys.stderr.encoding.lower() == expected_enc, (sys.stderr.encoding, expected_enc)\n"
                "assert sys.stderr.errors == 'strict', sys.stderr.errors\n"
                "\n"
                "# A. Mods/LargeMaps/probe.py (native UTF-8-bootstrapped child + --geometry Python child).\n"
                "game_dir = case_root / 'game'\n"
                "dll = game_dir / (GAME_NAME + '_Data') / 'Plugins/x86_64/CrusaderDE.dll'\n"
                "dll.parent.mkdir(parents=True, exist_ok=True)\n"
                "dll.write_bytes(b'probe-dll')\n"
                "with mock.patch.object(sys, 'argv', ['probe.py', '--game', str(game_dir), '--size', '800']), \\\n"
                "        mock.patch.object(probe, 'NATIVE_SHA256', hashlib.sha256(b'probe-dll').hexdigest()), \\\n"
                "        mock.patch.object(probe, 'compile_engine', return_value=utf8_exe):\n"
                "    rc = probe.main()\n"
                "assert rc == 0, rc\n"
                "\n"
                "fake_geom_dir = case_root / 'geom_mod'\n"
                "fake_geom_dir.mkdir()\n"
                "(fake_geom_dir / 'EditorProbe.cs').write_text('', encoding='utf-8')\n"
                "(fake_geom_dir / 'geometry.py').write_text(\n"
                "    'import sys; print(\"GEOM_OUT_caf\\\\u00e9_\\\\u20ac_\\\\u6f22_\\\\u252c\\\\u2310\"); '\n"
                "    'print(\"GEOM_ERR_caf\\\\u00e9_\\\\u20ac_\\\\u6f22_\\\\u252c\\\\u2310\", file=sys.stderr)\\n',\n"
                "    encoding='utf-8',\n"
                ")\n"
                "with mock.patch.object(sys, 'argv', ['probe.py', '--game', str(game_dir), '--geometry', '--size', '800']), \\\n"
                "        mock.patch.object(probe, 'NATIVE_SHA256', hashlib.sha256(b'probe-dll').hexdigest()), \\\n"
                "        mock.patch.object(probe, '__file__', str(fake_geom_dir / 'probe.py')):\n"
                "    geom_rc = probe.main()\n"
                "assert geom_rc == 0, geom_rc\n"
                "\n"
                "# B. Mods/MarchMarshal/marshal.py:run_pair (both UTF-8-bootstrapped and raw OEM child).\n"
                "pair_work = case_root / 'marshal_utf8'\n"
                "pair_work.mkdir()\n"
                "marshal.run_pair(lambda seat, port: [str(utf8_exe), 'pair-host' if seat == 1 else 'pair-guest'],\n"
                "                 pair_work, 3, dict(os.environ, CRUSADER_CONSOLE_UTF8='1'))\n"
                "if oem_exe is not None:\n"
                "    oem_pair = case_root / 'marshal_oem'\n"
                "    oem_pair.mkdir()\n"
                "    oem_env = dict(os.environ)\n"
                "    oem_env.pop('CRUSADER_CONSOLE_UTF8', None)\n"
                "    marshal.run_pair(lambda seat, port: [str(oem_exe), 'pair-host' if seat == 1 else 'pair-guest'],\n"
                "                     oem_pair, 3, oem_env)\n"
                "\n"
                "# C. Mods/LargeMaps/twinwall_build.py:certify.\n"
                "twin_work = case_root / 'twinwall'\n"
                "twin_work.mkdir()\n"
                "(twin_work / 'wide-runtime.bin').write_bytes(b'rt')\n"
                "fake_map = twin_work / 'source.map'\n"
                "fake_map.write_bytes(b'map')\n"
                "with mock.patch.object(twinwall_build, 'compile_engine', return_value=utf8_exe), \\\n"
                "        mock.patch.object(twinwall_build, 'layout', return_value=[(60, 100, 100, 1, 1)]):\n"
                "    twinwall_build.certify(game_dir, twin_work, fake_map, [(twin_work / 'a.lordjson', twin_work / 'a.aivjson')])\n"
                "\n"
                "# D. Tests/FrontierMatchProbe.py:run_probe_job (both UTF-8-bootstrapped and raw OEM child).\n"
                "fmp_utf8 = case_root / 'fmp_utf8'\n"
                "fmp_utf8.mkdir()\n"
                "assert FrontierMatchProbe.run_probe_job([str(utf8_exe), 'diag'], fmp_utf8,\n"
                "                                        dict(os.environ, CRUSADER_CONSOLE_UTF8='1'),\n"
                "                                        fmp_utf8 / 'host.log', timeout=30) == 0\n"
                "if oem_exe is not None:\n"
                "    fmp_oem = case_root / 'fmp_oem'\n"
                "    fmp_oem.mkdir()\n"
                "    oem_env = dict(os.environ)\n"
                "    oem_env.pop('CRUSADER_CONSOLE_UTF8', None)\n"
                "    assert FrontierMatchProbe.run_probe_job([str(oem_exe), 'diag'], fmp_oem, oem_env,\n"
                "                                            fmp_oem / 'host.log', timeout=30) == 0\n"
                "print('REAL_PIPES_OK', flush=True)\n",
                encoding="utf-8",
            )

            full_utf8_marker = "caf\u00e9_\u20ac_\u2026_\u6f22_\u252c\u2310"
            cp1252_marker = "caf\u00e9_\u20ac_\u2026_?_??"
            for label, flag, pyutf8, ioenc in (
                ("cp1252", "utf8=0", "0", "cp1252"),
                ("utf8", "utf8=1", "1", "utf-8"),
            ):
                case_root = work / label
                env = dict(os.environ, PYTHONUTF8=pyutf8, PYTHONIOENCODING=ioenc + ":strict")
                res = subprocess.run(
                    [sys.executable, "-X", flag, "-B", str(driver), str(case_root), ioenc],
                    capture_output=True, encoding=ioenc, errors="strict",
                    env=env, creationflags=NO_WINDOW,
                )
                self.assertEqual(
                    res.returncode, 0,
                    f"{label} strict redirected pipe failed:\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}",
                )
                self.assertIn("REAL_PIPES_OK", res.stdout)
                expected_pipe = full_utf8_marker if ioenc == "utf-8" else cp1252_marker
                self.assertIn("NATIVE_OUT_" + expected_pipe, res.stdout)
                self.assertIn("NATIVE_ERR_" + expected_pipe, res.stderr)
                self.assertIn("PAIR_HOST_OUT_" + expected_pipe, res.stdout)
                self.assertIn("PAIR_GUEST_OUT_" + expected_pipe, res.stdout)
                self.assertIn("PAIR_HOST_ERR_" + expected_pipe, res.stderr)
                self.assertIn("PAIR_GUEST_ERR_" + expected_pipe, res.stderr)
                self.assertIn("TWIN_ALLY_OUT_" + expected_pipe, res.stdout)

                # Complete UTF-8 logs on disk must ALWAYS preserve full lossless Unicode, even when stdout was CP1252.
                remote_utf8 = (case_root / "marshal_utf8/remote.log").read_text(encoding="utf-8")
                self.assertIn("PAIR_GUEST_OUT_" + full_utf8_marker, remote_utf8)
                twin1 = (case_root / "twinwall/1/client.log").read_text(encoding="utf-8")
                twin2 = (case_root / "twinwall/2/client.log").read_text(encoding="utf-8")
                self.assertIn("TWIN_HOST_OUT_Restoring\u2026_caf\u00e9_\u20ac_\u6f22_\u252c\u2310", twin1)
                self.assertIn("TWIN_HOST_ERR_caf\u00e9_\u20ac_\u6f22_\u252c\u2310", twin1)
                self.assertIn("TWIN_ALLY_OUT_" + full_utf8_marker, twin2)
                fmp_utf8_log = (case_root / "fmp_utf8/host.log").read_text(encoding="utf-8")
                self.assertIn("NATIVE_OUT_" + full_utf8_marker, fmp_utf8_log)
                self.assertIn("NATIVE_ERR_" + full_utf8_marker, fmp_utf8_log)

                if oem_non_cp1252 is not None:
                    oem_remote = (case_root / "marshal_oem/remote.log").read_text(encoding="utf-8")
                    self.assertIn("OEM_GUEST_OUT_" + oem_non_cp1252, oem_remote)
                    oem_fmp = (case_root / "fmp_oem/host.log").read_text(encoding="utf-8")
                    self.assertIn("OEM_OUT_" + oem_non_cp1252, oem_fmp)
                    self.assertIn("OEM_ERR_" + oem_non_cp1252, oem_fmp)
                    if ioenc == "utf-8":
                        self.assertIn("OEM_OUT_" + oem_non_cp1252, res.stdout)
                        self.assertIn("OEM_HOST_OUT_" + oem_non_cp1252, res.stdout)
                    else:
                        self.assertIn("OEM_OUT_" + ("?" * len(oem_non_cp1252)), res.stdout)
                        self.assertIn("OEM_HOST_OUT_" + ("?" * len(oem_non_cp1252)), res.stdout)

            # 4. Real Windows ConPTY: production play.py:run_match and play_wide.py:play preserve Unicode
            #    outside the host OEM repertoire (e.g. map name € / 漢 and CoopCheckpoint's U+2026 ellipsis).
            conpty_game = work / "conpty_game"
            (conpty_game / (GAME_NAME + "_Data")).mkdir(parents=True)
            conpty_out_dir = work / "conpty_wide_out"
            conpty_map_dir = conpty_out_dir / "1600/42"
            conpty_map_dir.mkdir(parents=True)
            (conpty_map_dir / "six-keeps.map").write_bytes(b"map")
            conpty_runtime = work / "conpty_runtime_utf8.py"
            conpty_runtime.write_text(
                "import importlib.util, os, sys\n"
                "from pathlib import Path\n"
                "from types import SimpleNamespace\n"
                "from unittest import mock\n"
                f"ROOT = Path({str(ROOT)!r})\n"
                "sys.path.insert(0, str(ROOT))\n"
                "sys.path.insert(0, str(ROOT / 'Mods/LargeMaps'))\n"
                "import play_wide\n"
                "play_spec = importlib.util.spec_from_file_location('skirmish_play_u8', ROOT / 'Mods/PlayerSkirmish/play.py')\n"
                "play_mod = importlib.util.module_from_spec(play_spec)\n"
                "play_spec.loader.exec_module(play_mod)\n"
                f"exe = Path({str(utf8_exe)!r})\n"
                "rc = play_mod.run_match([str(exe), 'captain-map'], cwd=exe.parent, env=os.environ.copy(), interactive=False)\n"
                "assert rc == 0, rc\n"
                "args = SimpleNamespace(seed=42, landscape='classic', size=1600, "
                f"game=Path({str(conpty_game)!r}), output=Path({str(conpty_out_dir)!r}), "
                "prepare=False, check=False, opening=True, edit=False, edit_check=False, "
                "host=False, join=None, port=37842, bind='127.0.0.1', resume=False, coop_check=False)\n"
                "with mock.patch.object(play_wide, 'compile_engine', return_value=exe), \\\n"
                "        mock.patch.object(play_wide, 'prepare_lords'), \\\n"
                "        mock.patch.object(play_wide, 'write_plan'):\n"
                "    play_wide.play(args)\n"
                "print('CONPTY_RUNTIME_UTF8_OK', flush=True)\n",
                encoding="utf-8",
            )
            rc, conpty_out = _run_in_conpty(conpty_runtime)
            conpty_text = _strip_vt_sequences(conpty_out)
            self.assertEqual(rc, 0, conpty_out)
            self.assertIn("Map_caf\u00e9_\u20ac_\u6f22 | The Captain vs The Iron Warden", conpty_text)
            self.assertIn("CAPTAIN_ERR_\u2026_\u6f22", conpty_text)
            self.assertIn("Restoring co-op match to frame 1200\u2026 | Map_\u20ac_\u6f22", conpty_text)
            self.assertIn("WIDE_ERR_\u2026_\u6f22", conpty_text)
            self.assertNotIn("\ufffd", conpty_out)
            self.assertIn("CONPTY_RUNTIME_UTF8_OK", conpty_text)

    def test_frontier_probe_nested_peer_logs_preserve_unicode(self):
        if os.name != "nt" or not (framework_dir() / "csc.exe").is_file():
            self.skipTest("Windows .NET compiler unavailable")
        from Mods.CaptainDuel import setup as captain_setup
        from Shared.bepinex import get_loader
        from Tests import FrontierMatchProbe as fmp
        data = find_game(extra_managed=captain_setup.EXTRA_MANAGED) / (GAME_NAME + "_Data")
        if not (data / "Plugins/x86_64/CrusaderDE.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")

        with tempfile.TemporaryDirectory(prefix="nested-peer-utf8-") as temp:
            work = Path(temp)
            stage = work / "stage"
            stage.mkdir()
            files = dict(get_loader())
            captain_setup.build(data, files, stage)
            peer_exe = stage / "CaptainPeer.exe"
            self.assertTrue(peer_exe.is_file())
            probe_exe = fmp.compile_probe(data, stage)
            self.assertTrue(probe_exe.is_file())

            # 1. Exercise the REAL unmodified FrontierMatchProbe.exe entry point (Main -> Run ->
            #    StartPeerProcess) launched via FrontierMatchProbe.py:run_probe_job() with a Unicode
            #    work directory and a UTF-8-bootstrapped peer exe emitting BOTH stdout & stderr Unicode.
            real_stub_src = work / "RealPeerStub.cs"
            real_stub_exe = work / "RealPeerStub.exe"
            real_stub_src.write_text(
                "using System; using System.IO; using System.Net; using System.Net.Sockets;\n"
                "internal static class RealPeerStub {\n"
                "  public static int Main(string[] args) {\n"
                "    Console.WriteLine(\"PEER_OUT_caf\\u00e9_\\u20ac_\\u2026_\\u6f22\");\n"
                "    Console.Error.WriteLine(\"PEER_ERR_caf\\u00e9_\\u20ac_\\u2026_\\u6f22\");\n"
                "    using (var client = new TcpClient()) {\n"
                "      client.Connect(IPAddress.Loopback, int.Parse(args[1]));\n"
                "      using (var bw = new BinaryWriter(client.GetStream())) { bw.Write(args[2]); bw.Flush(); }\n"
                "    }\n"
                "    return 1;\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            stub_shim, stub_main = shared_game.write_utf8_bootstrap(work, "RealPeerStub")
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001",
                  stub_main, "/out:" + str(real_stub_exe), str(real_stub_src), str(stub_shim)])

            probe_run_dir = work / "run_caf\u00e9_\u20ac_\u6f22"
            probe_run_dir.mkdir()
            probe_host_log = work / "real_probe_host.log"
            stock_map = data / "StreamingAssets/Maps/Border Patrol.map"
            with mock.patch.object(sys, "stdout", io.StringIO()):
                probe_rc = fmp.run_probe_job(
                    [str(probe_exe), str(data), str(stock_map), str(real_stub_exe),
                     str(probe_run_dir), "split", "false", "5000",
                     str(ROOT / "CustomLords/Hard Lords/The Iron Warden"), "0"],
                    cwd=work, env=dict(os.environ, CRUSADER_CONSOLE_UTF8="1"),
                    log_path=probe_host_log, timeout=45,
                )
            self.assertNotEqual(probe_rc, 0)
            probe_host_text = probe_host_log.read_text(encoding="utf-8")
            self.assertIn("run_caf\u00e9_\u20ac_\u6f22", probe_host_text)
            self.assertNotIn("\ufffd", probe_host_text)
            real_peer2_log = (probe_run_dir / "peer-2.log").read_text(encoding="utf-8")
            real_peer2_err = (probe_run_dir / "peer-2.err").read_text(encoding="utf-8")
            self.assertIn("PEER_OUT_caf\u00e9_\u20ac_\u2026_\u6f22", real_peer2_log)
            self.assertIn("PEER_ERR_caf\u00e9_\u20ac_\u2026_\u6f22", real_peer2_err)
            self.assertNotIn("\ufffd", real_peer2_log)
            self.assertNotIn("\ufffd", real_peer2_err)

            # 2. Also exercise the REAL setup.py-built CaptainPeer.exe through production
            #    FrontierMatchProbe.StartPeerProcess(...) on a missing Unicode map path so
            #    Peer.cs:31 writes a real FileNotFoundException containing café_€_漢 into peer-2.err.
            parent_src = work / "NestedParent.cs"
            parent_exe = work / "NestedParent.exe"
            parent_src.write_text(
                "using System; using System.Collections.Generic; using System.Diagnostics; using System.IO;\n"
                "using System.Net; using System.Net.Sockets; using System.Reflection;\n"
                "using System.Runtime.CompilerServices; using System.Runtime.InteropServices;\n"
                "using Crusader.Game; using E = EngineInterface;\n"
                "internal static class NestedParent {\n"
                "  [DllImport(\"kernel32.dll\", CharSet = CharSet.Unicode)]\n"
                "  private static extern bool SetDllDirectory(string path);\n"
                "  public static int Main(string[] args) {\n"
                "    AppDomain.CurrentDomain.AssemblyResolve += (s, r) => {\n"
                "      string p = Path.Combine(args[0], \"Managed\", new AssemblyName(r.Name).Name + \".dll\");\n"
                "      return File.Exists(p) ? Assembly.LoadFrom(p) : null;\n"
                "    };\n"
                "    if (!SetDllDirectory(Path.Combine(args[0], \"Plugins\", \"x86_64\"))) return 2;\n"
                "    return Run(args[0], args[1], args[2]);\n"
                "  }\n"
                "  [MethodImpl(MethodImplOptions.NoInlining)]\n"
                "  private static int Run(string data, string peerExe, string work) {\n"
                "    E.sendPath(Path.Combine(data, \"StreamingAssets\"), Path.Combine(work, \"auto.sav\"), work);\n"
                "    var setup = E.initMultiplayerGame(false, new byte[0]);\n"
                "    byte[] rules = E.Serialize(E.setMPSetup(setup));\n"
                "    var roster = new SkirmishRoster(1, 2, \"The Salt Widow\");\n"
                "    roster.HumanPlayer(1, \"Human\", 1, -1);\n"
                "    roster.Player(2, 2, 30, 0);\n"
                "    var logs = new List<StreamWriter>();\n"
                "    var server = new TcpListener(IPAddress.Loopback, 0);\n"
                "    server.Start(1);\n"
                "    try {\n"
                "      string token = Guid.NewGuid().ToString(\"N\");\n"
                "      int port = ((IPEndPoint)server.LocalEndpoint).Port;\n"
                "      using (var proc = FrontierMatchProbe.StartPeerProcess(data, peerExe, port, token, \"sess\", work, 2, logs)) {\n"
                "        var pending = server.BeginAcceptTcpClient(null, null);\n"
                "        if (!pending.AsyncWaitHandle.WaitOne(15000)) return 3;\n"
                "        using (var wire = new DuelWire(server.EndAcceptTcpClient(pending))) {\n"
                "          wire.Timeout(10000);\n"
                "          if (wire.Input.ReadString() != token) return 4;\n"
                "          wire.Output.Write(Path.Combine(work, \"caf\\u00e9_\\u20ac_\\u6f22_missing.map\"));\n"
                "          wire.Output.Write(1234);\n"
                "          wire.Output.Write(\"Human\");\n"
                "          wire.Output.Write(\"caf\\u00e9_\\u20ac_\\u6f22\");\n"
                "          wire.Output.Write(40);\n"
                "          wire.WriteBlock(rules);\n"
                "          wire.WriteBlock(new byte[0]);\n"
                "          roster.Write(wire, 2, false);\n"
                "          wire.Output.Flush();\n"
                "          if (!proc.WaitForExit(15000)) { proc.Kill(); proc.WaitForExit(); return 5; }\n"
                "          proc.WaitForExit();\n"
                "        }\n"
                "      }\n"
                "    } finally {\n"
                "      server.Stop();\n"
                "      foreach (var log in logs) log.Dispose();\n"
                "    }\n"
                "    return 0;\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            parent_shim, parent_main = shared_game.write_utf8_bootstrap(work, "NestedParent")
            refs = [framework_dir() / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
            sources = [parent_src, ROOT / "Tests/FrontierMatchProbe.cs", parent_shim, *api_sources(online=True)]
            sources += [ROOT / "Mods/CaptainDuel" / (n + ".cs")
                        for n in ("DuelWire", "DuelState", "TeamMatch", "SkirmishRoster", "LobbyFrames")]
            _run([str(framework_dir() / "csc.exe"), "/nologo", "/utf8output", "/codepage:65001", "/unsafe", "/platform:x64",
                  parent_main, "/out:" + str(parent_exe)] + ["/r:" + str(r) for r in refs] + [str(s) for s in sources])

            captain_work = work / "captain_peer_work"
            captain_work.mkdir()
            host_log = work / "host.log"
            with mock.patch.object(sys, "stdout", io.StringIO()):
                rc = fmp.run_probe_job(
                    [str(parent_exe), str(data), str(peer_exe), str(captain_work)],
                    cwd=work, env=dict(os.environ, CRUSADER_CONSOLE_UTF8="1"),
                    log_path=host_log, timeout=45,
                )
            self.assertEqual(rc, 0, host_log.read_text(encoding="utf-8"))
            peer2_err = (captain_work / "peer-2.err").read_text(encoding="utf-8")
            self.assertIn("caf\u00e9_\u20ac_\u6f22_missing.map", peer2_err)
            self.assertNotIn("\ufffd", peer2_err)

    def test_find_game_prioritizes_steam_registry_and_vdf_over_legacy_fallback(self):
        all_game_managed = (
            *MANAGED,
            "UnityEngine",
            "UnityEngine.IMGUIModule",
            "UnityEngine.InputLegacyModule",
            "UnityEngine.ImageConversionModule",
            "com.rlabrecque.steamworks.net",
        )

        def make_install(library, native_bytes=b"native", omit_managed=()):
            game_dir = library / "steamapps/common" / GAME_NAME
            data = game_dir / (GAME_NAME + "_Data")
            (data / "Managed").mkdir(parents=True, exist_ok=True)
            (data / "Plugins/x86_64").mkdir(parents=True, exist_ok=True)
            (game_dir / (GAME_NAME + ".exe")).write_bytes(b"")
            for name in all_game_managed:
                if name not in omit_managed:
                    (data / "Managed" / (name + ".dll")).write_bytes(b"")
            if native_bytes is not None:
                (data / "Plugins/x86_64/CrusaderDE.dll").write_bytes(native_bytes)
            return game_dir

        # This fixture also supplies Frontier's --work, which must be on D: even with a C: TEMP.
        with tempfile.TemporaryDirectory(dir=headless.scratch()) as temp:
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

            # 4d. A preferred install missing any required MANAGED compiler reference (UnityEngine.CoreModule or
            #     Noesis.NoesisGUI) must fall back to a complete legacy install; when none exists, partial is returned.
            for missing_dll in ("UnityEngine.CoreModule", "Noesis.NoesisGUI"):
                incomplete_ref = root / ("IncompleteMissing_" + missing_dll.replace(".", "_"))
                partial_ref_game = make_install(incomplete_ref, omit_managed=(missing_dll,))
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_ref]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                    self.assertEqual(shared_game.find_game(), expected_legacy)
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_ref]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                    self.assertEqual(shared_game.find_game(), partial_ref_game)

            # 4d-2. Entry-point-specific extra managed references (editor_plugin, setup, steam_build, marshal package):
            #       a preferred install lacking an entry-point reference must fall back to a complete legacy install.
            sys.path.insert(0, str(ROOT / "Mods/LargeMaps"))
            try:
                from Mods.CaptainDuel import setup as captain_setup
                from Mods.MarchMarshal import marshal as marshal_mod
                import editor_plugin as editor_plugin_mod
                import steam_build as steam_build_mod
            finally:
                if str(ROOT / "Mods/LargeMaps") in sys.path:
                    sys.path.remove(str(ROOT / "Mods/LargeMaps"))

            for label, extra_refs, missing_dll in (
                ("editor_plugin", editor_plugin_mod.EXTRA_MANAGED, "UnityEngine.IMGUIModule"),
                ("captain_setup", captain_setup.EXTRA_MANAGED, "com.rlabrecque.steamworks.net"),
                ("steam_build", steam_build_mod.EXTRA_MANAGED, "UnityEngine.ImageConversionModule"),
                ("marshal_package", marshal_mod.PACKAGE_EXTRA_MANAGED, "UnityEngine.InputLegacyModule"),
            ):
                self.assertIn(missing_dll, extra_refs, f"{label} missing expected extra ref {missing_dll}")
                incomplete_extra = root / ("IncompleteExtra_" + label)
                partial_extra = make_install(incomplete_extra, omit_managed=(missing_dll,))
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_extra]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                    self.assertEqual(shared_game.find_game(extra_managed=extra_refs), expected_legacy, label)
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[incomplete_extra]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", missing_legacy):
                    self.assertEqual(shared_game.find_game(extra_managed=extra_refs), partial_extra, label)

            # Verify EVERY extra-managed entry point forwards its requirements to find_game(),
            # selects fallback consistently for install & --remove, handles BepInEx core deps for
            # editor_plugin, uses real park/restore + shipped wrapper for Captain removal, and
            # upgrades the existing Frontier copy from ModLoader/app.py:main().
            native_hash = __import__("hashlib").sha256(b"native").hexdigest()
            shutil_mod = __import__("shutil")

            # Seed real BepInEx 5.4.23.4 core refs on expected_legacy so real editor_plugin.compile_plugin
            # dependency checks AND real ModLoader runtime_files checks succeed there.
            from Shared.bepinex import get_loader as _get_bep_loader
            bep_payloads = _get_bep_loader()
            for core_name in editor_plugin_mod.CORE_REFS:
                core_file = expected_legacy / "BepInEx/core" / core_name
                core_file.parent.mkdir(parents=True, exist_ok=True)
                core_file.write_bytes(bep_payloads["game", "BepInEx/core/" + core_name])

            missing_bepinex = root / "MissingBepInExForEditorMain"
            no_bep_game = make_install(missing_bepinex)  # Has EXE + native + ALL Managed DLLs, NO BepInEx!
            missing_harmony = root / "MissingHarmonyForEditorMain"
            no_harm_game = make_install(missing_harmony)
            (no_harm_game / "BepInEx/core").mkdir(parents=True, exist_ok=True)
            (no_harm_game / "BepInEx/core/BepInEx.dll").write_bytes(b"bep")
            missing_imgui = root / "MissingImGuiForEditorMain"
            partial_editor_game = make_install(missing_imgui, omit_managed=("UnityEngine.IMGUIModule",))
            for core_name in editor_plugin_mod.CORE_REFS:
                p = partial_editor_game / "BepInEx/core" / core_name
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_bytes(b"core-dll")

            # Exercise REAL editor_plugin.compile_plugin reference validation (stubbing only subprocess.run).
            seen_editor_cmds = []
            def stub_editor_csc(cmd, *a, **kw):
                seen_editor_cmds.append(list(cmd))
                out_flag = next(arg for arg in cmd if arg.startswith("/out:"))
                Path(out_flag[5:]).write_bytes(b"editor-dll")
                return subprocess.CompletedProcess(cmd, 0)

            for label, preferred_lib in (
                ("missing BepInEx", missing_bepinex),
                ("missing 0Harmony", missing_harmony),
                ("missing UnityEngine.IMGUIModule", missing_imgui),
            ):
                seen_editor_cmds.clear()
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[preferred_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                        mock.patch.object(editor_plugin_mod, "NATIVE_SHA256", native_hash), \
                        mock.patch.object(subprocess, "run", side_effect=stub_editor_csc), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    with mock.patch.object(sys, "argv", ["editor_plugin.py", "--install"]):
                        editor_plugin_mod.main()
                    legacy_editor_dll = expected_legacy / "BepInEx/plugins/LargeTerrainEditor.dll"
                    self.assertEqual(len(seen_editor_cmds), 1, label)
                    self.assertIn("/r:" + str(expected_legacy.resolve() / "BepInEx/core/BepInEx.dll"), seen_editor_cmds[0], label)
                    self.assertIn("/r:" + str(expected_legacy.resolve() / "BepInEx/core/0Harmony.dll"), seen_editor_cmds[0], label)
                    self.assertTrue(legacy_editor_dll.is_file(), label)
                    # Uninstalled-game remnant in a third library (no EXE/Assembly-CSharp) must NOT cause ambiguity.
                    remnant_lib = root / "RemovedGameRemnant"
                    remnant_dll = remnant_lib / "steamapps/common" / GAME_NAME / "BepInEx/plugins/LargeTerrainEditor.dll"
                    remnant_dll.parent.mkdir(parents=True, exist_ok=True)
                    remnant_dll.write_bytes(b"remnant")
                    with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[remnant_lib, preferred_lib]):
                        with mock.patch.object(sys, "argv", ["editor_plugin.py", "--remove"]):
                            editor_plugin_mod.main()
                    self.assertFalse(legacy_editor_dll.exists(), f"{label}: automatic --remove left plugin active")
                    remnant_dll.unlink()

            # Ambiguous multi-copy --remove across two real game copies MUST require explicit --game with
            # PowerShell single-quoted literal paths runnable from outside the repository checkout, even
            # when directory segments contain legal $ variables and apostrophes.
            outside_cwd = root / "outside_caller_dir"
            outside_cwd.mkdir(exist_ok=True)

            def assert_powershell_command(command_text):
                if os.name != "nt":
                    return
                ps_script = (
                    "$line = $env:PS_CMD_LINE; $errs = $null; "
                    "$ast = [System.Management.Automation.Language.Parser]::ParseInput($line, [ref]$null, [ref]$errs); "
                    "if ($errs.Count -ne 0) { Write-Error ('Parse errors: ' + ($errs -join '; ')); exit 2 }; "
                    "$cmds = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)); "
                    "if ($cmds.Count -ne 1) { Write-Error ('Expected 1 command, got ' + $cmds.Count); exit 3 }; "
                    "$cmds[0].CommandElements | ForEach-Object { "
                    "  [pscustomobject]@{ text = $_.Extent.Text; kind = $_.GetType().Name; "
                    "    quote = $(if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.StringConstantType.ToString() } else { '' }) } "
                    "} | ConvertTo-Json -Compress"
                )
                parsed = subprocess.run(
                    ["powershell.exe", "-NoProfile", "-Command", ps_script],
                    capture_output=True, text=True, check=True, creationflags=NO_WINDOW,
                    env=dict(os.environ, PS_CMD_LINE=command_text),
                )
                elems = json.loads(parsed.stdout)
                self.assertEqual([e["text"] for e in elems[:3]], ["py", "-3", "-B"])
                # Script path (index 3) and --game target (last element) must be literal SingleQuoted strings.
                self.assertEqual(elems[3]["quote"], "SingleQuoted", command_text)
                self.assertEqual(elems[-1]["quote"], "SingleQuoted", command_text)

            editor_dollar_lib = root / "Editor_$lib_O'Connor"
            editor_dollar_game = make_install(editor_dollar_lib)
            legacy_editor_dll = expected_legacy / "BepInEx/plugins/LargeTerrainEditor.dll"
            dollar_editor_dll = editor_dollar_game / "BepInEx/plugins/LargeTerrainEditor.dll"
            legacy_editor_dll.parent.mkdir(parents=True, exist_ok=True)
            legacy_editor_dll.write_bytes(b"dll-a")
            dollar_editor_dll.parent.mkdir(parents=True, exist_ok=True)
            dollar_editor_dll.write_bytes(b"dll-b")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[editor_dollar_lib]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                    mock.patch.object(sys, "stdout", io.StringIO()):
                with mock.patch.object(sys, "argv", ["editor_plugin.py", "--remove"]):
                    with self.assertRaises(ValueError) as cm:
                        editor_plugin_mod.main()
                editor_err = str(cm.exception)
                self.assertIn("Multiple game installations", editor_err)
                self.assertIn(" Run: ", editor_err)
                captured_editor_cmd = editor_err.split(" Run: ", 1)[1].strip()
                expected_editor_script = shared_game.ps_quote(Path(editor_plugin_mod.__file__).resolve())
                self.assertTrue(
                    captured_editor_cmd.startswith(f"py -3 -B {expected_editor_script} --remove --game "),
                    captured_editor_cmd,
                )
                assert_powershell_command(captured_editor_cmd)
                if os.name == "nt":
                    exec_ed = subprocess.run(
                        ["powershell.exe", "-NoProfile", "-Command", "$lib = 'WRONG'; " + captured_editor_cmd + "; exit $LASTEXITCODE"],
                        cwd=outside_cwd, capture_output=True, text=True, timeout=30,
                        creationflags=NO_WINDOW,
                    )
                    self.assertEqual(exec_ed.returncode, 0, exec_ed.stdout + "\n" + exec_ed.stderr)
                    self.assertFalse(dollar_editor_dll.exists(), "Captured editor --remove command failed in PowerShell with $ and '")
                    self.assertTrue(legacy_editor_dll.is_file())
                    legacy_editor_dll.unlink()
                else:
                    with mock.patch.object(sys, "argv", ["editor_plugin.py", "--remove", "--game", str(expected_legacy)]):
                        editor_plugin_mod.main()
                    self.assertFalse(legacy_editor_dll.exists())
                    self.assertTrue(dollar_editor_dll.is_file())
                    dollar_editor_dll.unlink()

            # Also verify a script path AND game path containing $, ASCII ', and typographic apostrophes
            # (U+2018, U+2019, U+201A, U+201B) execute literally in PowerShell from outside_cwd.
            if os.name == "nt":
                for qch in ("'", "\u2018", "\u2019", "\u201a", "\u201b"):
                    sample = f"C:\\tmp\\a{qch}b\\$var"
                    quoted = shared_game.ps_quote(sample)
                    ps_check = (
                        "$var = 'WRONG'; $errs = $null; "
                        "$null = [System.Management.Automation.Language.Parser]::ParseInput('echo ' + $env:Q, [ref]$null, [ref]$errs); "
                        "if ($errs.Count -ne 0) { exit 2 }; "
                        "$val = Invoke-Expression $env:Q; "
                        "if ($val -ne $env:RAW) { Write-Error ($val + ' != ' + $env:RAW); exit 3 }"
                    )
                    chk = subprocess.run(
                        ["powershell.exe", "-NoProfile", "-Command", ps_check],
                        capture_output=True, text=True, timeout=15, creationflags=NO_WINDOW,
                        env=dict(os.environ, Q=quoted, RAW=sample),
                    )
                    self.assertEqual(chk.returncode, 0, f"U+{ord(qch):04X}: {chk.stderr}")

                typo_lib = root / "Lib_$lib_\u2018Curly\u2019_O'Connor"
                typo_game = make_install(typo_lib)
                dollar_script_dir = root / "Script_$seg_\u2018Curly\u2019_O'Connor"
                dollar_script_dir.mkdir(exist_ok=True)
                dollar_script = dollar_script_dir / "probe_hint.py"
                dollar_script.write_text(
                    "import argparse, sys\n"
                    "sys.stdout.reconfigure(encoding='utf-8')\n"
                    "p = argparse.ArgumentParser()\n"
                    "p.add_argument('--remove', action='store_true')\n"
                    "p.add_argument('--game', required=True)\n"
                    "a = p.parse_args()\n"
                    "print('REACHED=' + a.game)\n",
                    encoding="utf-8",
                )
                marker_a = typo_game / "BepInEx/plugins/ProbeDollar.dll"
                marker_b = expected_legacy / "BepInEx/plugins/ProbeDollar.dll"
                marker_a.parent.mkdir(parents=True, exist_ok=True)
                marker_b.parent.mkdir(parents=True, exist_ok=True)
                marker_a.write_bytes(b"a")
                marker_b.write_bytes(b"b")
                try:
                    with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[typo_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                        with self.assertRaises(ValueError) as cm_ds:
                            shared_game.find_installed_game(
                                ("BepInEx/plugins/ProbeDollar.dll",),
                                command_hint=f"py -3 -B {shared_game.ps_quote(dollar_script.resolve())} --remove",
                            )
                    captured_ds_cmd = str(cm_ds.exception).split(" Run: ", 1)[1].strip()
                    assert_powershell_command(captured_ds_cmd)
                    exec_ds = subprocess.run(
                        ["powershell.exe", "-NoProfile", "-Command",
                         "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); "
                         "$seg = 'WRONG'; $lib = 'WRONG'; " + captured_ds_cmd + "; exit $LASTEXITCODE"],
                        cwd=outside_cwd, capture_output=True, text=True, encoding="utf-8", timeout=30,
                        creationflags=NO_WINDOW,
                    )
                    self.assertEqual(exec_ds.returncode, 0, exec_ds.stdout + "\n" + exec_ds.stderr)
                    self.assertEqual(exec_ds.stdout.strip(), "REACHED=" + str(typo_game))
                finally:
                    marker_a.unlink(missing_ok=True)
                    marker_b.unlink(missing_ok=True)

            # Real Captain install / remove park behavior (NO stubbing of setup.remove), empty-dir / remnant
            # filtering, multi-copy disambiguation, AND shipped Remove Captain Duel.cmd argument forwarding.
            modloader_dir = str(ROOT / "ModLoader")
            added_ml = modloader_dir not in sys.path
            if added_ml:
                sys.path.insert(0, modloader_dir)
            try:
                import app as loader_app
                import lobby_sync as loader_lobby_sync
                import manager as loader_manager
                from packages import frontier_lords

                missing_sw = root / "MissingSteamworksForSetupMain"
                partial_sw_game = make_install(missing_sw, omit_managed=("com.rlabrecque.steamworks.net",))
                setup_profile_home = root / "setup_userprofile"
                setup_profile_home.mkdir()
                fl_mod = frontier_lords(ROOT / "CustomLords")

                # Single source of truth between CLI setup, package manifest, Mod Loader manager, and lobby_sync.
                self.assertEqual(loader_manager.STORE, captain_setup.LOADER_STORE)
                self.assertEqual(loader_manager.LOBBY_SESSION_FILE, captain_setup.LOBBY_SESSION_FILE)
                self.assertEqual(loader_lobby_sync.SYNC, loader_manager.LOBBY_SESSION_FILE.parent)
                self.assertEqual(loader_manager.FRONTIER_MARKER_FILES, captain_setup.FRONTIER_MARKER_FILES)
                self.assertEqual(fl_mod.units[-1].owner, captain_setup.CAPTAIN_OWNER)
                self.assertEqual(fl_mod.units[-1].name, captain_setup.PLUGIN.as_posix())

                def stub_real_frontier_build(data, files, stage):
                    self.assertTrue((data / "Managed/com.rlabrecque.steamworks.net.dll").is_file())
                    for fname in captain_setup.PLUGIN_FILES:
                        files["game", (captain_setup.PLUGIN / fname).as_posix()] = b"built-245"

                with mock.patch.dict(os.environ, {"USERPROFILE": str(setup_profile_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[missing_sw]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                        mock.patch.object(loader_manager, "require_closed"), \
                        mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash), \
                        mock.patch.object(loader_manager.captain, "build", side_effect=stub_real_frontier_build), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    # 1. Install picks expected_legacy and creates real active CaptainDuel plugin files.
                    with mock.patch.object(sys, "argv", ["setup.py"]):
                        captain_setup.main()
                    active_legacy_plugin = expected_legacy / captain_setup.PLUGIN
                    self.assertTrue((active_legacy_plugin / "CaptainDuel.dll").is_file())
                    self.assertFalse((partial_sw_game / captain_setup.PLUGIN).exists())

                    # 2. Empty leftover CaptainDuel dir on preferred copy + remnant file in an uninstalled game dir
                    #    MUST NOT make removal ambiguous — real setup.remove parks expected_legacy's plugin!
                    (partial_sw_game / captain_setup.PLUGIN).mkdir(parents=True, exist_ok=True)
                    remnant_cap_lib = root / "RemovedCaptainGame"
                    remnant_cap_dll = remnant_cap_lib / "steamapps/common" / GAME_NAME / captain_setup.PLUGIN / "CaptainDuel.dll"
                    remnant_cap_dll.parent.mkdir(parents=True, exist_ok=True)
                    remnant_cap_dll.write_bytes(b"remnant")
                    with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[remnant_cap_lib, missing_sw]):
                        with mock.patch.object(sys, "argv", ["setup.py", "--remove"]):
                            captain_setup.main()
                    self.assertFalse(active_legacy_plugin.exists())
                    parked_legacy = expected_legacy / loader_manager.STORE / "disabled/captain" / captain_setup.PLUGIN
                    self.assertTrue((parked_legacy / "CaptainDuel.dll").is_file(), "Real remove must park plugin files")
                    (partial_sw_game / captain_setup.PLUGIN).rmdir()
                    remnant_cap_dll.unlink()

                    # 3. Re-enable restores the parked copy; having real active plugin files in TWO valid games
                    #    (including a library path containing $ and ') exits with a PowerShell single-quoted command
                    #    that executes literally in PowerShell from outside_cwd, and shipped Remove Captain Duel.cmd
                    #    also forwards --game from outside_cwd!
                    with mock.patch.object(sys, "argv", ["setup.py"]):
                        captain_setup.main()
                    self.assertTrue((active_legacy_plugin / "CaptainDuel.dll").is_file())
                    setup_dollar_lib = root / "Setup_$lib_O'Connor"
                    setup_dollar_game = make_install(setup_dollar_lib, omit_managed=("com.rlabrecque.steamworks.net",))
                    (setup_dollar_game / captain_setup.PLUGIN).mkdir(parents=True, exist_ok=True)
                    for fname in captain_setup.PLUGIN_FILES:
                        (setup_dollar_game / captain_setup.PLUGIN / fname).write_bytes(b"other-active")
                    expected_setup_script = shared_game.ps_quote(Path(captain_setup.__file__).resolve())
                    with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[setup_dollar_lib]):
                        # Check install ambiguity command hint too.
                        with mock.patch.object(sys, "argv", ["setup.py"]):
                            with self.assertRaises(SystemExit) as cm_inst:
                                captain_setup.main()
                        inst_err = str(cm_inst.exception)
                        self.assertIn(" Run: ", inst_err)
                        captured_setup_inst_cmd = inst_err.split(" Run: ", 1)[1].strip()
                        self.assertTrue(
                            captured_setup_inst_cmd.startswith(f"py -3 -B {expected_setup_script} --game "),
                            captured_setup_inst_cmd,
                        )
                        assert_powershell_command(captured_setup_inst_cmd)

                        # Check --remove ambiguity command hint and EXECUTE it verbatim in PowerShell from outside_cwd!
                        with mock.patch.object(sys, "argv", ["setup.py", "--remove"]):
                            with self.assertRaises(SystemExit) as cm:
                                captain_setup.main()
                        rem_err = str(cm.exception)
                        self.assertIn("Multiple game installations", rem_err)
                        self.assertIn(" Run: ", rem_err)
                        captured_setup_rem_cmd = rem_err.split(" Run: ", 1)[1].strip()
                        self.assertTrue(
                            captured_setup_rem_cmd.startswith(f"py -3 -B {expected_setup_script} --remove --game "),
                            captured_setup_rem_cmd,
                        )
                        assert_powershell_command(captured_setup_rem_cmd)

                    if os.name == "nt":
                        cmd_env = dict(os.environ, USERPROFILE=str(setup_profile_home))
                        exec_rem = subprocess.run(
                            ["powershell.exe", "-NoProfile", "-Command",
                             "$lib = 'WRONG'; " + captured_setup_rem_cmd + "; exit $LASTEXITCODE"],
                            cwd=outside_cwd, capture_output=True, text=True, env=cmd_env, timeout=30,
                            creationflags=NO_WINDOW,
                        )
                        self.assertEqual(exec_rem.returncode, 0, exec_rem.stdout + "\n" + exec_rem.stderr)
                        self.assertFalse((setup_dollar_game / captain_setup.PLUGIN).exists(), "Captured setup --remove command failed in PowerShell with $ and '")
                        self.assertTrue(
                            (setup_dollar_game / captain_setup.parked_unit_path(captain_setup.CAPTAIN_OWNER, captain_setup.PLUGIN) / "CaptainDuel.dll").is_file()
                        )
                        cmd_line = f'cmd.exe /d /s /c ""{ROOT / "Remove Captain Duel.cmd"}" --game "{expected_legacy}""'
                        cmd_res = subprocess.run(
                            cmd_line,
                            cwd=outside_cwd, input="\r\n", text=True, capture_output=True, env=cmd_env, timeout=30,
                            creationflags=NO_WINDOW,
                        )
                        self.assertEqual(cmd_res.returncode, 0, cmd_res.stdout + "\n" + cmd_res.stderr)
                        self.assertFalse(active_legacy_plugin.exists(), "Remove Captain Duel.cmd did not forward --game from outside cwd")
                        self.assertTrue((parked_legacy / "CaptainDuel.dll").is_file())
                    else:
                        with mock.patch.object(sys, "argv", ["setup.py", "--remove", "--game", str(expected_legacy)]):
                            captain_setup.main()
                    for p_clean in (setup_dollar_game / captain_setup.PLUGIN, setup_dollar_game / loader_manager.STORE):
                        if p_clean.is_dir():
                            shutil_mod.rmtree(p_clean)
                    shutil_mod.rmtree(expected_legacy / loader_manager.STORE)
                    for rel in ("winhttp.dll", "doorstop_config.ini", "BepInEx/core", "BepInEx/plugins"):
                        p = expected_legacy / rel
                        if p.is_dir():
                            shutil_mod.rmtree(p)
                        elif p.is_file():
                            p.unlink()
                    for core_name in editor_plugin_mod.CORE_REFS:
                        cf = expected_legacy / "BepInEx/core" / core_name
                        cf.parent.mkdir(parents=True, exist_ok=True)
                        cf.write_bytes(b"core-dll")

                # Verify documented Mod Loader entry point (ModLoader/app.py:main -> LibraryWindow -> Installation)
                # for: (a) two complete copies where F: already holds Frontier 2.4.4 (auto-selects F: & upgrades it!),
                # (b) two complete copies BOTH holding Frontier (asks user to select game before Enable/Update!),
                # (c) fresh enable Steam dependency fallback when preferred copy lacks Steamworks, and
                # (d) native SHA256 fingerprint preservation on a complete preferred copy with unsupported hash.
                captured_windows = []
                class CaptureServer:
                    url = "http://127.0.0.1:0"
                    server_port = 0
                    attestation_url = None
                    def __init__(self, window):
                        self.loader_pid = os.getpid()
                        self.loader_creation_time = 0
                        captured_windows.append(window)
                    def __enter__(self):
                        return self
                    def __exit__(self, exc_type, exc, tb):
                        return False
                    def set_automation_session(self, session):
                        self.automation_session = session
                    def serve_window(self):
                        pass

                # (a) Two COMPLETE copies: preferred registry copy is clean; F: holds Frontier 2.4.4.
                clean_reg_lib = root / "CompleteCleanRegistrySteam"
                clean_reg_game = make_install(clean_reg_lib)
                f_old_lib = root / "CompleteLegacyWith244"
                f_old_game = make_install(f_old_lib)
                shared_prof_home = root / "shared_ml_home"
                shared_prof = shared_prof_home / "AppData/LocalLow/Firefly Studios" / GAME_NAME
                for index, unit in enumerate(fl_mod.units):
                    if unit.area != "lords":
                        continue
                    lord_dir = shared_prof / "CustomLords" / unit.name
                    lord_dir.mkdir(parents=True, exist_ok=True)
                    for fname in unit.files:
                        shutil_mod.copyfile(fl_mod.roster[index] / fname, lord_dir / fname)
                f_old_plugin = f_old_game / captain_setup.PLUGIN
                f_old_plugin.mkdir(parents=True, exist_ok=True)
                for fname in captain_setup.PLUGIN_FILES:
                    (f_old_plugin / fname).write_bytes(b"old-244-" + fname.encode())
                # Empty leftover CaptainDuel dir in clean_reg_game must NOT confuse auto-detection.
                (clean_reg_game / captain_setup.PLUGIN).mkdir(parents=True, exist_ok=True)

                captured_windows.clear()
                with mock.patch.dict(os.environ, {"USERPROFILE": str(shared_prof_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_old_lib), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                self.assertEqual(len(captured_windows), 1)
                win = captured_windows[0]
                self.assertEqual(win.install.game, f_old_game.resolve())
                self.assertIsNone(win.selection_issue)
                new_ver = tuple(map(int, captain_setup.PLUGIN_VERSION.split(".")))
                with mock.patch.object(loader_manager, "require_closed"), \
                        mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash), \
                        mock.patch.object(loader_manager, "file_version",
                                          side_effect=lambda p: new_ver if p.read_bytes() == b"built-245" else (2, 4, 4, 0)), \
                        mock.patch.object(loader_manager.captain, "build", side_effect=stub_real_frontier_build):
                    st = win.state()
                    self.assertTrue(st["valid"])
                    fl_entry = next(m for m in st["mods"] if m["key"] == "frontier-lords")
                    self.assertEqual(fl_entry["status"], "Update available")
                    self.assertEqual(fl_entry["action"], "enable")
                    win.action({"action": "enable", "key": "frontier-lords"})
                    self.assertEqual((f_old_plugin / "CaptainDuel.dll").read_bytes(), b"built-245")
                    self.assertFalse((clean_reg_game / captain_setup.PLUGIN / "CaptainDuel.dll").exists())
                    self.assertEqual(win.install.status(fl_mod), "Enabled")

                # (a2) Two COMPLETE copies: preferred registry copy is clean; F: holds ONLY a parked 2.4.4 controller
                #      (no active plugin files anywhere). Cold restart MUST select F: and upgrade F:, not clean_reg_game!
                f_parked_lib = root / "CompleteLegacyParkedOnly244"
                f_parked_game = make_install(f_parked_lib)
                parked_only_dir = f_parked_game / captain_setup.parked_unit_path(captain_setup.CAPTAIN_OWNER, captain_setup.PLUGIN)
                parked_only_dir.mkdir(parents=True, exist_ok=True)
                for fname in captain_setup.PLUGIN_FILES:
                    (parked_only_dir / fname).write_bytes(b"parked-244-" + fname.encode())
                parked_prof_home = root / "parked_ml_home"
                parked_prof = parked_prof_home / "AppData/LocalLow/Firefly Studios" / GAME_NAME
                for index, unit in enumerate(fl_mod.units):
                    if unit.area != "lords":
                        continue
                    lord_parked = parked_prof / captain_setup.parked_unit_path(unit.owner or fl_mod.key, unit.name)
                    lord_parked.mkdir(parents=True, exist_ok=True)
                    for fname in unit.files:
                        shutil_mod.copyfile(fl_mod.roster[index] / fname, lord_parked / fname)

                captured_windows.clear()
                with mock.patch.dict(os.environ, {"USERPROFILE": str(parked_prof_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_parked_lib), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                parked_win = captured_windows[0]
                self.assertEqual(parked_win.install.game, f_parked_game.resolve())
                self.assertIsNone(parked_win.selection_issue)
                with mock.patch.object(loader_manager, "require_closed"), \
                        mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash), \
                        mock.patch.object(loader_manager, "file_version",
                                          side_effect=lambda p: new_ver if p.read_bytes() == b"built-245" else (2, 4, 4, 0)), \
                        mock.patch.object(loader_manager.captain, "build", side_effect=stub_real_frontier_build):
                    pst = parked_win.state()
                    self.assertTrue(pst["valid"])
                    fl_parked = next(m for m in pst["mods"] if m["key"] == "frontier-lords")
                    self.assertEqual(fl_parked["status"], "Update available")
                    parked_win.action({"action": "enable", "key": "frontier-lords"})
                    self.assertEqual((f_parked_game / captain_setup.PLUGIN / "CaptainDuel.dll").read_bytes(), b"built-245")
                    self.assertFalse((clean_reg_game / captain_setup.PLUGIN / "CaptainDuel.dll").exists())

                # (a3) Cold restart with an INTERRUPTED LOBBY SYNC on secondary F: while preferred registry copy is clean:
                #      F:'s original Frontier controller is backed up inside lobby/sessions/<token>/before/CaptainDuel
                #      and active/disabled Frontier plugin files are absent. Startup MUST select F:, show canRestore=True,
                #      block mod changes (both in Mod Loader and setup.py), and restore original Frontier files cleanly!
                f_lobby_lib = root / "CompleteLegacyLobbyInterrupted"
                f_lobby_game = make_install(f_lobby_lib)
                lobby_prof_home = root / "lobby_ml_home"
                lobby_prof = lobby_prof_home / "AppData/LocalLow/Firefly Studios" / GAME_NAME
                f_lobby_plugin = f_lobby_game / captain_setup.PLUGIN
                f_lobby_plugin.mkdir(parents=True, exist_ok=True)
                for fname in captain_setup.PLUGIN_FILES:
                    (f_lobby_plugin / fname).write_bytes(b"orig-frontier-" + fname.encode())
                edited_lord_file = lobby_prof / "CustomLords/The Copper Rider/The Copper Rider.lordjson"
                edited_lord_file.parent.mkdir(parents=True, exist_ok=True)
                edited_lord_file.write_bytes(b"player-edited-copper-rider")

                host_lib = root / "RemoteLobbyHost"
                host_game = make_install(host_lib)
                host_prof = root / "RemoteLobbyHostProfile"
                (host_game / "BepInEx/plugins/HostOnly.dll").parent.mkdir(parents=True, exist_ok=True)
                (host_game / "BepInEx/plugins/HostOnly.dll").write_bytes(b"host-plugin")
                (host_prof / "CustomLords/Host Lord/Host Lord.lordjson").parent.mkdir(parents=True, exist_ok=True)
                (host_prof / "CustomLords/Host Lord/Host Lord.lordjson").write_bytes(b"host-lord")

                host_install = loader_manager.Installation(host_game, host_prof)
                f_lobby_install = loader_manager.Installation(f_lobby_game, lobby_prof)
                lobby_zip = root / "interrupted_lobby.zip"
                with mock.patch.object(loader_lobby_sync, "require_closed"), \
                        mock.patch.object(loader_manager, "require_closed"):
                    sig, _ = loader_lobby_sync.write_pack(host_install, lobby_zip)
                    loader_lobby_sync.apply_pack(f_lobby_install, lobby_zip, sig)
                self.assertFalse(f_lobby_plugin.exists(), "Lobby sync should have parked original CaptainDuel under lobby session")
                self.assertEqual(loader_lobby_sync.session_file(f_lobby_install), (f_lobby_game / loader_manager.LOBBY_SESSION_FILE).resolve())
                self.assertTrue(loader_lobby_sync.session_file(f_lobby_install).is_file())
                self.assertFalse(edited_lord_file.exists())

                captured_windows.clear()
                with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                lobby_win = captured_windows[0]
                self.assertEqual(lobby_win.install.game, f_lobby_game.resolve())
                self.assertIsNone(lobby_win.selection_issue)
                lobby_state = lobby_win.state()
                self.assertTrue(lobby_state["valid"])
                self.assertTrue(lobby_state["canRestore"])

                with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                        mock.patch.object(loader_lobby_sync, "require_closed"), \
                        mock.patch.object(loader_manager, "require_closed"), \
                        mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash):
                    with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                        lobby_win.action({"action": "enable", "key": "frontier-lords"})

                    # Folder switch to clean_reg_game MUST keep Restore available and protect the shared profile!
                    lobby_win.action({"action": "folder", "path": str(clean_reg_game)})
                    self.assertEqual(lobby_win.install.game, clean_reg_game.resolve())
                    switched_state = lobby_win.state()
                    self.assertTrue(switched_state["canRestore"], "Folder switch must keep Restore my mods visible")
                    self.assertTrue(any(str(f_lobby_game.resolve()) in msg for msg in switched_state["issues"]), switched_state["issues"])
                    with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                        lobby_win.action({"action": "enable", "key": "frontier-lords"})
                    with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                        lobby_win.action({"action": "launch"})

                    # Spec #2: Host 1600 through Steam MUST reject inside Release.enable_host's shared-profile
                    # lock BEFORE writing any Maps, CustomLords, or SixKeepsSteam plugin files!
                    import steam_scenarios as loader_scenarios
                    maps_before = sorted(p.relative_to(lobby_prof).as_posix() for p in lobby_prof.rglob("*") if p.is_file())
                    plugins_before = sorted(p.relative_to(clean_reg_game).as_posix() for p in (clean_reg_game / "BepInEx").rglob("*") if p.is_file())
                    with mock.patch.object(loader_scenarios, "NATIVE_SHA256", native_hash):
                        with self.assertRaisesRegex(ValueError, "Restore your lobby session"):
                            lobby_win.action({"action": "play-wide", "key": "six-keeps", "mode": "steam-host"})
                    maps_after = sorted(p.relative_to(lobby_prof).as_posix() for p in lobby_prof.rglob("*") if p.is_file())
                    plugins_after = sorted(p.relative_to(clean_reg_game).as_posix() for p in (clean_reg_game / "BepInEx").rglob("*") if p.is_file())
                    self.assertEqual(maps_after, maps_before, "Rejected Steam host click modified shared profile")
                    self.assertEqual(plugins_after, plugins_before, "Rejected Steam host click modified clean_reg_game")

                    # Spec #4: When closed A owns the pending journal and selected clean copy B is STILL RUNNING,
                    # Restore MUST check running profile consumers and refuse BEFORE moving any shared profile files!
                    def running_only_clean_b(game_arg=None):
                        if game_arg is None or Path(game_arg).resolve() == clean_reg_game.resolve():
                            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")

                    with mock.patch.object(loader_lobby_sync, "require_closed", side_effect=running_only_clean_b):
                        with self.assertRaisesRegex(ValueError, "Close Crusader"):
                            lobby_win.action({"action": "restore"})
                        with self.assertRaisesRegex(ValueError, "Close Crusader"):
                            loader_lobby_sync.restore(f_lobby_install)
                    self.assertTrue(loader_lobby_sync.session_file(f_lobby_install).is_file())
                    self.assertTrue((lobby_prof / "CustomLords/Host Lord/Host Lord.lordjson").is_file())
                    self.assertFalse(edited_lord_file.exists())

                    # Explicit --game <clean_reg_game> in ModLoader/app.py AND setup.py MUST ALSO protect the shared profile!
                    captured_windows.clear()
                    with mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                            mock.patch.object(sys, "argv", ["app.py", "--no-browser", "--game", str(clean_reg_game)]), \
                            mock.patch.object(sys, "stdout", io.StringIO()):
                        loader_app.main()
                    explicit_win = captured_windows[0]
                    self.assertEqual(explicit_win.install.game, clean_reg_game.resolve())
                    self.assertTrue(explicit_win.state()["canRestore"])
                    with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                        explicit_win.action({"action": "enable", "key": "frontier-lords"})
                    for setup_argv in (["setup.py"], ["setup.py", "--game", str(clean_reg_game)], ["setup.py", "--remove", "--game", str(clean_reg_game)]):
                        with mock.patch.object(sys, "argv", setup_argv):
                            with self.assertRaises(SystemExit) as cm_lobby:
                                captain_setup.main()
                        self.assertIn("Restore your own mods", str(cm_lobby.exception), setup_argv)
                    self.assertFalse((clean_reg_game / captain_setup.PLUGIN / "CaptainDuel.dll").exists())

                    # Clicking Restore my mods EVEN AFTER explicit --game <clean_reg_game> restores f_lobby_game cleanly!
                    res_restore = explicit_win.action({"action": "restore"})
                    self.assertIn("restored", res_restore["message"].lower())
                self.assertFalse(loader_lobby_sync.session_file(f_lobby_install).exists())
                self.assertFalse(explicit_win.state()["canRestore"])
                for fname in captain_setup.PLUGIN_FILES:
                    self.assertEqual((f_lobby_plugin / fname).read_bytes(), b"orig-frontier-" + fname.encode())
                self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                self.assertFalse((f_lobby_game / "BepInEx/plugins/HostOnly.dll").exists())

                # (a4) Successive real lobby sessions across Copy A (f_lobby_game) then Copy B (clean_reg_game)
                #      sharing the same profile: apply_pack on B MUST unwind A first so B parks true originals,
                #      never stacking A's temporary lobby lords as B's baseline!
                host2_lib = root / "RemoteLobbyHost2"
                host2_game = make_install(host2_lib)
                host2_prof = root / "RemoteLobbyHost2Profile"
                (host2_game / "BepInEx/plugins/HostTwo.dll").parent.mkdir(parents=True, exist_ok=True)
                (host2_game / "BepInEx/plugins/HostTwo.dll").write_bytes(b"host2-plugin")
                (host2_prof / "CustomLords/Host Lord Two/Host Lord Two.lordjson").parent.mkdir(parents=True, exist_ok=True)
                (host2_prof / "CustomLords/Host Lord Two/Host Lord Two.lordjson").write_bytes(b"host2-lord")
                host2_install = loader_manager.Installation(host2_game, host2_prof)
                lobby2_zip = root / "interrupted_lobby_2.zip"
                reg_orig_plugin = clean_reg_game / "BepInEx/plugins/RegOriginal.dll"
                if (clean_reg_game / captain_setup.PLUGIN).is_dir():
                    (clean_reg_game / captain_setup.PLUGIN).rmdir()
                reg_orig_plugin.parent.mkdir(parents=True, exist_ok=True)
                reg_orig_plugin.write_bytes(b"reg-original-plugin")
                reg_lobby_install = loader_manager.Installation(clean_reg_game, lobby_prof)
                try:
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        sig2, _ = loader_lobby_sync.write_pack(host2_install, lobby2_zip)
                        loader_lobby_sync.apply_pack(f_lobby_install, lobby_zip, sig)
                        self.assertTrue(loader_lobby_sync.session_file(f_lobby_install).is_file())
                        # Applying lobby 2 on clean_reg_game without manual restore unwinds f_lobby_game first!
                        loader_lobby_sync.apply_pack(reg_lobby_install, lobby2_zip, sig2)
                    self.assertFalse(loader_lobby_sync.session_file(f_lobby_install).exists())
                    self.assertTrue(loader_lobby_sync.session_file(reg_lobby_install).is_file())
                    for fname in captain_setup.PLUGIN_FILES:
                        self.assertEqual((f_lobby_plugin / fname).read_bytes(), b"orig-frontier-" + fname.encode())
                    self.assertFalse((lobby_prof / "CustomLords/Host Lord").exists())
                    self.assertTrue((lobby_prof / "CustomLords/Host Lord Two/Host Lord Two.lordjson").is_file())
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(reg_lobby_install)
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertFalse((lobby_prof / "CustomLords/Host Lord Two").exists())

                    # (a5) Spec #1 — Authoritative overlap ordering on O -> P -> edited Q -> O:
                    #      Session A parks original lord O and downloads P (sequence=1). Player edits P to Q.
                    #      Session B parks Q and downloads O (exact same bytes as A's original O!) with sequence=2.
                    #      Content hashing would falsely invert A/B; authoritative order MUST restore B first,
                    #      then A second, leaving original O (NOT edited lobby version Q) active!
                    host_p_lib = root / "HostPackP"
                    host_p_game = make_install(host_p_lib)
                    host_p_prof = root / "HostPackPProfile"
                    (host_p_game / "BepInEx/plugins/HostP.dll").parent.mkdir(parents=True, exist_ok=True)
                    (host_p_game / "BepInEx/plugins/HostP.dll").write_bytes(b"host-p")
                    (host_p_prof / "CustomLords/The Copper Rider/The Copper Rider.lordjson").parent.mkdir(parents=True, exist_ok=True)
                    (host_p_prof / "CustomLords/The Copper Rider/The Copper Rider.lordjson").write_bytes(b"lobby-version-P")

                    host_o_lib = root / "HostPackO"
                    host_o_game = make_install(host_o_lib)
                    host_o_prof = root / "HostPackOProfile"
                    (host_o_game / "BepInEx/plugins/HostO.dll").parent.mkdir(parents=True, exist_ok=True)
                    (host_o_game / "BepInEx/plugins/HostO.dll").write_bytes(b"host-o")
                    (host_o_prof / "CustomLords/The Copper Rider/The Copper Rider.lordjson").parent.mkdir(parents=True, exist_ok=True)
                    (host_o_prof / "CustomLords/The Copper Rider/The Copper Rider.lordjson").write_bytes(b"player-edited-copper-rider")

                    zip_p = root / "pack_p.zip"
                    zip_o = root / "pack_o.zip"
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        sig_p, _ = loader_lobby_sync.write_pack(loader_manager.Installation(host_p_game, host_p_prof), zip_p)
                        sig_o, _ = loader_lobby_sync.write_pack(loader_manager.Installation(host_o_game, host_o_prof), zip_o)
                        # Step 1: A parks O, installs P (sequence=1).
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        self.assertEqual(edited_lord_file.read_bytes(), b"lobby-version-P")
                        # Step 2: Player edits P -> Q in active profile.
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        # Step 3: Simulate stacked Session B (sequence=2) parking Q and installing O.
                        a_session = loader_lobby_sync.session_file(f_lobby_install)
                        saved_a_session = a_session.read_bytes()
                        a_rec = json.loads(saved_a_session)
                        a_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    b_session = loader_lobby_sync.session_file(reg_lobby_install)
                    b_rec = json.loads(b_session.read_bytes())
                    b_rec["sequence"] = a_rec["sequence"] + 1
                    b_rec["created_at_ns"] = a_rec["created_at_ns"] + 1000
                    b_session.write_text(json.dumps(b_rec), encoding="utf-8")
                    a_session.write_bytes(saved_a_session)
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib):
                        ordered_pending = loader_lobby_sync.pending_lobby_games(f_lobby_install)
                        self.assertEqual(ordered_pending, [clean_reg_game.resolve(), f_lobby_game.resolve()])
                        with self.assertRaisesRegex(ValueError, "newer lobby sync session"):
                            loader_lobby_sync.restore_locked(f_lobby_install)
                        captured_windows.clear()
                        with mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                                mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                                mock.patch.object(sys, "stdout", io.StringIO()):
                            loader_app.main()
                        multi_lobby_win = captured_windows[0]
                        self.assertTrue(multi_lobby_win.state()["canRestore"])
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            multi_lobby_win.action({"action": "restore"})
                    self.assertFalse(a_session.exists())
                    self.assertFalse(b_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")
                    for fname in captain_setup.PLUGIN_FILES:
                        self.assertEqual((f_lobby_plugin / fname).read_bytes(), b"orig-frontier-" + fname.encode())

                    # (a5b) Spec #1 — Legacy overlapping journals WITHOUT authoritative order (no sequence / created_at_ns / ledger):
                    #       Restore my mods MUST stop BEFORE modifying any files, keeping BOTH backups and journals intact!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        saved_a_legacy = json.loads(a_session.read_bytes())
                        saved_a_legacy.pop("sequence", None)
                        saved_a_legacy.pop("created_at_ns", None)
                        a_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    saved_b_legacy = json.loads(b_session.read_bytes())
                    saved_b_legacy.pop("sequence", None)
                    saved_b_legacy.pop("created_at_ns", None)
                    a_session.write_text(json.dumps(saved_a_legacy), encoding="utf-8")
                    b_session.write_text(json.dumps(saved_b_legacy), encoding="utf-8")
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)

                    a_before_lord = lobby_prof / loader_lobby_sync.SYNC / "sessions" / saved_a_legacy["token"] / "before/The Copper Rider/The Copper Rider.lordjson"
                    b_before_lord = lobby_prof / loader_lobby_sync.SYNC / "sessions" / saved_b_legacy["token"] / "before/The Copper Rider/The Copper Rider.lordjson"
                    self.assertEqual(a_before_lord.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(b_before_lord.read_bytes(), b"edited-lobby-version-Q")
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib):
                        captured_windows.clear()
                        with mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                                mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                                mock.patch.object(sys, "stdout", io.StringIO()):
                            loader_app.main()
                        ambig_legacy_win = captured_windows[0]
                        self.assertIn("cannot be ordered safely", ambig_legacy_win.selection_issue)
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            with self.assertRaisesRegex(ValueError, "cannot be ordered safely"):
                                ambig_legacy_win.action({"action": "restore"})
                        # Both journals and both backups MUST remain completely untouched!
                        self.assertTrue(a_session.is_file())
                        self.assertTrue(b_session.is_file())
                        self.assertEqual(a_before_lord.read_bytes(), b"player-edited-copper-rider")
                        self.assertEqual(b_before_lord.read_bytes(), b"edited-lobby-version-Q")
                        # Cleanly unwind manually in B -> A order for subsequent subtests.
                        b_session.write_text(json.dumps(dict(saved_b_legacy, sequence=2)), encoding="utf-8")
                        a_session.write_text(json.dumps(dict(saved_a_legacy, sequence=1)), encoding="utf-8")
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            ambig_legacy_win.action({"action": "restore"})
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a6) Spec #3a — Unavailable / disconnected removable drive MUST keep the pending profile
                    #      protected, preserve its ledger entry, report the needed folder, and recover once reconnected!
                    removable_mount = root / "RemovableDriveMounted"
                    removable_offline = root / "RemovableDriveOffline"
                    rem_game = make_install(removable_mount)
                    rem_plugin = rem_game / "BepInEx/plugins/RemOrig.dll"
                    rem_plugin.parent.mkdir(parents=True, exist_ok=True)
                    rem_plugin.write_bytes(b"rem-orig")
                    rem_install = loader_manager.Installation(rem_game, lobby_prof)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(rem_install, lobby_zip, sig)
                    # Unplug removable drive.
                    removable_mount.rename(removable_offline)
                    try:
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"), \
                                mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash):
                            offline_win = loader_app.LibraryWindow(reg_lobby_install)
                            off_state = offline_win.state()
                            self.assertTrue(off_state["canRestore"])
                            self.assertTrue(any(str(rem_game.resolve()) in m for m in off_state["issues"]), off_state["issues"])
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                offline_win.action({"action": "enable", "key": "frontier-lords"})
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                offline_win.action({"action": "launch"})
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                offline_win.action({"action": "restore"})
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                loader_lobby_sync.apply_pack(reg_lobby_install, lobby2_zip, sig2)
                            self.assertTrue(loader_lobby_sync.active_sessions_file(lobby_prof).is_file())
                    finally:
                        if removable_offline.exists() and not removable_mount.exists():
                            removable_offline.rename(removable_mount)
                    # Reconnect drive -> Restore my mods recovers cleanly!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_app.LibraryWindow(reg_lobby_install).action({"action": "restore"})
                    self.assertEqual(rem_plugin.read_bytes(), b"rem-orig")
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertFalse(loader_lobby_sync.active_sessions_file(lobby_prof).exists())

                    # (a7) Spec #3b — Visible legacy journal in a manually selected folder OUTSIDE Steam discovery
                    #      MUST survive a Game folder switch to clean_reg_game and keep the profile protected!
                    manual_outside_root = root / "ManualOutsideSteam"
                    manual_game = make_install(manual_outside_root)
                    manual_plugin = manual_game / "BepInEx/plugins/ManualOrig.dll"
                    manual_plugin.parent.mkdir(parents=True, exist_ok=True)
                    manual_plugin.write_bytes(b"manual-orig")
                    manual_install = loader_manager.Installation(manual_game, lobby_prof)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(manual_install, lobby_zip, sig)
                    # Convert to legacy journal (strip sequence/created_at_ns and delete active-sessions.json).
                    m_sess = loader_lobby_sync.session_file(manual_install)
                    m_rec = json.loads(m_sess.read_bytes())
                    m_rec.pop("sequence", None)
                    m_rec.pop("created_at_ns", None)
                    m_sess.write_text(json.dumps(m_rec), encoding="utf-8")
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash):
                        # Open Mod Loader on manual_game, then switch Game folder to clean_reg_game.
                        manual_win = loader_app.LibraryWindow(manual_install)
                        manual_win.action({"action": "folder", "path": str(clean_reg_game)})
                        sw_state = manual_win.state()
                        self.assertTrue(sw_state["canRestore"], "Switching away from manual legacy journal lost Restore")
                        self.assertTrue(any(str(manual_game.resolve()) in m for m in sw_state["issues"]), sw_state["issues"])
                        with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                            manual_win.action({"action": "enable", "key": "frontier-lords"})
                        manual_win.action({"action": "restore"})
                    self.assertFalse(m_sess.exists())
                    self.assertEqual(manual_plugin.read_bytes(), b"manual-orig")
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a8) Mixed-format overlapping journals: older A (seq=1, T1) + newer legacy B (seq=None, T2 > T1).
                    #      Validation and sorting MUST use the SAME authority (restoring B first, then A -> original O!).
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        saved_a_mixed = json.loads(a_session.read_bytes())
                        a_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    saved_b_mixed = json.loads(b_session.read_bytes())
                    saved_a_mixed["sequence"] = 1
                    saved_a_mixed["created_at_ns"] = 1_700_000_000_000_000_000
                    saved_b_mixed.pop("sequence", None)
                    saved_b_mixed["created_at_ns"] = saved_a_mixed["created_at_ns"] + 50_000
                    a_session.write_text(json.dumps(saved_a_mixed), encoding="utf-8")
                    b_session.write_text(json.dumps(saved_b_mixed), encoding="utf-8")
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib):
                        mixed_state = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                        self.assertIsNone(mixed_state.ambiguous_order)
                        self.assertEqual(mixed_state.unresolved, [])
                        self.assertEqual(mixed_state.available, [clean_reg_game.resolve(), f_lobby_game.resolve()])
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            loader_app.LibraryWindow(f_lobby_install).action({"action": "restore"})
                    self.assertFalse(a_session.exists())
                    self.assertFalse(b_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")

                    # Mixed 3-journal clock-skew cycle (A: seq=1 T=1000, B: seq=2 T=500, C: seq=None T=750) MUST stop safely!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        cyc_a = json.loads(a_session.read_bytes())
                        a_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                        cyc_b = json.loads(b_session.read_bytes())
                        b_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(manual_install, zip_p, sig_p)
                        cyc_c = json.loads(m_sess.read_bytes())
                    cyc_a["sequence"], cyc_a["created_at_ns"] = 1, 1000
                    cyc_b["sequence"], cyc_b["created_at_ns"] = 2, 500
                    cyc_c.pop("sequence", None)
                    cyc_c["created_at_ns"] = 750
                    a_session.write_text(json.dumps(cyc_a), encoding="utf-8")
                    b_session.write_text(json.dumps(cyc_b), encoding="utf-8")
                    m_sess.write_text(json.dumps(cyc_c), encoding="utf-8")
                    loader_lobby_sync.active_sessions_file(lobby_prof).write_text(
                        json.dumps({
                            "next_sequence": 3,
                            "sessions": [
                                {"game": str(f_lobby_game.resolve()), "token": cyc_a["token"], "sequence": 1},
                                {"game": str(clean_reg_game.resolve()), "token": cyc_b["token"], "sequence": 2},
                                {"game": str(manual_game.resolve()), "token": cyc_c["token"], "sequence": None},
                            ],
                        }),
                        encoding="utf-8",
                    )
                    cyc_state = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                    self.assertIsNotNone(cyc_state.ambiguous_order)
                    self.assertIn("cannot be ordered safely", cyc_state.ambiguous_order)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        with self.assertRaisesRegex(ValueError, "cannot be ordered safely"):
                            loader_lobby_sync.restore(f_lobby_install)
                    self.assertTrue(a_session.is_file() and b_session.is_file() and m_sess.is_file())
                    # Unwind cleanly in true creation order C -> B -> A.
                    cyc_c["sequence"] = 3
                    m_sess.write_text(json.dumps(cyc_c), encoding="utf-8")
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore_locked(manual_install)
                        loader_lobby_sync.restore_locked(reg_lobby_install)
                        loader_lobby_sync.restore_locked(f_lobby_install)
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a9) Spec #2 — Automatic restoration (lobby_helper.main()) MUST check all shared-profile consumers
                    #      before restoring AND retain exact-session matching; Installation.launch() MUST hold
                    #      exclusive(profile) continuously across prepare_locked -> subprocess.Popen.
                    import lobby_helper as loader_lobby_helper
                    import packages as loader_packages
                    helper_dir = f_lobby_game / loader_lobby_sync.SYNC
                    helper_dir.mkdir(parents=True, exist_ok=True)
                    helper_zip = helper_dir / ("b" * 32 + ".zip")
                    shutil.copyfile(lobby_zip, helper_zip)
                    helper_args = types.SimpleNamespace(
                        game=f_lobby_game, file=helper_zip.name, hash=sig, lobby=987654321, pid=400
                    )
                    clean_b_open = [False]

                    def helper_closed_check(game_arg=None):
                        if clean_b_open[0] and (game_arg is None or Path(game_arg).resolve() == clean_reg_game.resolve()):
                            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")

                    def helper_wait(pid_arg, _timeout):
                        if pid_arg == 401:
                            # Synced copy A exited, while clean copy B sharing lobby_prof is STILL RUNNING!
                            clean_b_open[0] = True

                    def helper_start(uri):
                        self.assertEqual(uri, "steam://rungameid/3024040")
                        tok = (helper_dir / "rejoin-session.txt").read_text(encoding="utf-8").strip()
                        (helper_dir / "rejoin.txt").unlink(missing_ok=True)
                        (helper_dir / "rejoin-session.txt").unlink(missing_ok=True)
                        (helper_dir / "rejoin-process.txt").write_text(f"987654321 401 {tok}", encoding="utf-8")

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game", side_effect=helper_wait), \
                            mock.patch.object(loader_lobby_helper, "require_closed", side_effect=helper_closed_check), \
                            mock.patch.object(loader_lobby_helper, "prepare", side_effect=loader_lobby_sync.snapshot), \
                            mock.patch("os.startfile", side_effect=helper_start):
                        with self.assertRaisesRegex(ValueError, "Close Crusader"):
                            loader_lobby_helper.main()
                    # Automatic restore MUST have stopped BEFORE moving any files!
                    self.assertTrue(a_session.is_file())
                    self.assertTrue((lobby_prof / "CustomLords/Host Lord/Host Lord.lordjson").is_file())
                    self.assertFalse(edited_lord_file.exists())
                    # Exact-session check: stale helper bytes return False cleanly without touching active session.
                    self.assertFalse(
                        loader_lobby_sync.restore_matching_session(
                            f_lobby_install, b"stale-session-bytes", check_closed=helper_closed_check
                        )
                    )
                    self.assertTrue(a_session.is_file())
                    # Once copy B closes, exact matching session restores cleanly.
                    clean_b_open[0] = False
                    self.assertTrue(
                        loader_lobby_sync.restore_matching_session(
                            f_lobby_install, a_session.read_bytes(), check_closed=helper_closed_check
                        )
                    )
                    self.assertFalse(a_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # Prepare-to-launch serialization: exclusive(profile) MUST stay held across prepare_locked -> Popen!
                    handoff_events = []
                    frontier_mod_obj = next(m for m in loader_packages.library()[0] if m.key == "frontier-lords")

                    def spy_prepare_locked(inst, *, check_closed=None):
                        handoff_events.append(("prepare", inst.game))
                        with self.assertRaisesRegex(ValueError, "Another mod operation"):
                            with loader_manager.exclusive(inst.profile):
                                pass

                    def spy_popen(cmd, cwd=None):
                        handoff_events.append(("popen", Path(cmd[0]).name))
                        # Concurrent profile transactions MUST be blocked by exclusive(profile) right at Popen!
                        with self.assertRaisesRegex(ValueError, "Another mod operation"):
                            reg_lobby_install.change(frontier_mod_obj, True)
                        with self.assertRaisesRegex(ValueError, "Another mod operation"):
                            loader_lobby_sync.restore(reg_lobby_install)
                        return types.SimpleNamespace(pid=9999)

                    with mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "prepare_locked", side_effect=spy_prepare_locked), \
                            mock.patch.object(loader_manager.subprocess, "Popen", side_effect=spy_popen):
                        f_lobby_install.launch()
                    self.assertEqual(handoff_events, [("prepare", f_lobby_game.resolve()), ("popen", shared_game.GAME_NAME + ".exe")])
                    # Mutex MUST be released after launch() returns.
                    with loader_manager.exclusive(lobby_prof):
                        pass

                    # (a10) Spec #3 — Drive disappearing BETWEEN discovery and restore_locked MUST NOT clear its
                    #       ledger entry or continue into an older journal (in both restore() and apply_pack()).
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        saved_a_mid = a_session.read_bytes()
                        a_rec_mid = json.loads(saved_a_mid)
                        a_session.unlink()
                        loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(rem_install, zip_o, sig_o)
                    rem_sess = loader_lobby_sync.session_file(rem_install)
                    rem_rec_mid = json.loads(rem_sess.read_bytes())
                    rem_rec_mid["sequence"] = a_rec_mid["sequence"] + 1
                    rem_rec_mid["created_at_ns"] = a_rec_mid["created_at_ns"] + 1000
                    rem_sess.write_text(json.dumps(rem_rec_mid), encoding="utf-8")
                    a_session.write_bytes(saved_a_mid)
                    loader_lobby_sync.active_sessions_file(lobby_prof).write_text(
                        json.dumps({
                            "next_sequence": rem_rec_mid["sequence"] + 1,
                            "sessions": [
                                {"game": str(f_lobby_game.resolve()), "token": a_rec_mid["token"], "sequence": a_rec_mid["sequence"]},
                                {"game": str(rem_game.resolve()), "token": rem_rec_mid["token"], "sequence": rem_rec_mid["sequence"]},
                            ],
                        }),
                        encoding="utf-8",
                    )
                    orig_restore_locked = loader_lobby_sync.restore_locked

                    def disconnect_on_rem(target_inst, **kw):
                        if target_inst.game.resolve() == rem_game.resolve() and removable_mount.exists():
                            removable_mount.rename(removable_offline)
                        return orig_restore_locked(target_inst, **kw)

                    try:
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"), \
                                mock.patch.object(loader_lobby_sync, "restore_locked", side_effect=disconnect_on_rem):
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                loader_lobby_sync.restore(f_lobby_install)
                        # rem_game MUST remain in active-sessions.json AND older A MUST NOT have been restored!
                        _, ledger_entries, _, ledger_err = loader_lobby_sync._read_ledger(lobby_prof)
                        self.assertIsNone(ledger_err)
                        self.assertTrue(any(Path(e["game"]).resolve() == rem_game.resolve() for e in ledger_entries), ledger_entries)
                        self.assertTrue(a_session.is_file(), "Older session A was restored while newer drive B disappeared!")
                        # Reconnect, then verify the exact same mid-restore disconnect inside apply_pack().
                        removable_offline.rename(removable_mount)
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"), \
                                mock.patch.object(loader_lobby_sync, "restore_locked", side_effect=disconnect_on_rem):
                            with self.assertRaisesRegex(ValueError, "Reconnect or make available"):
                                loader_lobby_sync.apply_pack(reg_lobby_install, lobby2_zip, sig2)
                        _, ledger_entries2, _, ledger_err2 = loader_lobby_sync._read_ledger(lobby_prof)
                        self.assertIsNone(ledger_err2)
                        self.assertTrue(any(Path(e["game"]).resolve() == rem_game.resolve() for e in ledger_entries2), ledger_entries2)
                        self.assertTrue(a_session.is_file())
                        self.assertFalse(b_session.exists())
                    finally:
                        if removable_offline.exists() and not removable_mount.exists():
                            removable_offline.rename(removable_mount)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(rem_plugin.read_bytes(), b"rem-orig")

                    # (a11) Spec #4 — Unreadable/malformed recovery metadata MUST be treated as unresolved and
                    #       stop BEFORE any profile moves (both active-sessions.json and session.json).
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(rem_install, lobby_zip, sig)
                    ledger_file = loader_lobby_sync.active_sessions_file(lobby_prof)
                    saved_valid_ledger = ledger_file.read_bytes()
                    removable_mount.rename(removable_offline)
                    try:
                        for bad_ledger in (b"{corrupt-ledger", b'{"sessions": "not-a-list"}', b"[123]"):
                            ledger_file.write_bytes(bad_ledger)
                            with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                    mock.patch.object(loader_manager, "require_closed"), \
                                    mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash), \
                                    mock.patch.object(loader_scenarios, "NATIVE_SHA256", native_hash):
                                unres_state = loader_lobby_sync.inspect_pending_sessions(reg_lobby_install)
                                self.assertTrue(unres_state.unresolved, bad_ledger)
                                bad_win = loader_app.LibraryWindow(reg_lobby_install)
                                bad_ui = bad_win.state()
                                self.assertTrue(bad_ui["canRestore"])
                                self.assertTrue(any("Lobby recovery ledger" in m for m in bad_ui["issues"]), bad_ui["issues"])
                                with self.assertRaisesRegex(ValueError, "Lobby recovery ledger"):
                                    bad_win.action({"action": "enable", "key": "frontier-lords"})
                                with self.assertRaisesRegex(ValueError, "Lobby recovery ledger"):
                                    bad_win.action({"action": "play-wide", "key": "six-keeps", "mode": "steam-host"})
                                with self.assertRaisesRegex(ValueError, "Lobby recovery ledger"):
                                    bad_win.action({"action": "restore"})
                                with self.assertRaisesRegex(ValueError, "Lobby recovery ledger"):
                                    loader_lobby_sync.apply_pack(reg_lobby_install, lobby2_zip, sig2)
                                # Damaged ledger MUST NOT be overwritten or cleared!
                                self.assertEqual(ledger_file.read_bytes(), bad_ledger)
                        # Directory in place of active-sessions.json MUST ALSO be treated as unresolved!
                        ledger_file.unlink()
                        ledger_file.mkdir()
                        try:
                            with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                    mock.patch.object(loader_manager, "require_closed"):
                                dir_state = loader_lobby_sync.inspect_pending_sessions(reg_lobby_install)
                                self.assertTrue(dir_state.unresolved)
                                with self.assertRaisesRegex(ValueError, "Lobby recovery ledger"):
                                    loader_lobby_sync.restore(reg_lobby_install)
                        finally:
                            if ledger_file.is_dir():
                                ledger_file.rmdir()
                        ledger_file.write_bytes(saved_valid_ledger)
                    finally:
                        if removable_offline.exists() and not removable_mount.exists():
                            removable_offline.rename(removable_mount)
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(reg_lobby_install)
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # Corrupt/malformed newer session.json alongside a valid older journal MUST block restoring A!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        saved_a_u4 = a_session.read_bytes()
                        a_rec_u4 = json.loads(saved_a_u4)
                        a_session.unlink()
                        ledger_file.unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    saved_b_u4 = b_session.read_bytes()
                    b_rec_u4 = json.loads(saved_b_u4)
                    b_rec_u4["sequence"] = a_rec_u4["sequence"] + 1
                    saved_b_u4_valid = json.dumps(b_rec_u4).encode("utf-8")
                    a_session.write_bytes(saved_a_u4)
                    ledger_file.unlink(missing_ok=True)
                    for bad_journal in (b"{damaged-journal", b'{"token": "not-hex", "changes": "bad"}'):
                        b_session.write_bytes(bad_journal)
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            u4_state = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                            self.assertTrue(u4_state.unresolved, bad_journal)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.restore(f_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.restore_locked(f_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.apply_pack(manual_install, lobby2_zip, sig2)
                        # Valid older journal A MUST remain untouched!
                        self.assertTrue(a_session.is_file())
                    # Directory in place of newer session.json MUST ALSO stop restoring valid older A!
                    b_session.unlink()
                    b_session.mkdir()
                    try:
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            dir_j_state = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                            self.assertTrue(dir_j_state.unresolved)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.restore(f_lobby_install)
                        self.assertTrue(a_session.is_file())
                    finally:
                        if b_session.is_dir():
                            b_session.rmdir()
                    b_session.write_bytes(saved_b_u4_valid)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(a_session.exists())
                    self.assertFalse(b_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a12) Spec #1 & Standards — Keep the applied session reserved across delayed Steam
                    #       dispatch until Unity writes a session-bound acknowledgement; exercise the REAL
                    #       prepare_locked production path (NOT patching lobby_helper.prepare with snapshot).
                    rejoin_marker = helper_dir / "rejoin.txt"
                    rejoin_session_marker = helper_dir / "rejoin-session.txt"
                    rejoin_ack_marker = helper_dir / "rejoin-process.txt"
                    launch_res_marker = loader_lobby_sync.launch_reservation_file(f_lobby_game)
                    orig_helper_apply = loader_lobby_helper.apply_pack

                    def fake_bridge_compile(cmd, **_kw):
                        out_arg = next(a for a in cmd if isinstance(a, str) and a.startswith("/out:"))
                        Path(out_arg[len("/out:"):]).write_bytes(b"MZ-test-lobby-sync-bridge")
                        return subprocess.CompletedProcess(cmd, 0)

                    # 12a: Manual Restore removes the overlay right after apply_pack returns and before startup lock.
                    start_calls_12a = []

                    def apply_then_manual_restore(*a, **kw):
                        sess = orig_helper_apply(*a, **kw)
                        loader_lobby_sync.restore(f_lobby_install)
                        return sess

                    shutil.copyfile(lobby_zip, helper_zip)
                    with mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game"), \
                            mock.patch.object(loader_lobby_helper, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_helper, "apply_pack", side_effect=apply_then_manual_restore), \
                            mock.patch.object(loader_lobby_sync.subprocess, "run", side_effect=fake_bridge_compile), \
                            mock.patch("os.startfile", side_effect=lambda u: start_calls_12a.append(u)):
                        with self.assertRaisesRegex(ValueError, "Lobby session changed"):
                            loader_lobby_helper.main()
                    self.assertEqual(start_calls_12a, [], "Helper launched Steam after overlay was manually restored!")
                    self.assertFalse(rejoin_marker.exists())
                    self.assertFalse(rejoin_session_marker.exists())
                    self.assertFalse(launch_res_marker.exists())
                    self.assertFalse(a_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12b: Helper B supersedes Helper A right after Helper A's apply_pack; Helper A's failure rollback
                    #      MUST NOT clobber Helper B's rejoin markers or unwind Helper B's session!
                    start_calls_12b = []
                    helper_b_session = [None]

                    def apply_then_helper_b_supersedes(*a, **kw):
                        sess_a = orig_helper_apply(*a, **kw)
                        helper_b_session[0] = loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                        rejoin_marker.write_text("222222", encoding="utf-8")
                        rejoin_session_marker.write_text(json.loads(helper_b_session[0])["token"], encoding="utf-8")
                        return sess_a

                    shutil.copyfile(lobby_zip, helper_zip)
                    with mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game"), \
                            mock.patch.object(loader_lobby_helper, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_helper, "apply_pack", side_effect=apply_then_helper_b_supersedes), \
                            mock.patch.object(loader_lobby_sync.subprocess, "run", side_effect=fake_bridge_compile), \
                            mock.patch("os.startfile", side_effect=lambda u: start_calls_12b.append(u)):
                        with self.assertRaisesRegex(ValueError, "Lobby session changed"):
                            loader_lobby_helper.main()
                    self.assertEqual(start_calls_12b, [])
                    self.assertEqual(rejoin_marker.read_text(encoding="utf-8"), "222222")
                    self.assertEqual(a_session.read_bytes(), helper_b_session[0])
                    self.assertTrue((lobby_prof / "CustomLords/Host Lord Two/Host Lord Two.lordjson").is_file())
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(rejoin_marker.exists())
                    self.assertFalse(rejoin_session_marker.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12c: REAL prepare_locked branch + delayed Steam dispatch (os.startfile returns BEFORE Unity
                    #      starts!). During the delayed window, BOTH Restore (from either copy) AND Helper B
                    #      supersession MUST be blocked, forged 2-field and wrong-token acks MUST be ignored, and
                    #      only the exact session-bound 3-field ack releases the reservation and completes startup!
                    delayed_12c_token = [None]
                    delayed_12c_ticks = [0]
                    delayed_12c_waits = []
                    bridge_compile_calls = []

                    def spy_bridge_compile(cmd, **_kw):
                        bridge_compile_calls.append(cmd)
                        return fake_bridge_compile(cmd, **_kw)

                    def start_delayed_12c(uri):
                        self.assertEqual(uri, "steam://rungameid/3024040")
                        self.assertEqual(rejoin_marker.read_text(encoding="utf-8"), str(helper_args.lobby))
                        tok = rejoin_session_marker.read_text(encoding="utf-8").strip()
                        self.assertEqual(tok, json.loads(a_session.read_bytes())["token"])
                        delayed_12c_token[0] = tok
                        self.assertTrue(launch_res_marker.is_file())
                        # exclusive(profile) is held right during os.startfile.
                        with self.assertRaisesRegex(ValueError, "Another mod operation"):
                            loader_lobby_sync.restore(f_lobby_install)
                        # Return WITHOUT writing rejoin-process.txt (delayed Steam dispatch!).

                    def sleep_delayed_12c(_sec):
                        delayed_12c_ticks[0] += 1
                        tok = delayed_12c_token[0]
                        if delayed_12c_ticks[0] == 1:
                            # exclusive(profile) has been released, no Crusader process exists yet,
                            # yet the session-bound reservation MUST block Restore and supersession!
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.restore(f_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.restore(reg_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.apply_pack(reg_lobby_install, lobby2_zip, sig2)
                            self.assertEqual(rejoin_marker.read_text(encoding="utf-8"), str(helper_args.lobby))
                            self.assertEqual(rejoin_session_marker.read_text(encoding="utf-8").strip(), tok)
                            # Forged 2-field acknowledgement (no session token) MUST be ignored!
                            rejoin_ack_marker.write_text(f"{helper_args.lobby} 402", encoding="utf-8")
                        elif delayed_12c_ticks[0] == 2:
                            # Reservation MUST STILL be active after unauthenticated 2-field ack.
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.restore(f_lobby_install)
                            # Wrong-token 3-field acknowledgement MUST ALSO be ignored!
                            rejoin_ack_marker.write_text(f"{helper_args.lobby} 402 {'0' * 32}", encoding="utf-8")
                        elif delayed_12c_ticks[0] == 3:
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                            # Delayed Unity ResumeLobbyInvite.Postfix finally fires with the matching token!
                            rejoin_marker.unlink()
                            rejoin_session_marker.unlink()
                            rejoin_ack_marker.write_text(f"{helper_args.lobby} 402 {tok}", encoding="utf-8")
                            # Even AFTER Unity writes the matching 3-field acknowledgement, the reservation MUST
                            # remain active until the helper clears it under exclusive(profile), preventing
                            # Restore or supersession from moving files while Crusader is loading!
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.restore(f_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Steam is still starting Crusader"):
                                loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                            self.assertTrue(a_session.is_file())
                            self.assertTrue(rejoin_ack_marker.is_file())
                            self.assertTrue(launch_res_marker.is_file())
                            self.assertTrue((lobby_prof / "CustomLords/Host Lord/Host Lord.lordjson").is_file())
                        else:
                            raise AssertionError("Helper did not accept delayed session-bound acknowledgement!")

                    def wait_12c(pid_arg, _timeout):
                        delayed_12c_waits.append(pid_arg)
                        if pid_arg == 402:
                            self.assertFalse(launch_res_marker.exists())
                            self.assertTrue(a_session.is_file())

                    shutil.copyfile(lobby_zip, helper_zip)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game", side_effect=wait_12c), \
                            mock.patch.object(loader_lobby_helper, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_sync.subprocess, "run", side_effect=spy_bridge_compile), \
                            mock.patch("os.startfile", side_effect=start_delayed_12c), \
                            mock.patch.object(loader_lobby_helper.time, "sleep", side_effect=sleep_delayed_12c):
                        loader_lobby_helper.main()
                    self.assertEqual(delayed_12c_ticks[0], 3)
                    self.assertEqual(delayed_12c_waits, [400, 402])
                    self.assertTrue(bridge_compile_calls, "Production prepare_locked path was bypassed!")
                    self.assertTrue((f_lobby_game / "BepInEx/plugins" / loader_lobby_sync.BRIDGE).is_file())
                    self.assertTrue((helper_dir / "helper.txt").is_file())
                    self.assertFalse(a_session.exists())
                    self.assertFalse(launch_res_marker.exists())
                    self.assertFalse(rejoin_marker.exists())
                    self.assertFalse(rejoin_session_marker.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12c-race: Acknowledgement published right between the reservation check and the fresh
                    #           process check MUST be caught by the reservation-first ordering with zero moves!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        sess_r = loader_lobby_sync.apply_pack(f_lobby_install, lobby_zip, sig)
                    tok_r = json.loads(sess_r)["token"]
                    orig_req_res = loader_lobby_sync.require_no_active_launch_reservation

                    for op_name in ("restore", "apply_pack"):
                        call_order = []
                        crusader_started = [False]
                        rejoin_ack_marker.unlink(missing_ok=True)
                        rejoin_marker.write_text(str(helper_args.lobby), encoding="utf-8")
                        rejoin_session_marker.write_text(tok_r, encoding="utf-8")

                        def spy_res(*a, **kw):
                            call_order.append("reservation")
                            res = orig_req_res(*a, **kw)
                            # Simulate Unity starting and publishing matching ack right AFTER the reservation
                            # check succeeds and BEFORE the fresh process check runs!
                            rejoin_marker.unlink(missing_ok=True)
                            rejoin_session_marker.unlink(missing_ok=True)
                            rejoin_ack_marker.write_text(f"{helper_args.lobby} 409 {tok_r}", encoding="utf-8")
                            crusader_started[0] = True
                            return res

                        def spy_closed(game_arg=None):
                            call_order.append("process")
                            if crusader_started[0]:
                                raise ValueError("Close Crusader, then try again. The game loads mods at startup.")

                        with mock.patch.object(
                            loader_lobby_sync, "require_no_active_launch_reservation", side_effect=spy_res
                        ), mock.patch.object(loader_lobby_sync, "require_closed", side_effect=spy_closed):
                            with self.assertRaisesRegex(ValueError, "Close Crusader"):
                                if op_name == "restore":
                                    loader_lobby_sync.restore(f_lobby_install)
                                else:
                                    loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                        self.assertEqual(call_order[:2], ["reservation", "process"], op_name)
                        # Zero files moved: journal, ack marker, and active lobby overlay remain intact!
                        self.assertEqual(a_session.read_bytes(), sess_r)
                        self.assertEqual(
                            rejoin_ack_marker.read_text(encoding="utf-8"), f"{helper_args.lobby} 409 {tok_r}"
                        )
                        self.assertTrue((lobby_prof / "CustomLords/Host Lord/Host Lord.lordjson").is_file())
                        self.assertFalse(edited_lord_file.exists())

                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(a_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12d: Supersession AFTER delayed Unity ack and Crusader exit (e.g., player joined Lobby 2
                    #      from inside Crusader): Helper B succeeds cleanly and Helper A leaves B intact!
                    supersede_after_ack_b = [None]
                    ack_12d_done = [False]

                    def sleep_ack_12d(_sec):
                        if not ack_12d_done[0]:
                            ack_12d_done[0] = True
                            tok = rejoin_session_marker.read_text(encoding="utf-8").strip()
                            rejoin_marker.unlink()
                            rejoin_session_marker.unlink()
                            rejoin_ack_marker.write_text(f"{helper_args.lobby} 403 {tok}", encoding="utf-8")

                    def wait_12d(pid_arg, _timeout):
                        if pid_arg == 403:
                            # Crusader exited to switch lobbies; Helper B now supersedes Session A cleanly.
                            supersede_after_ack_b[0] = loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                            rejoin_marker.write_text("333333", encoding="utf-8")
                            rejoin_session_marker.write_text(
                                json.loads(supersede_after_ack_b[0])["token"], encoding="utf-8"
                            )

                    shutil.copyfile(lobby_zip, helper_zip)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game", side_effect=wait_12d), \
                            mock.patch.object(loader_lobby_helper, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_sync.subprocess, "run", side_effect=fake_bridge_compile), \
                            mock.patch("os.startfile"), \
                            mock.patch.object(loader_lobby_helper.time, "sleep", side_effect=sleep_ack_12d):
                        loader_lobby_helper.main()
                    self.assertTrue(ack_12d_done[0])
                    self.assertEqual(rejoin_marker.read_text(encoding="utf-8"), "333333")
                    self.assertEqual(a_session.read_bytes(), supersede_after_ack_b[0])
                    self.assertTrue((lobby_prof / "CustomLords/Host Lord Two/Host Lord Two.lordjson").is_file())
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12e: Startup timeout releases its own reservation and restores baseline; an orphaned
                    #      reservation left by a crashed/expired helper never deadlocks manual Restore.
                    shutil.copyfile(lobby_zip, helper_zip)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch("argparse.ArgumentParser.parse_args", return_value=helper_args), \
                            mock.patch.object(loader_lobby_helper, "Installation", return_value=f_lobby_install), \
                            mock.patch.object(loader_lobby_helper, "wait_for_game"), \
                            mock.patch.object(loader_lobby_helper, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_lobby_sync.subprocess, "run", side_effect=fake_bridge_compile), \
                            mock.patch.object(loader_lobby_helper, "STARTUP_TIMEOUT", 0), \
                            mock.patch("os.startfile"):
                        with self.assertRaisesRegex(ValueError, "Steam did not start"):
                            loader_lobby_helper.main()
                    self.assertFalse(a_session.exists())
                    self.assertFalse(rejoin_marker.exists())
                    self.assertFalse(rejoin_session_marker.exists())
                    self.assertFalse(launch_res_marker.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # Orphaned/expired reservation (crashed helper PID) MUST NOT deadlock Restore.
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        sess_orphan = loader_lobby_sync.apply_pack(f_lobby_install, lobby_zip, sig)
                        tok_orphan = json.loads(sess_orphan)["token"]
                        loader_lobby_sync.reserve_launch_locked(
                            f_lobby_install, tok_orphan, 777, helper_pid=os.getpid(), ttl=-5.0
                        )
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(a_session.exists())
                    self.assertFalse(launch_res_marker.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # 12f: Compile and execute real C# ModLoader/LobbySync.cs ResumeLobbyInvite.TryConsumeRejoin
                    #      when installed Crusader Managed assemblies are available.
                    real_game_for_cs = shared_game.find_game()
                    real_managed = real_game_for_cs / (GAME_NAME + "_Data") / "Managed"
                    if (real_managed / "Assembly-CSharp.dll").is_file():
                        cs_work = root / "lobbysync_cs_verify"
                        cs_work.mkdir()
                        cs_game = cs_work / "game"
                        cs_game.mkdir()
                        for rel_f, payload in loader_manager.runtime_files(cs_game).items():
                            dst = cs_game / rel_f[1]
                            dst.parent.mkdir(parents=True, exist_ok=True)
                            dst.write_bytes(payload)
                        cs_refs = [cs_game / "BepInEx/core" / n for n in ("BepInEx.dll", "0Harmony.dll")]
                        cs_refs += [real_managed / (n + ".dll") for n in (
                            "Assembly-CSharp", "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.IMGUIModule",
                            "com.rlabrecque.steamworks.net", "Noesis.NoesisGUI",
                        )]
                        bridge_dll = cs_work / "CrusaderLobbySync.dll"
                        fw = framework_dir()
                        _run([str(fw / "csc.exe"), "/nologo", "/utf8output", "/target:library", "/out:" + str(bridge_dll)]
                             + ["/r:" + str(r) for r in cs_refs] + [str(ROOT / "ModLoader/LobbySync.cs")])
                        probe_cs = cs_work / "RejoinProbe.cs"
                        probe_cs.write_text(
                            "using System;\n"
                            "using System.IO;\n"
                            "using System.Reflection;\n"
                            "public static class RejoinProbe {\n"
                            "    public static int Main(string[] args) {\n"
                            "        var asm = Assembly.LoadFrom(args[0]);\n"
                            "        var t = asm.GetType(\"ResumeLobbyInvite\", true);\n"
                            "        var m = t.GetMethod(\"TryConsumeRejoin\", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);\n"
                            "        string folder = args[1];\n"
                            "        string tokA = \"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\";\n"
                            "        string tokB = \"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\";\n"
                            "        object[] p;\n"
                            "        // 1. Missing rejoin-session.txt -> rejected, rejoin.txt kept.\n"
                            "        File.WriteAllText(Path.Combine(folder, \"rejoin.txt\"), \"123456\");\n"
                            "        File.WriteAllText(Path.Combine(folder, \"session.json\"), \"{\\\"token\\\":\\\"\" + tokA + \"\\\"}\");\n"
                            "        p = new object[] { folder, (ulong)0 };\n"
                            "        if ((bool)m.Invoke(null, p)) return 10;\n"
                            "        if (File.Exists(Path.Combine(folder, \"rejoin-process.txt\"))) return 11;\n"
                            "        if (!File.Exists(Path.Combine(folder, \"rejoin.txt\"))) return 12;\n"
                            "        // 2. Mismatched session.json token -> rejected, rejoin.txt kept.\n"
                            "        File.WriteAllText(Path.Combine(folder, \"rejoin-session.txt\"), tokA);\n"
                            "        File.WriteAllText(Path.Combine(folder, \"session.json\"), \"{\\\"token\\\":\\\"\" + tokB + \"\\\"}\");\n"
                            "        p = new object[] { folder, (ulong)0 };\n"
                            "        if ((bool)m.Invoke(null, p)) return 20;\n"
                            "        if (File.Exists(Path.Combine(folder, \"rejoin-process.txt\"))) return 21;\n"
                            "        if (!File.Exists(Path.Combine(folder, \"rejoin.txt\"))) return 22;\n"
                            "        // 3. Matching token -> consumed, markers deleted, 3-field ack written.\n"
                            "        File.WriteAllText(Path.Combine(folder, \"session.json\"), \"{\\\"token\\\":\\\"\" + tokA + \"\\\"}\");\n"
                            "        p = new object[] { folder, (ulong)0 };\n"
                            "        if (!(bool)m.Invoke(null, p)) return 30;\n"
                            "        if ((ulong)p[1] != 123456UL) return 31;\n"
                            "        if (File.Exists(Path.Combine(folder, \"rejoin.txt\"))) return 32;\n"
                            "        if (File.Exists(Path.Combine(folder, \"rejoin-session.txt\"))) return 33;\n"
                            "        string[] ack = File.ReadAllText(Path.Combine(folder, \"rejoin-process.txt\")).Trim().Split(' ');\n"
                            "        if (ack.Length != 3 || ack[0] != \"123456\" || ack[2] != tokA) return 34;\n"
                            "        int pid;\n"
                            "        if (!Int32.TryParse(ack[1], out pid) || pid <= 0) return 35;\n"
                            "        return 0;\n"
                            "    }\n"
                            "}\n",
                            encoding="utf-8",
                        )
                        probe_exe = cs_work / "RejoinProbe.exe"
                        _run([str(fw / "csc.exe"), "/nologo", "/utf8output", "/out:" + str(probe_exe), str(probe_cs)])
                        cs_state = cs_work / "lobby_state"
                        cs_state.mkdir()
                        _run([str(probe_exe), str(bridge_dll), str(cs_state)])

                    # (a13) Spec #2 — Journal with valid token/changes/sequence but damaged `units` (null / bad entry)
                    #       MUST fail closed BEFORE moving any files or consuming journals in multi-install recovery!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        saved_a_u2 = a_session.read_bytes()
                        a_rec_u2 = json.loads(saved_a_u2)
                        a_session.unlink()
                        ledger_file.unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    b_rec_u2 = json.loads(b_session.read_bytes())
                    b_rec_u2["sequence"] = a_rec_u2["sequence"] + 1
                    b_rec_u2_valid = json.dumps(b_rec_u2).encode("utf-8")
                    a_session.write_bytes(saved_a_u2)
                    ledger_file.unlink(missing_ok=True)
                    a_before_u2 = lobby_prof / loader_lobby_sync.SYNC / "sessions" / a_rec_u2["token"] / "before/The Copper Rider/The Copper Rider.lordjson"
                    b_before_u2 = lobby_prof / loader_lobby_sync.SYNC / "sessions" / b_rec_u2["token"] / "before/The Copper Rider/The Copper Rider.lordjson"
                    for bad_units in (
                        None,
                        [{"area": "lords", "name": "The Copper Rider", "files": "not-a-dict"}],
                        [{"area": "lords", "name": "../evil", "files": {}}],
                        [{"area": "lords", "name": "The Copper Rider", "files": {}}],
                        [{"area": "plugins", "name": "Solo.dll", "files": {}}],
                        [{"area": "lords", "name": "The Copper Rider", "files": {"": "a" * 64}}],
                        [{"area": "plugins", "name": "FolderPlugin", "files": {"": "a" * 64}}],
                        [{"area": "lords", "name": "The Copper Rider", "files": {"bad.exe": "a" * 64}}],
                        [{"area": "maps", "name": "Six Keeps Crossing 1600.map", "files": {"sub.map": "a" * 64}}],
                    ):
                        bad_rec = dict(b_rec_u2, units=bad_units)
                        b_session.write_text(json.dumps(bad_rec), encoding="utf-8")
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            st_u2 = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                            self.assertTrue(st_u2.unresolved, bad_units)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.restore(f_lobby_install)
                            with self.assertRaisesRegex(ValueError, "Lobby sync journal"):
                                loader_lobby_sync.restore_locked(reg_lobby_install)
                        # ZERO files moved, BOTH journals and BOTH backups remain untouched!
                        self.assertTrue(a_session.is_file())
                        self.assertTrue(b_session.is_file())
                        self.assertFalse(reg_orig_plugin.exists())
                        self.assertEqual(a_before_u2.read_bytes(), b"player-edited-copper-rider")
                        self.assertEqual(b_before_u2.read_bytes(), b"edited-lobby-version-Q")
                    # Locally added Six Keeps map ({"": hash}) and SixKeepsSteam plugin units MUST remain valid!
                    valid_six_keeps_rec = dict(
                        b_rec_u2,
                        units=list(b_rec_u2.get("units", [])) + [
                            {"area": "maps", "name": "Six Keeps Crossing 1600.map", "files": {"": "a" * 64}},
                            {"area": "plugins", "name": loader_scenarios.PLUGIN, "files": {"SixKeepsSteam.dll": "b" * 64}},
                        ],
                    )
                    b_session.write_text(json.dumps(valid_six_keeps_rec), encoding="utf-8")
                    parsed_sk, sk_err = loader_lobby_sync._read_session_record(clean_reg_game)
                    self.assertIsNone(sk_err)
                    self.assertIsNotNone(parsed_sk)
                    b_session.write_bytes(b_rec_u2_valid)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(a_session.exists())
                    self.assertFalse(b_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a14) Spec #3 — Overlapping journals with EQUAL positive sequences (`sequence=1`) and distinct
                    #       valid `created_at_ns` timestamps MUST fall back to timestamps and restore B then A!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                        edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                        eq_a = json.loads(a_session.read_bytes())
                        a_session.unlink()
                        ledger_file.unlink(missing_ok=True)
                        loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                    eq_b = json.loads(b_session.read_bytes())
                    eq_a["sequence"] = 1
                    eq_b["sequence"] = 1
                    eq_a["created_at_ns"] = 1_700_000_000_000_000_000
                    eq_b["created_at_ns"] = eq_a["created_at_ns"] + 50_000
                    a_session.write_text(json.dumps(eq_a), encoding="utf-8")
                    b_session.write_text(json.dumps(eq_b), encoding="utf-8")
                    ledger_file.unlink(missing_ok=True)
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib):
                        eq_state = loader_lobby_sync.inspect_pending_sessions(f_lobby_install)
                        self.assertIsNone(eq_state.ambiguous_order)
                        self.assertEqual(eq_state.unresolved, [])
                        self.assertEqual(eq_state.available, [clean_reg_game.resolve(), f_lobby_game.resolve()])
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            loader_app.LibraryWindow(f_lobby_install).action({"action": "restore"})
                    self.assertFalse(a_session.exists())
                    self.assertFalse(b_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")

                    # (a15) Spec #4 — Legacy recovery journal on a Steam copy needing repair (`Assembly-CSharp.dll`
                    #       missing, no ledger entry) MUST still be discovered and block the healthy registry copy!
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, lobby_zip, sig)
                    rep_rec = json.loads(a_session.read_bytes())
                    rep_rec.pop("sequence", None)
                    rep_rec.pop("created_at_ns", None)
                    a_session.write_text(json.dumps(rep_rec), encoding="utf-8")
                    ledger_file.unlink(missing_ok=True)
                    f_managed_asm = f_lobby_game / loader_manager.DATA / "Managed/Assembly-CSharp.dll"
                    f_managed_bak = f_managed_asm.with_suffix(".dll.repair_bak")
                    f_managed_asm.rename(f_managed_bak)
                    try:
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"), \
                                mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash), \
                                mock.patch.object(loader_scenarios, "NATIVE_SHA256", native_hash):
                            # Managed-only Frontier discovery still ignores incomplete copies, while recovery sees it!
                            self.assertEqual(shared_game.find_game_matches(captain_setup.FRONTIER_MARKER_FILES), [])
                            captured_windows.clear()
                            with mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                                    mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                                    mock.patch.object(sys, "stdout", io.StringIO()):
                                loader_app.main()
                            repair_win = captured_windows[0]
                            self.assertEqual(repair_win.install.game, f_lobby_game.resolve())
                            self.assertTrue(repair_win.state()["canRestore"])
                            # Healthy registry copy MUST ALSO be blocked until F: is restored!
                            healthy_win = loader_app.LibraryWindow(reg_lobby_install)
                            h_state = healthy_win.state()
                            self.assertTrue(h_state["canRestore"])
                            self.assertTrue(any(str(f_lobby_game.resolve()) in m for m in h_state["issues"]), h_state["issues"])
                            with self.assertRaisesRegex(ValueError, "Restore your own mods"):
                                healthy_win.action({"action": "enable", "key": "frontier-lords"})
                            with self.assertRaisesRegex(ValueError, "Restore your lobby session"):
                                healthy_win.action({"action": "play-wide", "key": "six-keeps", "mode": "steam-host"})
                            for s_argv in (["setup.py"], ["setup.py", "--game", str(clean_reg_game)]):
                                with mock.patch.object(sys, "argv", s_argv):
                                    with self.assertRaises(SystemExit) as cm_rep:
                                        captain_setup.main()
                                self.assertIn("Restore your own mods", str(cm_rep.exception), s_argv)
                            # Restore my mods succeeds cleanly even while F: still needs Steam repair!
                            healthy_win.action({"action": "restore"})
                        self.assertFalse(a_session.exists())
                        self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                        for fname in captain_setup.PLUGIN_FILES:
                            self.assertEqual((f_lobby_plugin / fname).read_bytes(), b"orig-frontier-" + fname.encode())
                    finally:
                        if f_managed_bak.exists() and not f_managed_asm.exists():
                            f_managed_bak.rename(f_managed_asm)

                    # (a16) Spec #5 — Complete the ENTIRE journal unwind BEFORE rebuilding lobby offers (both
                    #       restore() and pre-apply recovery in apply_pack()).
                    def setup_stacked_b_over_a():
                        with mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                            edited_lord_file.write_bytes(b"edited-lobby-version-Q")
                            sa = json.loads(a_session.read_bytes())
                            a_session.unlink()
                            ledger_file.unlink(missing_ok=True)
                            loader_lobby_sync.apply_pack(reg_lobby_install, zip_o, sig_o)
                        sb = json.loads(b_session.read_bytes())
                        sb["sequence"] = sa["sequence"] + 1
                        sb["created_at_ns"] = sa["created_at_ns"] + 1000
                        a_session.write_text(json.dumps(sa), encoding="utf-8")
                        b_session.write_text(json.dumps(sb), encoding="utf-8")
                        ledger_file.unlink(missing_ok=True)

                    # 16a: During B-then-A restore(), snapshot(B) MUST see final restored profile O (with A already gone)!
                    setup_stacked_b_over_a()
                    observed_snapshots = []
                    orig_snapshot = loader_lobby_sync.snapshot

                    def spy_snapshot(target_inst, *a, **kw):
                        observed_snapshots.append((
                            target_inst.game.resolve(),
                            a_session.exists(),
                            b_session.exists(),
                            edited_lord_file.read_bytes() if edited_lord_file.exists() else None,
                        ))
                        return orig_snapshot(target_inst, *a, **kw)

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "snapshot", side_effect=spy_snapshot):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertEqual(
                        observed_snapshots,
                        [
                            (clean_reg_game.resolve(), False, False, b"player-edited-copper-rider"),
                            (f_lobby_game.resolve(), False, False, b"player-edited-copper-rider"),
                        ],
                    )

                    # 16b: Snapshot I/O error on B MUST NOT prevent unwinding A in restore() OR pre-apply apply_pack()!
                    def failing_snapshot_on_b(target_inst, *a, **kw):
                        if target_inst.game.resolve() == clean_reg_game.resolve():
                            raise OSError("simulated snapshot write failure")
                        return orig_snapshot(target_inst, *a, **kw)

                    setup_stacked_b_over_a()
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "snapshot", side_effect=failing_snapshot_on_b):
                        with self.assertRaisesRegex(OSError, "simulated snapshot write failure"):
                            loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(b_session.exists())
                    self.assertFalse(a_session.exists(), "Snapshot failure on B stopped unwinding older session A!")
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")

                    setup_stacked_b_over_a()
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "snapshot", side_effect=failing_snapshot_on_b):
                        with self.assertRaisesRegex(OSError, "simulated snapshot write failure"):
                            loader_lobby_sync.apply_pack(manual_install, lobby2_zip, sig2)
                    self.assertFalse(b_session.exists())
                    self.assertFalse(a_session.exists(), "Pre-apply snapshot failure on B stopped unwinding older session A!")
                    self.assertFalse(m_sess.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")

                    # (a17) Spec #2 — Keep recovery retryable if Windows blocks removal of rejoin.txt (WinError 32),
                    #       covering BOTH the newest journal AND an older journal after the newer copy completes!
                    def offer_lord_bytes(game_root):
                        out_zip = game_root / loader_lobby_sync.SYNC / "out.zip"
                        with zipfile.ZipFile(out_zip) as zf:
                            mf = json.loads(zf.read("manifest.json"))
                            unit = next(u for u in mf["units"] if u["area"] == "lords" and u["name"] == "The Copper Rider")
                            h = unit["files"]["The Copper Rider.lordjson"]
                            return zf.read("files/" + h)

                    # 17a: Locked rejoin.txt on the newest journal B retains B, A, and all files for retry.
                    setup_stacked_b_over_a()
                    b_rejoin = clean_reg_game / loader_lobby_sync.SYNC / "rejoin.txt"
                    b_rejoin_sess = clean_reg_game / loader_lobby_sync.SYNC / "rejoin-session.txt"
                    b_rejoin.write_text("555555", encoding="utf-8")
                    b_rejoin_sess.write_text(json.loads(b_session.read_bytes())["token"], encoding="utf-8")
                    with open(b_rejoin, "rb") as _locked_reader:
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            with self.assertRaises(PermissionError) as cm_w32:
                                loader_lobby_sync.restore(f_lobby_install)
                            if os.name == "nt":
                                self.assertEqual(getattr(cm_w32.exception, "winerror", None), 32)
                        # Recovery journal MUST be retained (not cleared!), and older journal A MUST remain intact!
                        self.assertTrue(b_session.is_file())
                        self.assertTrue(a_session.is_file())
                        self.assertTrue(b_rejoin.is_file())
                        self.assertFalse(reg_orig_plugin.exists())
                    # Once the ordinary reader closes rejoin.txt, retrying restore() succeeds cleanly!
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertFalse(b_rejoin.exists())
                    self.assertFalse(b_rejoin_sess.exists())
                    self.assertFalse(b_session.exists())
                    self.assertFalse(a_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin")

                    # 17b: Locked rejoin.txt on the OLDER journal A after newer journal B completes MUST invalidate
                    #      and durably defer B's offer BEFORE consuming B's journal so retry rebuilds BOTH offers!
                    for trigger_mode in ("restore", "apply_pack"):
                        setup_stacked_b_over_a()
                        loader_lobby_sync.snapshot(reg_lobby_install)
                        loader_lobby_sync.snapshot(f_lobby_install)
                        b_offer_17b = clean_reg_game / loader_lobby_sync.SYNC / "offer.txt"
                        b_out_17b = clean_reg_game / loader_lobby_sync.SYNC / "out.zip"
                        self.assertTrue(b_offer_17b.is_file())
                        self.assertTrue(b_out_17b.is_file())
                        a_rejoin = f_lobby_game / loader_lobby_sync.SYNC / "rejoin.txt"
                        a_rejoin_sess = f_lobby_game / loader_lobby_sync.SYNC / "rejoin-session.txt"
                        a_rejoin.write_text("666666", encoding="utf-8")
                        a_rejoin_sess.write_text(json.loads(a_session.read_bytes())["token"], encoding="utf-8")
                        with open(a_rejoin, "rb") as _locked_older_reader:
                            with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                    mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                    mock.patch.object(loader_lobby_sync, "require_closed"), \
                                    mock.patch.object(loader_manager, "require_closed"):
                                with self.assertRaises(PermissionError) as cm_old_w32:
                                    if trigger_mode == "restore":
                                        loader_lobby_sync.restore(f_lobby_install)
                                    else:
                                        loader_lobby_sync.apply_pack(manual_install, lobby2_zip, sig2)
                                if os.name == "nt":
                                    self.assertEqual(getattr(cm_old_w32.exception, "winerror", None), 32)
                            # B completed: its stale offer MUST already be gone and durably deferred; A stays intact!
                            self.assertFalse(b_session.exists(), trigger_mode)
                            self.assertFalse(b_offer_17b.exists(), trigger_mode)
                            self.assertFalse(b_out_17b.exists(), trigger_mode)
                            self.assertTrue(loader_lobby_sync._is_deferred_offer(lobby_prof, clean_reg_game), trigger_mode)
                            self.assertTrue(a_session.is_file(), trigger_mode)
                            self.assertTrue(a_rejoin.is_file(), trigger_mode)
                        # Release older A's marker and retry restore(A): BOTH A and deferred B rebuild from final O!
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            loader_lobby_sync.restore(f_lobby_install)
                        self.assertFalse(a_rejoin.exists(), trigger_mode)
                        self.assertFalse(a_rejoin_sess.exists(), trigger_mode)
                        self.assertFalse(a_session.exists(), trigger_mode)
                        self.assertFalse(ledger_file.exists(), trigger_mode)
                        self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider", trigger_mode)
                        self.assertEqual(reg_orig_plugin.read_bytes(), b"reg-original-plugin", trigger_mode)
                        self.assertEqual(offer_lord_bytes(f_lobby_game), b"player-edited-copper-rider", trigger_mode)
                        self.assertEqual(offer_lord_bytes(clean_reg_game), b"player-edited-copper-rider", trigger_mode)

                    # (a18) Spec #4 — Defer/invalidate offers while an older journal still owns shared files, AND
                    #       refresh/invalidate unwound install's offer when a subsequent apply_pack fails!

                    # 18a: Exact-session automatic recovery on B while A still owns shared Copper Rider MUST
                    #      invalidate B's offer (NOT publish A's temporary Q!) and defer B's refresh until A unwinds!
                    setup_stacked_b_over_a()
                    loader_lobby_sync.snapshot(reg_lobby_install)
                    b_offer_file = clean_reg_game / loader_lobby_sync.SYNC / "offer.txt"
                    b_out_zip = clean_reg_game / loader_lobby_sync.SYNC / "out.zip"
                    self.assertTrue(b_offer_file.is_file())
                    snaps_18a = []

                    def spy_snap_18a(target_inst, *a, **kw):
                        snaps_18a.append((
                            target_inst.game.resolve(),
                            a_session.exists(),
                            b_session.exists(),
                            edited_lord_file.read_bytes() if edited_lord_file.exists() else None,
                        ))
                        return orig_snapshot(target_inst, *a, **kw)

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "snapshot", side_effect=spy_snap_18a):
                        self.assertTrue(
                            loader_lobby_sync.restore_matching_session(reg_lobby_install, b_session.read_bytes())
                        )
                    self.assertFalse(b_session.exists())
                    self.assertTrue(a_session.is_file())
                    self.assertEqual(snaps_18a, [], "restore_matching_session published an offer while older A was still active!")
                    self.assertFalse(b_offer_file.exists(), "Stale offer.txt survived deferred restore!")
                    self.assertFalse(b_out_zip.exists(), "Stale out.zip survived deferred restore!")
                    self.assertTrue(loader_lobby_sync._is_deferred_offer(lobby_prof, clean_reg_game))
                    # Now manual restore() unwinds A and MUST refresh BOTH A and deferred B from final baseline O!
                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(loader_lobby_sync, "snapshot", side_effect=spy_snap_18a):
                        loader_lobby_sync.restore(f_lobby_install)
                    self.assertEqual(
                        snaps_18a,
                        [
                            (f_lobby_game.resolve(), False, False, b"player-edited-copper-rider"),
                            (clean_reg_game.resolve(), False, False, b"player-edited-copper-rider"),
                        ],
                    )
                    self.assertEqual(offer_lord_bytes(f_lobby_game), b"player-edited-copper-rider")
                    self.assertEqual(offer_lord_bytes(clean_reg_game), b"player-edited-copper-rider")
                    self.assertFalse(ledger_file.exists())

                    # 18b: Pre-apply unwind of install's own prior session followed by failing subsequent apply_pack
                    #      (both pre-commit conflict error AND activation PermissionError) MUST refresh install's
                    #      offer from final restored baseline O rather than leaving the previous lobby offer!
                    loader_lobby_sync.snapshot(f_lobby_install)
                    baseline_f_offer = (f_lobby_game / loader_lobby_sync.SYNC / "offer.txt").read_text(encoding="utf-8")
                    # Case 1: Pre-commit conflict error after unwinding install's prior session.
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                    loader_lobby_sync.snapshot(f_lobby_install)
                    stale_p_offer = (f_lobby_game / loader_lobby_sync.SYNC / "offer.txt").read_text(encoding="utf-8")
                    self.assertNotEqual(stale_p_offer, baseline_f_offer)
                    # Build a pack targeting a plugin name that conflicts with a non-DLL local folder on f_lobby_game.
                    conflict_dir = f_lobby_game / "BepInEx/plugins/ConflictDir"
                    conflict_dir.mkdir(parents=True, exist_ok=True)
                    (conflict_dir / "notes.txt").write_bytes(b"local-non-plugin-dir")
                    conflict_host = loader_manager.Installation(root / "conflict_host_game", root / "conflict_host_prof")
                    conflict_native = (f_lobby_game / loader_manager.DATA / "Plugins/x86_64/CrusaderDE.dll").read_bytes()
                    for rel_f, data_b in (
                        (loader_manager.GAME_EXE, b"exe"),
                        (loader_manager.DATA + "/Managed/Assembly-CSharp.dll", b"m"),
                        (loader_manager.DATA + "/Plugins/x86_64/CrusaderDE.dll", conflict_native),
                        ("BepInEx/plugins/ConflictDir/mod.dll", b"host-mod"),
                    ):
                        p_out = conflict_host.game / rel_f
                        p_out.parent.mkdir(parents=True, exist_ok=True)
                        p_out.write_bytes(data_b)
                    conflict_zip = root / "conflict_host.zip"
                    conflict_sig, _ = loader_lobby_sync.write_pack(conflict_host, conflict_zip)
                    try:
                        with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                                mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                                mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                                mock.patch.object(loader_lobby_sync, "require_closed"), \
                                mock.patch.object(loader_manager, "require_closed"):
                            with self.assertRaisesRegex(ValueError, "already uses"):
                                loader_lobby_sync.apply_pack(f_lobby_install, conflict_zip, conflict_sig)
                        self.assertFalse(a_session.exists())
                        self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                        self.assertEqual(
                            (f_lobby_game / loader_lobby_sync.SYNC / "offer.txt").read_text(encoding="utf-8"),
                            baseline_f_offer,
                        )
                        self.assertEqual(offer_lord_bytes(f_lobby_game), b"player-edited-copper-rider")
                    finally:
                        shutil.rmtree(conflict_dir, ignore_errors=True)

                    # Case 2: Activation PermissionError rollback after unwinding install's prior session.
                    with mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"):
                        loader_lobby_sync.apply_pack(f_lobby_install, zip_p, sig_p)
                    loader_lobby_sync.snapshot(f_lobby_install)
                    self.assertEqual(
                        (f_lobby_game / loader_lobby_sync.SYNC / "offer.txt").read_text(encoding="utf-8"),
                        stale_p_offer,
                    )
                    orig_path_rename = Path.rename

                    def fail_new_activation(src, dst):
                        if src.parent.name == "new":
                            raise PermissionError("simulated activation lock")
                        return orig_path_rename(src, dst)

                    with mock.patch.dict(os.environ, {"USERPROFILE": str(lobby_prof_home)}), \
                            mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                            mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                            mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_lobby_lib), \
                            mock.patch.object(loader_lobby_sync, "require_closed"), \
                            mock.patch.object(loader_manager, "require_closed"), \
                            mock.patch.object(Path, "rename", fail_new_activation):
                        with self.assertRaisesRegex(PermissionError, "simulated activation lock"):
                            loader_lobby_sync.apply_pack(f_lobby_install, lobby2_zip, sig2)
                    self.assertFalse(a_session.exists())
                    self.assertEqual(edited_lord_file.read_bytes(), b"player-edited-copper-rider")
                    self.assertEqual(
                        (f_lobby_game / loader_lobby_sync.SYNC / "offer.txt").read_text(encoding="utf-8"),
                        baseline_f_offer,
                    )
                    self.assertEqual(offer_lord_bytes(f_lobby_game), b"player-edited-copper-rider")
                finally:
                    reg_orig_plugin.unlink(missing_ok=True)
                    for g_clean in (f_lobby_game, clean_reg_game):
                        for fn in (
                            loader_lobby_sync.REJOIN_FILE,
                            loader_lobby_sync.REJOIN_SESSION_FILE,
                            loader_lobby_sync.REJOIN_ACK_FILE,
                            loader_lobby_sync.LAUNCH_RESERVATION_FILE,
                        ):
                            (g_clean / loader_lobby_sync.SYNC / fn).unlink(missing_ok=True)
                    loader_lobby_sync.session_file(f_lobby_install).unlink(missing_ok=True)
                    loader_lobby_sync.session_file(reg_lobby_install).unlink(missing_ok=True)
                    loader_lobby_sync.active_sessions_file(lobby_prof).unlink(missing_ok=True)

                # (b) Two COMPLETE copies BOTH contain Frontier files -> Mod Loader prompts Select game,
                #     keeps Import mod working (needs no selected game), and refuses Enable/Launch until
                #     user explicitly chooses a game folder.
                (clean_reg_game / captain_setup.PLUGIN).mkdir(parents=True, exist_ok=True)
                (clean_reg_game / captain_setup.PLUGIN / "CaptainDuel.dll").write_bytes(b"reg-244")
                captured_windows.clear()
                with mock.patch.dict(os.environ, {"USERPROFILE": str(shared_prof_home)}), \
                        mock.patch.object(shared_game, "_steam_registry_roots", return_value=[clean_reg_lib]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", f_old_lib), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                ambig_win = captured_windows[0]
                self.assertIsNotNone(ambig_win.selection_issue)
                ambig_state = ambig_win.state()
                self.assertFalse(ambig_state["valid"])
                self.assertTrue(any("Multiple Crusader installations" in msg for msg in ambig_state["issues"]))
                fl_ambig = next(m for m in ambig_state["mods"] if m["key"] == "frontier-lords")
                self.assertEqual(fl_ambig["status"], "Select game")
                self.assertEqual(fl_ambig["action"], "folder")
                # Import mod MUST remain available while game selection is pending.
                temp_import_src = root / "PendingSelectionMod.dll"
                temp_import_src.write_bytes(b"MZ-test-plugin")
                temp_import_lib = root / "temp_mods_library"
                temp_import_lib.mkdir()
                with mock.patch.object(loader_app, "pick", return_value=str(temp_import_src)), \
                        mock.patch.object(loader_app, "import_mod",
                                          side_effect=lambda p: loader_manager.import_mod(p, folder=temp_import_lib)):
                    imported = ambig_win.action({"action": "import"})
                self.assertIn("key", imported)
                self.assertTrue((temp_import_lib / "PendingSelectionMod.dll").is_file())
                self.assertIsNotNone(ambig_win.selection_issue)
                # Game-dependent actions MUST stay blocked until folder selection resolves ambiguity.
                with self.assertRaises(ValueError):
                    ambig_win.action({"action": "enable", "key": "frontier-lords"})
                with self.assertRaises(ValueError):
                    ambig_win.action({"action": "launch"})
                ambig_win.action({"action": "folder", "path": str(f_old_game)})
                self.assertIsNone(ambig_win.selection_issue)
                self.assertEqual(ambig_win.install.game, f_old_game.resolve())
                self.assertTrue(ambig_win.state()["valid"])

                # (c) Fresh install with NO existing Frontier: preferred lacks Steamworks -> falls back to expected_legacy.
                captured_windows.clear()
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[missing_sw]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                self.assertEqual(captured_windows[0].install.game, expected_legacy.resolve())
                self.assertIsNone(captured_windows[0].selection_issue)

                # (d) Preferred install WITH all required DLLs + unsupported native hash is still selected by
                #     ModLoader/app.py:main() and rejected by Installation.change()'s native fingerprint check.
                other_ml_steam = root / "OtherBuildForModLoader"
                other_ml_game = make_install(other_ml_steam, native_bytes=b"unsupported-ml-build")
                captured_windows.clear()
                with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[other_ml_steam]), \
                        mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                        mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                        mock.patch.object(loader_app, "LocalServer", CaptureServer), \
                        mock.patch.object(sys, "argv", ["app.py", "--no-browser"]), \
                        mock.patch.object(sys, "stdout", io.StringIO()):
                    loader_app.main()
                self.assertEqual(captured_windows[0].install.game, other_ml_game.resolve())
                bad_inst = loader_manager.Installation(captured_windows[0].install.game, root / "loader_profile_bad")
                with mock.patch.object(loader_manager, "require_closed"), \
                        mock.patch.object(loader_manager, "NATIVE_SHA256", native_hash):
                    with self.assertRaises(ValueError) as cm:
                        bad_inst.change(fl_mod, True)
                self.assertIn("Crusader DE 2.8.2", str(cm.exception))
            finally:
                if added_ml and modloader_dir in sys.path:
                    sys.path.remove(modloader_dir)

            missing_imgconv = root / "MissingImgConvForSteamBuildMain"
            make_install(missing_imgconv, omit_managed=("UnityEngine.ImageConversionModule",))
            seen_steam_games = []
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[missing_imgconv]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                    mock.patch.object(steam_build_mod, "build",
                                      side_effect=lambda game, stage, prev: seen_steam_games.append(game.resolve())), \
                    mock.patch.object(sys, "argv", ["steam_build.py", str(root / "steam_out.zip")]):
                steam_build_mod.main()
            self.assertEqual(seen_steam_games, [expected_legacy.resolve()])

            missing_input = root / "MissingInputForMarshalMain"
            make_install(missing_input, omit_managed=("UnityEngine.InputLegacyModule",))
            seen_marshal_data = []
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[missing_input]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                    mock.patch.object(marshal_mod, "NATIVE_SHA256", native_hash), \
                    mock.patch.object(marshal_mod, "package",
                                      side_effect=lambda args, data, tmp: seen_marshal_data.append(data)), \
                    mock.patch.object(sys, "argv", ["marshal.py", "package"]):
                marshal_mod.main()
            self.assertEqual(seen_marshal_data, [expected_legacy.resolve() / (GAME_NAME + "_Data")])

            from Tests import FrontierMatchProbe as fmp_mod
            seen_fmp_data = []
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[missing_sw]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                    mock.patch.object(fmp_mod, "get_loader", return_value={}), \
                    mock.patch.object(fmp_mod, "build", side_effect=lambda data, files, stage, **kwargs: (
                        seen_fmp_data.append(data),
                        (stage / "CaptainPeer.exe").write_bytes(b"p"),
                        files.__setitem__(("game", (fmp_mod.PLUGIN / "CaptainPeer.exe").as_posix()), b"p"),
                    )), \
                    mock.patch.object(fmp_mod, "compile_probe", return_value=root / "probe.exe"), \
                    mock.patch.object(sys, "argv", ["FrontierMatchProbe.py", "--work", str(root / "fmp_w"), "--build-only"]), \
                    mock.patch.object(sys, "stdout", io.StringIO()):
                fmp_mod.main()
            self.assertEqual(seen_fmp_data, [expected_legacy / (GAME_NAME + "_Data")])

            # 4e. A preferred install WITH all required MANAGED DLLs, BepInEx core refs, and CrusaderDE.dll
            #     (even an unsupported build fingerprint) is still selected so callers' SHA256 checks run.
            other_build_steam = root / "OtherBuildSteam"
            other_build_game = make_install(other_build_steam, native_bytes=b"different-build-bytes")
            for core_name in editor_plugin_mod.CORE_REFS:
                cf = other_build_game / "BepInEx/core" / core_name
                cf.parent.mkdir(parents=True, exist_ok=True)
                cf.write_bytes(b"core-dll")
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[other_build_steam]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library):
                self.assertEqual(shared_game.find_game(), other_build_game)
                self.assertEqual(
                    shared_game.find_game(
                        extra_managed=editor_plugin_mod.EXTRA_MANAGED,
                        required_files=editor_plugin_mod.REQUIRED_FILES,
                    ),
                    other_build_game,
                )
            err_buf = io.StringIO()
            with mock.patch.object(shared_game, "_steam_registry_roots", return_value=[other_build_steam]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=default_steam), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", legacy_library), \
                    mock.patch.object(editor_plugin_mod, "NATIVE_SHA256", native_hash), \
                    mock.patch.object(sys, "argv", ["editor_plugin.py"]), \
                    mock.patch.object(sys, "stderr", err_buf):
                with self.assertRaises(SystemExit) as cm:
                    editor_plugin_mod.main()
            self.assertEqual(cm.exception.code, 2)
            self.assertIn("supported Crusader DE 2.8.2 build", err_buf.getvalue())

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


class PosixGameSeamTests(unittest.TestCase):
    def setUp(self):
        base = headless.scratch() if os.name == "nt" and Path("D:/").is_dir() else None
        temp = tempfile.TemporaryDirectory(prefix="posix-game-seam-", dir=base)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()

    def _populate_data_dir(self, data_dir, *, include_native=True, include_managed=True, extra_managed=()):
        if include_managed:
            managed = data_dir / "Managed"
            managed.mkdir(parents=True, exist_ok=True)
            for name in tuple(MANAGED) + tuple(extra_managed):
                (managed / (name + ".dll")).write_bytes(b"dll")
        if include_native:
            native = data_dir / "Plugins/x86_64/CrusaderDE.dll"
            native.parent.mkdir(parents=True, exist_ok=True)
            native.write_bytes(b"native")
        return data_dir

    def test_default_profile_on_posix_without_userprofile_or_windir(self):
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {"HOME": "/home/ubuntu"}, clear=True):
            profile = shared_game.default_profile()
            self.assertEqual(profile.as_posix(), "/home/ubuntu/.local/share/crushader-verification/profile")

        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {
                    "HOME": "/home/ubuntu",
                    "CRUSADER_PROFILE_DIR": "~/custom-profile",
                }, clear=True):
            profile = shared_game.default_profile()
            self.assertEqual(profile.as_posix(), "/home/ubuntu/custom-profile")

        # Must not crash even if HOME, USERPROFILE and WINDIR are all absent.
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {}, clear=True):
            profile = shared_game.default_profile()
            self.assertTrue(profile.as_posix().endswith("crushader-verification/profile"))

        # Windows behavior remains unchanged.
        with mock.patch.object(shared_game.os, "name", "nt"), \
                mock.patch.dict(os.environ, {"USERPROFILE": r"C:\Users\Player"}, clear=True):
            self.assertEqual(
                shared_game.default_profile(),
                Path(r"C:\Users\Player") / "AppData/LocalLow/Firefly Studios" / GAME_NAME,
            )

    def test_find_game_honors_crusader_data_dir_before_steam_and_resolves_linux_layouts(self):
        # Set up a valid Steam install so we prove CRUSADER_DATA_DIR wins ahead of C:/F: Steam.
        steam_lib = self.root / "SteamLib"
        steam_game = steam_lib / "steamapps/common" / GAME_NAME
        steam_game.mkdir(parents=True)
        (steam_game / (GAME_NAME + ".exe")).write_bytes(b"exe")
        self._populate_data_dir(steam_game / (GAME_NAME + "_Data"))

        # 1. Direct Linux Data directory (~ubuntu/.local/share/crushader-verification/Data style).
        linux_home = self.root / "home-ubuntu"
        direct_data = self._populate_data_dir(linux_home / ".local/share/crushader-verification/Data")
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {
                    "HOME": str(linux_home),
                    "CRUSADER_DATA_DIR": str(direct_data),
                }, clear=True), \
                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
            self.assertEqual(shared_game.find_game(), direct_data)
            self.assertEqual(shared_game.game_data_dir(), direct_data)

        # 2. Tilde expansion via HOME on POSIX (~/.local/share/crushader-verification/Data).
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {
                    "HOME": str(linux_home),
                    "CRUSADER_DATA_DIR": "~/.local/share/crushader-verification/Data",
                }, clear=True), \
                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
            self.assertEqual(shared_game.find_game(), direct_data)

        # 3. Default POSIX ~/.local/share/crushader-verification/Data fallback when CRUSADER_DATA_DIR unset.
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {"HOME": str(linux_home)}, clear=True), \
                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
            self.assertEqual(shared_game.find_game(), direct_data)

        # 4. CRUSADER_DATA_DIR pointing to <parent>/<GAME_NAME>_Data returns parent so game/<GAME_NAME>_Data works.
        named_game = self.root / "NamedInstall"
        named_data = self._populate_data_dir(named_game / (GAME_NAME + "_Data"))
        with mock.patch.dict(os.environ, {"CRUSADER_DATA_DIR": str(named_data)}, clear=False), \
                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
            found = shared_game.find_game()
            self.assertEqual(found, named_game)
            self.assertEqual(found / (GAME_NAME + "_Data"), named_data)
            self.assertEqual(shared_game.game_data_dir(found), named_data)

        # 5. Incomplete CRUSADER_DATA_DIR (missing CrusaderDE.dll or Managed/ or extra_managed) falls back.
        no_native = self._populate_data_dir(self.root / "NoNative", include_native=False, include_managed=True)
        no_managed = self._populate_data_dir(self.root / "NoManaged", include_native=True, include_managed=False)
        empty_home = self.root / "empty-home"
        empty_home.mkdir()
        for bad_dir in (no_native, no_managed, self.root / "does-not-exist"):
            with self.subTest(bad_dir=bad_dir.name), \
                    mock.patch.object(shared_game.os, "name", "posix"), \
                    mock.patch.dict(os.environ, {"HOME": str(empty_home), "CRUSADER_DATA_DIR": str(bad_dir)}, clear=True), \
                    mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                    mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                    mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
                self.assertEqual(shared_game.find_game(), steam_game)

        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {"HOME": str(empty_home), "CRUSADER_DATA_DIR": str(direct_data)}, clear=True), \
                mock.patch.object(shared_game, "_steam_registry_roots", return_value=[steam_lib]), \
                mock.patch.object(shared_game, "_default_steam_root", return_value=steam_lib), \
                mock.patch.object(shared_game, "_LEGACY_FALLBACK", steam_lib):
            # Missing requested extra_managed skips direct_data and falls back.
            self.assertEqual(shared_game.find_game(extra_managed=("UnityEngine.IMGUIModule",)), steam_game)

    def test_framework_dir_and_prebuilt_exe_decoupling_on_posix_and_windows(self):
        prebuilt = self.root / "Captain.exe"
        prebuilt.write_bytes(b"MZ-prebuilt")
        compile_called = []

        # On POSIX without WINDIR: framework_dir() gives an actionable RuntimeError (not KeyError).
        with mock.patch.object(shared_game.os, "name", "posix"), \
                mock.patch.dict(os.environ, {"HOME": str(self.root)}, clear=True):
            self.assertFalse(shared_game.has_windows_compiler())
            with self.assertRaisesRegex(RuntimeError, r"csc\.exe[\s\S]*prebuilt"):
                shared_game.framework_dir()

            # Prebuilt .exe resolves cleanly without touching csc.exe or compile_fn.
            resolved = shared_game.resolve_executable(
                prebuilt=prebuilt,
                compile_fn=lambda: compile_called.append("compiled"),
            )
            self.assertEqual(resolved, prebuilt)
            self.assertEqual(compile_called, [])

            # Attempting compilation on POSIX without a prebuilt .exe fails with an actionable error.
            with self.assertRaisesRegex(RuntimeError, r"prebuilt \.exe"):
                shared_game.resolve_executable(prebuilt=None, compile_fn=lambda: prebuilt)

            # Missing prebuilt path raises FileNotFoundError.
            with self.assertRaises(FileNotFoundError):
                shared_game.resolve_executable(prebuilt=self.root / "missing.exe")

        # On Windows: framework_dir() and compile_fn path remain unchanged.
        with mock.patch.object(shared_game.os, "name", "nt"), \
                mock.patch.dict(os.environ, {"WINDIR": r"C:\Windows"}, clear=True):
            self.assertEqual(
                shared_game.framework_dir(),
                Path(r"C:\Windows") / "Microsoft.NET/Framework64/v4.0.30319",
            )
            built = shared_game.resolve_executable(
                prebuilt=None,
                compile_fn=lambda: (compile_called.append("win"), prebuilt)[1],
            )
            self.assertEqual(built, prebuilt)
            self.assertEqual(compile_called, ["win"])
