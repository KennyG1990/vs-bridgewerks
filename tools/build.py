"""Compile Atlas Core, RopeWerks, and BridgeWerks from main, and package clean standalone ZIPs into run/dist.
Zero .cs source files and zero vs-live references enter the release archives."""
import atexit, hashlib, json, msvcrt, os, shutil, subprocess, sys, tempfile, time, zipfile, _winapi
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
MOD = Path(os.environ.get("BRIDGEWERKS", REPO / "BridgeWerks"))        # another state of this mod, to compare with
G = Path(os.environ["APPDATA"]) / "Vintagestory"
ATLAS_WT = Path(os.environ.get("ATLAS_CORE", REPO.parent / "vs-atlas-core")) / "AtlasCore"
ROPEWERKS = Path(os.environ.get("ROPEWERKS", REPO.parent / "vs-ropewerks")) / "RopeWerks"

# BUILD_AS keeps a second build beside the first, for example against released versions of the other two mods.
AS = os.environ.get("BUILD_AS", "")
WORK = REPO / f"run/build{AS}"
OBJ = WORK / "obj"
OUT = WORK / "out"
DIST = REPO / f"run/dist{AS}"

GAME = [
    G / "VintagestoryAPI.dll",
    G / "Lib/protobuf-net.dll",
    G / "Lib/cairo-sharp.dll",
    G / "Mods/VSSurvivalMod.dll",
]
HARMONY = G / "Lib/0Harmony.dll"

class Scratch:
    """One folder for everything that a run needs only while it lasts, TEMP included. It goes when the program ends, also after a failure. A run that was killed leaves its folder, and a later one clears it away after a day.
    It lies in BRIDGEWERKS_TMP, or in a folder for this mod below the .tmp that the repository lies in, or in run/tmp."""
    def __init__(self):
        near = next((p for p in REPO.parents if p.name == ".tmp"), None)
        self.root = Path(os.environ.get("BRIDGEWERKS_TMP") or (near / "bridgewerks" if near else REPO / "run/tmp"))
        self.root.mkdir(parents=True, exist_ok=True)
        for old in self.root.glob("run-*"):
            if time.time() - old.stat().st_mtime > 86400: self.clear(old)
        self.dir = Path(tempfile.mkdtemp(prefix="run-", dir=self.root))
        (self.dir / "temp").mkdir()
        os.environ["TEMP"] = os.environ["TMP"] = tempfile.tempdir = str(self.dir / "temp")
        self.lock = None
        atexit.register(self.drop)

    @staticmethod
    def clear(folder):
        for link in (folder / "Cache/unpack", *folder.glob("*/Cache/unpack")):
            if link.is_junction(): os.rmdir(link)       # only the way there, never what lies behind it
        for _ in range(10):
            shutil.rmtree(folder, ignore_errors=True)
            if not folder.exists(): return
            time.sleep(.5)
        print("could not be deleted:", folder.name, flush=True)

    def drop(self):
        self.clear(self.dir)
        if self.lock: self.lock.close()

    def share_unpacked(self, data, zips):
        """The game unpacks every mod anew into each data folder, 640 files a time, but takes what is there already. So all runs share one place for that, one at a time. A second run beside it unpacks for itself.
        The game does not look whether something is missing in there. That is done here."""
        there = self.root / "unpack"
        there.mkdir(exist_ok=True)
        if not self.lock:
            f = open(self.root / "unpack.busy", "a+"); f.seek(0)
            try: msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError: f.close(); return False
            self.lock = f
        for z in zips:
            to = there / f"{z.name}_{hashlib.sha1(z.read_bytes()).hexdigest()[:12]}"
            if not to.exists(): continue
            with zipfile.ZipFile(z) as f:
                whole = all((to / i.filename).is_file() and (to / i.filename).stat().st_size == i.file_size for i in f.infolist() if not i.is_dir())
            if not whole: shutil.rmtree(to)
        (data / "Cache").mkdir(parents=True, exist_ok=True)
        if not (data / "Cache/unpack").exists(): _winapi.CreateJunction(str(there), str(data / "Cache/unpack"))
        return True


_scratch = None
def scratch():
    global _scratch
    _scratch = _scratch or Scratch()
    return _scratch


class Log:
    """The text of a log that somebody else writes. It is opened only when it has grown, and every few seconds in case Windows tells its size late."""
    def __init__(self, path): self.path, self.size, self.at, self.text = path, -1, 0, ""
    def read(self):
        try: size = self.path.stat().st_size
        except OSError: self.size, self.text = -1, ""; return ""
        if size != self.size or time.monotonic() - self.at > 3:
            self.text, self.size, self.at = self.path.read_text("utf-8-sig", "replace"), size, time.monotonic()
        return self.text


def ensure_icon():
    icon = MOD / "modicon.png"
    if not icon.exists():
        raise FileNotFoundError(f"Missing brand icon: {icon}")

def ver(root):
    raw = json.loads((root / "modinfo.json").read_text("utf-8"))["version"]
    parts = (raw.partition("-")[0].split(".") + ["0", "0", "0", "0"])[:4]
    return ".".join(parts), raw

def compile_mod(name, src, refs, root, warn_as_error=False):
    """Compiles one mod. When neither its sources nor what it is built against have changed, the DLL from before is used."""
    d = OBJ / name
    d.mkdir(parents=True, exist_ok=True)
    asm_v, info_v = ver(root)
    if name == "AtlasCore":
        asm_v = "1.0.0.0"          # as its package says since 0.3.0-rc.11. Another mod that was built against the package does not load beside a lower one
    project = f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <AssemblyName>{name}</AssemblyName>
    <AssemblyVersion>{asm_v}</AssemblyVersion>
    <FileVersion>{asm_v}</FileVersion>
    <InformationalVersion>{info_v}</InformationalVersion>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
    <DebugType>none</DebugType>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{src}\\**\\*.cs" />
    {"".join(f'<Reference Include="{r}" Private="false" />' for r in refs)}
  </ItemGroup>
</Project>"""
    dll, mark = OUT / name / f"{name}.dll", d / "built.sha256"
    h = hashlib.sha256(project.encode())
    for f in [*sorted(Path(src).rglob("*.cs")), *map(Path, refs)]:
        h.update(f.name.encode()); h.update(f.read_bytes())
    if dll.exists() and mark.exists() and mark.read_text() == h.hexdigest():
        return dll
    mark.unlink(missing_ok=True)
    (d / f"{name}.csproj").write_text(project, "utf-8")
    r = subprocess.run(
        ["dotnet", "build", str(d), "-c", "Release", "-o", str(OUT / name), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false", *(["-warnaserror"] if warn_as_error else [])],
        capture_output=True, text=True
    )
    if r.returncode != 0:
        print(f"BUILD FAILED: {name}\n{r.stdout}\n{r.stderr}", file=sys.stderr)
        sys.exit(1)
    mark.write_text(h.hexdigest())
    return dll

def pack(dest_zip, root, dll, license_path):
    with zipfile.ZipFile(dest_zip, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(dll, dll.name)
        z.write(root / "modinfo.json", "modinfo.json")
        if (root / "modicon.png").exists():
            z.write(root / "modicon.png", "modicon.png")
        if license_path.exists():
            z.write(license_path, "LICENSE.txt")
        assets = root / "assets"
        if assets.exists():
            for f in assets.rglob("*"):
                if f.is_file():
                    z.write(f, f.relative_to(root).as_posix())

def main():
    """Builds and packs. Two runs at once wait for each other, or one would read a ZIP that the other is just writing."""
    scratch(); WORK.mkdir(parents=True, exist_ok=True)
    with open(WORK / "busy", "a+") as f:
        while True:
            try: f.seek(0); msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1); break
            except OSError: time.sleep(.5)
        build_all()


def build_all():
    ensure_icon()
    DIST.mkdir(parents=True, exist_ok=True)

    atlas_dll = compile_mod(
        "AtlasCore",
        ATLAS_WT / "src",
        GAME[:2] + [GAME[3], G / "VintagestoryLib.dll", G / "Mods/VSEssentials.dll", HARMONY]
        + [G / f"Lib/{n}.dll" for n in ("Newtonsoft.Json", "OpenTK.Mathematics", "OpenTK.Graphics")],
        ATLAS_WT
    )

    rw_src_root = ROPEWERKS
    ropes_dll = compile_mod("RopeWerks", rw_src_root / "src", GAME + [G / "Mods/VSEssentials.dll", atlas_dll], rw_src_root)
    bridge_dll = compile_mod("BridgeWerks", MOD / "src", GAME + [atlas_dll, ropes_dll], MOD)

    ver_str = json.loads((MOD / "modinfo.json").read_text("utf-8"))["version"]
    pack(DIST / "atlasphysics.zip", ATLAS_WT, atlas_dll, ATLAS_WT.parent / "LICENSE")
    pack(DIST / "ropewerks.zip", rw_src_root, ropes_dll, ROPEWERKS.parent / "LICENSE")
    pack(DIST / "bridgewerks.zip", MOD, bridge_dll, REPO / "LICENSE")
    pack(DIST / f"BridgeWerks_{ver_str}.zip", MOD, bridge_dll, REPO / "LICENSE")

    print("BUILT:", DIST / "atlasphysics.zip", DIST / "ropewerks.zip", DIST / "bridgewerks.zip", DIST / f"BridgeWerks_{ver_str}.zip")


if __name__ == "__main__":
    main()
