"""Offline tests. Run with python -B packaging/test_release_assets.py."""

import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import release_assets as release


class ReleaseAssetsTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)

    def fixture(self, channel, delta=False):
        if delta:
            prefix = "HostDeck-1.2.3" + ("-linux" if channel == "linux" else "")
            (self.folder / f"{prefix}-delta.nupkg").write_bytes(b"delta")
        binaries, metadata, sums = release.asset_names(channel, "1.2.3", self.folder)
        entries = []
        for name in binaries:
            path = self.folder / name
            path.write_bytes(name.encode("ascii"))
            if name.endswith(".nupkg"):
                entries.append(dict(FileName=name, Version="1.2.3", PackageId="HostDeck",
                                    Type="Delta" if "-delta." in name else "Full", Size=path.stat().st_size,
                                    SHA1=release.digest(path, "sha1"), SHA256=release.digest(path)))
        (self.folder / f"releases.{channel}.json").write_text(json.dumps({"Assets": entries}))
        if channel == "win":
            full = self.folder / "HostDeck-1.2.3-full.nupkg"
            line = f"{release.digest(full, 'sha1')} {full.name} {full.stat().st_size}"
            (self.folder / "RELEASES").write_text(line, encoding="utf-8-sig")
        return binaries, metadata, sums

    def test_final_checksums_cover_metadata_and_optional_delta(self):
        for channel in ["win", "linux"]:
            for delta in [False, True]:
                with self.subTest(channel=channel, delta=delta):
                    binaries, metadata, _ = self.fixture(channel, delta)
                    release.validate_feed(self.folder, channel, "1.2.3", binaries)
                    lines = release.checksums(self.folder, binaries | metadata).splitlines()
                    self.assertEqual(any("delta.nupkg" in line for line in lines), delta)
                    for name in metadata:
                        sha = hashlib.sha256((self.folder / name).read_bytes()).hexdigest()
                        self.assertIn(f"{sha}  {name}", lines)

    def test_mismatched_and_missing_uploads_fail(self):
        binaries, metadata, sums = self.fixture("linux")
        (self.folder / sums).write_text(release.checksums(self.folder, binaries | metadata))
        expected = binaries | metadata | {sums}
        assets = [dict(name=p.name, size=p.stat().st_size, state="uploaded",
                       digest="sha256:" + release.digest(p)) for p in self.folder.iterdir()]
        release.verify_assets(assets, self.folder, expected)
        with self.assertRaises(ValueError):
            release.verify_assets(assets[:-1], self.folder, expected)
        for name in ["releases.linux.json", "HostDeck.AppImage", sums]:
            tampered = [dict(a, digest="sha256:invalid") if a["name"] == name else a for a in assets]
            with self.assertRaises(ValueError):
                release.verify_assets(tampered, self.folder, expected)

    def test_feed_cannot_describe_changed_or_missing_packages(self):
        binaries, _, _ = self.fixture("win")
        full = self.folder / "HostDeck-1.2.3-full.nupkg"
        full.write_bytes(b"different")
        with self.assertRaises(ValueError):
            release.validate_feed(self.folder, "win", "1.2.3", binaries)
        self.fixture("win")
        (self.folder / "RELEASES").write_text("")
        with self.assertRaises(ValueError):
            release.validate_feed(self.folder, "win", "1.2.3", binaries)
        (self.folder / "releases.win.json").write_text('{"Assets": []}')
        with self.assertRaises(ValueError):
            release.validate_feed(self.folder, "win", "1.2.3", binaries)

    @patch.dict("os.environ", GITHUB_SHA="abc", GITHUB_REPOSITORY="example/project")
    def test_wrong_target_and_published_releases_fail(self):
        for draft, sha in [(True, "xyz"), (False, "abc")]:
            response = dict(draft=draft, tag_name="v1.2.3", target_commitish=sha)
            with patch("subprocess.check_output", side_effect=["https://example.test/releases/1", json.dumps(response)]):
                with self.assertRaises(ValueError):
                    release.draft("v1.2.3")


if __name__ == "__main__":
    unittest.main()
