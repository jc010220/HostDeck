# Development Progress – Security Program (handover state)

> Keep this file current. If a session or context limit ends the work, the next session continues from here.

## Repository state

- Branch: `main`, pushed to `origin/main` after each step (owner's approval). No feature branches. Baseline `818949f` (1.2.5).
- Commits: `git log --oneline 818949f..main`. There is one commit per finding group.
- The owner asked for version 1.2.6 (Windows `v1.2.6`, Linux `linux-v1.2.6`) once M4–M6 are done.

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
- M4 complete:
  - Machine policy (`docs/POLICY.md`), client-side only.
  - Local security event log (not tamper-proof).
  - Security overview (settings menu, command palette).
  - `docs/RELEASE_VERIFICATION.md`.
  - Report in `SECURITY_ROADMAP.md`, controls table in `SECURITY_AUDIT.md`.
- M5 complete (design only): `docs/adr/0001-central-team-service.md`, status Proposed.

## Current task

- M6: tests, documentation, final audit, release matrix.

## Open tasks

- M6 per `SECURITY_ROADMAP.md`, then the 1.2.6 release.
- Still to write: `THREAT_MODEL.md`, `ENTERPRISE_READINESS.md`, `SECURITY_MIGRATION.md`, and complete `SECURITY_TESTS.md`.
- Final German report with release matrix.

## Changed files (M4)

- New: `Presentation/Services/{SecurityPolicy,SecurityEvents}.cs`, `Presentation/ViewModels/MainViewModel.Security.cs`, `Desktop/SecurityStartup.cs`, `docs/{POLICY,RELEASE_VERIFICATION}.md`.
- Changed: `MainViewModel{,.Team}.cs`, `WorkspaceViewModel.cs` (policy block, RDP restriction), `SettingsViewModel.cs`, `TerminalSessionViewModel.cs` (host-key events); Windows `App.xaml.cs`, `Services/LockService.cs`, `Views/{SettingsWindow,MainWindow,SessionPlaceholderView}.xaml`; Linux `Program.cs`, `App.cs`, `Services/{LockService,BackupRestore}.cs`, `Views/{SettingsWindow,MainWindow}.axaml`, `Views/SessionView.cs`.
- Tests: `tests/HostDeck.Tests/Security/M4PolicyTests.cs`, `M4SecurityEventTests.cs`.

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

- `dotnet test --project tests/HostDeck.Tests` with both sshd instances (after M4): 631 total, 627 passed, 4 skipped (VNC server not configured), 0 failed.
- Windows build (Debug, `EnableWindowsTargeting`) and Linux build (Release): 0 warnings, 0 errors.

## Next concrete step

- M6: `THREAT_MODEL.md`, `ENTERPRISE_READINESS.md`, `SECURITY_TESTS.md`, `SECURITY_MIGRATION.md`; performance test for large trees; final audit and release matrix.
- Then: bump `Directory.Build.props` to 1.2.6, push, run the Windows release (tag `v1.2.6`) and the Linux workflow (`linux-v1.2.6`).
