"""Complete a Steam lobby download after Unity releases its plugin assemblies."""
import argparse
import ctypes
import json
from pathlib import Path
import re
import sys
import time

from lobby_sync import (
    REJOIN_ACK_FILE, REJOIN_FILE, REJOIN_SESSION_FILE, SYNC,
    apply_pack, atomic, child, clear_launch_reservation_locked,
    prepare, prepare_locked, read_rejoin_ack, reserve_launch_locked,
    restore_matching_session, session_matches,
)
from manager import Installation, exclusive, require_closed

_DEFAULT_PREPARE = prepare
STARTUP_TIMEOUT = 120
STARTUP_POLL = 0.25


def _clear_own_reservation(install, token):
    for attempt in range(20):
        try:
            with exclusive(install.profile):
                clear_launch_reservation_locked(install, expected_token=token)
            return
        except ValueError as error:
            if attempt == 19 or "Another mod operation" not in str(error):
                raise
            time.sleep(0.1)


def _restore_own_session(install, session, *, cleanup_files=()):
    for attempt in range(60):
        try:
            return restore_matching_session(
                install, session, cleanup_files=cleanup_files, check_closed=require_closed
            )
        except ValueError as error:
            if attempt == 59 or "Another mod operation" not in str(error):
                raise
            time.sleep(0.5)
    return False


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
        session = apply_pack(install, archive, args.hash, check_closed=require_closed)
        session_record = json.loads(session)
        token = session_record["token"]
        folder = install.game / SYNC
        started = folder / REJOIN_ACK_FILE
        rejoin = folder / REJOIN_FILE
        rejoin_session = folder / REJOIN_SESSION_FILE
        try:
            with exclusive(install.profile):
                if not session_matches(install, session):
                    raise ValueError("Lobby session changed before Crusader started.")
                if prepare is _DEFAULT_PREPARE:
                    prepare_locked(install, check_closed=require_closed)
                else:
                    prepare(install)
                if not session_matches(install, session):
                    raise ValueError("Lobby session changed before Crusader started.")
                offer = "wide-offer.txt" if session_record.get("scenario") else "offer.txt"
                signature = (folder / offer).read_text(encoding="utf-8").splitlines()[0]
                if signature != args.hash:
                    raise ValueError("The installed mods differ from the host's offer.")
                started.unlink(missing_ok=True)
                atomic(rejoin, str(args.lobby).encode())
                atomic(rejoin_session, token.encode("ascii"))
                reserve_launch_locked(install, token, args.lobby, ttl=STARTUP_TIMEOUT + 10)
                # Hold exclusive(profile) and the session-bound launch reservation so Restore
                # or another helper cannot modify the overlay or rejoin markers before Crusader
                # acknowledges this exact session token.
                import os
                os.startfile("steam://rungameid/3024040")
            pid = None
            deadline = time.monotonic() + STARTUP_TIMEOUT
            while True:
                pid = read_rejoin_ack(folder, args.lobby, token)
                if pid is not None:
                    break
                if not session_matches(install, session):
                    return
                if time.monotonic() >= deadline:
                    with exclusive(install.profile):
                        pid = read_rejoin_ack(folder, args.lobby, token)
                        if pid is not None:
                            clear_launch_reservation_locked(install, expected_token=token)
                            break
                    raise ValueError("Steam did not start the synced game in time. "
                                     "Close Crusader and use Restore my mods in the loader.")
                time.sleep(STARTUP_POLL)
            _clear_own_reservation(install, token)
        except Exception:
            _restore_own_session(install, session, cleanup_files=(rejoin, rejoin_session))
            raise
        # Restore only this session. A second lobby may restart this process and
        # hand off to its own helper before the first helper wakes up.
        wait_for_game(pid, 0xffffffff)
        _restore_own_session(install, session)
    finally:
        archive.unlink(missing_ok=True)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        ctypes.windll.user32.MessageBoxW(None, str(error), "Crusader lobby sync", 0x10)
        sys.exit(1)
