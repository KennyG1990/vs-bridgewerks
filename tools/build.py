"""Compile Atlas Core (bridgewerks branch), RopeWerks, and BridgeWerks, and package clean standalone ZIPs into run/dist.
Zero .cs source files and zero vs-live references enter the release archives."""
import json, os, shutil, subprocess, sys, zipfile
from pathlib import Path
from PIL import Image, ImageDraw

REPO = Path(__file__).resolve().parents[1]
MOD = REPO / "BridgeWerks"
G = Path(os.environ["APPDATA"]) / "Vintagestory"
ATLAS_WT = Path(os.environ.get("ATLAS_CORE", REPO.parent / "vs-atlas-core/run/bridgewerks")) / "AtlasCore"
if not ATLAS_WT.exists():
    ATLAS_WT = Path(os.environ.get("ATLAS_CORE", REPO.parent / "vs-atlas-core")) / "AtlasCore"
ROPEWERKS = Path(os.environ.get("ROPEWERKS", REPO.parent / "vs-ropewerks")) / "RopeWerks"

WORK = REPO / "run/build"
OBJ = WORK / "obj"
OUT = WORK / "out"
DIST = REPO / "run/dist"

GAME = [
    G / "VintagestoryAPI.dll",
    G / "Lib/protobuf-net.dll",
    G / "Lib/cairo-sharp.dll",
    G / "Mods/VSSurvivalMod.dll",
]
HARMONY = G / "Lib/0Harmony.dll"

def ensure_icon():
    icon = MOD / "modicon.png"
    if icon.exists():
        return
    # Simple crisp procedural icon: sagging suspension rope bridge silhouette over warm sunset sky
    im = Image.new("RGBA", (256, 256), (34, 42, 54, 255))
    dr = ImageDraw.Draw(im)
    # Sky gradient + canyon cliffs
    for y in range(256):
        t = y / 255.0
        dr.line([(0, y), (255, y)], fill=(int(48 + 110 * t), int(62 + 78 * t), int(86 + 34 * (1 - t)), 255))
    dr.polygon([(0, 128), (44, 128), (58, 255), (0, 255)], fill=(42, 34, 28, 255))
    dr.polygon([(212, 128), (256, 128), (256, 255), (198, 255)], fill=(42, 34, 28, 255))
    # Timber anchor posts
    dr.rectangle([28, 76, 44, 132], fill=(116, 78, 44, 255))
    dr.rectangle([212, 76, 228, 132], fill=(116, 78, 44, 255))
    # Main catenary cables & handrails
    deck_pts, rail_pts = [], []
    for i in range(33):
        s = i / 32.0
        x = 36 + s * 184
        sag = 4 * s * (1 - s) * 44
        deck_pts.append((x, 126 + sag))
        rail_pts.append((x, 90 + sag * 0.92))
    dr.line(rail_pts, fill=(216, 196, 152, 255), width=4)
    dr.line(deck_pts, fill=(190, 168, 126, 255), width=5)
    # Vertical droppers + wood slats
    for i in range(2, 31, 2):
        dr.line([rail_pts[i], deck_pts[i]], fill=(196, 174, 132, 255), width=2)
        x, y = deck_pts[i]
        dr.rectangle([x - 4, y - 2, x + 4, y + 6], fill=(142, 92, 52, 255))
    im.save(icon)

def ver(root):
    raw = json.loads((root / "modinfo.json").read_text("utf-8"))["version"]
    parts = (raw.partition("-")[0].split(".") + ["0", "0", "0", "0"])[:4]
    return ".".join(parts), raw

def compile_mod(name, src, refs, root):
    d = OBJ / name
    d.mkdir(parents=True, exist_ok=True)
    asm_v, info_v = ver(root)
    (d / f"{name}.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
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
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{src}\\**\\*.cs" />
    {"".join(f'<Reference Include="{r}" Private="false" />' for r in refs)}
  </ItemGroup>
</Project>""", "utf-8")
    r = subprocess.run(
        ["dotnet", "build", str(d), "-c", "Release", "-o", str(OUT / name), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false"],
        capture_output=True, text=True
    )
    if r.returncode != 0:
        print(f"BUILD FAILED: {name}\n{r.stdout}\n{r.stderr}", file=sys.stderr)
        sys.exit(1)
    return OUT / name / f"{name}.dll"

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

ensure_icon()
DIST.mkdir(parents=True, exist_ok=True)

atlas_dll = compile_mod(
    "AtlasCore",
    ATLAS_WT / "src",
    GAME[:2] + [GAME[3], G / "VintagestoryLib.dll", G / "Mods/VSEssentials.dll", HARMONY]
    + [G / f"Lib/{n}.dll" for n in ("Newtonsoft.Json", "OpenTK.Mathematics", "OpenTK.Graphics")],
    ATLAS_WT
)

# Use published origin/rope-mod (v0.1.0-rc.6) if local RopeWerks targets newer unpublished AtlasCore APIs (e.g. RopeTie.Cloth)
rw_src_root = ROPEWERKS
rw_dll_attempt_dir = WORK / "rw_clean"
rw_needs_cloth = "RopeTie.Cloth" in (ROPEWERKS / "src/RopeSystem.cs").read_text("utf-8", errors="ignore")
atlas_has_cloth_tie = "Cloth" in (ATLAS_WT / "src/Api/IAtlasPhysicsApi.cs").read_text("utf-8", errors="ignore").split("enum RopeTie")[1].split("}")[0]
if rw_needs_cloth and not atlas_has_cloth_tie:
    import io, tarfile
    if rw_dll_attempt_dir.exists():
        shutil.rmtree(rw_dll_attempt_dir, ignore_errors=True)
    rw_dll_attempt_dir.mkdir(parents=True, exist_ok=True)
    arch = subprocess.run(["git", "-C", str(ROPEWERKS.parent), "archive", "origin/rope-mod", "RopeWerks"], capture_output=True)
    with tarfile.open(fileobj=io.BytesIO(arch.stdout)) as tf:
        tf.extractall(rw_dll_attempt_dir, filter="data")
    rw_src_root = rw_dll_attempt_dir / "RopeWerks"

ropes_dll = compile_mod("RopeWerks", rw_src_root / "src", GAME + [atlas_dll], rw_src_root)
bridge_dll = compile_mod("BridgeWerks", MOD / "src", GAME + [atlas_dll, ropes_dll], MOD)

pack(DIST / "atlasphysics.zip", ATLAS_WT, atlas_dll, ATLAS_WT.parent / "LICENSE")
pack(DIST / "ropewerks.zip", rw_src_root, ropes_dll, ROPEWERKS.parent / "LICENSE")
pack(DIST / "bridgewerks.zip", MOD, bridge_dll, REPO / "LICENSE")

print("BUILT:", DIST / "atlasphysics.zip", DIST / "ropewerks.zip", DIST / "bridgewerks.zip")
