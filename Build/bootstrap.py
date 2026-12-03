"""Start the repository's native Build command, compiling it on a cache miss."""

import hashlib
import os
import platform
import subprocess
import sys
import tempfile
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / ".artifacts" / "build"
BINARY = CACHE / ("build.exe" if os.name == "nt" else "build")
STAMP = CACHE / ("inputs.sha256" if os.name == "nt" else "build.inputs.sha256")
RETIRED = CACHE.parent / "build-retired"


def install_binary(staging):
    published = staging / ("Repository.Build.exe" if os.name == "nt" else "Repository.Build")
    try:
        published.replace(BINARY)
    except PermissionError:
        if os.name != "nt" or not BINARY.exists():
            raise
        # NTFS permits replacing the name of a mapped image when another link keeps
        # its old file alive until the running process exits.
        RETIRED.mkdir(exist_ok=True)
        os.link(BINARY, RETIRED / (staging.name + ".exe"))
        published.replace(BINARY)


def clean_retired():
    if not RETIRED.exists():
        return
    import msvcrt

    with (CACHE / "publish.lock").open("a+b") as lock:
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            return
        for image in RETIRED.glob("tmp*.exe"):
            try:
                image.unlink(missing_ok=True)
            except PermissionError:
                pass  # Another process still has this image mapped.


def input_stamp():
    files = []
    for directory, dirs, names in os.walk(ROOT / "Build"):
        dirs[:] = [d for d in dirs if d not in {"bin", "obj", "__pycache__"}]
        files.extend(Path(directory, n) for n in names)
    for name in ("Directory.Build.props", "Directory.Build.targets", "global.json"):
        if (ROOT / name).is_file():
            files.append(ROOT / name)
    files.extend(p for p in ROOT.iterdir() if p.name.lower() == "nuget.config" and p.is_file())
    digest = hashlib.sha256()
    for field in (sys.platform, platform.machine()):
        digest.update(field.encode() + b"\0")
    for path in sorted(files, key=lambda p: p.relative_to(ROOT).as_posix()):
        digest.update(path.relative_to(ROOT).as_posix().encode() + b"\0")
        digest.update(hashlib.sha256(path.read_bytes()).digest())
    return digest.hexdigest()


def matches(stamp):
    try:
        return BINARY.is_file() and STAMP.read_text(encoding="ascii") == stamp
    except FileNotFoundError:
        return False


def lock_publish(handle):
    if os.name == "nt":
        import errno
        import msvcrt

        while True:
            try:
                msvcrt.locking(handle.fileno(), msvcrt.LK_LOCK, 1)
                return
            except OSError as error:
                if error.errno not in (errno.EACCES, errno.EDEADLK):
                    raise
    else:
        import fcntl

        fcntl.flock(handle, fcntl.LOCK_EX)


def ensure_binary():
    if matches(input_stamp()):
        return
    CACHE.mkdir(parents=True, exist_ok=True)
    with (CACHE / "publish.lock").open("a+b") as lock:
        lock_publish(lock)
        while True:
            stamp = input_stamp()
            if matches(stamp):
                return
            with tempfile.TemporaryDirectory(dir=CACHE) as staging:
                subprocess.run(
                    ["dotnet", "publish", "Build/Build.fsproj", "-c", "Release",
                     "-p:PublishAot=true", "-o", staging],
                    cwd=ROOT, stdout=sys.stderr, check=True,
                )
                if stamp != input_stamp():
                    continue
                staged_stamp = Path(staging) / STAMP.name
                staged_stamp.write_text(stamp, encoding="ascii")
                old_stamp = Path(staging) / "previous.sha256"
                if STAMP.exists():
                    STAMP.replace(old_stamp)
                try:
                    install_binary(Path(staging))
                except OSError:
                    if old_stamp.exists():
                        old_stamp.replace(STAMP)
                    raise
                staged_stamp.replace(STAMP)
                return


if __name__ == "__main__":
    if os.name == "nt":
        os.environ.setdefault("OS", "Windows_NT")
        installer = os.path.join(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"),
                                 "Microsoft Visual Studio", "Installer")
        paths = []
        for entry in os.get_exec_path():
            path = os.path.normcase(entry.strip('"')).rstrip("\\/")
            if path.endswith(r"\git\usr\bin"):
                continue
            if path.endswith(r"\.dotnet\tools") and not os.path.isdir(path):
                continue
            paths.append(entry)
        os.environ["PATH"] = os.pathsep.join(dict.fromkeys([installer, *paths]))
    try:
        ensure_binary()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    # System.CommandLine includes argv[0] among the root's command tokens. Keep it
    # distinct from the public "build" subcommand while executing the cached binary.
    args = [str(CACHE / "Repository.Build"), *sys.argv[1:]]
    if os.name == "nt":
        try:
            sys.exit(subprocess.call(args, executable=BINARY))
        finally:
            clean_retired()
    os.execv(BINARY, args)
