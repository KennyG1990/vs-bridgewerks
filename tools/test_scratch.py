"""Checks that a run cleans up after itself: normal end, crash, killed, two at once, and a shared copy with a hole. No game needed, a few seconds."""
import os, sys, zipfile, hashlib, time, subprocess, shutil, tempfile
from pathlib import Path
sys.dont_write_bytecode=True
REPO=Path(__file__).resolve().parents[1]; mode=sys.argv[2] if len(sys.argv)>2 else "main"; S=Path(sys.argv[1]) if len(sys.argv)>1 else Path(tempfile.mkdtemp()); os.environ["BRIDGEWERKS_TMP"]=str(S/"root")
sys.path.insert(0,str(REPO/"tools")); import build as b
Z=S/"some.zip"
if not Z.exists():
    with zipfile.ZipFile(Z,"w") as f:
        f.writestr("modinfo.json","{}"); f.writestr("assets/a/b.json","x"*50); f.writestr("assets/c.json","y")
def game(data):     # what the game does with a ZIP
    to=data/"Cache/unpack"/f"{Z.name}_{hashlib.sha1(Z.read_bytes()).hexdigest()[:12]}"; made=0
    if not to.exists():
        with zipfile.ZipFile(Z) as f: f.extractall(to); made=len(f.namelist())
    return made
def run(name):
    d=b.scratch().dir/name; (d/"Mods").mkdir(parents=True); ok=b.scratch().share_unpacked(d,[Z]); return d,ok,game(d)
if mode=="child-crash": run("srv-x"); (Path(os.environ["TEMP"])/"left").write_text("x"); raise SystemError("on purpose")
if mode=="child-second": d,ok,n=run("srv-y"); print("shared" if ok else "own", n); sys.exit()
if mode=="child-hang": run("srv-z"); print("up",flush=True); time.sleep(60)
root=S/"root"; un=root/"unpack"; res=[]
def ok(name,x): res.append(bool(x)); print("PASS" if x else "FAIL",name)
def runs(): return [p for p in root.glob("run-*")]
me=[sys.executable,"-I",__file__,str(S)]
d,shared,n=run("srv-1"); ok("the first run unpacks once",shared and n==3)
b.Scratch.clear(d); ok("its folder is gone, the shared copy is whole",not d.exists() and len([p for p in un.rglob("*") if p.is_file()])==3)
d,shared,n=run("srv-2"); ok("the second one unpacks nothing",shared and n==0)
r=subprocess.run([*me,"child-second"],capture_output=True,text=True); ok("one that runs beside it uses a copy of its own",r.stdout.strip()=="own 3")
ok("and leaves nothing",len(runs())==1)
next(un.rglob("c.json")).unlink(); b.scratch().share_unpacked(d,[Z]); ok("a copy with a hole is made anew",game(d)==3)
b._scratch.drop(); ok("nothing is left after the end",runs()==[] and len([p for p in un.rglob("*") if p.is_file()])==3)
r=subprocess.run([*me,"child-crash"],capture_output=True,text=True); ok("nor after a crash",r.returncode==1 and "on purpose" in r.stderr and runs()==[] and len([p for p in un.rglob("*") if p.is_file()])==3)
p=subprocess.Popen([*me,"child-hang"],stdout=subprocess.PIPE,text=True); p.stdout.readline(); p.kill(); p.wait(); left=runs(); ok("one that was killed leaves its folder",len(left)==1)
b._scratch=None; b.scratch(); ok("which stays while it is young",left[0].exists()); b._scratch.drop()
os.utime(left[0],(1,1)); b._scratch=None; b.scratch(); ok("and goes after a day, the shared copy stays",not left[0].exists() and len([p for p in un.rglob("*") if p.is_file()])==3); b._scratch.drop()
l=S/"a.log"; l.write_text("one\n"); g=b.Log(l); a=g.read(); l.write_text("one\ntwo\n"); ok("a log that grows is read again",a=="one\n" and g.read()=="one\ntwo\n"); l.unlink(); ok("one that is gone is empty",g.read()=="")
shutil.rmtree(S,ignore_errors=True); print("ALL PASS" if all(res) else "SOMETHING FAILED"); sys.exit(not all(res))
