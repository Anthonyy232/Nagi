import argparse
import hashlib
import json
import os
import re
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path

REPO = "Anthonyy232/Nagi.Native"
TARGET = Path("src/Nagi.Audio.Mpv/LibMpv.Windows.targets")
MACHINES = {"win-x64": 0x8664, "win-arm64": 0xAA64}
NOTICES = ("LICENSE.LGPL", "NOTICE.txt")


def version(tag):
    match = re.fullmatch(r"v([0-9]+)\.([0-9]+)\.([0-9]+)-([0-9]+)", tag)
    if not match:
        raise SystemExit(f"Unexpected Nagi.Native tag: {tag}")
    return tuple(map(int, match.groups()))


def api(endpoint):
    return json.loads(subprocess.check_output(["gh", "api", f"repos/{REPO}/{endpoint}"]))


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def verify(archive, rid, commit):
    subprocess.run(
        [
            "gh",
            "attestation",
            "verify",
            archive,
            "-R",
            REPO,
            "--source-ref",
            "refs/heads/main",
            "--source-digest",
            commit,
            "--signer-workflow",
            f"{REPO}/.github/workflows/build.yml",
            "--deny-self-hosted-runners",
        ],
        check=True,
    )
    with zipfile.ZipFile(archive) as payload:
        if sorted(payload.namelist()) != sorted(["libmpv-2.dll", *NOTICES]):
            raise SystemExit(f"Unexpected files in {archive.name}")
        dll = payload.read("libmpv-2.dll")
        offset = int.from_bytes(dll[60:64], "little")
        if dll[:2] != b"MZ" or dll[offset : offset + 6] != struct.pack("<4sH", b"PE\0\0", MACHINES[rid]):
            raise SystemExit(f"Expected a {rid} library in {archive.name}")
        return digest(dll), {name: digest(payload.read(name)) for name in NOTICES}


def pin(text, prefix, value):
    updated, count = re.subn(rf'({prefix})[A-Fa-f0-9]{{64}}(?=[<"])', lambda m: m[1] + value, text)
    if count != 1:
        raise SystemExit(f"Expected one hash after {prefix} in {TARGET}")
    return updated


def main():
    parser = argparse.ArgumentParser(description="Update libmpv from a verified Nagi.Native release.")
    parser.add_argument("--verify-current", action="store_true", help="Verify the pinned release without editing files")
    args = parser.parse_args()
    original = TARGET.read_bytes().decode()
    (current,) = re.findall(r"<MpvVersion>([^<]+)</MpvVersion>", original)
    current_version = version(current)
    release = api(f"releases/tags/{current}" if args.verify_current else "releases/latest")
    tag = release["tag_name"]
    if release["draft"] or release["prerelease"] or not release["published_at"]:
        raise SystemExit(f"Not a published stable release: {tag}")
    if version(tag) <= current_version and not args.verify_current:
        print(f"Already pinned to {current}, latest is {tag}")
        return

    commit = api(f"commits/refs/tags/{tag}")["sha"]
    assets = {a["name"]: a["digest"] for a in release["assets"]}
    updated = original.replace(f"<MpvVersion>{current}</MpvVersion>", f"<MpvVersion>{tag}</MpvVersion>")
    with tempfile.TemporaryDirectory(dir=TARGET.parent) as folder:
        notices = None
        for rid in MACHINES:
            archive = Path(folder) / f"libmpv-{rid}.zip"
            subprocess.run(["gh", "release", "download", tag, "-R", REPO, "-p", archive.name, "-D", folder], check=True)
            sha = digest(archive.read_bytes())
            if assets[archive.name] != f"sha256:{sha.lower()}":
                raise SystemExit(f"Asset digest mismatch for {archive.name}")
            library, shared = verify(archive, rid, commit)
            if notices is not None and notices != shared:
                raise SystemExit("License or notice differs across architectures")
            notices = shared
            prefix = rf"<MpvRid>{rid}</MpvRid>\s*<MpvArchiveHash>"
            updated = pin(updated, prefix, sha)
            updated = pin(updated, prefix + rf"{sha}</MpvArchiveHash>\s*<MpvLibraryHash>", library)
        for name, sha in notices.items():
            updated = pin(updated, rf'{re.escape(name)}"\s+Hash="', sha)
        if args.verify_current:
            if updated != original:
                raise SystemExit(f"Pins for {current} differ from the verified release")
            print(f"Verified {tag} at {commit}")
            return
        staged = Path(folder) / TARGET.name
        staged.write_bytes(updated.encode())
        staged.replace(TARGET)
        if output := os.getenv("GITHUB_OUTPUT"):
            with open(output, "a", encoding="utf-8") as file:
                print(f"tag={tag}", file=file)
        print(f"Updated {current} to {tag} at {commit}")


if __name__ == "__main__":
    main()
