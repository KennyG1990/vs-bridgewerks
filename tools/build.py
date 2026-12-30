"""Compile Atlas Core, RopeWerks, and BridgeWerks from main, and package clean standalone ZIPs into run/dist.
Zero .cs source files and zero vs-live references enter the release archives."""
import hashlib, json, os, shutil, subprocess, sys, time, zipfile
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
    WORK.mkdir(parents=True, exist_ok=True)
    with open(WORK / "busy", "a+") as f:
        import msvcrt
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
    ropes_dll = compile_mod("RopeWerks", rw_src_root / "src", GAME + [atlas_dll], rw_src_root)
    bridge_dll = compile_mod("BridgeWerks", MOD / "src", GAME + [atlas_dll, ropes_dll], MOD)

    ver_str = json.loads((MOD / "modinfo.json").read_text("utf-8"))["version"]
    pack(DIST / "atlasphysics.zip", ATLAS_WT, atlas_dll, ATLAS_WT.parent / "LICENSE")
    pack(DIST / "ropewerks.zip", rw_src_root, ropes_dll, ROPEWERKS.parent / "LICENSE")
    pack(DIST / "bridgewerks.zip", MOD, bridge_dll, REPO / "LICENSE")
    pack(DIST / f"BridgeWerks_{ver_str}.zip", MOD, bridge_dll, REPO / "LICENSE")

    print("BUILT:", DIST / "atlasphysics.zip", DIST / "ropewerks.zip", DIST / "bridgewerks.zip", DIST / f"BridgeWerks_{ver_str}.zip")


if __name__ == "__main__":
    main()
