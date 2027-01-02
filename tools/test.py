"""Checks BridgeWerks on a throw-away server of its own, without a window and without touching anybody's worlds.
Usage: test.py [sums|bridges|cuts|rim|pairs|upgrade|towers|release|all]. sums needs no game: the rigger's sums against the span physics of Atlas Core, in seconds. ATLAS_CORE and ROPEWERKS point at the sources to build against, BUILD_AS keeps a second build beside the first.
bridges: strings, decks, loads, cuts and takes down bridges, starts the server again and looks at what is left. cuts: ten bridges cut on both sides, in still air and in a storm. rim: the ground goes from under a post, with the ZIP of Heavy World in HEAVY_WORLD also over a cave. pairs: two posts in one piece, joined on the ground or at the top. upgrade: a world of the published version, whose ZIPs lie in the folder PUBLISHED or in run/published, opened with this one. towers: the same with bridges between towers, with the three ZIPs named in PUBLISHED_TOWERS, a semicolon between them. release: what is in the ZIP, and does it start with nothing but itself and what it needs."""
import hashlib, json, os, re, shutil, socket, sqlite3, subprocess, sys, tempfile, time, zipfile
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).parent))
import build as b

REPO, GAME, DIST = b.REPO, b.G, b.DIST
RUN = REPO / "run/test"
OURS = ("bridgewerks", "atlasphysics", "ropewerks", "bridgerobot", "heavyworld")


def robot():
    b.main()
    src = REPO / "tests/BridgeRobot"
    refs = b.GAME + [GAME / "VintagestoryLib.dll", GAME / "Mods/VSEssentials.dll", *(b.OUT / f"{n}/{n}.dll" for n in ("AtlasCore", "RopeWerks", "BridgeWerks"))]
    dll = b.compile_mod("BridgeRobot", src, refs, src, warn_as_error=True)
    RUN.mkdir(parents=True, exist_ok=True)
    to = RUN / f"BridgeRobot{b.AS}.zip"
    with zipfile.ZipFile(to, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(dll, dll.name)
        z.write(src / "modinfo.json", "modinfo.json")
    for p in sorted(DIST.glob("*.zip")):
        print("ZIP_SHA256", p.name, hashlib.sha256(p.read_bytes()).hexdigest(), flush=True)
    return to


class Server:
    """A dedicated server in a folder of its own. Asks for a free port, and only ever ends the process it started."""
    def __init__(self, mods):
        self.data = Path(tempfile.mkdtemp(prefix="srv-", dir=b.scratch().dir))
        self.env = {k: v for k, v in os.environ.items() if not k.upper().startswith("VSLIVE_") and k.upper() not in ("DOTNET_STARTUP_HOOKS", "DOTNET_MODIFIABLE_ASSEMBLIES")}
        self.env.update(BRIDGE_TEST_MODE="1", APPDATA=str(self.data), LOCALAPPDATA=str(self.data))
        self.cmd = [str(GAME / "VintagestoryServer.exe"), "--dataPath", str(self.data)]
        self.opt = dict(cwd=self.data, env=self.env, creationflags=subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS)
        subprocess.run([*self.cmd, "--genconfig"], **self.opt, timeout=120, capture_output=True, check=True)
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0)); self.port = s.getsockname()[1]
        cfg = self.data / "serverconfig.json"
        c = json.loads(cfg.read_text("utf-8-sig"))
        c.update(AdvertiseServer=False, Ip="127.0.0.1", Port=self.port, Upnp=False, WhitelistMode=1)
        c["WorldConfig"].update(WorldName="BridgeTest", PlayStyle="creativebuilding", WorldType="superflat")
        cfg.write_text(json.dumps(c, indent=2), "utf-8")
        (self.data / "Mods").mkdir(exist_ok=True)
        for z in mods:
            shutil.copyfile(z, self.data / "Mods" / z.name)
        b.scratch().share_unpacked(self.data, mods)

    def run(self, commands, until, seconds):
        log = self.data / "Logs/server-main.log"
        log.unlink(missing_ok=True)
        text = b.Log(log).read
        started = time.monotonic()
        with (self.data / "console.txt").open("wb") as out:
            p = subprocess.Popen([*self.cmd, "--ip", "127.0.0.1", "--port", str(self.port)], **self.opt, stdin=subprocess.PIPE, stdout=out, stderr=subprocess.STDOUT)
            def wait(token, most):
                end = time.monotonic() + most
                while time.monotonic() < end and p.poll() is None:
                    t = text()
                    if token in t: return True
                    if "[Fatal]" in t: return False
                    time.sleep(.2)
                return False
            up = done = False
            try:
                if up := wait("Dedicated Server now running", 240):
                    up_after = time.monotonic() - started
                    for c in commands:
                        # The console takes two lines that come together for one. So each waits until the one before has been taken.
                        p.stdin.write((c + "\r\n").encode()); p.stdin.flush()
                        if not wait("Handling Console Command " + c, 60): print("the console did not take", c, flush=True)
                    done = wait(until, seconds)
                    print(f"up after {up_after:.0f} s, done after {time.monotonic() - started:.0f} s", flush=True)
            finally:
                if p.poll() is None:
                    p.stdin.write(b"/stop\r\n"); p.stdin.flush()
                    try: p.wait(60)
                    except subprocess.TimeoutExpired: p.kill(); p.wait()
        t = log.read_text("utf-8-sig", "replace") if log.is_file() else ""
        errors = [l for l in t.splitlines() if re.search(r"\[(Fatal|Error)\]", l) and any(m in l.lower() for m in OURS)]
        return up and done and p.returncode == 0, t, errors

    def drop(self, good=True):
        """Of a run that failed the logs stay, in run/failed. Everything else goes."""
        if not good:
            to = REPO / "run/failed" / f"{time.strftime('%m%d-%H%M%S')}-{self.data.name}"
            shutil.copytree(self.data / "Logs", to, dirs_exist_ok=True)
            if (self.data / "console.txt").exists(): shutil.copyfile(self.data / "console.txt", to / "console.txt")
            print("logs kept in", to.relative_to(REPO).as_posix(), flush=True)
        b.Scratch.clear(self.data)


def tell(name, ok, how=""):
    print(f"{'PASS' if ok else 'FAIL'} {name}: {how}", flush=True)
    return bool(ok)


def bridges(robot_zip, modes=(("all", 480), ("again", 180)), before=None, more=()):
    """Runs the parts one after the other on one world. With older ZIPs in before, the first part runs with those."""
    now = [DIST / f"{n}.zip" for n in ("atlasphysics", "ropewerks", "bridgewerks")]
    s = Server([*(before or now), *more, robot_zip])
    good = True
    try:
        for mode, most in modes:
            if before and mode != modes[0][0]:
                for z in before: (s.data / "Mods" / z.name).unlink()
                for z in now: shutil.copyfile(z, s.data / "Mods" / z.name)
                b.scratch().share_unpacked(s.data, now)
                before = None
            ended, text, errors = s.run([f"/bridgetest {mode}"], f"[bridgetest] DONE {mode}", most)
            lines = [l.split("[bridgetest] ", 1)[1] for l in text.splitlines() if "[bridgetest] " in l]
            print("\n".join(l[:1500] for l in lines), flush=True)
            good &= tell(f"the run '{mode}' ends, without an error in the log", ended and not errors, f"{len(errors)} errors")
            print("\n".join(e[:400] for e in errors[:8]), flush=True)
            good &= any(l.startswith("PASS") for l in lines) and not any(l.startswith("FAIL") for l in lines)
            if not ended: break
    finally:
        s.drop(good)
    return good


def sums():
    """The physics of a span and the sums of the mod, compiled together from their sources."""
    b.scratch(); d = b.OBJ / "Sums"; d.mkdir(parents=True, exist_ok=True)
    src = [REPO / "tests/Sums/Sums.cs", b.MOD / "src/Rigger.cs", *(p for n in ("Ribbon", "RopeLine", "RopeWay", "V3", "Air") if (p := b.ATLAS_WT / f"src/Physics/{n}.cs").exists())]
    (d / "Sums.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath></PropertyGroup>
<ItemGroup>{"".join(f'<Compile Include="{f}" />' for f in src)}<Reference Include="{GAME / 'VintagestoryAPI.dll'}" /></ItemGroup></Project>""", "utf-8")
    r = subprocess.run(["dotnet", "build", str(d), "-c", "Release", "-o", str(b.OUT / "Sums"), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false"], capture_output=True, text=True)
    if r.returncode: print("\n".join(sorted({l for l in r.stdout.splitlines() if "error" in l}))[:3000]); return False
    r = subprocess.run([str(b.OUT / "Sums/Sums.exe")], capture_output=True, text=True); print(r.stdout + r.stderr, flush=True)
    return r.returncode == 0


def release():
    version = json.loads((REPO / "BridgeWerks/modinfo.json").read_text("utf-8"))["version"]
    z = DIST / f"BridgeWerks_{version}.zip"
    with zipfile.ZipFile(z) as f:
        names = f.namelist()
    good = tell("the ZIP holds the mod and nothing of ours besides", not [n for n in names if n.endswith((".cs", ".pdb")) or "robot" in n.lower() or "hands" in n.lower()] and {"modicon.png", "LICENSE.txt", "modinfo.json", "BridgeWerks.dll"} <= set(names), f"{len(names)} files")
    s = Server([DIST / "atlasphysics.zip", DIST / "ropewerks.zip", z])
    try:
        ended, text, errors = s.run(["/time"], "Handling Console Command /time", 60)
        noise = [l for l in text.splitlines() if "[Warning]" in l and "bridgewerks" in l.lower()]
        good &= tell("it starts with what it needs and nothing else", ended and not errors and not noise and "bridgewerks" in text.lower(), f"{len(errors)} errors, {len(noise)} warnings")
        print("\n".join(l[:300] for l in (errors + noise)[:8]), flush=True)
        save = next((s.data / "Saves").glob("*.vcdbs"), None)
        con = sqlite3.connect(save); whole = con.execute("PRAGMA integrity_check").fetchone()[0]; con.close()
        good &= tell("the world it leaves is whole", whole == "ok", whole)
    finally:
        s.drop(good)
    return good


if __name__ == "__main__":
    what = sys.argv[1:] or ["all"]
    good = True
    if {"sums", "all"} & set(what): good &= sums()
    if what != ["sums"]:
        z = robot()
        if what == ["build"]: sys.exit()
    if {"bridges", "all"} & set(what): good &= bridges(z)
    if "cuts" in what: good &= bridges(z, (("cuts", 400),))
    if "upgrade" in what:
        old = sorted(Path(os.environ.get("PUBLISHED") or REPO / "run/published").glob("*.zip"))
        print("published:", ", ".join(z.name for z in old), flush=True)
        good &= tell("the three published ZIPs are there", len(old) == 3) and bridges(z, (("old", 200), ("upgraded", 200)), old)
    if "towers" in what:
        old = [Path(p) for p in os.environ.get("PUBLISHED_TOWERS", "").split(";") if p]
        print("published:", ", ".join(p.name for p in old), flush=True)
        good &= tell("the three published ZIPs with towers are there", len(old) == 3 and all(p.is_file() for p in old)) and bridges(z, (("oldtowers", 240), ("newtowers", 240)), old)
    if "rim" in what:
        heavy = [Path(p) for p in [os.environ.get("HEAVY_WORLD")] if p]
        good &= tell("Heavy World is there for the caves", all(p.is_file() for p in heavy), heavy[0].name if heavy else "not asked for") and bridges(z, (("rim", 240),), more=heavy)
    if "pairs" in what: good &= bridges(z, (("pairs", 300),))
    if "steps" in what: good &= bridges(z, (("steps", 700),))
    if {"release", "all"} & set(what): good &= release()
    print("ALL PASS" if good else "SOMETHING FAILED")
    sys.exit(not good)
