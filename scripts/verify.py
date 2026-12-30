"""Verify a clean copy of tracked inputs, never a user's portable install."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
NAME = "JAM Dup Detector"
WINDOWS = sys.platform == "win32"
EXE = ".exe" if WINDOWS else ""
PLATFORM = "Windows" if WINDOWS else "Linux"


def run(*args, **kwargs):
    return subprocess.run(args, check=True, timeout=600, **kwargs)


def smoke(folder, profile):
    launcher = folder / (NAME + EXE)
    env = dict(os.environ, LOCALAPPDATA=str(profile), XDG_DATA_HOME=str(profile),
               DOTNET_MULTILEVEL_LOOKUP="0")
    if WINDOWS:
        run("pwsh", "-NoProfile", "-File", ROOT / "scripts/check-window.ps1",
            launcher, cwd=folder.parent, env=env)
        return
    binary = folder / "app/DupDetector"
    for path in (launcher, binary):
        if not os.access(path, os.X_OK):
            raise RuntimeError(f"Missing execute permission on {path.name}")
    with subprocess.Popen([launcher], cwd=folder.parent, env=env) as process:
        try:
            for _ in range(120):
                if process.poll() is not None:
                    break
                windows = run("xwininfo", "-root", "-tree", capture_output=True).stdout
                if b'"JAM Dup Detector"' in windows and Path(f"/proc/{process.pid}/exe").resolve() == binary:
                    return
                time.sleep(.25)
            raise RuntimeError("Packaged window did not open")
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(5)
                except subprocess.TimeoutExpired:
                    process.kill()


def verify(output):
    os.environ.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    reviewed = Path("scripts/reviewed-screenshots.sha256").read_text().splitlines()
    actual = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}"
              for p in Path("docs/screenshots").iterdir() if p.is_file()]
    if not reviewed or sorted(actual) != sorted(reviewed):
        raise RuntimeError("Review changed screenshots for privacy before updating the manifest")
    for suite in ("CoreTests", "VisualTests", "DesktopTests"):
        project = f"tests/{suite}"
        run("dotnet", "build", project, "-c", "Release", "-warnaserror",
            "-p:NuGetAudit=true", "-p:NuGetAuditMode=all")
        run("dotnet", "run", "--project", project, "-c", "Release", "--no-build")
    run("dotnet", "package", "list", "--project", "src/Desktop", "--outdated", "--no-restore")
    if WINDOWS:
        run("pwsh", "-NoProfile", "-File", "scripts/build-windows.ps1")
    else:
        run("bash", "scripts/build-linux.sh")
    parent = Path("dist") / PLATFORM.lower()
    built = parent / NAME
    extension = ".zip" if WINDOWS else ".tar.gz"
    archive = Path.cwd() / f"{NAME}-{PLATFORM}-dev{extension}"
    with tempfile.TemporaryDirectory() as temp:
        if WINDOWS:
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as package:
                for path in built.rglob("*"):
                    if path.is_file():
                        package.write(path, path.relative_to(parent))
            with zipfile.ZipFile(archive) as package:
                package.extractall(temp)
        else:
            with tarfile.open(archive, "w:gz", compresslevel=5) as package:
                package.add(built, arcname=NAME)
            with tarfile.open(archive) as package:
                package.extractall(temp, filter="data")
        folder = Path(temp) / NAME
        expected = {"app", "docs", NAME + EXE, "LICENSE", "README.md", "THIRD-PARTY-NOTICES.txt"}
        if {p.name for p in folder.iterdir()} != expected:
            raise RuntimeError("Unexpected package layout")
        for path in folder.rglob("*"):
            if path.is_symlink() or path.suffix.lower() in {".pdb", ".log", ".user", ".key", ".pem", ".pfx"}:
                raise RuntimeError(f"Unexpected package entry {path.name}")
        for resource in ["README.md", "LICENSE", "THIRD-PARTY-NOTICES.txt",
                         *Path("docs/screenshots").glob("*.png"),
                         *re.findall(r"\((docs/screenshots/[^)]+)\)", Path("README.md").read_text("utf-8"))]:
            if Path(resource).read_bytes() != (folder / resource).read_bytes():
                raise RuntimeError(f"Resource mismatch {resource}")
        for file in ("DupDetector.dll", "DupDetector.deps.json", "DupDetector.runtimeconfig.json",
                     "coreclr.dll" if WINDOWS else "libcoreclr.so"):
            if not (folder / "app" / file).stat().st_size:
                raise RuntimeError(f"Empty runtime file {file}")
        installed = folder / "app/assets/JAM Themes.json"
        asset = Path("assets/JAM Themes.json").read_bytes()
        if installed.read_bytes() != asset or list(folder.rglob("JAM Themes.json")) != [installed]:
            raise RuntimeError("Expected one matching JAM Themes asset")
        for private in ("User Themes.json", "color-themes-v1.json", "appearance-v1.dat", "appearance.dat"):
            if any(folder.rglob(private)):
                raise RuntimeError("Private appearance data in package")
        profile = Path(temp) / "profile"
        sentinel = profile / NAME / "preserve.txt"
        sentinel.parent.mkdir(parents=True)
        sentinel.write_bytes(b"existing user data")
        library = sentinel.parent / "User Themes.json"
        obsolete = sentinel.parent / "color-themes-v1.json"
        obsolete.write_bytes(asset)
        smoke(folder, profile)
        if library.exists() or installed.read_bytes() != asset:
            raise RuntimeError("First launch changed a catalog or copied old themes")

        # A portable upgrade replaces only the program folder. Exercise the
        # installed launcher with a personal file and no default collection.
        data = json.loads(asset)
        data["themes"] = data["themes"][:1]
        data["testMetadata"] = True
        personal = json.dumps(data).encode()
        library.write_bytes(personal)
        folder.rename(Path(temp) / "previous")
        shutil.copytree(Path(temp) / "previous", folder)
        installed.unlink()
        smoke(folder, profile)
        if installed.exists() or library.read_bytes() != personal or obsolete.read_bytes() != asset:
            raise RuntimeError("Portable upgrade changed an independent theme file")
        if sentinel.read_bytes() != b"existing user data":
            raise RuntimeError("Profile changed during portable upgrade")
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    output.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(archive, output / archive.name)
    (output / (archive.name + ".sha256")).write_text(f"{digest}  {archive.name}\n", "utf-8")
    print(f"Verified {archive.name}  SHA256 {digest}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--both", action="store_true", help="Include Linux via WSL on Windows")
    parser.add_argument("--snapshot", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.snapshot:
        os.chdir(ROOT)
        verify(args.snapshot.absolute())
        return
    if args.both and not WINDOWS:
        parser.error("--both requires Windows and WSL")
    output = ROOT / "dist/packages"
    with tempfile.TemporaryDirectory() as tmp:
        source = Path(tmp)
        files = run("git", "ls-files", "-z", cwd=ROOT, capture_output=True).stdout
        for name in files.decode().split("\0"):
            if name:
                target = source / name
                target.parent.mkdir(exist_ok=True, parents=True)
                shutil.copy2(ROOT / name, target)
        if args.both:
            output.mkdir(exist_ok=True, parents=True)
            linux_output = run("wsl.exe", "-e", "wslpath", "-u", str(output),
                               capture_output=True, text=True).stdout.strip()
            run("wsl.exe", "-e", "bash", "-ec", """
                stage=$(mktemp -d)
                trap 'rm -rf -- "$stage"' EXIT
                cp -R . "$stage/source"
                cd "$stage/source"
                env -u WAYLAND_DISPLAY xvfb-run -a python3 scripts/verify.py --snapshot "$1"
            """, "verify", linux_output, cwd=source)
        command = [sys.executable, "scripts/verify.py", "--snapshot", str(output)]
        if not WINDOWS:
            command = ["env", "-u", "WAYLAND_DISPLAY", "xvfb-run", "-a", *command]
        run(*command, cwd=source)


if __name__ == "__main__":
    main()
