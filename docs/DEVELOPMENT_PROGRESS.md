# Development Progress – Security Program (handover state)

> Keep this file current. If a session or context limit ends the work, the next session continues from here.

## Repository state

- Branch: `security-hardening` (local only – **not pushed**, no release). Baseline `818949f` (1.2.5).
- Commits on the branch: see `git log 818949f..security-hardening`.
- Push or release only after the owner explicitly approves.

## Done

- Architecture inventory:
  - Projects: Core, Import.MRemoteNG, Storage, Protocols.Ssh/Rdp/Vnc, Presentation, Desktop, Terminal, App (WPF), Linux (Avalonia).
  - Storage: SQLCipher v4 via SQLite3MC, Argon2id key file, device unlock via DPAPI / Secret Service.
- M1 complete. HD-01 … HD-06 are VERIFIED; see `SECURITY_AUDIT.md`.

## Current task

- M2: validate and fix HD-07 … HD-20.

## Open tasks

- M2 … M6 per `SECURITY_ROADMAP.md`.
- Still to write: `THREAT_MODEL.md`, `ENTERPRISE_READINESS.md`, `SECURITY_MIGRATION.md`, and complete `SECURITY_TESTS.md`.
- Final German report with release matrix.

## Changed files (M1)

- `src/HostDeck.Storage/EncryptedConnectionStore.cs`: Rebuild, CountCredentials, robust BackupTo.
- `src/HostDeck.Desktop/StoreAdapter.cs`, `src/HostDeck.Presentation/Services/Services.cs`: interface additions.
- `src/HostDeck.Presentation/ViewModels/MainViewModel.cs`: rebuild flow, Persist emergency backup, HD-04, CreateTab reconnect resolver.
- `src/HostDeck.Presentation/ViewModels/WorkspaceViewModel.cs`: `PrepareConnect`, pane → ActiveTab notification.
- `src/HostDeck.Presentation/ViewModels/{Terminal,Rdp,Vnc}SessionViewModel.cs`: call `PrepareConnect`.
- `src/HostDeck.Presentation/ViewModels/MainViewModel.Team.cs`: conflict status.
- `src/HostDeck.Core/Sync/TreeMerge.cs`: keep the base for unresolved conflicts.
- `src/HostDeck.Protocols.Rdp/FreeRdp.cs`, `src/HostDeck.Linux/Controls/RdpView.cs`: drive mapping.
- Tests: `tests/HostDeck.Tests/Security/M1*.cs`; `Presentation/ViewModelTests.cs` (test doubles).

## Known problems

- Windows UI paths are tested only through the view models. There is no interactive Windows run.

## Test results (last run)

- `dotnet test --project tests/HostDeck.Tests` with a local sshd: 523 total, 519 passed, 4 skipped, 0 failed.

## Next concrete step

- HD-07: check every command or handler that can run while `IsLocked` is true (tree, tabs, multi-exec, snippets, team sync, hotkeys).
