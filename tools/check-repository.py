"""Read-only checks for the Git checkout. Run with Python 3.10+ from any directory."""
import hashlib
import posixpath
import re
import struct
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path, PurePosixPath
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[1]
DOWNLOADS = "https://github.com/JasonZcl/Lock/raw/refs/heads/main/"
LINK = re.compile(r'(?:\]\(|\b(?:src|srcset)=")([^)"\s]+)')


def tracked(*options):
    output = subprocess.check_output(["git", "ls-files", "-z", *options], cwd=ROOT)
    return set(output.decode("utf-8").split("\0")) - {""}


def check_projects(files, errors):
    solution = (ROOT / "Lock.sln").read_text(encoding="utf-8-sig")
    included = {name.replace("\\", "/") for name in re.findall(r'"([^"]+\.csproj)"', solution)}
    expected = {f for f in files if f.startswith(("src/", "tests/")) and f.endswith(".csproj")}
    for name in sorted(included ^ expected):
        errors.append(f"Lock.sln and the project tree disagree about {name}")
    for name in sorted(expected):
        project = ET.parse(ROOT / name)
        for ref in project.iter("ProjectReference"):
            target = ref.attrib["Include"].replace("\\", "/")
            path = posixpath.normpath(posixpath.join(posixpath.dirname(name), target))
            if path not in files:
                errors.append(f"{name} references an untracked project {path}")
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    installer = (ROOT / "installer/AppLock.iss").read_text(encoding="utf-8-sig")
    if not version or f'#define AppVersion "{version}"' not in installer:
        errors.append("Align the standalone installer version with Directory.Build.props")


def check_links(files, errors):
    # Compare Git names directly to catch casing mistakes on Windows, too.
    targets = files | {d.as_posix() for f in files for d in PurePosixPath(f).parents}
    for name in sorted(f for f in files if f.endswith(".md")):
        for link in LINK.findall((ROOT / name).read_text(encoding="utf-8-sig")):
            if link.startswith(DOWNLOADS):
                path = link.removeprefix(DOWNLOADS)
            else:
                url = urlsplit(link)
                if url.scheme or url.netloc or not url.path:
                    continue
                path = posixpath.join(posixpath.dirname(name), unquote(url.path))
            if posixpath.normpath(path) not in targets:
                errors.append(f"{name} has a missing or mis-cased link to {link}")


def check_icons(files, errors):
    """Keep the executable, installer, dock and tray resources in sync."""
    assets = "src/Lock/Assets/"
    required = {assets + name for name in ("applock.ico", "applock.png", "applock-tray.png")}
    required.update({"installer/macOS/AppLock.icns", "tools/MakeIcon/applock-master.png"})
    missing = sorted(name for name in required if name not in files or not (ROOT / name).is_file())
    if missing:
        errors.append("Missing icon resources: " + ", ".join(missing))
        return

    def check_png(data, size):
        if (len(data) < 33 or data[:8] != b"\x89PNG\r\n\x1a\n" or data[12:16] != b"IHDR"
                or struct.unpack_from(">II", data, 16) != (size, size) or data[25] != 6
                or data[-8:-4] != b"IEND"):
            raise ValueError(f"expected an RGBA PNG of {size} x {size} pixels")

    try:
        ico = (ROOT / assets / "applock.ico").read_bytes()
        sizes = (16, 20, 24, 32, 40, 48, 64, 128, 256)
        if struct.unpack_from("<HHH", ico) != (0, 1, len(sizes)):
            raise ValueError("unexpected Windows icon header")
        for i, size in enumerate(sizes):
            w, h, length, offset = struct.unpack_from("<BB6xII", ico, 6 + 16 * i)
            if (w or 256, h or 256) != (size, size) or offset + length > len(ico):
                raise ValueError(f"invalid {size} px ICO entry")
            frame = ico[offset:offset + length]
            check_png(frame, size)
            resource = {64: "applock-tray.png", 256: "applock.png"}.get(size)
            if resource and frame != (ROOT / assets / resource).read_bytes():
                raise ValueError(f"{resource} differs from the ICO")

        mac = (ROOT / "installer/macOS/AppLock.icns").read_bytes()
        if struct.unpack_from(">4sI", mac) != (b"icns", len(mac)):
            raise ValueError("invalid macOS icon header")
        expected = {b"icp4": 16, b"icp5": 32, b"icp6": 64, b"ic07": 128, b"ic08": 256,
                    b"ic09": 512, b"ic10": 1024, b"ic11": 32, b"ic12": 64, b"ic13": 256, b"ic14": 512}
        pos = 8
        while pos < len(mac):
            kind, length = struct.unpack_from(">4sI", mac, pos)
            if kind not in expected or length < 8 or pos + length > len(mac):
                raise ValueError(f"invalid or duplicate ICNS entry {kind!r}")
            check_png(mac[pos + 8:pos + length], expected.pop(kind))
            pos += length
        if expected:
            raise ValueError("missing macOS icon sizes")
    except (ValueError, struct.error) as exc:
        errors.append(f"Icon validation failed: {exc}")


def check_packages(files, errors):
    for manifest in sorted(f for f in files if f.startswith("dist/") and f.endswith("-SHA256SUMS.txt")):
        version = PurePosixPath(manifest).name.removeprefix("AppLock-").removesuffix("-SHA256SUMS.txt")
        expected = {f"AppLock-{version}-{suffix}.zip" for suffix in ("source", "osx-x64", "osx-arm64")}
        expected.add(f"AppLock-Setup-{version}.exe")
        for line in (ROOT / manifest).read_text(encoding="ascii").splitlines():
            digest, _, name = line.partition("  ")
            if name not in expected or not re.fullmatch("[0-9a-f]{64}", digest):
                errors.append(f"{manifest} has an invalid or duplicate entry")
                continue
            expected.remove(name)
            path = ROOT / "dist" / name
            if f"dist/{name}" not in files or not path.is_file() or path.is_symlink():
                errors.append(f"{manifest} requires a tracked regular file {name}")
                continue
            sha = hashlib.sha256()
            with path.open("rb") as stream:
                for block in iter(lambda: stream.read(1024 * 1024), b""):
                    sha.update(block)
            if sha.hexdigest() != digest:
                errors.append(f"SHA-256 mismatch for {name}")
        for name in sorted(expected):
            errors.append(f"{manifest} is missing {name}")


def main():
    if not (ROOT / ".git").exists():
        sys.exit("This check requires a Git checkout with the distribution files.")
    files = tracked()
    ignored = tracked("--cached", "--ignored", "--exclude-per-directory=.gitignore")
    errors = [f"Tracked file matches a repository ignore rule: {f}" for f in sorted(ignored)]
    check_projects(files, errors)
    check_links(files, errors)
    check_icons(files, errors)
    check_packages(files, errors)
    if errors:
        sys.exit("\n".join(errors))
    print(f"PASS {len(files)} tracked files, project references, documentation links, app icons and release checksums")


if __name__ == "__main__":
    main()
