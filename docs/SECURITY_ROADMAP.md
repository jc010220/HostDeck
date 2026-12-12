# HostDeck – Security Roadmap

Baseline 1.2.5 (`818949f`). Work happens on the local branch `security-hardening`. Nothing is pushed or released without the owner's explicit approval.

| Milestone | Content | Status |
|---|---|---|
| M1 | HD-01 … HD-06, regression tests, full build (Windows + Linux) and full test suite | **Done** – all six VERIFIED; 523 tests: 519 passed, 4 skipped (VNC server/Linux pty, as before), 0 failed |
| M2 | HD-07 … HD-20: validate each against the code, regression test, fix | Next |
| M3 | Team sync: conflict handling, versioning, backup/restore, multi-user tests | Open |
| M4 | Policies, audit log (local, **not** tamper-proof), app lock, protocol security, security overview, distribution and update integrity | Open |
| M5 | Optional central team service: ADR, roles, server-side enforcement (design only unless approved) | Open |
| M6 | Performance, UI and integration tests, documentation, final audit, release matrix | Open |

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
