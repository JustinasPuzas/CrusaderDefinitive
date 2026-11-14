"""Relay a fresh Captain battlefield snapshot to one signed-in Codex Terra chat."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import threading
import time
import uuid
import zlib

ROOT = Path(os.environ.get("CAPTAIN_ADVISER_DIR") or Path(os.environ["LOCALAPPDATA"]) / "CrusaderCaptain/adviser")
POSTURES = ["balanced", "fortify", "raid", "assault"]
FOCUSES = ["balanced", "mobile", "ranged", "heavy"]
NAMES = {22:"archer",23:"crossbow",24:"spearman",25:"pikeman",26:"maceman",27:"swordsman",
         28:"knight",39:"catapult",40:"trebuchet",58:"siege tower",59:"ram",60:"shield",
         61:"ballista",70:"Arabian archer",71:"slave",72:"slinger",73:"assassin",74:"horse archer",
         75:"Arabian swordsman",76:"fire thrower",77:"fire ballista",78:"camel lancer",
         79:"healer",80:"eunuch",81:"ambusher",82:"skirmisher",83:"heavy camel",84:"sapper",85:"demolisher"}
PALETTE = [(66,57,51),(187,158,109),(107,146,86),(149,126,110),(58,127,241),
           (234,74,68),(218,103,212),(18,57,137),(137,28,26),(134,40,128),(255,246,178),
           (245,156,62),(162,91,15)]
SCHEMA = {"type":"object","properties":{"posture":{"type":"string","enum":POSTURES},
          "focus":{"type":"string","enum":FOCUSES},"reason":{"type":"string"}},
          "required":["posture","focus","reason"],"additionalProperties":False}


def draw_map(state, path):
    scale = 8
    size = 64 * scale
    pixels = [bytearray(size) for _ in range(size)]
    for y, row in enumerate(state["terrain"]):
        strip = b"".join(bytes([{"#":0,".":1,"o":2,"^":3}[c]]) * scale for c in row)
        for dy in range(scale):
            pixels[y*scale+dy][:] = strip
    rivals = sorted({entity[0] for entity in state["buildings"]+state["units"] if entity[0] != state["seat"]})
    def draw(entity, radius, building=False):
        owner, kind, tx, ty = entity
        x = (tx-state["mapLeft"])*scale//state["tileStep"]
        y = (ty-state["mapTop"])*scale//state["tileStep"]
        team = 0 if owner == state["seat"] else min(3,1+rivals.index(owner))
        color = ((7,8,9,12) if building else (4,5,6,11))[team]
        keep = building and 40 <= kind <= 44
        for py in range(max(0,y-radius),min(size,y+radius+1)):
            for px in range(max(0,x-radius),min(size,x+radius+1)):
                edge = max(abs(px-x),abs(py-y)) == radius
                pixels[py][px] = 10 if keep and edge else color
    for x,y in state.get("walls",[]):
        draw((state["seat"],0,x,y),1,True)
    for b in state["buildings"]:
        if not 40 <= b[1] <= 44:
            draw(b,3,True)
    for u in state["units"]:
        draw(u,2)
    for b in state["buildings"]:
        if 40 <= b[1] <= 44:
            draw(b,6,True)
    def chunk(name,data):
        return struct.pack(">I",len(data))+name+data+struct.pack(">I",zlib.crc32(name+data)&0xffffffff)
    raster = b"".join(b"\0"+row for row in pixels)
    path.write_bytes(b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",size,size,8,3,0,0,0))+
                     chunk(b"PLTE",bytes(v for rgb in PALETTE for v in rgb))+chunk(b"IDAT",zlib.compress(raster))+chunk(b"IEND",b""))


def packet(state):
    seats = {}
    for owner,kind,x,y in state["units"]:
        seats.setdefault(owner,Counter())[NAMES.get(kind,"unit "+str(kind))] += 1
    fields = ("match","tick","seat","phase","posture","focus","gold","food","wood","stone","population","housing","nearKeep")
    data = {k:state[k] for k in fields}
    for key in ("peaceMinutes","peaceTicksRemaining","sincePeaceEnded","ironMines","bakeries","peasantsAvailable"):
        if key in state:
            data[key] = state[key]
    data["armiesBySeat"] = seats
    data["keeps"] = [b for b in state["buildings"] if 40 <= b[1] <= 44]
    return ("Advise the Captain in Stronghold Crusader from this single current observation. Examine the attached tactical map. "
            "Blue is your seat. Opponents, in seat order, are red, magenta and orange when present. Bright dots are troops, darker squares are buildings, "
            "yellow outlines mark keeps. Green is oasis influence, gray-brown is higher ground, dark ground is disconnected. "
            "During peace this seat can build and trade. Recruitment and military orders unlock at the end. "
            "peaceTicksRemaining and sincePeaceEnded use 2,400 ticks per game minute. "
            "nearKeep counts enemies within 75 tiles. Choose one strategic posture and recruitment focus from the schema, "
            "with one short reason grounded in this frame. The local controller handles movement, budget and emergencies. "
            "Use only the packet and map. Return JSON only.\n"+json.dumps(data,separators=(",",":")))


def relay(exe, chat, state, folder, stop):
    with tempfile.TemporaryDirectory(prefix="captain-advice-") as work:
        stage = Path(work)
        image, schema, answer = (stage / n for n in ("map.png","schema.json","answer.json"))
        draw_map(state,image)
        schema.write_text(json.dumps(SCHEMA),encoding="utf-8")
        # Desktop can retain a writer lock even while its chat is idle. Fork that
        # chat once and keep the returned thread ID for subsequent decisions.
        session = ROOT / ("controller-"+chat+".txt")
        active = str(uuid.UUID(session.read_text().strip())) if session.exists() else chat
        def call(mode, thread_id):
            cmd = [exe,"exec","-s","read-only",mode,"--json","--skip-git-repo-check","-m","gpt-6.1-terra",
                   "--output-schema",str(schema),"-o",str(answer),"-i",str(image),thread_id,"-"]
            with subprocess.Popen(cmd,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
                                  text=True,encoding="utf-8",errors="replace",cwd=folder,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as child:
                message=packet(state)
                deadline=time.monotonic()+100
                while not stop.is_set() and time.monotonic()<deadline:
                    try:
                        stdout,stderr=child.communicate(message,timeout=0.5)
                        return subprocess.CompletedProcess(cmd,child.returncode,stdout,stderr)
                    except subprocess.TimeoutExpired:
                        message=None
                child.kill()
                child.communicate()
                raise RuntimeError("Match ended or Terra timed out.")
        result = call("resume",active)
        if result.returncode and "already has an active writer" in (result.stderr+result.stdout):
            result = call("fork",active)
            if not result.returncode:
                event = next((e for e in map(json.loads,result.stdout.splitlines()) if e.get("type")=="thread.started"),None)
                if not event:
                    raise RuntimeError("Codex did not return its live chat ID")
                live_id = str(uuid.UUID(event["thread_id"]))
                session.write_text(live_id,encoding="ascii")
                print("Live Terra chat: "+live_id,flush=True)
        if result.returncode or not answer.is_file():
            raise RuntimeError(result.stderr[-1400:] or "Codex returned no plan")
        plan = json.loads(answer.read_text(encoding="utf-8-sig"))
        if plan.get("posture") not in POSTURES or plan.get("focus") not in FOCUSES:
            raise ValueError("Unknown strategy from Codex")
        statefile = folder/"state.json"
        latest = json.loads(statefile.read_text(encoding="utf-8-sig"))
        if (latest["match"] != state["match"] or latest["tick"] - state["tick"] > 3000
                or (not state.get("checkpoint") and time.time()-statefile.stat().st_mtime > 35)):
            print("Discarded an outdated plan.",flush=True)
            return False
        plan.update(match=state["match"],tick=state["tick"])
        pending = folder/"plan.pending"
        pending.write_text(json.dumps(plan),encoding="utf-8")
        os.replace(pending,folder/"plan.json")
        print("Tick {} | {} / {} | {}".format(state["tick"],plan["posture"],plan["focus"],plan["reason"]),flush=True)
        return True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--chat",help="Codex chat UUID to use and remember on this PC")
    parser.add_argument("--once",action="store_true",help="Exit after one decision")
    parser.add_argument("--match",help=argparse.SUPPRESS)
    parser.add_argument("--parent",type=int,help=argparse.SUPPRESS)
    args = parser.parse_args()
    if bool(args.match)!=bool(args.parent):
        parser.error("Match and parent are required together.")
    match=uuid.UUID(args.match).hex if args.match else None
    ROOT.mkdir(parents=True,exist_ok=True)
    config = ROOT/"terra-thread.txt"
    if args.chat:
        config.write_text(str(uuid.UUID(args.chat)),encoding="ascii")
    if not config.is_file():
        parser.error("Pass --chat followed by the UUID of your Captain strategy chat on this PC.")
    chat = str(uuid.UUID(config.read_text().strip()))
    exe = shutil.which("codex.exe")
    if not exe:
        bins = (Path(os.environ["LOCALAPPDATA"])/"OpenAI/Codex/bin").glob("*/codex.exe")
        exe = next((str(p) for p in sorted(bins,key=lambda p:p.stat().st_mtime,reverse=True)),None)
    if not exe:
        parser.error("Sign in to Codex and add its CLI to PATH on the host PC.")
    # An OS lock also releases if the adviser is forcibly closed.
    import msvcrt
    with (ROOT/"wrapper.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
        except OSError:
            if match:
                return
            parser.error("The Captain adviser is already running.")
        stop = threading.Event()
        folder=ROOT/match if match else ROOT
        folder.mkdir(exist_ok=True)
        lease = folder/"listening"
        if match:
            import ctypes
            kernel=ctypes.WinDLL("kernel32",use_last_error=True)
            kernel.OpenProcess.restype=ctypes.c_void_p
            handle=kernel.OpenProcess(0x00100000,False,args.parent)
            if not handle:
                return
            def watch_parent():
                try:
                    kernel.WaitForSingleObject(ctypes.c_void_p(handle),0xffffffff)
                finally:
                    stop.set()
                    kernel.CloseHandle(ctypes.c_void_p(handle))
            threading.Thread(target=watch_parent,daemon=True).start()
        def heartbeat():
            while not stop.is_set():
                lease.touch()
                stop.wait(10)
        thread = threading.Thread(target=heartbeat,daemon=True)
        started = time.time()
        thread.start()
        try:
            print("Terra adviser ready. Start or continue a Captain match. Close this window to stop.",flush=True)
            last = None
            while not stop.is_set():
                candidates=folder.glob("state.json") if match else ROOT.glob("*/state.json")
                files = [p for p in candidates if p.stat().st_mtime >= (started-1 if match else max(started-1,time.time()-35))]
                if files:
                    statefile = max(files,key=lambda p:p.stat().st_mtime)
                    try:
                        state = json.loads(statefile.read_text(encoding="utf-8-sig"))
                        key = (state["match"],state["tick"])
                        if key != last and (state.get("checkpoint") or time.time()-statefile.stat().st_mtime<35):
                            last = key
                            if relay(exe,chat,state,statefile.parent,stop) and args.once:
                                for _ in range(100):
                                    time.sleep(.25)
                                    newest = json.loads(statefile.read_text(encoding="utf-8-sig"))
                                    if newest.get("appliedTick") == state["tick"]:
                                        print("Captain applied the plan.",flush=True)
                                        return
                                raise RuntimeError("Plan published, game acknowledgement timed out.")
                            if not state.get("checkpoint"):
                                stop.wait(60)
                    except (OSError,ValueError,RuntimeError,subprocess.SubprocessError) as error:
                        print(str(error),flush=True)
                        if args.once:
                            raise SystemExit(1)
                        stop.wait(60)
                stop.wait(1)
        finally:
            stop.set()
            thread.join()
            lease.unlink(missing_ok=True)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
