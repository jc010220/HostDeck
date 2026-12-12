# HostDeck – Security & Stability Audit

| | |
|---|---|
| Baseline | Version 1.2.5, commit `818949f6c110b9ff98aa2321c3bfc6c47a6d2255` |
| Branch | `security-hardening` (local, **not pushed**) |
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
| HD-07 | Actions possible while the app is locked | High | OPEN (M2) |
| HD-08 | Paste policy: trailing newline in Multi-Exec bypasses confirmation | Medium | OPEN (M2) |
| HD-09 | Backups skip vault-only databases; key/backup pairing; retention | Medium | OPEN (M2) |
| HD-10 | Moving a team library root into a normal folder loses the link | Medium | OPEN (M2) |
| HD-11 | RfbClient: input blocks while a read waits | Medium | OPEN (M2) |
| HD-12 | Saved quick-connect stays marked transient; duplicates | Low | OPEN (M2) |
| HD-13 | Update service: "auto-update off" must mean no checks/downloads; signing/trust model | High | OPEN (M2) |
| HD-14 | Shared snippet preview is incomplete | Medium | OPEN (M2) |
| HD-15 | SSH keyboard-interactive/MFA: first hidden prompt is not necessarily the password | Medium | OPEN (M2) |
| HD-16 | Restore must use exactly the validated backup; atomic and reversible | High | OPEN (M2) |
| HD-17 | DPAPI-protected mRemoteNG files must not be silently weakened | Medium | OPEN (M2) |
| HD-18 | Team password change must cover all files (library, snippets, caches) | High | OPEN (M2) |
| HD-19 | Linux app lock integration (session lock, suspend) | Medium | OPEN (M2) |
| HD-20 | SFTP partial failures reported as success | Low | OPEN (M2) |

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

## HD-07 … HD-20

Reported in the assignment. Validation, regression tests and fixes are scheduled for Milestone 2. The entries are completed here as soon as
each finding has been checked against the code.
