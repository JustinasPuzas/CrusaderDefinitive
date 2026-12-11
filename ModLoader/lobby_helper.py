"""Complete a Steam lobby download after Unity releases its plugin assemblies."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import re
import sys
import time

from lobby_sync import SYNC, apply_pack, atomic, child, prepare, restore, restore_locked, session_file, snapshot
from manager import Installation, exclusive, require_closed


def process_handle(pid):
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = ctypes.c_void_p
    handle = kernel.OpenProcess(0x00100000, False, pid)
    if not handle and ctypes.get_last_error() != 87:
        raise ctypes.WinError(ctypes.get_last_error())
    return handle


def wait_for_game(pid, timeout):
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    handle = process_handle(pid)
    if not handle:  # Process has already exited.
        return
    try:
        if kernel.WaitForSingleObject(ctypes.c_void_p(handle), timeout) != 0:
            raise ValueError("Crusader is still open. Close the game and join the lobby again.")
    finally:
        kernel.CloseHandle(ctypes.c_void_p(handle))


def launch_rejoin(folder, lobby, timeout=120):
    """Request one Steam launch and wait for the game's command-line hook."""
    started = folder / "rejoin-process.txt"
    request = folder / "rejoin.txt"
    started.unlink(missing_ok=True)
    atomic(request, str(lobby).encode())
    try:
        os.startfile("steam://rungameid/3024040")
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if started.is_file():
                text = started.read_text(encoding="utf-8-sig").split()
                if len(text) == 2 and text[0] == str(lobby) and text[1].isdigit() and int(text[1]) > 0:
                    return int(text[1])
            time.sleep(0.25)
        raise ValueError("Steam did not acknowledge the restart. Close Crusader before reopening the loader.")
    finally:
        request.unlink(missing_ok=True)
        started.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", required=True, type=Path)
    parser.add_argument("--file", required=True)
    parser.add_argument("--hash", required=True)
    parser.add_argument("--lobby", required=True, type=int)
    parser.add_argument("--pid", required=True, type=int)
    args = parser.parse_args()
    if (not re.fullmatch(r"[0-9a-f]{32}\.zip", args.file) or not re.fullmatch("[0-9a-f]{64}", args.hash)
            or not 0 < args.lobby < 2**64 or args.pid < 1):
        raise ValueError("Invalid lobby restart request.")
    install = Installation(args.game)
    archive = child(install.game, SYNC / args.file)
    try:
        wait_for_game(args.pid, 120000)
        apply_pack(install, archive, args.hash)
        try:
            prepare(install)
            record = session_file(install)
            session = record.read_bytes()
            offer = "wide-offer.txt" if json.loads(session).get("scenario") else "offer.txt"
            signature = (install.game / SYNC / offer).read_text(encoding="utf-8").splitlines()[0]
            if signature != args.hash:
                raise ValueError("The installed mods differ from the host's offer.")
            pid = launch_rejoin(install.game / SYNC, args.lobby)
        except Exception:
            restore(install)
            raise
        # Restore only this session. A second lobby may restart this process and
        # hand off to its own helper before the first helper wakes up.
        wait_for_game(pid, 0xffffffff)
        for attempt in range(60):
            try:
                with exclusive(install.profile):
                    if record.exists() and record.read_bytes() == session:
                        require_closed(install.game)
                        restore_locked(install)
                        snapshot(install)
                break
            except ValueError as error:
                if attempt == 59 or "Another mod operation" not in str(error):
                    raise
                time.sleep(0.5)
    finally:
        archive.unlink(missing_ok=True)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        ctypes.windll.user32.MessageBoxW(None, str(error), "Crusader lobby sync", 0x10)
        sys.exit(1)
