# Verifying HostDeck downloads and updates

## What the release workflows check

| Protection | Status |
|---|---|
| Built only by the public GitHub Actions workflows (`.github/workflows/release.yml`, `release-linux.yml`) from a tagged commit | Yes |
| SHA-256 checksums of all release files (`SHA256SUMS.txt` for Windows, `SHA256SUMS-linux.txt` for Linux), attached to the release and shown in the release notes | Yes |
| Build provenance attestation (Sigstore, `actions/attest-build-provenance`) for the installers, update packages, final feeds and checksum file | Yes |
| Windows Authenticode code signing | **Not available** – no code-signing certificate exists. The workflow can sign when one is configured (`SIGN_PFX_BASE64` or Azure Trusted Signing); until then the installer is unsigned and SmartScreen warns. |
| Signature check of automatic update packages | **No.** Updates are downloaded over HTTPS from the configured source; the package hash is checked against the release feed from the same source. Trust therefore rests on HTTPS and on the integrity of the GitHub repository or update share. |

Velopack rewrites update metadata during upload. The workflows now create a draft, download the final
feed files and validate their package references against the build. Before publishing, the workflows check
the full draft asset list, file sizes and GitHub SHA-256 digests, including the uploaded checksum file.
A missing digest or a mismatch stops publication. Test these checks offline with Python 3.11 or later
using `python -B packaging/test_release_assets.py`.

These changes apply to future builds. On 1.2.6, the three feed files differ from their attested digests.
The Linux checksum list also contains an outdated hash for `releases.linux.json`. Verify the individual
binaries separately and exclude those metadata files from automated distribution.

## Verify a download

Checksum (Windows PowerShell):

```powershell
Get-FileHash .\HostDeck-win-Setup.exe -Algorithm SHA256
```

Compare the value with the line for the file in `SHA256SUMS.txt` of the same release.

Checksum (Linux):

```bash
sha256sum -c SHA256SUMS-linux.txt --ignore-missing
```

Build provenance (needs the GitHub CLI):

```bash
gh attestation verify HostDeck-win-Setup.exe --repo jc010220/HostDeck
```

```bash
gh attestation verify hostdeck_1.2.6_amd64.deb --repo jc010220/HostDeck
```

A successful check proves that the file was built by this repository's workflow; it does not prove that the
source code is free of defects.

## Company update share

When releases are copied to an internal share (`\\server\software\HostDeck`), verify the checksums **before**
copying, and make the share writable only for the people who publish updates: every HostDeck that uses the
share installs what it finds there.
