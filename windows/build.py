import argparse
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
OUTPUT = WORK / "outputs" / "Tongwang-Desktop-Setup-x64-v1.1.1.exe"
PORTABLE_OUTPUT = WORK / "outputs" / "Tongwang-Portable-x64-v1.1.1.exe"
BASE = Path(sys.base_prefix)
TAG = f"python{sys.version_info.major}{sys.version_info.minor}"
CSC = Path(os.environ["WINDIR"]) / "Microsoft.NET" / "Framework64" / "v4.0.30319" / "csc.exe"


def compile_executable(output, sources, icon, *options):
    references = ("System.Drawing.dll", "System.Windows.Forms.dll", "System.IO.Compression.dll", "Microsoft.CSharp.dll",
                  "System.Net.Http.dll", "System.Security.dll", "System.Web.Extensions.dll")
    command = [
        str(CSC), "/nologo", "/target:winexe", "/platform:x64", "/optimize+", "/codepage:65001",
        "/out:" + str(output), "/win32manifest:" + str(HERE / "windows.manifest"), "/win32icon:" + str(icon),
        *["/reference:" + name for name in references], *options, *[str(HERE / name) for name in sources],
    ]
    subprocess.run(command, check=True)


def make_icon(path):
    image = Image.new("RGBA", (256, 256))
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle((12, 12, 244, 244), radius=56, fill="#215d46")
    draw.rounded_rectangle((63, 70, 193, 165), radius=26, outline="white", width=10)
    draw.rectangle((83, 155, 112, 172), fill="#215d46")
    draw.line([(89, 156), (89, 185), (117, 161)], fill="white", width=10, joint="curve")
    for x in (99, 128, 157):
        draw.ellipse((x - 5, 112, x + 5, 122), fill="white")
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


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--portable", action="store_true", help="Build one self-contained desktop executable")
    args = parser.parse_args()
    if sys.platform != "win32" or struct.calcsize("P") != 8:
        raise SystemExit("Build with 64-bit CPython on Windows.")
    import tempfile

    desktop = ("Shared.cs", "DesktopLauncher.cs", "DesktopApi.cs", "DesktopDialogs.cs", "DesktopWindow.cs", "DesktopSession.cs")
    output = PORTABLE_OUTPUT if args.portable else OUTPUT
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="tongwang-build-", dir=WORK) as scratch:
        scratch = Path(scratch)
        app = scratch / "app"
        app.mkdir()
        icon = scratch / "tongwang.ico"
        make_icon(icon)
        bundle_runtime(app / "runtime")
        shutil.copyfile(WORK / "tongwang" / "server.py", app / "server.py")
        shutil.copytree(WORK / "tongwang" / "web", app / "web")

        if not args.portable:
            compile_executable(app / "Tongwang.exe", desktop, icon)
            compile_executable(app / "Uninstall.exe", ("Shared.cs", "Installer.cs"), icon, "/define:UNINSTALLER")
            shutil.copyfile(HERE / "README.md", app / "README.md")
            (app / ".tongwang-install").write_text("Tongwang 1.1.1\n", encoding="ascii")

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
            compile_executable(executable, ("Shared.cs", "Installer.cs"), icon, "/resource:" + str(payload) + ",Tongwang.payload")
        shutil.copyfile(executable, output)
    print(f"{output}: {output.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
