"""Build and certify the stock Steam version of Twinwall March. No plugin is installed."""
import argparse
from contextlib import ExitStack
import hashlib
import json
import secrets
import shutil
import socket
import subprocess
import tempfile
import time
import zipfile
from pathlib import Path

from play_wide import prepare_lords, write_plan
from probe import compile_engine, wide_environment
from generate import generate, layout
from Shared.game import GAME_NAME, NO_WINDOW, emit_output, find_game, hidden_stdio

HERE = Path(__file__).resolve().parent
TITLE, SEED = "Twinwall March", 113


def certify(game, work, map_file, roster):
    data = game / (GAME_NAME + "_Data")
    exe = compile_engine(data, work, expanded=True, navigation=True, window=True)
    shutil.copyfile(map_file, work / "six-keeps.map")
    keeps = [(x,y) for tool,x,y,size,seat in layout("2v4",SEED,"twinwall") if tool==60]
    (work/"keeps.txt").write_text("".join(f"{x} {y}\n" for x,y in keeps),encoding="ascii")
    (work/"seed.txt").write_text(str(SEED),encoding="ascii")
    (work/"lords.txt").write_text("\n".join(str(p)+"\t"+str(c) for p,c in roster),encoding="utf-8")
    def command(folder, phase):
        return [str(exe),str(data),str(folder),"match-800-"+phase]
    for phase in ("castle","castle-load"):
        with hidden_stdio(encoding="utf-8") as stdio:
            subprocess.run(command(work,phase),cwd=work,env=wide_environment(),timeout=120,check=True,
                           creationflags=NO_WINDOW,**stdio)

    with socket.socket() as reserve:
        reserve.bind(("127.0.0.1",0))
        port=reserve.getsockname()[1]
    key=secrets.token_hex(16)
    clients=[]
    deadline=time.monotonic()+150
    try:
        for seat in (1,2):
            child=work/str(seat)
            child.mkdir()
            for filename in ("lords.txt","keeps.txt","seed.txt","wide-runtime.bin"):
                shutil.copyfile(work/filename,child/filename)
            shutil.copyfile(map_file,child/"coop.map")
            (child/"save-path.txt").write_text(str(child/"test.sav"),encoding="utf-8")
            (child/"coop.txt").write_text(f"{seat}\n127.0.0.1\n{port}\n{key}\nnew\n127.0.0.1\n",encoding="ascii")
            client_stack=ExitStack()
            try:
                log=client_stack.enter_context((child/"client.log").open("w",encoding="utf-8"))
                stdio=client_stack.enter_context(hidden_stdio(stdout=log,stderr=subprocess.STDOUT,encoding="utf-8"))
                process=subprocess.Popen(command(child,"castle-peer"),cwd=child,env=wide_environment(),
                                         creationflags=NO_WINDOW,**stdio)
            except BaseException:
                client_stack.close()
                raise
            clients.append((process,child,client_stack))
            if seat==1:
                while "Waiting for your ally." not in (child/"client.log").read_text(encoding="utf-8",errors="replace"):
                    if process.poll() is not None or time.monotonic()>deadline:
                        if process.poll() is None:
                            process.kill()
                            process.wait()
                        client_stack.close()
                        if "Waiting for your ally." in (child/"client.log").read_text(encoding="utf-8",errors="replace"):
                            break
                        raise RuntimeError("Host did not open: "+(child/"client.log").read_text(encoding="utf-8",errors="replace"))
                    time.sleep(.1)
        for process,child,client_stack in clients:
            result=process.wait(timeout=max(1,deadline-time.monotonic()))
            client_stack.close()
            report=(child/"client.log").read_text(encoding="utf-8")
            emit_output(report,end="\n",flush=True)
            if result:
                raise RuntimeError("Twinwall local multiplayer verification failed.")
    finally:
        for process,child,client_stack in clients:
            if process.poll() is None:
                process.kill()
                process.wait()
            client_stack.close()


def build(game, output):
    with tempfile.TemporaryDirectory(prefix="twinwall-release-") as tmp:
        work=Path(tmp)
        stage=work/"package"
        profile=stage/"profile"
        map_file,_=generate(game,profile/"Maps","2v4",SEED,title=TITLE,landscape="twinwall")
        prepare_lords(work,"twinwall",800)
        roster=[]
        for i,line in enumerate((work/"lords.txt").read_text(encoding="utf-8").splitlines()):
            lord,castle=map(Path,line.split("\t"))
            if i:
                name=lord.stem if i<=2 else "Twinwall Sapper" if i==3 else "Twinwall Marshal"
                folder=profile/"CustomLords"/name
                folder.mkdir(parents=True)
                shutil.copyfile(lord,folder/(name+".lordjson"))
                shutil.copyfile(castle,folder/castle.name)
                for portrait in lord.parent.glob("*.png"):
                    shutil.copyfile(portrait,folder/portrait.name)
                lord,castle=folder/(name+".lordjson"),folder/castle.name
            roster.append((lord,castle))
        certify(game,work,map_file,roster)
        for name in ("Twinwall March.md","Install Twinwall March.ps1","Install Twinwall March.cmd"):
            shutil.copyfile(HERE/name,stage/name)
        (stage/"manifest.json").write_text(json.dumps({p.relative_to(profile).as_posix():
            hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(profile.rglob("*")) if p.is_file()},indent=2))
        output.parent.mkdir(parents=True,exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=output.parent,delete=False,suffix=".zip") as dest:
            temp=Path(dest.name)
        try:
            with zipfile.ZipFile(temp,"w",zipfile.ZIP_DEFLATED) as archive:
                for path in sorted(stage.rglob("*")):
                    if path.is_file(): archive.write(path,path.relative_to(stage))
            temp.replace(output)
        finally:
            temp.unlink(missing_ok=True)


def check_wide(game):
    """Verify the native castles, then both human seats and their replayed checkpoint."""
    with tempfile.TemporaryDirectory(prefix="twinwall-1600-") as tmp:
        work=Path(tmp)
        data=game/(GAME_NAME+"_Data")
        exe=compile_engine(data,work,expanded=True,navigation=True,window=True)
        write_plan(work,SEED,1600,"twinwall")
        prepare_lords(work,"twinwall")
        for phase in ("write","keeps","castle","castle-load"):
            with hidden_stdio(encoding="utf-8") as stdio:
                subprocess.run([str(exe),str(data),str(work),"match-1600-"+phase],
                               cwd=work,env=wide_environment(),timeout=180,check=True,creationflags=NO_WINDOW,
                               **stdio)
        from check_coop import check
        # Reuse this exact native map for both halves of the multiplayer check.
        host_map=work/"1600"/str(SEED)/"twinwall"/"six-keeps.map"
        host_map.parent.mkdir(parents=True)
        shutil.copyfile(work/"six-keeps.map",host_map)
        for resume in (False,True):
            check(1600,work,resume,"twinwall",SEED)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("output",type=Path,nargs="?")
    p.add_argument("--check-wide",action="store_true",help="Run the experimental 1600 castle check without publishing")
    args=p.parse_args()
    if args.check_wide:
        check_wide(find_game())
    elif args.output:
        build(find_game(),args.output.resolve())
    else:
        p.error("Specify the output ZIP or --check-wide.")
