# Development Progress – Security Program (handover state)

> Keep this file current. If a session or context limit ends the work, the next session continues from here.

## Repository state

- Branch: `main` (local only – **not pushed**, no release; work happens directly on `main`, no feature branches). Baseline `818949f` (1.2.5).
- Commits: `git log --oneline 818949f..main`. There is one commit per finding group.
- Push or release only after the owner explicitly approves.

## Done

- Architecture inventory:
  - Projects: Core, Import.MRemoteNG, Storage, Protocols.Ssh/Rdp/Vnc, Presentation, Desktop, Terminal, App (WPF), Linux (Avalonia).
  - Storage: SQLCipher v4 via SQLite3MC, Argon2id key file, device unlock via DPAPI / Secret Service.
- M1 complete: HD-01 … HD-06 VERIFIED.
- M2 complete:
  - HD-08 … HD-20 VERIFIED, with the limits noted in `SECURITY_AUDIT.md`.
  - HD-07 FIXED, without a red baseline test.
  - Interim report in `SECURITY_ROADMAP.md`.

- M3 complete:
  - Multi-user tests with parallel writers.
  - In-app library version restore.
  - Report in `SECURITY_ROADMAP.md`.

## Current task

- M4: policies, local audit log (not tamper-proof), app lock / protocol security, security overview, distribution and update integrity.

## Open tasks

- M3 … M6 per `SECURITY_ROADMAP.md`.
- Still to write: `THREAT_MODEL.md`, `ENTERPRISE_READINESS.md`, `SECURITY_MIGRATION.md`, and complete `SECURITY_TESTS.md`.
- Final German report with release matrix.

## Changed files (M2)

- New: `Presentation/Services/LockAwareDialogService.cs`, `Presentation/Snippets/SnippetPreview.cs`, `Desktop/RestoreTransaction.cs`, `Desktop/LogindLockMonitor.cs`.
- Changed:
  - `Presentation/Terminal/PastePolicy.cs`
  - `Storage/EncryptedConnectionStore.cs`
  - `Desktop/{BackupService,UpdateService}.cs`
  - `Presentation/ViewModels/{MainViewModel,MainViewModel.Team,WorkspaceViewModel,SessionTreeViewModel,TerminalSessionViewModel}.cs`
  - `Presentation/Team/{TeamLibraryFile,TeamSnippetFile,TeamBackup}.cs`
  - `Protocols.Ssh/{SshSession,SftpSession}.cs`
  - `Protocols.Vnc/RfbClient.cs`
  - Windows `App.xaml.cs`, `Services/LockService.cs`, `Views/SettingsWindow.xaml`
  - Linux `App.cs`, `Services/{LockService,BackupRestore}.cs`, `Views/SettingsWindow.axaml`, `Controls/RdpView.cs`, `PaneView`
  - `Directory.Packages.props`, `Desktop/HostDeck.Desktop.csproj` (Tmds.DBus.Protocol)
- Tests:
  - `tests/HostDeck.Tests/Security/M2*.cs`
  - `tests/HostDeck.Tests/Ssh/M2SftpPartialFailureTests.cs`
  - HD-15 integration test in `Ssh/SshIntegrationTests.cs`
  - `Presentation/ViewModelTests.cs`: FakeDialogs gains `ConfirmMessages` and `Infos`.

## Known problems

- Windows UI paths are tested only through the view models. There is no interactive Windows run.
- HD-07 has no red baseline test.
- HD-13 signing is BLOCKED (no certificate).

## Test environment

- Local sshd (synthetic user `hdtest`), started from the session scratchpad:
  - `sshd_config` (port 2222: password and public key);
  - `sshd_kbd_config` (port 2223: keyboard-interactive/PAM only).
- Environment for the tests:
  - `HOSTDECK_TEST_SSH=127.0.0.1:2222`
  - `HOSTDECK_TEST_SSH_KBD=127.0.0.1:2223`
  - `HOSTDECK_TEST_SSH_USER=hdtest`
  - `HOSTDECK_TEST_SSH_PASSWORD`
  - `HOSTDECK_TEST_SSH_KEYFILE`
- The HD-19 tests start their own private `dbus-daemon` (skipped if it is missing).

## Test results (last run)

- `dotnet test --project tests/HostDeck.Tests` with both sshd instances: 596 total, 592 passed, 4 skipped (VNC server not configured), 0 failed.
- Windows build (Debug, `EnableWindowsTargeting`) and Linux build (Release): 0 warnings, 0 errors.

## Next concrete step

- M4: machine policy file (client-side enforcement only – say so).
- M4: local security event log (JSON lines, no secrets, **not** tamper-proof).
- M4: security overview report.
- M4: SHA-256 checksums for release assets.
- After M4–M6: version 1.2.6 release – Windows `v1.2.6` + Linux `linux-v1.2.6` (the owner asked for it).
