# HostDeck – Security Roadmap

Baseline 1.2.5 (`818949f`). Work happens directly on `main` (no feature branches) and is pushed to `origin/main` after each step, as approved by the owner. The 1.2.6 release follows M6 (owner's request).

| Milestone | Content | Status |
|---|---|---|
| M1 | HD-01 … HD-06, regression tests, full build (Windows + Linux) and full test suite | **Done** – all six VERIFIED; 523 tests: 519 passed, 4 skipped (VNC server/Linux pty, as before), 0 failed |
| M2 | HD-07 … HD-20: validate each against the code, regression test, fix | **Done**: 13 VERIFIED (HD-13 signing BLOCKED; HD-17 Windows and HD-19 real logind NOT TESTED), HD-07 FIXED without a red baseline test; 596 tests: 592 passed, 4 skipped (VNC server), 0 failed |
| M3 | Team sync: conflict handling, versioning, backup/restore, multi-user tests | **Done**: parallel multi-user tests and in-app version restore added; SMB share BLOCKED |
| M4 | Policies, audit log (local, **not** tamper-proof), app lock, protocol security, security overview, distribution and update integrity | **Done**: machine policy (client-side only), security event log, security overview, release verification docs; 631 tests: 627 passed, 4 skipped (VNC server), 0 failed |
| M5 | Optional central team service: ADR, roles, server-side enforcement (design only unless approved) | **Done (design only)**: `docs/adr/0001-central-team-service.md`, status Proposed – nothing implemented |
| M6 | Performance, UI and integration tests, documentation, final audit, release matrix | **Done**: performance tests (5,000 entries), threat model, test evidence, readiness matrix, upgrade notes; 634 tests: 630 passed, 4 skipped (VNC server), 0 failed. Interactive UI tests NOT TESTED |

## Interim report M1

- **Fixed and proven by tests:**
  - HD-01: rebuild data loss.
  - HD-02: stale credentials on reconnect, including after a team sync.
  - HD-03: SFTP sidebar binding.
  - HD-04: RDP check after a merge import.
  - HD-05: lost team conflicts.
  - HD-06: Linux home directory share.
- **New tests:** 25 in `tests/HostDeck.Tests/Security/M1*.cs`. Existing tests unchanged; one test double (`MemoryStore`) extended.
- **Builds:** `HostDeck.App` (Windows target, Debug) and `HostDeck.Linux` (Release) build with 0 warnings.
- **Not verified here:**
  - Interactive Windows UI (no Windows host).
  - Network share behaviour for team files (no SMB test share).
- **Open follow-ups from M1:**
  - Start the team library and online check after a rebuild without a restart.
  - Show the Linux drive notice in the UI.

## Interim report M2

- **Fixed and proven by tests (red against the baseline, green after the fix):**
  - HD-08: paste with a trailing line break in Multi-Exec.
  - HD-09: backups of vault-only databases and DB/key pairing.
  - HD-10: library root moved into a folder.
  - HD-11: VNC input blocked by reads.
  - HD-12: saved quick-connect.
  - HD-13: no update checks or downloads when disabled.
  - HD-14: full snippet preview.
  - HD-15: MFA prompts.
  - HD-16: transactional restore.
  - HD-17: no DPAPI/legacy downgrade.
  - HD-18: password change covers snippets, backups and versions.
  - HD-19: Linux lock via logind.
  - HD-20: SFTP partial failures.
- **Fixed, tests green, no red baseline test:** HD-07, dialogs while locked. The gap was shown by code inspection only.
- **BLOCKED / NOT TESTED in this environment:**
  - Code-signing certificates for updates (HD-13): none exist, and none were invented.
  - Windows DPAPI path (HD-17) and Windows UI flows in general: no Windows host.
  - Real systemd-logind / desktop lock (HD-19): container without logind. Tested against a private dbus-daemon.
  - Real MFA server (HD-15): tested against a real sshd with PAM keyboard-interactive (password only).
  - Multi-user tests on an SMB share: no test share.
- **New dependency:** `Tmds.DBus.Protocol` 0.94.1, now referenced explicitly. Avalonia already shipped it on Linux, so it is new only in the Windows build output.
- **Builds:** Windows app (Debug, `EnableWindowsTargeting`) and Linux app (Release): 0 warnings, 0 errors.
- **Follow-ups found during M2:**
  - Take a logind delay inhibitor before suspend (HD-19).
  - Folder upload/download over SFTP (HD-20).
  - Show the Linux RDP drive notice in the UI (from M1).

## Interim report M3

- **Starting point:**
  - The three-way merge per entry (`TreeMerge`) existed before M3.
  - Conflict handling was fixed in M1 (HD-05).
  - The password change was fixed in M2 (HD-18).
  - Snippet re-encryption was fixed in M2 (HD-18).
- **Multi-user behaviour, now proven with real parallel writers on one local file** (`tests/HostDeck.Tests/Team/M3MultiUserTests.cs`):
  - Four users add entries at the same time; none is lost and all converge. 11 of 11 runs were green.
  - Parallel edits of different entries are all kept.
  - A fresh lock file is respected. A stale lock (> 2 min, crashed writer) is taken over.
  - No `.hostdeck-lock` or `.hostdeck-tmp` files are left behind.
- **New: restore a library version inside HostDeck** ("Restore library version …"; `tests/HostDeck.Tests/Team/M3RestoreVersionTests.cs`):
  - The chosen version or backup is opened and summarised.
  - It is written through the normal locked, hash-checked write path, using the file's **current** password and format, so an old version cannot roll back its protection.
  - The previous state is kept as a version and in the local backups.
  - Restore is refused while there are unsaved local changes.
- **BLOCKED:**
  - SMB/network-share behaviour (oplocks, latency, lock-file timestamps across machines): no test share.
  - Real concurrent use from several PCs.
- **Known limits (documented, unchanged):**
  - Conflicts are detected per entry, not per field.
  - The 2-minute stale-lock rule assumes that a write takes far less than 2 minutes.

## Interim report M4

- **Machine policy** (`docs/POLICY.md`, `Presentation/Services/SecurityPolicy.cs`):
  - Rules: blocked protocols, forced auto-update, maximum auto-lock, lock with the session, RDP drive / clipboard / device redirection off, password-free export only, no session logging.
  - Enforced at start, in the settings dialog (controls locked, values re-applied), when a tab is opened and on every reconnect.
  - **Client-side only.** Documented as not a security boundary. An invalid file is ignored as a whole and reported (start-up warning, log, overview).
- **Security event log** (`Presentation/Services/SecurityEvents.cs`, wired in `Desktop/SecurityStartup.cs`):
  - Local JSON lines, 1 MB rotation. **Not tamper-proof** – stated in the code, the overview and the docs.
  - Tests feed synthetic passwords through password change and export and check that none reaches the log.
- **Security overview**: settings menu "Security overview …" in both apps and the command palette.
- **Protocol security**: existing safeguards reviewed (host keys, plaintext consent, RDP certificate check); host-key decisions are now logged; the overview flags plaintext protocols, RDP without server authentication and VNC.
- **Distribution**: the release workflows already produce SHA-256 checksum files and build provenance; `docs/RELEASE_VERIFICATION.md` explains how to verify. Code signing stays **BLOCKED** (no certificate).
- **Tests:** 29 new (`tests/HostDeck.Tests/Security/M4*.cs`). Full run: 631 total, 627 passed, 4 skipped (VNC server not configured), 0 failed.
- **Not tested here:** Windows settings dialog and menus (no Windows host); a real admin-owned policy file under `/etc` or `%ProgramData%` (tests use temporary files and an in-process override).

## Interim report M5

- `docs/adr/0001-central-team-service.md`, status **Proposed**. Design only – no code, no server, no claims of role-based access control in the product.
- Content: why file libraries cannot enforce roles; optional self-hosted service; roles (Viewer, Operator, Editor, Library admin, Auditor) evaluated by the server on every request; OIDC sign-in; three secret models (server-held with KMS, end-to-end, delegation to an existing secrets manager) with a recommendation; hash-chained server audit described as tamper-**evident**, not tamper-proof; migration including rotation of every secret that was ever in a file library; what the service would and would not protect; open questions.
- The product today: library "read-only" remains a client setting; access control is the file share. This is stated in the security overview and the docs.

## Interim report M6 and final audit

- **Performance** (`tests/HostDeck.Tests/Performance/M6PerformanceTests.cs`): 5,000 synthetic entries – team file read 1.3 s, three-way merge 0.7 s, locked write 4.1 s, two-user sync 2–7 s, overview and search about 0.3 s (details in `SECURITY_TESTS.md`).
- **Documents:** `THREAT_MODEL.md`, `SECURITY_TESTS.md`, `ENTERPRISE_READINESS.md` (release matrix), `SECURITY_MIGRATION.md`, `POLICY.md`, `RELEASE_VERIFICATION.md`, ADR 0001; `SECURITY.md` and `CHANGELOG.md` updated.
- **Final run:** 634 tests, 630 passed, 4 skipped (VNC server not configured), 0 failed – with both local sshd instances. Windows app (Debug, `EnableWindowsTargeting`) and Linux app (Release): 0 warnings, 0 errors.
- **Final audit:** all 20 findings closed in code: 19 VERIFIED (with the platform limits in the summary table), HD-07 FIXED without a red baseline test. No finding is OPEN.
- **Still BLOCKED / NOT TESTED:** code signing (no certificate), interactive Windows UI, Windows DPAPI files, real logind, real TOTP/push MFA, SMB share with several PCs, VNC server, RDP against a real server.
- **Not claimed:** role-based access control (none – file share permissions decide), tamper-proof audit (the local log is not), policy as a security boundary (client-side only).
- **Release 1.2.6:** published – Windows `v1.2.6` and Linux `linux-v1.2.6`, both built from `9b22b9b` by the release workflows (tests included), with checksums and build provenance (owner's request).
