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
- M6 complete: performance tests, threat model, test evidence, readiness matrix, upgrade notes, final audit.
- Version 1.2.6: `Directory.Build.props`, `CHANGELOG.md`.

## Current task

- None. Latest releases: `v1.2.15` and `linux-v1.2.15` (see below); 1.2.14 was built from `c2d9615`, 1.2.13 was built from `070978b`, 1.2.12 was built from `c2df64e`, 1.2.11 from `2e34c4c`, 1.2.10 from `dc46e82`, 1.2.9 from `3859e1c`, 1.2.8 from `7a1a2ad`, 1.2.7 from `dd91669`, 1.2.6 from `9b22b9b`.
- Pull request #3 (`fix/team-sync-conflicts`) is merged into `main` (merge commit `28e942e`). The 8 findings from its
  review are fixed on `main` (CHANGELOG 1.2.7), each with a test that was shown to fail without the fix:
  - SFTP replace keeps permissions/owner: `SshIntegrationTests.Sftp_overwrite_keeps_the_permissions_of_the_previous_file`.
  - SFTP upload pipelined again (`UploadFileAsync`): not measured on a high-latency link.
  - SFTP replace without posix-rename: `SftpPublishTests.Without_atomic_rename_*`.
  - Backup list without full hashing: `BackupIsolationTests.Retention_deletes_only_after_a_full_hash_check_*`.
  - SSH password autofill for common prompts: `KeyboardInteractivePromptTests`.
  - Legacy shared `policy.json` only raised: `TeamBackupTests.An_existing_shared_policy_*`, `No_shared_policy_file_*`.
  - Restore without the resolved-file document: `M3RestoreVersionTests.Restore_works_for_a_library_file_connected_before_*`.
  - Single undecryptable password: `Team/UnreadableSecretTests.cs`.
- Version 1.2.7 (owner's request) is published: `v1.2.7` and `linux-v1.2.7`, both from `dd91669`, both workflows green
  (first run of the new draft checks and provenance steps from PR #3).
  - Checked from this session over the REST API: every asset has a GitHub SHA-256 digest that matches the
    published checksum list, and one build-provenance attestation per asset (incl. the feed files).
  - Downloaded and recomputed: `RELEASES`, `releases.win.json`, `releases.linux.json`, `hostdeck_1.2.7_amd64.deb` – all match.
  - Not done here: `gh attestation verify` (needs Sigstore hosts that this session's network does not allow).
- Released as 1.2.8 (see CHANGELOG), on top of 1.2.7:
  - Update check: network hint for connection/DNS failures, token hint only on 401/403/404 (`UpdateLifecycleTests`).
  - Library order: `BaseEntry.Position`; reordered = not in the longest unchanged sequence (`TreeMerge.Reordered`);
    the local order leads a folder only if the file did not reorder it (`Team/TeamReorderTests.cs`). Old saved bases
    without positions never show reorder changes.
  - Credential manager: re-insert after save, empty state, no auto-select after clean-up (`Presentation/CredentialVaultTests.cs`).
  - Vault selection clears own login fields except in shared libraries (`Presentation/VaultSelectionTests.cs`).
  - Personal favorites in libraries (`Team/PersonalFavoriteTests.cs`), drop line in the middle of the gap (`DropLineTests`),
    two-state editor checkboxes on Windows (`EditorCheckBoxTests`), no container recycling in the Windows tree.
  - Windows/Linux UI changes are checked by build (and XAML checks) only – no interactive run in this environment.
- Version 1.2.8 (owner's request) is published: `v1.2.8` and `linux-v1.2.8`, both from `7a1a2ad`, both workflows green.
  - Checked from this session over the REST API: both tags point to `7a1a2ad`, `releases/latest` is `v1.2.8`, no draft or
    prerelease; every asset's GitHub SHA-256 digest matches the published checksum list, and each asset (incl. the feed
    files and checksum lists) has one build-provenance attestation.
  - Downloaded and recomputed: `RELEASES`, `releases.win.json`, `releases.linux.json`, `hostdeck_1.2.8_amd64.deb` – all match.
  - Not done here: `gh attestation verify` (needs Sigstore hosts that this session's network does not allow).

## Open tasks

- Follow-ups in `ENTERPRISE_READINESS.md` (open items carried forward).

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

- Version 1.2.15 (owner's request) is published: `v1.2.15` and `linux-v1.2.15`, both from `367c868`, both workflows green
  (runs 52625510691, 52625514182), CI green (52625511144). Contents: Ctrl+Z for personal settings (below). Checked as for
  1.2.14: tags, `releases/latest` = `v1.2.15`, no draft/prerelease, all digests match the checksum lists, 13
  attestations, `RELEASES`, both feeds (1.2.15) and the `.deb` downloaded and recomputed – all match.
  `gh attestation verify` not run (Sigstore hosts blocked).
- Ctrl+Z and personal settings (found while answering the owner, fixed on request, released in 1.2.15): the undo signature used
  `TreeMerge.Fingerprint`, which excludes `PersonalFields`, so a personal-only change was no step and Ctrl+Z undid the
  step before as well. `MainViewModel.Undo.Signature` now adds `PersonalFields.Key` (includes the vault assignment).
  Tests: `Presentation/UndoPersonalSettingsTests.cs` (9; all failed before the fix). Full suite without sshd: 865 total,
  849 passed, 16 skipped, 0 failed. Builds 0 warnings.
- Version 1.2.14 (owner's request) is published: `v1.2.14` and `linux-v1.2.14`, both from `c2d9615`, both workflows green
  (runs 52257175505, 52257179424), CI green. Contents: properties dialog keeps unchanged text fields (below). Checked as
  for 1.2.13: tags, `releases/latest` = `v1.2.14`, no draft/prerelease, all digests match the checksum lists, 13
  attestations, `RELEASES`, both feeds (1.2.14) and the `.deb` downloaded and recomputed – all match.
  `gh attestation verify` not run (Sigstore hosts blocked).
- Bug reported by the owner after 1.2.13: assigning a vault login to a library folder showed a change to sync. Most likely
  cause, reproduced with the original mRemoteNG fixture `confCons_v2_6.xml`: `ConnectionEditorViewModel.Apply` turned
  explicitly empty strings ("" = not inherited) into null (= inherit) for description, tags, user name, domain and gateway
  host, so OK without edits changed the fingerprint and, below the top level, the inheritance. Fix: `Edited(stored, text)`
  keeps the stored value if the text is unchanged. Tests: `Team/EditorNoTeamChangeTests.cs` (3; all failed before the fix).
  Full suite without sshd (new container): 856 total, 840 passed, 16 skipped, 0 failed. Builds 0 warnings. Released in 1.2.14.
- Version 1.2.13 (owner's request) is published: `v1.2.13` and `linux-v1.2.13`, both from `070978b`. Contents: drive
  names with trailing NUL (below). Linux run 50674216416 green. The first Windows run (50674214371) stayed queued without
  a job for ~45 min (GitHub side; no other run held the `release-windows` group). Before dispatching again it was checked
  that a late start could not publish twice: `vpk upload` without `--merge` stops if the tag already has a release, and
  `release_assets.py` requires an unpublished draft. Second run 50677470979 green; the first then started and was
  cancelled during checkout (all later steps skipped). Checked as for 1.2.12: tags, `releases/latest` = `v1.2.13`, no
  draft/prerelease, all digests match the checksum lists, 13 attestations, `RELEASES`, both feeds (1.2.13) and the `.deb`
  downloaded and recomputed – all match. `gh attestation verify` not run (Sigstore hosts blocked). Old drafts
  `v1.1.27`/`v1.1.28` (from 2026-11-25) are untouched.
- Bug reported by the owner after 1.2.12 (screenshot: `\\tsclient\T` not reachable). Cause found with the Windows CI
  control test (`ecb18ca` failed on purpose-built assertion): mstscax reports drive names as `C:\` + NUL; `RedirectsDrive`
  did not strip the NUL, found no letter and returned false ⇒ nothing shared for Local/Custom (since 1.2.9; masked in
  1.2.9–1.2.11 by the IDispatch error). Fix: `RdpPlan.CleanDriveName` removes control characters, `DriveLetterOf` reads
  plain and labeled names ("Data (T:)"); the log lists every reported drive with its state. Tests: new cases in
  `Rdp/RdpDriveSelectionTests` (counter-proof without cleaning fails 3); `RdpDriveInteropTests` checks on Windows that
  every name the real control reports maps to a real drive letter of the runner.
  Still not verified: an actual RDP session to a server showing the drive (needs a real server).
- Version 1.2.12 (owner's request) is published: `v1.2.12` and `linux-v1.2.12`, both from `c2df64e`, both workflows green
  (runs 50321771904, 50321778042). Contents: fix for RDP connect with drive selection (below). Checked as for 1.2.11:
  tags, `releases/latest` = `v1.2.12`, no draft/prerelease, all asset digests match the checksum lists, one attestation
  per asset (13), `RELEASES`, both feed files (version 1.2.12) and the `.deb` downloaded and recomputed – all match.
  `gh attestation verify` not run here (Sigstore hosts blocked). The Windows-only control test ran in CI for `584a7fb`.
- Bug reported by the owner after 1.2.11 (screenshot): RDP "could not be started (client version 11): COM target does
  not implement IDispatch". Cause: `RdpView.ApplyDriveSelection` (since 1.2.9, only for drive mode Local/Custom) used
  late binding (`Dispatch.Get`/`InvokeMember`) on `IMsRdpDriveCollection`/`IMsRdpDrive`, which are IUnknown-only
  (mstsax.idl; cross-checked with Devolutions MsRdpEx's generated interop), and the exception type was not caught, so
  `Apply` failed before Connect. Fix: typed interfaces in `RdpInterop.cs`, `GetDriveCollection` returns
  `IMsRdpDriveCollection`, logic moved to `Rdp/RdpDriveSelection.cs`; any failure there is logged and the connection
  continues (no drives shared, because `RedirectDrives` is off for Local/Custom). Test: `Rdp/RdpDriveInteropTests`
  links both files into the test project and runs on Windows only (CI windows-latest) against the real mstscax control:
  late binding fails (old cause), typed read/set works. Skipped on Linux.
- Version 1.2.11 (owner's request) is published: `v1.2.11` and `linux-v1.2.11`, both from `2e34c4c`, both workflows green
  (runs 50318304344, 50318309528). Contents: personal drives, display, audio, clipboard, printers and Windows keys in
  shared libraries (below). Checked as for 1.2.10: tags, `releases/latest` = `v1.2.11`, no draft/prerelease, all asset
  digests match the checksum lists, one attestation per asset (13), `RELEASES`, both feed files (version 1.2.11) and the
  `.deb` downloaded and recomputed – all match. `gh attestation verify` not run here (Sigstore hosts blocked).
- Version 1.2.10 (owner's request) is published: `v1.2.10` and `linux-v1.2.10`, both from `dc46e82`, both workflows green.
  Contents: drives of this PC to tick for "Selected drives". Checked as for 1.2.9: tags, `releases/latest` = `v1.2.10`,
  no draft/prerelease, all asset digests match the checksum lists, one attestation per asset (13), `RELEASES`, both feed
  files and the `.deb` downloaded and recomputed – all match. `gh attestation verify` not run here (Sigstore hosts blocked).
- Version 1.2.9 (owner's request) is published: `v1.2.9` and `linux-v1.2.9`, both from `3859e1c`, both workflows green.
  Contents: paste after a pending ^V, RDP drive sharing (both below). Checked over the REST API as for 1.2.8: tags,
  `releases/latest` = `v1.2.9`, no draft/prerelease, every asset digest matches the checksum lists, one attestation per
  asset; `RELEASES`, both feed files and the `.deb` downloaded and recomputed – all match. `gh attestation verify` not run
  here (Sigstore hosts blocked).
- RDP drive sharing (owner's request, released in 1.2.9): the editor offers "Selected drives …" with a letter field
  (validated, stored as `C,D`, an unchanged imported value is kept), a platform hint and bulk copy. On Windows "Local"
  now means fixed drives only (per-drive `RedirectionState`, as mRemoteNG's `SetDriveRedirection`), "All" sets
  `RedirectDrives` + dynamic drives; the selection is applied before `Connect` and again on `OnConnecting`
  (`RdpPlan.DriveMode`, `RdpPlan.RedirectsDrive`). Linux unchanged (home folder after asking for local/all).
  Tests: `Rdp/RdpDriveSelectionTests.cs`, `Presentation/DriveEditorTests.cs`; counter-proof (old "Local", editor without
  checks) fails 5. Not run against a real Windows RDP client in this environment.
- After the drive change, with both sshd instances: 803 total, 799 passed, 4 skipped (VNC), 0 failed.

- RDP "Selected drives …" (owner's request, released in 1.2.10): `ConnectionEditorViewModel.DriveChoices` lists this PC's
  drives (Windows, `DriveInfo`) plus saved letters missing here; `DriveChoice.IsChecked` edits `DriveLetters`, typing
  updates the ticks. Linux shows no list. Tests in `Presentation/DriveEditorTests.cs` (5 new); counter-proof (ticks
  without effect, no refresh) fails 4. Full suite with sshd: 808 total, 804 passed, 4 skipped (VNC), 0 failed.
  The WPF list is checked by build only.

- Drive sharing personal in libraries (owner's request, CHANGELOG Unreleased): `Core/Sync/PersonalFields` (vault
  assignment, favorite, `RedirectDiskDrives`, `RedirectDiskDrivesCustom`) used by the fingerprint, `WithPersonalFrom`,
  `ForFile`, `CopyNode`, the connect map and the read-only revert in `Edit`. `SameContent` accepts bases from ≤ 1.2.10
  (any drive mode, own/no letters, any favorite; cached). Editor hint for library entries. Tests:
  `Team/PersonalDriveTests.cs` (7); `PersonalFavoriteTests` now builds its old baseline with `TreeMerge.LegacyFingerprint`
  (same assertion, the old reflection target changed). Counter-proof (drives not personal) fails 5.
  Full suite with sshd: 815 total, 811 passed, 4 skipped (VNC), 0 failed.
- Further personal RDP settings (owner's choice: display, audio, clipboard + printers, Windows keys; CHANGELOG
  Unreleased): `PersonalFields` is now a field list (15 fields), legacy fingerprint (≤ 1.2.10) uses the entry's own values
  for all personal RDP fields. Editor: `PersonalRdpNotice` on the RDP tab (WPF + Avalonia). Read-only revert message
  updated. Tests: `Team/PersonalRdpSettingsTests.cs` (21, per group: no team change, file keeps its value, own choice
  survives file changes, legacy base; read-only edit; editor notice; security settings stay shared; exact field list; the documented one-time change from an old base).
  `PersonalDriveTests.Personal_fields_…` uses `UseCredSsp` as the shared field now (clipboard became personal by the
  owner's decision). Counter-proof (new fields not in the list) fails 15. Test helper `UiThread.Post` ignores posts after
  `Dispose` (a late continuation from `TeamLibraryTests` occasionally crashed the test host: 1 of 5 runs; 8 of 8 clean
  after the fix). Full suite with sshd: 836 total, 832 passed, 4 skipped (VNC), 0 failed. Builds 0 warnings.
  Not verified: the editor notice in the real UI (build only).

## Known problems

- Windows UI paths are tested only through the view models. There is no interactive Windows run.
- HD-07 has no red baseline test.
- HD-13 signing is BLOCKED (no certificate).
- **Bracketed-paste markers in the shell line (reported by the owner, 2026-12): analysed and fixed (released in 1.2.9).**
  - Symptom: `^[[200~docker logs web~` after pasting on Windows with a keyboard shortcut, "sometimes".
  - Cause (reproduced with bash 5.2 in a pty and over the test sshd): a single ^V was sent right before the paste.
    bash's quoted-insert (and the tty's lnext) takes the next character literally – the ESC of `ESC[200~` – so `^[[200~`
    and the text land in the line, and the unbound `ESC[201~` leaves a `~`. Ctrl+V sends ^V when "Ctrl+V pastes" is off
    (the default), so Ctrl+V followed by Ctrl+Shift+V / Shift+Insert / right click gives exactly this. Same path on Linux.
  - Ruled out: pasting while a command runs shows both markers (`^[[200~…^[[201~`), not the reported trailing `~`.
  - Fix: `TerminalSessionViewModel.QuotedInsertPending` follows everything sent (`PastePolicy.QuotedInsertPendingAfter`;
    ^V^V closes it again; reset on connect). With a pending ^V the first pasted character goes ahead without brackets,
    the rest stays bracketed (`PastePolicy.SplitAfterQuotedInsert`, `ToTerminalInput(text, bracketed, pending)`).
    Windows: `TerminalView.Paste` posts `{t:'paste', d, lead}`; `terminal.js` sends `lead` as input and pastes the rest
    if xterm.js is in mode 2004, otherwise pastes `lead + d`. Linux: `Controls/TerminalView.PasteAsync`.
  - Tests: `Presentation/QuotedInsertPasteTests.cs` (state, split, surrogates), `Ssh/QuotedInsertPasteIntegrationTests.cs`
    (real bash over the test sshd: shows the old symptom with the old framing, then the fixed path). Counter-proofs:
    without the split 4 tests fail (bash shows `^[[200~echo hd-paste-$((6*7))~`); without the tracking in `Send` the
    integration test fails.
  - `terminal.js` checked in headless Chromium with the bundled xterm.js (mode 2004 on/off, with/without lead); there is
    no automated JS test in the suite. No interactive Windows run.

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

- `dotnet test --project tests/HostDeck.Tests` with both sshd instances (final, 1.2.8): 767 total, 763 passed, 4 skipped (VNC server not configured), 0 failed.
- After the bracketed-paste fix, with both sshd instances: 779 total, 775 passed, 4 skipped (VNC), 0 failed.
- After PR #3 and the review fixes (1.2.7): 738 total, 734 passed, 4 skipped.
- Earlier (final, 1.2.6): 634 total, 630 passed, 4 skipped.
- Windows build (Debug, `EnableWindowsTargeting`) and Linux build (Release): 0 warnings, 0 errors.

## Next concrete step

- Follow-ups listed in `ENTERPRISE_READINESS.md` (code signing, Windows interactive test pass, SMB test, logind inhibitor, SFTP folders, Linux Secret Service, Linux RDP drive notice).
- Note: tag pushes from this cloud session are refused by the git proxy; releases were started with `gh workflow run` (the workflows create the tags).
