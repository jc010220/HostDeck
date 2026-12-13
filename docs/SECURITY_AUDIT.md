# HostDeck – Security & Stability Audit

| | |
|---|---|
| Baseline | Version 1.2.5, commit `818949f6c110b9ff98aa2321c3bfc6c47a6d2255` |
| Branch | `main` (pushed to `origin/main` after each step, with the owner's approval) |
| Scope | Windows app (WPF), Linux app (Avalonia), Core/Storage/Import/Protocols/Presentation |
| Test basis | Automated tests (xunit v3) on Linux; synthetic data only. Windows UI paths were **not** run interactively (no Windows host available). |

Allowed statuses: **OPEN**, **IN PROGRESS**, **FIXED** (code changed, not yet proven by tests), **VERIFIED** (regression test(s) fail against
the baseline and pass after the fix), **BLOCKED** (needs infrastructure/decision that is not available), **NOT APPLICABLE**.

"Baseline proof" lists how the regression test was shown to fail on the unfixed code. Where the test needs an API that only exists after
the fix, the old code path was exercised through a compatible subset of the tests in a separate worktree at the baseline commit.

## Summary

| ID | Title | Priority | Status |
|---|---|---|---|
| HD-01 | Data loss when the rebuild after a failed load fails | Critical | VERIFIED |
| HD-02 | Reconnect after an edit uses the new host with the old credentials | High | VERIFIED |
| HD-03 | SFTP sidebar stays bound to the previous session after a tab switch in the same pane | High | VERIFIED |
| HD-04 | RDP certificate check runs on the emptied import tree after a merge | Medium | VERIFIED |
| HD-05 | Background team sync loses unresolved conflicts; KeepMine later overwrites others silently | High | VERIFIED |
| HD-06 | Linux FreeRDP shares the whole home directory for a restricted drive selection | High | VERIFIED |
| HD-07 | Actions possible while the app is locked | High | FIXED (no red baseline test – see entry) |
| HD-08 | Paste policy: trailing newline in Multi-Exec bypasses confirmation | Medium | VERIFIED |
| HD-09 | Backups skip vault-only databases; key/backup pairing; retention | Medium | VERIFIED |
| HD-10 | Moving a team library root into a normal folder loses the link | Medium | VERIFIED |
| HD-11 | RfbClient: input blocks while a read waits | Medium | VERIFIED |
| HD-12 | Saved quick-connect stays marked transient; duplicates | Low | VERIFIED |
| HD-13 | Update service: "auto-update off" must mean no checks/downloads; signing/trust model | High | VERIFIED (code); signing BLOCKED |
| HD-14 | Shared snippet preview is incomplete | Medium | VERIFIED |
| HD-15 | SSH keyboard-interactive/MFA: first hidden prompt is not necessarily the password | Medium | VERIFIED |
| HD-16 | Restore must use exactly the validated backup; atomic and reversible | High | VERIFIED |
| HD-17 | DPAPI-protected mRemoteNG files must not be silently weakened | Medium | VERIFIED (Linux); Windows DPAPI path NOT TESTED |
| HD-18 | Team password change must cover all files (library, snippets, caches) | High | VERIFIED |
| HD-19 | Linux app lock integration (session lock, suspend) | Medium | VERIFIED (D-Bus level); real logind/desktop NOT TESTED |
| HD-20 | SFTP partial failures reported as success | Low | VERIFIED |

---

## HD-01 – Data loss when the rebuild after a failed load fails

- **Status:** VERIFIED
- **Priority:** Critical
- **Components:** `MainViewModel.TryImportAsync`, `MainViewModel.Persist`, `EncryptedConnectionStore` (`Rebuild`, `BackupTo`, `CountCredentials`), `StoreAdapter`, `IConnectionStore`
- **Description:** If the personal database cannot be loaded, HostDeck blocks all saving. Importing an mRemoteNG file then offers a
  "rebuild". The baseline set the "load succeeded" flag **before** the import ran and ignored a failed backup. A cancelled or failed import
  (wrong master password, unreadable file) therefore lifted the write protection: on exit the unloadable database was overwritten with an
  empty or partial tree. Because the backup failure was only logged, the original data could be gone without any copy.
- **Impact:** Complete, silent loss of all connections and vault entries.
- **Cause:** Write protection was lifted at the start of the operation instead of after its verified completion. The emergency backup in
  `Persist` only fired for at least 10 connections and ignored the vault.
- **Fix:**
  1. The write protection stays until the import was read **and** the new database was written, read back and verified.
  2. If the backup fails, the rebuild is aborted with a clear message. Nothing is changed.
  3. `EncryptedConnectionStore.Rebuild` writes into `<db>.rebuild` with the same data key, reads it back, compares the counts, then closes the old connection, deletes the old WAL/SHM and renames the file atomically into place.
     - The key file is unchanged (same DEK), so key and database always match.
     - A leftover `.rebuild` file from an interrupted attempt is discarded on the next try.
  4. The rebuild contains only the import, never what was created in memory after the failed load.
  5. `Persist` also backs up when a small database or a vault-only database would be emptied. If that backup fails, the save is refused.
  6. If the checkpoint fails on a damaged file, `BackupTo` falls back to a raw copy, including the WAL.
- **Regression tests:** `tests/HostDeck.Tests/Security/M1DataSafetyTests.cs` (`HD01_*`, 9 cases incl. the real encrypted store); existing `DataSafetyTests` still pass.
- **Baseline proof:** `HD01_cancelled_rebuild…`, `HD01_failed_rebuild_import…`, `HD01_backup_failure_aborts…` and `HD01_successful_rebuild…` fail on 818949f. The store tests need the new API.
- **Residual risk:**
  - After a rebuild the team library and the online check start only after a restart.
  - A crash between deleting the old WAL and the rename can lose the last un-checkpointed transactions of the **old, unloadable** database. A backup of it was taken before.
  - The atomic rename relies on the file system (NTFS/ext4: same directory = atomic replace).

## HD-02 – Reconnect after an edit uses the new host with the old credentials

- **Status:** VERIFIED
- **Priority:** High
- **Components:** `SessionTabViewModel` (`WorkspaceViewModel.cs`), `MainViewModel.CreateTab`, `TerminalSessionViewModel.ConnectAsync`, `RdpSessionViewModel.CreatePlan` (Windows + Linux), `VncSessionViewModel.ConnectAsync`
- **Description:** A tab resolved settings and credentials once, when it was opened. The engines read the host name live from the entry.
  After the entry was edited (new host, other login), a reconnect sent the **old** credentials to the **new** host. After a team sync, the
  tab still pointed at a replaced node, so the "target changed" confirmation for personal logins was bypassed on reconnect.
- **Impact:** Credentials go to an unintended system. With team libraries, a colleague can redirect an entry.
- **Cause:** The resolved state (`Settings`, `Credentials`) was cached in the tab, while the target was read live.
- **Fix:**
  - `SessionTabViewModel.PrepareConnect()` is called by every engine before each connection.
    - First connect: the state from opening is used (target already confirmed).
    - Every later connect: the **current** entry is looked up by ID (a team sync replaces nodes), then settings and credentials are resolved again. For library entries, the target confirmation for personal logins runs again.
  - A protocol change blocks reconnecting the old engine with a clear message ("close this tab and open the entry again"). `Protocol` is now fixed at open.
- **Regression tests:** `tests/HostDeck.Tests/Security/M1ReconnectTests.cs` (4 cases: local edit, removed password, protocol change, team target change with personal login).
- **Baseline proof:** the local-edit and removed-password cases fail on 818949f.
- **Residual risk:**
  - HTTP/HTTPS tabs keep the start URL from opening. The WebView reloads the same URL and receives credentials only through the existing plaintext/HTTP consent.
  - A connection that is already running is not interrupted after an edit.

## HD-03 – SFTP sidebar stays bound to the previous session

- **Status:** VERIFIED
- **Priority:** High
- **Components:** `WorkspaceViewModel` (pane subscription), `MainViewModel.UpdateActiveSftp`
- **Description:** The SFTP sidebar follows `Workspace.ActiveTab`. Changing the selected tab **within the active pane** raised no change
  notification. The sidebar kept showing, and operating on, the previous server.
- **Impact:** File uploads or deletions on the wrong server.
- **Cause:** `ActiveTab` was only re-announced when the active pane changed.
- **Fix:** The workspace subscribes to each pane's `SelectedTab` changes and raises `ActiveTab` when the active pane's selection changes.
- **Regression tests:** `tests/HostDeck.Tests/Security/M1SftpBindingTests.cs` (2).
- **Baseline proof:** both fail when the notification is disabled.
- **Residual risk:** Detached windows have no SFTP sidebar of their own, which is unchanged.

## HD-04 – RDP certificate check runs on the emptied import tree

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `MainViewModel.TryImportAsync`, `OfferSecurityFixes`, `MergeInto`
- **Description:** When importing into a non-empty database, `MergeInto` moved the imported nodes into a new folder. The security check
  ("server certificate not verified", mRemoteNG default `NoAuth`) then ran on the now-empty import tree and never warned.
- **Impact:** Imported RDP entries silently keep "do not verify certificate" (MITM exposure).
- **Fix:** `MergeInto` returns the import folder. The check runs on exactly that subtree, with inheritance resolved where it now hangs. Existing entries are not touched.
- **Regression tests:** `M1DataSafetyTests.HD04_merge_import_into_existing_database_still_runs_the_rdp_security_check`.
- **Baseline proof:** fails when the old call (`OfferSecurityFixes(result.Tree)`) is restored.
- **Residual risk:** None known.

## HD-05 – Background team sync loses unresolved conflicts

- **Status:** VERIFIED
- **Priority:** High
- **Components:** `TreeMerge.Merge`, `MainViewModel.SyncLibraryAsync`
- **Description:** On a background pull (file watcher/timer, no dialog), a conflict was resolved with the local version, but the new
  sync base was set to the **remote** state. On the next save, the local version therefore looked like an ordinary local change and
  overwrote the colleague's change **without asking**.
- **Impact:** Silent loss of other users' changes in the shared library.
- **Cause:** The base was advanced past a decision that was never made.
- **Fix:**
  - For conflicts resolved as "keep mine" without a write, the new base keeps the **old** base entry, or no entry if none existed. The conflict therefore stays detectable.
  - Only an actual write after an explicit decision re-snapshots the base.
  - The library status shows "N conflict(s) – press Ctrl+S to decide", and the event is logged without content.
- **Regression tests:** `tests/HostDeck.Tests/Security/M1TeamConflictTests.cs` (3, two of them with two simulated users on a shared file).
- **Baseline proof:** all 3 fail on the old `TreeMerge`.
- **Residual risk:**
  - Conflicts are detected per entry (fingerprint), not per field.
  - Real multi-user tests on a network share (SMB locking, latency) are open: BLOCKED until a test share is available (see `SECURITY_TESTS.md`).

## HD-06 – Linux FreeRDP shares the whole home directory

- **Status:** VERIFIED
- **Priority:** High
- **Components:** `FreeRdpArguments.Build`, Linux `RdpView`
- **Description:** If an entry selected specific Windows drive letters (for example only `D:`), the Linux client mapped the **whole home
  directory** into the remote session.
- **Impact:** The remote server (and its administrators or malware) gets read/write access to all of the user's files, including SSH keys and browser profiles.
- **Fix:**
  - Specific drive letters are not shared on Linux. They have no Linux equivalent and are never widened to the home directory.
  - A notice is logged.
  - Only the explicit "local/all drives" setting shares the home directory, as before.
- **Regression tests:** `tests/HostDeck.Tests/Security/M1FreeRdpDriveTests.cs` (5).
- **Baseline proof:** the custom-letter cases fail with the old condition.
- **Residual risk:**
  - "All drives" still shares the entire home directory. A per-folder selection for Linux is a possible enhancement.
  - The notice is only in the log and not in the UI.

## HD-07 – Actions possible while the app is locked

- **Status:** FIXED. The wrapper is covered by tests, but no test fails against the baseline (see "Baseline proof").
- **Priority:** High
- **Components:** new `LockAwareDialogService`, `AppLockState`, `MainViewModel.IsLocked`/`Unlocked`, Windows `App.xaml.cs`, Linux `App.cs`, Linux `RdpView`.
- **Description:** While the lock screen was shown, background work could still open dialogs and get answers. Examples:
  - team sync errors;
  - host-key questions on an automatic reconnect;
  - the update restart question;
  - FreeRDP password and certificate prompts on Linux.
  Global hotkeys were already gated by `MayAct()`.
- **Impact:** Someone at an unattended, locked workstation could accept a host key or a certificate, enter credentials or trigger actions without the master password.
- **Fix:**
  - Both apps wrap their dialog service in `LockAwareDialogService`.
  - While locked, every question returns the safe answer and nothing is shown:
    - Confirm → No, host key → Reject;
    - prompts, file pickers and password dialogs → cancelled;
    - edit dialogs → not saved; vault manager → no-op.
  - Information and error messages are deferred and shown after unlock (at most the last 10).
  - Each suppression is logged with its kind only, no content.
  - On Linux, FreeRDP password prompts are cancelled while locked and certificate prompts are answered "N".
- **Regression tests:** `tests/HostDeck.Tests/Security/M2LockTests.cs` (4).
- **Baseline proof:**
  - The gap was established by code inspection: every dialog call went straight to the platform dialog service.
  - A baseline run of the closest view-model test (import while locked) did **not** fail at 1.2.5: that fixture triggers no question.
  - There is therefore no red-first proof, and the status stays FIXED.
- **Residual risk:**
  - Windows mstscax (ActiveX RDP) certificate and credential dialogs belong to the operating system and are **not** suppressed.
  - Sessions keep running behind the lock screen by design.

## HD-08 – Multi-Exec: a trailing line break bypasses the paste confirmation

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `Terminal/PastePolicy.cs`
- **Description:** With Multi-Exec active, a single line ending in a line break (`reboot\n`) was pasted into **all** sessions without asking. It also ran there immediately.
- **Impact:** One accidental paste runs a command on every connected server.
- **Fix:**
  - `ContainsLineBreak` treats CR, LF, NEL, U+2028 and U+2029 as line breaks.
  - With Multi-Exec, a line break always forces the confirmation.
  - The dialog says "ends with a line break – it is executed immediately".
- **Regression tests:** `tests/HostDeck.Tests/Security/M2PasteTests.cs`. The U+2028 case is built with `(char)0x2028`.
- **Baseline proof:** run in a worktree at `818949f`. The 4 trailing-line-break cases and the U+2028 case fail; the unchanged single-session cases pass.
- **Residual risk:** with a single session, an explicit one-line paste with a line break still runs without asking. This is unchanged behaviour, identical to common terminals.

## HD-09 – Automatic backups: vault-only databases, DB/key pairing, retention

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `EncryptedConnectionStore.BackupTo`, `Desktop/BackupService.cs`
- **Description:**
  - Databases that contained only vault entries were never backed up.
  - A failed key copy could leave a backup without its key file, which cannot be restored.
  - Retention left `-wal` files behind.
  - The backup age was read from the file date. On Windows, `File.Copy` keeps the date of the source, so a fresh backup could look old.
- **Fix:**
  - A backup runs when connections + credentials > 0.
  - DB, WAL fallback and key are written as `.partial` files and then moved in a fixed order: key → WAL → DB. Leftover `.partial` files are cleaned up on failure.
  - Retention also deletes `-wal`.
  - `List()` only counts complete pairs.
  - The backup time is parsed from the file name (`yyyyMMdd-HHmmss`), with the file date as fallback.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2BackupTests.cs` (5).
- **Baseline proof:** run in a worktree at `818949f`.
  - "vault-only is backed up" fails.
  - "failed key copy leaves no backup without key" fails.
  - The time-from-name test needs the new `TimeOf` API. The mtime behaviour itself is Windows-specific and was not reproduced on Linux.
- **Residual risk:** backups are as safe as their folder. A synced cloud folder copies encrypted files, which is intended, but it also copies the key file next to them, which is protected only by the master password.

## HD-10 – A library root moved into a normal folder loses its link

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `SessionTreeViewModel.CanMove`/`MustStayTopLevel`, `MainViewModel.Team.RestoreNestedLibraryFolders`
- **Description:** A team library folder could be dragged into a normal folder. The next sync no longer found it at the top level, treated the library as removed and disconnected it.
- **Fix:**
  - Library folders must stay at the top level; moving them inside the top level is still allowed.
  - Libraries nested by older versions are moved back to the top level when the team library starts.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2LibraryRootTests.cs` (2).
- **Baseline proof:** temporary revert of the repair → the nested-library test fails.
- **Residual risk:** none known.

## HD-11 – VNC: input blocks while a read waits

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `Protocols.Vnc/RfbClient.cs`
- **Description:** Reads and writes used the same `BufferedStream`. Key and pointer events waited until the server sent the next frame, and could hang completely on a quiet server.
- **Fix:** reads go through a `BufferedStream`; writes go directly to the `NetworkStream`, so input is never blocked behind a pending read.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2VncInputTests.cs`, with a silent synthetic RFB 3.8 server.
- **Baseline proof:** temporary revert → the test times out.
- **Residual risk:** the real-server VNC integration tests are skipped in this environment (no VNC server configured).

## HD-12 – A saved quick-connect stays transient; duplicates

- **Status:** VERIFIED
- **Priority:** Low
- **Components:** `SessionTabViewModel.IsTransient`/`MarkSaved`, `MainViewModel.SaveTransientSession`, `CreateTab` reconnect resolver, Linux `PaneView`
- **Description:**
  - After "save connection", the tab stayed marked transient.
  - A reconnect still used the quick-connect node and the full vault instead of the saved entry.
  - Saving the same host twice created duplicates.
- **Fix:**
  - The tab is marked saved, so all tabs sharing the node follow the saved entry.
  - If an equivalent entry exists (same host, protocol and port), HostDeck asks first.
  - The Linux tab header updates.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2QuickConnectSaveTests.cs` (3).
- **Baseline proof:** temporary revert → the tests fail.
- **Residual risk:** none known.

## HD-13 – Update service: "auto-update off" must mean no checks and no downloads

- **Status:** VERIFIED for the code change. The signing and trust model is **BLOCKED** on missing production certificates; this is a deployment item.
- **Priority:** High
- **Components:** `Desktop/UpdateService.cs`
- **Description:** With auto-update disabled, saving the settings still started an update check, which contacted the update source and could download a package.
- **Fix:**
  - `UpdateService.Decide(autoUpdate, interactive)` → `None` / `CheckAndAskBeforeDownload` / `CheckAndDownload`.
  - With auto-update off, background paths do nothing and no source is contacted.
  - A manual check asks before downloading.
  - If Velopack is not installed (tests, portable use), the update manager is treated as absent instead of throwing.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2UpdateTests.cs` (5).
- **Baseline proof:** temporary revert → the tests fail.
- **Trust model (honest):**
  - Velopack checks package hashes from the same release feed. This provides **integrity against transport errors, not authenticity**: whoever can write to the feed can publish a matching hash.
  - HTTP sources are rejected.
  - A file-share feed is trusted by anyone with write access to that share.
  - Authenticode/code-signing certificates and a signing key are **not** present. None were invented.
  - Signed releases and a pinned publisher check need a real certificate → BLOCKED until the owner provides one (see `ENTERPRISE_READINESS.md`).
- **Residual risk:** as described in the trust model above.

## HD-14 – The shared snippet preview is incomplete

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** new `Presentation/Snippets/SnippetPreview.cs`, `MainViewModel.Team.ConfirmTeamSnippet`
- **Description:** Before running a new or changed shared snippet, the confirmation showed only the first 600 characters. A command hidden after padding, or behind invisible or bidirectional control characters, was not visible.
- **Fix:**
  - The full command is shown with numbered lines.
  - Invisible characters (`<U+200B>`, BiDi overrides, BOM and others) are shown as visible markers; control characters are shown visibly.
  - The preview states the line and character count, whether Enter is sent, and whether Multi-Exec sends it to **all** sessions.
  - Snippets longer than 4,000 characters are refused instead of truncated.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2SnippetPreviewTests.cs` (5, including a two-user team test).
- **Baseline proof:** restoring the old 600-character confirmation → the team test fails.
- **Residual risk:** the user still has to read the preview. Personal snippets are not confirmed, which is intended.

## HD-15 – SSH keyboard-interactive/MFA: the first hidden prompt is not necessarily the password

- **Status:** VERIFIED
- **Priority:** Medium
- **Components:** `Protocols.Ssh/SshSession.cs` (`KeyboardInteractiveResponder`, `SshTerminalSession.ConnectAsync`)
- **Description:** Every hidden keyboard-interactive prompt counted as a password prompt. A server that asked for an OTP or verification code first received the **stored password** as the OTP answer. An interactively typed MFA code could also be kept as the "password" for the SFTP connection.
- **Impact:** The password is sent in the wrong field and can end up in MFA or PAM logs. The MFA flow fails, and locked-out accounts are possible.
- **Fix:**
  - Prompts are classified as Password, OneTimeCode or Other.
  - OTP, token, passcode, PIN, Duo and verification wording counts as a one-time code. "One-time password" is a one-time code, not a password.
  - Password-change wording ("New password", "Retype", "current password") and unlabelled hidden prompts go to the user.
  - The stored password is sent at most once, and only to a clear password prompt.
  - Only a real password answer is kept for SFTP.
- **Regression tests:**
  - `tests/HostDeck.Tests/Security/M2SshMfaTests.cs` (17, including classification).
  - `SshIntegrationTests.HD15_keyboard_interactive_only_server_gets_the_stored_password_without_asking`, against a real `sshd` with `KbdInteractiveAuthentication yes` + PAM. The server log shows "Accepted keyboard-interactive/pam".
- **Baseline proof:** old condition (`!IsEchoed || "passw"`) → 3 tests fail.
- **Residual risk:**
  - The classification is wording-based. An unusual server text can still be misclassified; the fallback is "ask the user".
  - A real MFA server (TOTP/Duo) was not available: BLOCKED for an end-to-end MFA test.

## HD-16 – Restore must use exactly the validated backup, atomically and reversibly

- **Status:** VERIFIED
- **Priority:** High
- **Components:** new `Desktop/RestoreTransaction.cs` (`RestoreStaging`, `RestoreTransaction`), Windows `App.RestoreBackup`, Linux `BackupRestore`, start-up of both apps
- **Description:**
  - The backup was validated in a temporary copy, but the **original file** was copied again later. A file changed in between (on a share, or by retention) was installed unvalidated.
  - The current DB/WAL/SHM were deleted first, then DB and key were copied one after the other. A failure in between left a DB without a matching key, or no database at all.
  - Backups with a WAL sidecar (HD-09 fallback) were restored without their WAL, so data was missing.
- **Fix:**
  - The backup, its key and its WAL are copied into `restore-staging-*` next to the database, which is the same volume.
  - That copy is unlocked and loaded, then sealed with SHA-256.
  - `Commit` re-checks the hashes, writes a journal, and **moves** the old files to `restore-rollback-*`.
  - It then moves the staged files into place and verifies them.
  - On any error, the old files are put back immediately.
  - On a crash, `RecoverInterrupted` (called before the database is opened) rolls back an unfinished restore, or cleans up a finished one.
  - The "BeforeRestore" safety backup is still created first.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2RestoreTests.cs` (12):
  - the backup is swapped after validation;
  - the staging copy is tampered with;
  - a copy that was never validated is committed;
  - failures at 4 steps;
  - crashes at 3 steps;
  - a crash after commit;
  - a WAL sidecar.
- **Baseline proof:**
  - The old flow lives in UI code and is not executable in tests. The TOCTOU and the non-atomic swap were established by code inspection.
  - Disabling the WAL copy → the WAL test fails.
- **Residual risk:**
  - Windows UI flow not run interactively.
  - A crash during the rollback itself leaves the journal; the next start retries.
  - An unreadable journal is left for manual inspection and is logged.

## HD-17 – DPAPI-protected mRemoteNG files must not be silently weakened

- **Status:** VERIFIED on Linux for the file layer. The Windows DPAPI view-model path is NOT TESTED: it needs Windows to decrypt.
- **Priority:** Medium
- **Components:** `Presentation/Team/TeamLibraryFile.cs`, `MainViewModel.Team` (connect, sync)
- **Description:**
  - A library file protected with Windows DPAPI (`KeyProtection="Dpapi"`) was written back on the next save with the **public mRemoteNG default key**. Every password in it became readable for anyone with file access.
  - Old (pre-2.6) fully encrypted files were rewritten as plain XML with only the password fields encrypted, which exposed hostnames and structure.
- **Fix:**
  - `TeamLibraryFile.Write` refuses DPAPI files (`TeamFileProtectionException`).
  - Connecting such a file switches the library to read-only and explains why. The same happens if a connected file later becomes DPAPI.
  - Legacy fully encrypted files stay fully encrypted.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2DpapiDowngradeTests.cs` (3).
- **Baseline proof:** removing both guards → "DPAPI never rewritten" and "legacy stays fully encrypted" fail.
- **Residual risk:**
  - DPAPI files cannot be edited in HostDeck. The way out is to set a master password in mRemoteNG.
  - Local changes made before a file became DPAPI are not written.

## HD-18 – A team password change must cover all files

- **Status:** VERIFIED
- **Priority:** High
- **Components:** `MainViewModel.Team.SetTeamPassword`/`RemoveTeamPassword`/snippet sync, `TeamSnippetFile.Reencrypt`, `TeamLibraryFile.ReencryptContent`, `TeamBackup.ReencryptAll`
- **Description:**
  - After "set library password", the snippet file was re-encrypted on a best-effort basis: a failure was only logged, while the user was told everything was protected.
  - The read and the rewrite were not under one lock, so a colleague's change in between could be lost.
  - Daily, weekly and monthly backups and the version history on the share kept the **old** password. That is exactly what a password change after someone leaves the team is meant to stop.
  - Local caches in the personal database are encrypted at rest with SQLCipher and are not affected.
- **Fix:**
  - The library file is re-encrypted as before.
  - The snippet file is re-encrypted under one lock. If it is locked or unreachable, this is reported and retried at the next snippet sync.
  - All backups and versions (XML and snippet JSON) are re-encrypted atomically.
  - Files that cannot be opened with the previous password are **listed** with their folder and a deletion hint.
  - The final dialog reports each part separately.
  - Removing the password never downgrades existing backups.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2TeamPasswordChangeTests.cs` (3).
- **Baseline proof:** disabling the backup re-encryption and the snippet retry → all 3 fail.
- **Residual risk:**
  - Copies outside HostDeck's folders (users' own copies, share snapshots, cloud history) cannot be reached. A password change cannot revoke what a former member already copied; only rotating the device passwords stored in the file helps.
  - Colleagues who are offline keep their local caches until their next sync.

## HD-19 – Linux app lock: desktop session lock and suspend

- **Status:** VERIFIED at the D-Bus level. A real logind on a desktop is NOT TESTED: the container has no systemd-logind.
- **Priority:** Medium
- **Components:** new `Desktop/LogindLockMonitor.cs`, Linux `Services/LockService.cs`, Windows `Services/LockService.cs`, settings texts
- **Description:** The Linux settings offered "Lock when the desktop session is locked", but nothing was implemented. The option had no effect, and HostDeck stayed unlocked behind a locked desktop and across suspend.
- **Fix:**
  - HostDeck listens on the system bus via `Tmds.DBus.Protocol`. This is the version Avalonia already ships; it is now referenced explicitly.
  - It reacts to:
    - `Session.Lock` of its own session;
    - `LockedHint = true` (GNOME/KDE);
    - `Manager.PrepareForSleep(true)`.
  - Only messages from the owner of `org.freedesktop.login1` count.
  - Its own session is found via `GetSessionByPID`, with `XDG_SESSION_ID` as fallback.
  - Without logind, HostDeck logs that the option is unavailable.
  - Windows now also locks before sleep when "Lock when Windows is locked" is on.
- **Regression tests:** `tests/HostDeck.Tests/Security/M2LogindLockTests.cs` (2), against a private `dbus-daemon`. They cover:
  - signals from logind;
  - signals from a foreign sender, which are ignored;
  - another session's lock, which is ignored;
  - LockedHint false/true;
  - PrepareForSleep false/true;
  - an unreachable bus.
- **Baseline proof:**
  - The baseline has no logind code; established by inspection.
  - Removing the sender filter → the test fails, which proves foreign senders are rejected.
- **Residual risk:**
  - No logind delay inhibitor is taken, so on very fast suspends the lock window may only appear right after resume.
  - Behaviour on real GNOME, KDE and other desktops was not tested.

## HD-20 – SFTP partial failures reported as success

- **Status:** VERIFIED
- **Priority:** Low
- **Components:** `SftpBrowserViewModel` (`TransferAsync`, `Summary`, `Report`, upload/download/delete), `SftpSession.UploadAsync`
- **Description:**
  - A multi-file transfer stopped at the first error, and the remaining files were never attempted.
  - "N file(s) downloaded" was shown anyway.
  - Selected folders were skipped silently.
  - The result was overwritten by the "N entries" list status.
  - An aborted upload left a truncated file under the target name.
- **Fix:**
  - Every item is attempted, and each failure is collected with its reason. A lost connection stops the batch and marks the rest as not started.
  - "N file(s) …" appears only when all items succeeded. Otherwise the status reads "Only X of Y …" and a dialog lists the failures.
  - The list is refreshed before the result is set.
  - Uploads go to `.<name>.hostdeck-part` and are then renamed: atomic with `posix-rename`, otherwise delete + rename. The temporary file is removed on failure.
- **Regression tests:** `tests/HostDeck.Tests/Ssh/M2SftpPartialFailureTests.cs` (3), two of them against the real test `sshd` in a private `/tmp` folder.
- **Baseline proof:** upload test in a worktree at `818949f` → fails: the folder is not reported and the good file is never uploaded.
- **Residual risk:**
  - The fallback rename without `posix-rename` is not atomic: the old target is deleted first.
  - Folder transfer is still not supported (now reported).

## M4 – new controls (not findings)

These are additions, not fixes of reported defects, so they carry no HD number and no baseline proof. Each is covered by
tests in `tests/HostDeck.Tests/Security/M4*.cs` (29 tests). A temporary revert of the enforcement in
`SessionTabViewModel` (protocol block, RDP restriction on reconnect) made the corresponding tests fail.

| Control | What it does | Limits (stated honestly) | Status |
|---|---|---|---|
| Machine policy (`docs/POLICY.md`) | Admin file `%ProgramData%\HostDeck\policy.json` / `/etc/hostdeck/policy.json`: block protocols, force updates, maximum auto-lock, lock with the session, strip RDP drive/clipboard/printer/port redirection, password-free export only, no session logging. Enforced at start, in the settings dialog, when a tab is created and on every reconnect. | **Client-side only, not a security boundary.** A user who can change the file or the program can bypass it. An invalid file is ignored as a whole (fail-open, with a visible warning) so that it cannot lock users out. Windows UI controls bound but not run interactively. | VERIFIED (tests); Windows UI NOT TESTED |
| Local security event log | JSON lines in the state directory (`logs/security-events.jsonl`, 1 MB rotation, one previous file). Records start, unlock ok/failed, lock, master password change, device unlock, import, export, backup restore, library connect/disconnect/restore, team password change/removal, host key accepted/changed/rejected, policy loaded/invalid/blocked. | **Not tamper-proof** – a plain file the user can edit or delete. Never contains passwords, keys, tokens, one-time codes, clipboard or terminal content, or snippet parameters (tested with synthetic secrets). Control characters are stripped, details capped at 300 characters. | VERIFIED (tests) |
| Security overview | Settings menu → "Security overview …" and command palette. Lists database protection, device unlock, auto-lock, lock with session, updates, update integrity, session logging, machine policy, each library (own password or mRemoteNG default key), plaintext protocols, RDP without server authentication, RDP drive sharing, VNC, recent failed unlocks. | Read-only report; changes nothing. "Read-only" libraries are described as a client setting, not access control. | VERIFIED (tests) |
| Protocol security review | Existing: SSH host-key prompt with changed-key warning (now logged); consent before a stored password goes over Telnet/HTTP (`PlaintextConsent`); RDP certificate check after import (HD-04). New: overview flags plaintext protocols, RDP `NoAuth` and VNC. | VNC has no transport encryption; HostDeck cannot change that. | Documented |
| Release integrity (`docs/RELEASE_VERIFICATION.md`) | Already in the workflows: SHA-256 checksum files, build provenance attestations. Now documented with verification commands. | No code-signing certificate (BLOCKED, none invented). Update packages are not signature-checked; trust rests on HTTPS and the update source. | Documented; signing BLOCKED |

## Final audit (1.2.6)

| Check | Result |
|---|---|
| Findings HD-01 … HD-20 | 19 VERIFIED, 1 FIXED (HD-07, no red baseline test); none OPEN |
| Platform limits | HD-13 signing BLOCKED; HD-17 Windows DPAPI NOT TESTED; HD-19 real logind NOT TESTED |
| Full test suite (both sshd instances) | 634 total, 630 passed, 4 skipped (VNC server), 0 failed |
| Builds | Windows app (Debug, `EnableWindowsTargeting`) and Linux app (Release): 0 warnings, 0 errors |
| Secrets in logs | Error log and security event log: none (M4 tests with synthetic secrets) |
| Claims reviewed | No role-based access control is claimed; the local security event log is described as not tamper-proof; the machine policy is described as client-side only; code signing is described as missing |
| Release matrix | `ENTERPRISE_READINESS.md` |
