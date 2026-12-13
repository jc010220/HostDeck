"""Prepare and recheck the exact assets of a Velopack GitHub draft."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess


def digest(path, algorithm="sha256"):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, algorithm).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def asset_names(channel, version, built):
    windows = channel == "win"
    prefix = f"HostDeck-{version}" + ("" if windows else "-linux")
    binaries = ({"HostDeck-win-Portable.zip", "HostDeck-win-Setup.exe"} if windows
                else {"HostDeck.AppImage", f"hostdeck_{version}_amd64.deb"})
    binaries.add(f"{prefix}-full.nupkg")
    delta = f"{prefix}-delta.nupkg"
    if (built / delta).is_file():
        binaries.add(delta)
    metadata = {"RELEASES", "releases.win.json"} if windows else {"releases.linux.json"}
    sums = "SHA256SUMS.txt" if windows else "SHA256SUMS-linux.txt"
    return binaries, metadata, sums


def validate_feed(folder, channel, version, binaries):
    packages = {name for name in binaries if name.endswith(".nupkg")}
    feed = json.loads((folder / f"releases.{channel}.json").read_text(encoding="utf-8-sig"))
    entries = feed["Assets"]
    require(len(entries) == len(packages) and {entry["FileName"] for entry in entries} == packages,
            "The update feed must list each uploaded package exactly once")
    for entry in entries:
        path = folder / entry["FileName"]
        kind = "Delta" if path.name.endswith("-delta.nupkg") else "Full"
        require(entry["PackageId"] == "HostDeck" and entry["Version"] == version
                and entry["Type"] == kind and entry["Size"] == path.stat().st_size
                and entry["SHA256"].lower() == digest(path)
                and entry["SHA1"].lower() == digest(path, "sha1"),
                f"Incorrect package details in the update feed for {path.name}")
    if channel == "win":
        # Legacy Velopack feed uses SHA-1. All assets additionally receive SHA-256.
        legacy = (folder / "RELEASES").read_text(encoding="utf-8-sig").strip().splitlines()
        full = f"HostDeck-{version}-full.nupkg"
        seen = set()
        for line in legacy:
            sha1, name, size = line.split()
            require(name in packages and name not in seen and sha1.lower() == digest(folder / name, "sha1")
                    and int(size) == (folder / name).stat().st_size, "Invalid Windows RELEASES entry")
            seen.add(name)
        require(full in seen, "Missing full package in RELEASES")


def verify_assets(assets, folder, expected):
    require(len(assets) == len(expected) and {a["name"] for a in assets} == expected,
            "Unexpected, duplicate or missing release asset")
    for asset in assets:
        path = folder / asset["name"]
        require(asset["state"] == "uploaded" and asset["size"] == path.stat().st_size > 0
                and asset.get("digest") == "sha256:" + digest(path),
                f"GitHub asset does not match the verified file or has no SHA-256 digest: {path.name}")


def checksums(folder, names):
    return "".join(f"{digest(folder / name)}  {name}\n" for name in sorted(names))


def draft(tag):
    url = subprocess.check_output(["gh", "release", "view", tag, "--json", "apiUrl", "-q", ".apiUrl"],
                                  text=True).strip()
    release_id = url.rsplit("/", 1)[-1]
    require(release_id.isdecimal(), "Invalid GitHub release ID")
    release = json.loads(subprocess.check_output(
        ["gh", "api", f"repos/{os.environ['GITHUB_REPOSITORY']}/releases/{release_id}"]))
    require(release["draft"] and release["tag_name"] == tag
            and release["target_commitish"] == os.environ["GITHUB_SHA"],
            "Expected an unpublished draft of this commit and tag")
    return release


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=["prepare", "verify"])
    parser.add_argument("channel", choices=["win", "linux"])
    args = parser.parse_args()
    version = os.environ["VERSION"]
    require(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version), "Invalid version")
    tag = ("v" if args.channel == "win" else "linux-v") + version
    built = Path("releases")
    folder = Path("verified-release")
    binaries, metadata, sums = asset_names(args.channel, version, built)
    release = draft(tag)
    if args.stage == "prepare":
        folder.mkdir()
        for name in binaries:
            shutil.copyfile(built / name, folder / name)
        # Velopack filters the feed at upload time. Only attest the resulting bytes.
        for name in metadata:
            subprocess.run(["gh", "release", "download", tag, "--pattern", name, "--dir", str(folder)], check=True)
        verify_assets(release["assets"], folder, binaries | metadata)
        validate_feed(folder, args.channel, version, binaries)
        lines = checksums(folder, binaries | metadata)
        (folder / sums).write_bytes(lines.encode("ascii"))
        repo = os.environ["GITHUB_REPOSITORY"]
        run = f"{os.environ['GITHUB_SERVER_URL']}/{repo}/actions/runs/{os.environ['GITHUB_RUN_ID']}"
        example = "HostDeck-win-Setup.exe" if args.channel == "win" else "HostDeck.AppImage"
        notes = (f"Built by [GitHub Actions]({run}) from commit {os.environ['GITHUB_SHA']}.\n\n"
                 f"**SHA-256 checksums** (`{sums}`)\n\n```\n{lines}```\n\n"
                 f"**Verify build provenance**\n\n```sh\ngh attestation verify {example} --repo {repo}\n```\n")
        Path("release-notes.md").write_text(notes, encoding="utf-8")
        print(lines)
    else:
        verify_assets(release["assets"], folder, binaries | metadata | {sums})
        require((folder / sums).read_bytes() == checksums(folder, binaries | metadata).encode("ascii"),
                "Published checksums would be inconsistent")


if __name__ == "__main__":
    main()
