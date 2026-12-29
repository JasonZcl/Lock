"""Check the actual distribution ZIP, or build an ad hoc candidate on clean macOS runners."""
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
    package = ROOT / "dist" / name
    command = [sys.executable, ROOT / "tools" / "package-macos.py", "--rid", rid]
    with tempfile.TemporaryDirectory(prefix="applock-smoke-") as base:
        root = Path(base)
        if package.is_file():
            with package.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            manifest = package.with_name(f"AppLock-{version}-SHA256SUMS.txt").read_text(encoding="ascii")
            if f"{digest}  {name}" not in manifest.splitlines():
                raise ValueError("Distributed macOS archive checksum mismatch")
            subprocess.run([*command, "--verify-only"], check=True)
        else:
            package = root / name
            subprocess.run([*command, "--out", root], check=True)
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
            print(f"PASS {rid} signed bundle integrity and native launch")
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
