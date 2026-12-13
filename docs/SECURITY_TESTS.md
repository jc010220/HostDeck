# HostDeck – Security tests and evidence

All tests use synthetic data only (TEST-NET addresses such as `192.0.2.x`, made-up passwords, temporary folders).
No production database, team file, credential or server was used.

## How to run

```bash
dotnet test --project tests/HostDeck.Tests
```

Optional integration tests (skipped without these variables):

| Variable | Purpose |
|---|---|
| `HOSTDECK_TEST_SSH=host:port` | OpenSSH server with password and public-key login |
| `HOSTDECK_TEST_SSH_KBD=host:port` | OpenSSH server with keyboard-interactive (PAM) only – HD-15 |
| `HOSTDECK_TEST_SSH_USER`, `HOSTDECK_TEST_SSH_PASSWORD`, `HOSTDECK_TEST_SSH_KEYFILE` | Synthetic test account |
| VNC variables (see `tests/HostDeck.Tests/Vnc`) | VNC server – not available in this environment |

The HD-19 tests start a private `dbus-daemon` and skip themselves if it is missing.

## Evidence per finding and milestone

"Baseline proof" means the test was shown to fail on the unfixed code (1.2.5, `818949f`) – by a temporary revert of the
fix or by running a compatible subset in a worktree at the baseline commit – and to pass after the fix.

| Area | Test file(s) | Test methods | Baseline proof |
|---|---|---|---|
| HD-01, drastic-loss guard | `Security/M1DataSafetyTests.cs` | 11 | yes |
| HD-02 | `Security/M1ReconnectTests.cs` | 4 | yes |
| HD-03 | `Security/M1SftpBindingTests.cs` | 2 | yes |
| HD-04 | part of `Security/M1DataSafetyTests.cs` | – | yes |
| HD-05 | `Security/M1TeamConflictTests.cs` | 3 | yes |
| HD-06 | `Security/M1FreeRdpDriveTests.cs` | 3 | yes |
| HD-07 | `Security/M2LockTests.cs` | 4 | **no** – gap shown by code inspection; status FIXED |
| HD-08 | `Security/M2PasteTests.cs` | 4 | yes |
| HD-09 | `Security/M2BackupTests.cs` | 5 | yes |
| HD-10 | `Security/M2LibraryRootTests.cs` | 2 | yes |
| HD-11 | `Security/M2VncInputTests.cs` | 1 | yes |
| HD-12 | `Security/M2QuickConnectSaveTests.cs` | 3 | yes |
| HD-13 | `Security/M2UpdateTests.cs` | 2 | yes (revert); signing BLOCKED |
| HD-14 | `Security/M2SnippetPreviewTests.cs` | 5 | yes (revert) |
| HD-15 | `Security/M2SshMfaTests.cs` + `Ssh/SshIntegrationTests.HD15_…` (real sshd, PAM) | 6 + 1 | yes |
| HD-16 | `Security/M2RestoreTests.cs` | 7 | yes |
| HD-17 | `Security/M2DpapiDowngradeTests.cs` | 3 | yes; Windows DPAPI path NOT TESTED |
| HD-18 | `Security/M2TeamPasswordChangeTests.cs` | 3 | yes |
| HD-19 | `Security/M2LogindLockTests.cs` (private D-Bus) | 2 | yes; real logind NOT TESTED |
| HD-20 | `Ssh/M2SftpPartialFailureTests.cs` (real sshd) | 3 | yes (worktree) |
| M3 multi-user | `Team/M3MultiUserTests.cs` | 3 | new behaviour; 11/11 repeated runs green |
| M3 version restore | `Team/M3RestoreVersionTests.cs` | 3 | new feature |
| M4 machine policy | `Security/M4PolicyTests.cs` | 12 | new feature; temporary revert of the tab enforcement made 2 tests fail |
| M4 security event log, overview | `Security/M4SecurityEventTests.cs` | 10 | new feature; includes "no synthetic secret reaches the log" |
| M6 performance | `Performance/M6PerformanceTests.cs` | 3 | timings below |

Theories count as one method here; the runner reports each data row separately.

## Results (Linux container, .NET 10)

| Run | Total | Passed | Skipped | Failed |
|---|---|---|---|---|
| After M1 | 523 | 519 | 4 | 0 |
| After M2 (both sshd instances) | 596 | 592 | 4 | 0 |
| After M4 (both sshd instances) | 631 | 627 | 4 | 0 |
| Final (1.2.6, both sshd instances) | 634 | 630 | 4 | 0 |

The 4 skipped tests need a VNC server, which is not available here.

## Performance (M6, 5,000 synthetic entries in 50 folders, Debug build, shared container)

| Operation | Measured |
|---|---|
| Export team file with own password | 3.5 s |
| Read team file | 1.3 s |
| Three-way merge | 0.7 s |
| Locked, hash-checked write | 4.1 s |
| Connect a library (per user) | 1.7–1.8 s |
| Sync with write (user A) | 6.8 s |
| Sync read + merge (user B) | 2.0 s |
| Security overview | 0.3 s |
| Command palette search | 0.3 s |
| Save + load in the encrypted database (existing test) | < 5 s budget |

Budgets in the tests are generous (5–60 s) so that slow CI runners do not fail; the numbers above are single
measurements, not benchmarks.

## Not tested (and why)

| Item | Reason |
|---|---|
| Interactive Windows UI (WPF dialogs, menus, settings bindings) | No Windows host. View models and Windows build are tested. |
| Windows DPAPI-protected mRemoteNG files (HD-17) | Needs Windows. |
| Real systemd-logind / desktop lock (HD-19) | Container without logind; tested against a private D-Bus. |
| Real MFA (TOTP/push) server (HD-15) | Tested with PAM keyboard-interactive (password) and unit tests of the prompt classifier. |
| Team files on an SMB share; several PCs | No test share; tested with parallel writers on one local file. |
| Code-signed updates (HD-13) | No certificate exists; none was invented. |
| Machine policy file owned by an administrator in `%ProgramData%` / `/etc` | Tests use temporary files and an in-process override. |
| VNC integration | No VNC server configured. |
