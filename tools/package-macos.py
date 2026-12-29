"""Build self-contained AppLock bundles. Requires .NET 10+, Python 3.10+ and a signing tool."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import plistlib
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
INSTALLER = ROOT / "installer" / "macOS"
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
CPUS = {"osx-arm64": 0x0100000C, "osx-x64": 0x01000007}
NATIVE = {"AppLock", "createdump"}


def run(*args):
    subprocess.run(args, cwd=ROOT, check=True)


def icon(output):
    # The repository ICO contains PNG frames. Reuse their original bytes in an ICNS container.
    source = (ROOT / "src" / "Lock" / "Assets" / "applock.ico").read_bytes()
    formats = {16: b"icp4", 32: b"icp5", 64: b"icp6", 128: b"ic07", 256: b"ic08"}
    frames = []
    for i in range(struct.unpack_from("<H", source, 4)[0]):
        width, height, size, offset = struct.unpack_from("<BB6xII", source, 6 + 16 * i)
        code = formats.get(width or 256)
        if not code or width != height:
            continue
        data = source[offset:offset+size]
        if not data.startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError("ICO frame is not PNG")
        frames.append(code + struct.pack(">I", size + 8) + data)
    if not frames:
        raise ValueError("No usable icon frames")
    contents = b"".join(frames)
    output.write_bytes(b"icns" + struct.pack(">I", len(contents) + 8) + contents)


def native(path):
    return path.name in NATIVE or path.suffix == ".dylib"


def check_macho(data, cpu, name, resources=None):
    if data[:4] == b"\xca\xfe\xba\xbe":  # Universal binary
        for i in range(struct.unpack_from(">I", data, 4)[0]):
            kind, _, start, size, _ = struct.unpack_from(">5I", data, 8 + 20 * i)
            if kind == cpu:
                return check_macho(data[start:start+size], cpu, name, resources)
        raise ValueError(f"{name} lacks the target architecture")
    if struct.unpack_from("<II", data) != (0xFEEDFACF, cpu):
        raise ValueError(f"Unexpected Mach-O header for {name}")
    index = 32
    for _ in range(struct.unpack_from("<I", data, 16)[0]):
        command, length = struct.unpack_from("<II", data, index)
        if command == 0x1D:  # LC_CODE_SIGNATURE
            start, size = struct.unpack_from("<II", data, index + 8)
            if size and start + size <= len(data) and data[start:start+4] == b"\xfa\xde\x0c\xc0":
                if resources is not None:
                    check_adhoc(data, start, resources)
                return
        index += length
    raise ValueError(f"Missing code signature for {name}")


def check_adhoc(data, signature, resources):
    """Cross-build integrity check. This is not an Apple trust or notarization check.

    Ad hoc signing has no CMS signer. Validate the SHA-256 page hashes and the sealed
    metadata in the primary code directory instead. See Apple TN3126.
    """
    slots = struct.unpack_from(">I", data, signature + 8)[0]
    for i in range(slots):
        kind, offset = struct.unpack_from(">II", data, signature + 12 + 8*i)
        if kind != 0:
            continue
        cd = signature + offset
        magic, _, _, flags, base, _, special, pages, limit, size, digest, _, shift = struct.unpack_from(">9I4B", data, cd)
        if (magic != 0xFADE0C02 or not flags & 2 or size != 32 or digest != 2 or limit != signature
                or shift not in (12, 14) or pages != (limit + (1 << shift) - 1) >> shift):
            raise ValueError("Unexpected ad hoc code directory")
        def check(slot, content):
            pos = cd + base + slot * size
            if data[pos:pos+size] != hashlib.sha256(content).digest():
                raise ValueError(f"Code directory hash mismatch in slot {slot}")
        for slot in range(pages):
            check(slot, data[slot << shift:min(limit, (slot + 1) << shift)])
        for slot, blob in resources.items():
            if special < slot:
                raise ValueError("Unsealed bundle metadata")
            check(-slot, blob)
        return
    raise ValueError("Code directory missing")


def sign(app, rcodesign, identity):
    binary = app / "Contents" / "MacOS" / "AppLock"
    if sys.platform == "darwin" and not rcodesign:
        # Sign nested code first. Developer ID builds get a timestamp and the hardened runtime.
        flags = ["--timestamp", "--options", "runtime"] if identity != "-" else ["--timestamp=none"]
        for item in binary.parent.iterdir():
            if item != binary and native(item):
                run("codesign", "--force", "--sign", identity, *flags, item)
        run("codesign", "--force", "--sign", identity, *flags,
            "--entitlements", INSTALLER / "Entitlements.plist", app)
        run("codesign", "--verify", "--strict", "--deep", "--verbose=2", app)
    else:
        if identity != "-":
            raise ValueError("Use codesign on macOS for Developer ID signing")
        tool = rcodesign or shutil.which("rcodesign")
        if not tool:
            raise RuntimeError("Install rcodesign or build on macOS with codesign")
        # rcodesign treats a colon as a scope delimiter, so don't pass a drive letter here.
        run(tool, "sign", "--entitlements-xml-file", "installer/macOS/Entitlements.plist", app)


def notarize(app, archive, profile):
    # A Keychain profile must be selected explicitly. No API keys or Apple ID
    # credentials are read by this script or passed on the command line.
    result = subprocess.run(
        ["xcrun", "notarytool", "submit", archive, "--keychain-profile", profile,
         "--wait", "--output-format", "json"], cwd=ROOT, check=True,
        stdout=subprocess.PIPE, text=True)
    report = json.loads(result.stdout)
    if report.get("status") != "Accepted":
        raise RuntimeError(f"Apple notarization was not accepted (submission {report.get('id', 'unknown')})")
    run("xcrun", "stapler", "staple", app)
    run("xcrun", "stapler", "validate", app)


def verify(archive, rid, check_pages=False, require_notary=False):
    prefix = "AppLock.app/Contents/"
    with zipfile.ZipFile(archive) as z:
        info = plistlib.loads(z.read(prefix + "Info.plist"))
        if info["CFBundleExecutable"] != "AppLock" or info["CFBundleShortVersionString"] != VERSION:
            raise ValueError("Invalid bundle metadata")
        for required in ("MacOS/AppLock", "MacOS/libHarfBuzzSharp.dylib",
                         "MacOS/libAvaloniaNative.dylib", "MacOS/libSkiaSharp.dylib", "Resources/AppLock.icns",
                         "Resources/zh-Hans.lproj/InfoPlist.strings", "_CodeSignature/CodeResources"):
            if z.getinfo(prefix + required).file_size <= 0:
                raise ValueError(f"Missing {required}")
        for entry in z.infolist():
            path = PurePosixPath(entry.filename)
            if (path.suffix == ".exe" or not entry.filename.startswith(prefix) or ".." in path.parts
                    or "\\" in entry.filename or stat.S_ISLNK(entry.external_attr >> 16)):
                raise ValueError(f"Unexpected archive entry {path}")
            if native(path):
                if not (entry.external_attr >> 16) & stat.S_IXUSR:
                    raise ValueError(f"{path} lacks executable permission")
                data = z.read(entry)
                resources = {}
                if path.name == "AppLock":
                    if not all(item in data for item in (b"AppLock.dll", b"AppLock.Core.dll", b"Avalonia.Base.dll")):
                        raise ValueError("Managed application missing from the single-file host")
                    resources = {1: z.read(prefix + "Info.plist"), 3: z.read(prefix + "_CodeSignature/CodeResources")}
                check_macho(data, CPUS[rid], path, resources if check_pages else None)
        codes = plistlib.loads(z.read(prefix + "_CodeSignature/CodeResources"))["files2"]
        for key, metadata in codes.items():
            if "hash2" in metadata and metadata["hash2"] != hashlib.sha256(z.read(prefix + key)).digest():
                raise ValueError(f"Resource mismatch for {key}")
        if z.testzip() is not None:
            raise ValueError("ZIP integrity check failed")
    if sys.platform == "darwin":
        with tempfile.TemporaryDirectory(prefix="applock-check-") as unpacked:
            run("ditto", "-x", "-k", archive, unpacked)
            extracted = Path(unpacked) / "AppLock.app"
            run("codesign", "--verify", "--strict", "--deep", "--verbose=2", extracted)
            if require_notary:
                run("xcrun", "stapler", "validate", extracted)
                run("spctl", "--assess", "--type", "execute", "--verbose=2", extracted)


def package_name(rid):
    return f"AppLock-{VERSION}-{rid}.zip"


def build(rid, dest, rcodesign, identity, notary_profile=None):
    dest.mkdir(parents=True, exist_ok=True)
    name = package_name(rid)
    with tempfile.TemporaryDirectory(prefix=".mac-package-", dir=dest) as tmp:
        root = Path(tmp)
        app = root / "AppLock.app"
        macos = app / "Contents" / "MacOS"
        resources = app / "Contents" / "Resources"
        resources.mkdir(parents=True)
        run("dotnet", "publish", "src/Lock/Lock.csproj", "-c", "Release", "-r", rid, "--self-contained",
            "true", "-p:PublishSingleFile=true", "-p:DebugType=none", "-p:DebugSymbols=false", "-o", macos)
        with (INSTALLER / "Info.plist").open("rb") as src:
            info = plistlib.load(src)
        info["CFBundleVersion"] = info["CFBundleShortVersionString"] = VERSION
        (app / "Contents" / "Info.plist").write_bytes(plistlib.dumps(info))
        shutil.copytree(INSTALLER / "zh-Hans.lproj", resources / "zh-Hans.lproj")
        icon(resources / "AppLock.icns")
        if os.name != "nt":
            for p in macos.iterdir():
                if native(p):
                    p.chmod(0o755)
        sign(app, rcodesign, identity)
        if notary_profile:
            upload = root / "submission.zip"
            run("ditto", "-c", "-k", "--keepParent", app, upload)
            notarize(app, upload, notary_profile)
        # Set explicit UNIX mode bits even on Windows so Finder can start the app.
        temp = root / name
        with zipfile.ZipFile(temp, "w", compression=zipfile.ZIP_DEFLATED) as z:
            for path in sorted(app.rglob("*")):
                if path.is_file():
                    info = zipfile.ZipInfo.from_file(path, path.relative_to(root).as_posix())
                    info.create_system = 3
                    info.external_attr = (stat.S_IFREG | (0o755 if native(path) else 0o644)) << 16
                    z.writestr(info, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
        verify(temp, rid, check_pages=sys.platform != "darwin" or rcodesign is not None,
               require_notary=bool(notary_profile))
        temp.replace(dest / name)
        print(f"Verified {dest / name}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", choices=CPUS, help="Default builds both architectures")
    parser.add_argument("--out", type=Path, default=ROOT / "build" / "packages",
                        help="Build or verify ZIPs here (default: build/packages). Use --out dist to check published ZIPs.")
    parser.add_argument("--verify-only", action="store_true", help="Check existing ZIPs in the output directory without rebuilding")
    parser.add_argument("--rcodesign", type=Path, help="Ad hoc signing tool for cross builds")
    parser.add_argument("--identity", default="-", help="Developer ID Application identity on macOS (default: ad hoc)")
    parser.add_argument("--notary-profile", help="Submit to Apple using this existing notarytool Keychain profile and staple the result")
    parser.add_argument("--require-notarization", action="store_true", help="Require a valid stapled ticket when verifying an existing ZIP on macOS")
    args = parser.parse_args()
    if args.verify_only and (args.identity != "-" or args.notary_profile is not None or args.rcodesign):
        parser.error("Verification cannot request signing or a notarization submission")
    if args.require_notarization and (not args.verify_only or sys.platform != "darwin"):
        parser.error("--require-notarization requires --verify-only on macOS")
    if args.identity != "-" and (sys.platform != "darwin" or args.rcodesign or not args.identity.strip()):
        parser.error("Use an existing signing identity with Apple codesign on macOS")
    if args.notary_profile is not None and (not args.notary_profile.strip() or not args.identity.startswith("Developer ID Application: ")):
        parser.error("--notary-profile requires a named Keychain profile and a Developer ID Application identity")
    for target in ([args.rid] if args.rid else CPUS):
        if args.verify_only:
            package = args.out.resolve() / package_name(target)
            verify(package, target, check_pages=sys.platform != "darwin", require_notary=args.require_notarization)
            print(f"Verified {package}", flush=True)
        else:
            build(target, args.out.resolve(), args.rcodesign.resolve() if args.rcodesign else None, args.identity, args.notary_profile)
