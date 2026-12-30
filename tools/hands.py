"""Plays BridgeWerks in the real game window (the editor without a screen), with keys and mouse, as a survival player. Needs the vs-live repository beside this one.
Usage: hands.py ten,thirty,... [build]. The parts run one after the other in one world: make, ten, thirty, lead, snap, cut, mend (a new rope for a cut one), chain, towers, gives (a tower of hay gives way), pairs (two posts in one piece), edge (posts one block behind the edge), light (a person on three bays), across (needs the grapnel of RopeWerks), reload (loads the world again), after (the bridge of ten), hangs (the cut one), down.
VSLIVE_ROOT points at the editor, ATLAS_CORE and ROPEWERKS at the sources to build against, CLIENT_PORT and SIZE=1280x720 are optional. Pictures end up in run/hands, and the logs of a run that failed. An empty file called stop there ends the run in an orderly way."""
import importlib.util, json, os, re, shutil, subprocess, sys, time, uuid, zipfile
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).parent))
import build as b

REPO, GAME = b.REPO, b.G
ROOT = Path(os.environ.get("VSLIVE_ROOT", REPO.parent / "vs-live"))
parts = sys.argv[1].split(",")

b.main()
src = REPO / "tests/BridgeHands"
refs = b.GAME + [GAME / n for n in ("VintagestoryLib.dll", "Mods/VSEssentials.dll", "Lib/0Harmony.dll")] + [b.OUT / f"{n}/{n}.dll" for n in ("AtlasCore", "RopeWerks", "BridgeWerks")]
hands = b.compile_mod("BridgeHands", src, refs, src)
if parts == ["build"]: sys.exit()

tag = uuid.uuid4().hex[:6]
keep, run = REPO / f"run/hands/{tag}", b.scratch().dir
mods, shots = run / "data/Mods", keep / "shots"
mods.mkdir(parents=True); shots.mkdir(parents=True)
for n in ("atlasphysics", "ropewerks", "bridgewerks"): shutil.copyfile(b.DIST / f"{n}.zip", mods / f"{n}.zip")
with zipfile.ZipFile(mods / "bridgehands.zip", "w") as f: f.write(hands, hands.name); f.write(src / "modinfo.json", "modinfo.json")
b.scratch().share_unpacked(run / "data", list(mods.glob("*.zip")))

# The scripts of the editor have a module called build as well.
sys.modules.pop("build"); sys.path[:] = [p for p in sys.path if Path(p or ".").resolve() != Path(__file__).resolve().parent]
os.environ["VSLIVE_API_PORT"] = os.environ.get("CLIENT_PORT", "47860")
sys.path.insert(0, str(ROOT / "scripts/harness/hotload8"))
import test as h
spec = importlib.util.spec_from_file_location("cb1", ROOT / "scripts/harness/crossbow1/test.py"); cb1 = importlib.util.module_from_spec(spec); spec.loader.exec_module(cb1)

def shot(to):
    """A busy computer may not draw a picture in time. That is no reason to end the run."""
    for _ in range(4):
        try: return cb1.save_shot_fast(to)
        except Exception as e: why = e; time.sleep(2)
    print(f"NO PICTURE {to.name}: {why}", flush=True)

blank = run / "blank"; (blank / "assets/bridgeblank/lang").mkdir(parents=True); (blank / "assets/bridgeblank/lang/en.json").write_text("{}")
(blank / "modinfo.json").write_text(json.dumps(dict(type="content", modid="bridgeblank", name="Blank", version="0.0.1", dependencies={"game": "1.22.0"})))
env = {k: v for k, v in os.environ.items() if k not in ("VSLIVE_TEST_WORLD", "VSLIVE_MCP_TOKEN")}
env.update(VSLIVE_DATA_PATH=str(run / "data"), VSLIVE_PREFS_PATH=str(run / "prefs.json"), VSLIVE_MCP_AGENTS_PATH=str(run / "agents.json"), VSLIVE_LAYOUT_PROFILE="bridge-" + tag, VSLIVE_MUTE="1", VSLIVE_HEADLESS="1", VSLIVE_SCRUB_SIGNIN="1")
for k in ("VSLIVE_DATA_PATH", "VSLIVE_PREFS_PATH", "VSLIVE_MCP_AGENTS_PATH"): os.environ[k] = env[k]
world = "bridge-" + tag; log = b.Log(run / "data/Logs/client-main.log"); t0 = time.time(); good = True

def say(*a):
    global good
    t = " ".join(map(str, a)); good &= not t.startswith("FAIL"); print(f"[{time.time() - t0:4.0f}s]", t, flush=True)

# On a busy computer the game may need longer than one request waits for. Ask again, for as long as it is alive.
def ask(path, body, seconds=180): h.wait(lambda: (h.api(path, body), True)[1], seconds)
def settle():
    try: h.ready(world)
    except OSError as e: say("slow:", str(e)[:120]); ask("dialogs/close", {}); h.wait(lambda: h.api("status")["paused"] is False, 180)
    for c in ("/time set 11:00", "/time speed 0", "/weather setprecip -1", "/weather acp 0", "/weather setw lightbreeze", "/gamemode survival"): ask("command", {"text": c})
    ask("viewport", {"mode": "free", "cameraMode": "firstperson"}); time.sleep(2)

def again():
    """Leaves the world and enters it again. The call answers while the old world is still there. Whoever takes that for the new one sends commands into a game that is loading, and it goes back to its menu."""
    errors(); ask("world/reload", {})
    for inside, most in ((False, 60), (True, 300)):
        end = time.time() + most; phase = None
        while phase is None or (phase == "in world") != inside:
            if time.time() > end: say("FAIL the world was not", "entered again" if inside else "left", f"in {most} seconds, it is: {phase}"); return False
            time.sleep(.2)
            try: phase = h.api("status").get("phase")
            except OSError: phase = None      # no answer says nothing
    settle(); say("the world is loaded again"); return True

errs = set()
def errors():
    """A server begins new logs with every world, so they are read before that and at the end."""
    for f in ("client-main.log", "server-main.log"):
        at = run / "data/Logs" / f
        if at.exists(): errs.update(l[20:320] for l in at.read_text("utf-8", "replace").splitlines() if re.search(r"\[(Error|Fatal)\]", l))

wide, high = os.environ.get("SIZE", "1280x720").split("x"); start = subprocess.STARTUPINFO(); start.dwFlags |= subprocess.STARTF_USESHOWWINDOW; start.wShowWindow = 4
ed = subprocess.Popen([str(ROOT / "bin/VsLive.Editor.exe"), "--headless", "--play", "--width", wide, "--height", high, "--api-port", str(h.G), "--world", world, "--mod", str(blank)], cwd=ROOT, env=env, startupinfo=start)
try:
    h.wait(lambda: h.editor("state").get("pid") == ed.pid, 120)
    settle(); say("in world"); seen = 0; short = False
    for part in parts:
        if short and part in ("reload", "after", "hangs", "down"): say("SKIPPED", part + ": the bridge of ten blocks did not get its whole deck"); continue
        say("----", part)
        if part == "reload":
            if again(): continue
            break
        lines = lambda: [l.split("[hands] ", 1)[1] for l in log.read().splitlines() if "[hands] " in l]
        # the log may have been started anew with the world
        seen = min(seen, len(lines())); ask("command", {"text": ".hands " + part}); end = time.time() + 420; done = False
        while time.time() < end and not done:
            now = lines()
            for t in now[seen:]:
                if t.startswith("SHOT "): shot(shots / (t[5:].strip() + ".png"))
                elif t.startswith("DONE"): done = True
                else: say(t[:600])
            seen = len(now); time.sleep(.1)
            if done and part == "ten": short = not any(t.startswith("PASS and the rest from the post") for t in now)
            if (run / "data/Logs/client-crash.log").exists(): say("FAIL the game crashed"); break
            if (keep / "stop").exists(): say("FAIL stopped by hand"); break
        if not done: say("FAIL the part did not come to an end"); break
finally:
    try: cb1.stop_and_close_editor(ed.pid)
    except Exception as e:
        say("FAIL the game did not close by itself:", e)      # only what was started here is ended
        q = "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*" + world + "*' -and $_.Name -like 'VsLive.E*' } | ForEach-Object { taskkill /F /PID $_.ProcessId }"
        print(subprocess.run(["powershell", "-NoProfile", "-Command", q], capture_output=True, text=True).stdout)
    for n in ("clientsettings.json", "clientsettings.json.bkp", "clientsettings.bkp"): (run / "data" / n).unlink(missing_ok=True)   # these copies hold sign-in data
    errors()
    say("FAIL" if errs else "PASS", "no errors in the logs of the game:", len(errs)); print("\n".join(sorted(errs)[:12])); print("pictures:", shots)
    if not good: shutil.copytree(run / "data/Logs", keep / "Logs", dirs_exist_ok=True)
sys.exit(not good)
