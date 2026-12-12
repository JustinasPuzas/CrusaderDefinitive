"""Exercise two independent tactical clients, then reopen their paired checkpoint."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
from landscapes import WIDE_LANDSCAPES

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import NO_WINDOW, emit_output


def check(size, folder, resume, landscape, seed):
    runner = [sys.executable, "-X", "utf8", "-B", str(Path(__file__).with_name("play_wide.py")), "--coop-check",
              "--output", str(folder)]
    child_env = dict(os.environ, PYTHONUTF8="1", PYTHONIOENCODING="utf-8")
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    host = subprocess.Popen(runner + ["--host", "--bind", "127.0.0.1", "--size", str(size), "--port", str(port),
                                      "--landscape", landscape, "--seed", str(seed)] +
                            (["--resume"] if resume else []), env=child_env, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, encoding="utf-8", errors="replace", creationflags=NO_WINDOW)
    ally = None
    def invite():
        for line in host.stdout:
            if line.startswith("Invite: "):
                return "127.0.0.1/" + line.strip().split("/", 1)[1]
            emit_output(line, sys.stdout, flush=True)
        raise RuntimeError("Host closed before issuing an invite.")
    with ThreadPoolExecutor(max_workers=1) as reader:
        try:
            code = reader.submit(invite).result(timeout=180)
            ally = subprocess.Popen(runner + ["--join", code], env=child_env, stdout=subprocess.PIPE,
                                    stderr=subprocess.STDOUT, encoding="utf-8", errors="replace", creationflags=NO_WINDOW)
            outputs = (host.communicate(timeout=350)[0], ally.communicate(timeout=60)[0])
            for output in outputs:
                emit_output(output, sys.stdout, end="\n", flush=True)
            if host.returncode or ally.returncode:
                raise RuntimeError(f"Co-op clients exited with {host.returncode}, {ally.returncode}.")
        finally:
            for process in (host, ally):
                if process and process.poll() is None:
                    subprocess.run(["taskkill", "/T", "/F", "/PID", str(process.pid)],
                                   capture_output=True, creationflags=NO_WINDOW)
                    process.wait()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--size", type=int, choices=(1600, 3200), default=1600)
    parser.add_argument("--landscape", choices=WIDE_LANDSCAPES, default="classic")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--output", type=Path, help="Retain the test checkpoints in a dedicated directory")
    parser.add_argument("--resume-only", action="store_true", help="Test a retained checkpoint")
    args = parser.parse_args()
    if args.resume_only and not args.output:
        parser.error("--resume-only needs --output")
    with tempfile.TemporaryDirectory(prefix="six-keeps-coop-") as tmp:
        for resume in ((True,) if args.resume_only else (False, True)):
            check(args.size, args.output or Path(tmp), resume, args.landscape, args.seed)
