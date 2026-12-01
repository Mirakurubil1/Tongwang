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

from PIL import Image, ImageDraw


HERE = Path(__file__).resolve().parent
WORK = HERE.parent
OUTPUT = WORK / "outputs" / "Tongwang-Desktop-Setup-x64-v2.0.0.exe"
PORTABLE_OUTPUT = WORK / "outputs" / "Tongwang-Portable-x64-v2.0.0.exe"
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


def make_icon(path):
    image = Image.new("RGBA", (256, 256))
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle((12, 12, 244, 244), radius=56, fill="#e3dcff")
    draw.rounded_rectangle((63, 70, 193, 165), radius=26, outline="#4d3b82", width=10)
    draw.rectangle((83, 155, 112, 172), fill="#e3dcff")
    draw.line([(89, 156), (89, 185), (117, 161)], fill="#4d3b82", width=10, joint="curve")
    for x in (99, 128, 157):
        draw.ellipse((x - 5, 112, x + 5, 122), fill="#4d3b82")
    image.save(path, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])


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

    desktop = ("Shared.cs", "DesktopLauncher.cs", "DesktopApi.cs", "DesktopDialogs.cs", "DesktopWindow.cs", "DesktopSession.cs", "LocalNode.cs", "CliRegistration.cs")
    output = PORTABLE_OUTPUT if args.portable else OUTPUT
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="tongwang-build-", dir=WORK) as scratch:
        scratch = Path(scratch)
        app = scratch / "app"
        app.mkdir()
        icon = scratch / "tongwang.ico"
        make_icon(icon)
        bundle_runtime(app / "runtime")
        for module in (WORK / "tongwang").glob("*.py"):
            shutil.copyfile(module, app / module.name)
        shutil.copytree(WORK / "tongwang" / "web", app / "web")
        shutil.copytree(WORK / "tongwang" / "skills", app / "skills")
        sys.path.insert(0, str(WORK / "tongwang"))
        from skill_package import skill_zip
        (app / "tongwang-skill.zip").write_bytes(skill_zip())
        (app / "bin").mkdir()
        compile_executable(app / "bin" / "tongwang.exe", ("CommandLine.cs",), icon, console=True)

        if not args.portable:
            compile_executable(app / "Tongwang.exe", desktop, icon)
            compile_executable(app / "Uninstall.exe", ("Shared.cs", "Installer.cs", "CliRegistration.cs"), icon, "/define:UNINSTALLER")
            shutil.copyfile(HERE / "README.md", app / "README.md")
            (app / ".tongwang-install").write_text("Tongwang 2.0.0\n", encoding="ascii")

        payload = scratch / "payload.zip"
        with ZipFile(payload, "w", ZIP_DEFLATED) as archive:
            for file in sorted(app.rglob("*")):
                if file.is_file():
                    archive.write(file, file.relative_to(app).as_posix())
        with ZipFile(payload) as archive:
            assert archive.testzip() is None
        executable = scratch / output.name
        if args.portable:
            compile_executable(executable, desktop + ("PortablePayload.cs",), icon, "/define:PORTABLE",
                               "/resource:" + str(payload) + ",Tongwang.portable")
        else:
            compile_executable(executable, ("Shared.cs", "Installer.cs", "CliRegistration.cs"), icon, "/resource:" + str(payload) + ",Tongwang.payload")
        shutil.copyfile(executable, output)
        with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as skill_file:
            skill_file.write((app / "tongwang-skill.zip").read_bytes())
        os.replace(skill_file.name, output.parent / "tongwang-skill.zip")
    print(f"{output}: {output.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
