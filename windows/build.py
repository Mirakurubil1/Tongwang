import argparse
import importlib.metadata
import importlib.util
import os
import shutil
import struct
import subprocess
import sys
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile

from PIL import Image, ImageFilter


HERE = Path(__file__).resolve().parent
WORK = HERE.parent
OUTPUT = WORK / "outputs" / "Bingliao-Desktop-Setup-x64-v2.0.3.exe"
PORTABLE_OUTPUT = WORK / "outputs" / "Bingliao-Portable-x64-v2.0.3.exe"
WEB = WORK / "bingliao" / "web"
ICON_RESOURCES = ("Brand.png", "Floating.png", "FloatingUnread.png")
BASE = Path(sys.base_prefix)
TAG = f"python{sys.version_info.major}{sys.version_info.minor}"
CSC = Path(os.environ["WINDIR"]) / "Microsoft.NET" / "Framework64" / "v4.0.30319" / "csc.exe"


def compile_executable(output, sources, icon, *options, console=False):
    references = ("System.Drawing.dll", "System.Windows.Forms.dll", "System.IO.Compression.dll", "Microsoft.CSharp.dll",
                  "System.Net.Http.dll", "System.Security.dll", "System.Web.Extensions.dll")
    command = [
        str(CSC), "/nologo", "/target:" + ("exe" if console else "winexe"), "/platform:x64", "/optimize+", "/codepage:65001",
        "/out:" + str(output), "/win32manifest:" + str(HERE / "windows.manifest"), "/win32icon:" + str(icon),
        *["/reference:" + name for name in references], *options, *[str(HERE / name) for name in sources],
    ]
    subprocess.run(command, check=True)


def make_icons(scratch, path):
    renderer = scratch / "RasterizeIcon.exe"
    subprocess.run([str(CSC), "/nologo", "/platform:x64", "/codepage:65001", "/reference:System.Drawing.dll",
                    "/out:" + str(renderer), str(HERE / "RasterizeIcon.cs")], check=True)
    brand = scratch / ICON_RESOURCES[0]
    unread = scratch / "Unread.png"
    for source, target in (("bingliao.svg", brand), ("bingliao-unread.svg", unread)):
        subprocess.run([str(renderer), str(WEB / source), str(target)], check=True)
    with Image.open(brand) as image:
        image.save(path, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    for artwork, name in ((brand, "Floating.png"), (unread, "FloatingUnread.png")):
        save_float(artwork, scratch / name)


def save_float(artwork, output):
    with Image.open(artwork) as image:
        face = image.convert("RGBA").resize((60, 60), Image.Resampling.LANCZOS)
    mask = Image.new("L", (80, 80))
    mask.paste(face.getchannel("A"), (10, 12))
    shadow = mask.filter(ImageFilter.GaussianBlur(3.3)).point(lambda alpha: round(alpha * .38))
    floating = Image.new("RGBA", mask.size, (24, 16, 36))
    floating.putalpha(shadow)
    floating.alpha_composite(face, (10, 7))
    floating.save(output)


def bundle_runtime(target):
    target.mkdir(exist_ok=True)
    for name in ("python.exe", "python3.dll", TAG + ".dll", "vcruntime140.dll", "vcruntime140_1.dll", "LICENSE.txt"):
        shutil.copyfile(BASE / name, target / name)
    (target / (TAG + "._pth")).write_text(f"{TAG}.zip\n.\nDLLs\n", encoding="ascii")
    extensions = target / "DLLs"
    extensions.mkdir(exist_ok=True)
    for file in (BASE / "DLLs").iterdir():
        if file.suffix in {".pyd", ".dll"} and not file.name.startswith(("_test", "_ctypes_test", "_tkinter", "tcl", "tk")):
            shutil.copyfile(file, extensions / file.name)

    omitted = {"site-packages", "test", "tests", "__pycache__", "ensurepip", "idlelib", "tkinter", "turtledemo", "venv"}
    library = BASE / "Lib"
    with ZipFile(target / (TAG + ".zip"), "w", ZIP_STORED) as archive:
        for directory, folders, names in os.walk(library):
            folders[:] = sorted(set(folders) - omitted)
            for name in sorted(names):
                if name.endswith(".py"):
                    source = Path(directory) / name
                    archive.write(source, source.relative_to(library).as_posix())

    for package in ("cryptography", "cffi", "pycparser"):
        dist = importlib.metadata.distribution(package)
        for name in dist.files:
            if name.parts[0] == package or (".dist-info" in name.parts[0] and "license" in str(name).lower()):
                if name.suffix != ".pyc" and "__pycache__" not in name.parts:
                    out = target / name
                    out.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(dist.locate_file(name), out)
    extension = Path(importlib.util.find_spec("_cffi_backend").origin)
    shutil.copyfile(extension, target / extension.name)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--portable", action="store_true", help="Build one self-contained desktop executable")
    args = parser.parse_args()
    if sys.platform != "win32" or struct.calcsize("P") != 8:
        raise SystemExit("Build with 64-bit CPython on Windows.")
    import tempfile

    desktop = ("Shared.cs", "DesktopLauncher.cs", "DesktopApi.cs", "DesktopDialogs.cs", "DesktopWindow.cs", "MarkdownBody.cs", "ImageAttachment.cs", "FloatingIcon.cs", "DesktopSession.cs", "LocalNode.cs", "CliRegistration.cs")
    output = PORTABLE_OUTPUT if args.portable else OUTPUT
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="bingliao-build-", dir=WORK) as scratch:
        scratch = Path(scratch)
        app = scratch / "app"
        app.mkdir()
        icon = scratch / "bingliao.ico"
        make_icons(scratch, icon)
        artwork = [f"/resource:{scratch / name},Bingliao.{name}" for name in ICON_RESOURCES]
        bundle_runtime(app / "runtime")
        for module in (WORK / "bingliao").glob("*.py"):
            shutil.copyfile(module, app / module.name)
        shutil.copytree(WEB, app / "web")
        shutil.copytree(WORK / "bingliao" / "skills", app / "skills")
        sys.path.insert(0, str(WORK / "bingliao"))
        from skill_package import skill_zip
        (app / "bingliao-skill.zip").write_bytes(skill_zip())
        (app / "bin").mkdir()
        compile_executable(app / "bin" / "bingliao.exe", ("CommandLine.cs",), icon, console=True)

        if not args.portable:
            compile_executable(app / "Tongwang.exe", desktop, icon, *artwork)
            compile_executable(app / "Uninstall.exe", ("Shared.cs", "Installer.cs", "CliRegistration.cs"), icon, "/define:UNINSTALLER")
            shutil.copyfile(HERE / "README.md", app / "README.md")
            (app / ".tongwang-install").write_text("Bingliao 2.0.3\n", encoding="ascii")

        payload = scratch / "payload.zip"
        with ZipFile(payload, "w", ZIP_DEFLATED) as archive:
            for file in sorted(app.rglob("*")):
                if file.is_file():
                    archive.write(file, file.relative_to(app).as_posix())
        with ZipFile(payload) as archive:
            assert archive.testzip() is None
        executable = scratch / output.name
        if args.portable:
            compile_executable(executable, desktop + ("PortablePayload.cs", "PortableUpdate.cs", "DesktopUpdate.cs"), icon, *artwork, "/define:PORTABLE",
                               "/resource:" + str(payload) + ",Bingliao.portable")
        else:
            compile_executable(executable, ("Shared.cs", "Installer.cs", "CliRegistration.cs"), icon, "/resource:" + str(payload) + ",Bingliao.payload")
        shutil.copyfile(executable, output)
        with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as skill_file:
            skill_file.write((app / "bingliao-skill.zip").read_bytes())
        os.replace(skill_file.name, output.parent / "bingliao-skill.zip")
    print(f"{output}: {output.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
