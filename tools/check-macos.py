"""Build and launch the current tree, then verify any matching published ZIP on macOS."""
from pathlib import Path
import hashlib
import os
import platform
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def main(rid):
    if sys.platform != "darwin" or platform.machine() != {"osx-arm64": "arm64", "osx-x64": "x86_64"}[rid]:
        raise RuntimeError("A matching native macOS host is required")
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    name = f"AppLock-{version}-{rid}.zip"
    candidate = ROOT / "build" / "packages" / name
    published = ROOT / "dist" / name
    command = [sys.executable, ROOT / "tools" / "package-macos.py", "--rid", rid]
    subprocess.run(command, check=True)
    check_launch(candidate)
    if published.is_file():
        digest = hashlib.sha256()
        with published.open("rb") as stream:
            for block in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(block)
        manifest = published.with_name(f"AppLock-{version}-SHA256SUMS.txt").read_text(encoding="ascii")
        if f"{digest.hexdigest()}  {name}" not in manifest.splitlines():
            raise ValueError("Distributed macOS archive checksum mismatch")
        subprocess.run([*command, "--out", published.parent, "--verify-only"], check=True)
        check_launch(published)


def check_launch(package):
    with tempfile.TemporaryDirectory(prefix="applock-smoke-") as base:
        root = Path(base)
        subprocess.run(["ditto", "-x", "-k", package, root], check=True)
        binary = root / "AppLock.app" / "Contents" / "MacOS" / "AppLock"
        data = root / "private-data"
        process = subprocess.Popen([binary], env={**os.environ, "APPLOCK_DATA": str(data)})
        try:
            for _ in range(100):
                if process.poll() is not None:
                    raise RuntimeError(f"AppLock quit at startup ({process.returncode})")
                if data.is_dir():
                    break
                time.sleep(0.1)
            if not data.is_dir() or data.stat().st_mode & 0o777 != 0o700:
                raise RuntimeError("AppLock failed to initialize its private data directory")
            time.sleep(3)
            if process.poll() is not None:
                raise RuntimeError("AppLock exited before the setup window could stay open")
            print(f"PASS {package.relative_to(ROOT)} signed bundle integrity and native launch")
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)


if __name__ == "__main__":
    main(sys.argv[1])
