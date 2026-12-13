# HostDeck – Threat model

Version 1.2.6. Scope: the Windows app (WPF), the Linux app (Avalonia) and the shared libraries. Method: assets →
actors → trust boundaries → threats with mitigations and residual risk. Finding IDs refer to `SECURITY_AUDIT.md`.

## 1. Assets

| Asset | Where it lives |
|---|---|
| Stored credentials (passwords, private keys, vault logins) | Local SQLCipher database; team library files (mRemoteNG format); backups |
| Master password / database key | User's head; key file (Argon2id-wrapped); optional device unlock (DPAPI / Secret Service) |
| Connection inventory (hosts, users, structure) | Same as credentials; also settings and the security event log (names only) |
| Live sessions (RDP, SSH, VNC, Telnet, serial) | Process memory, remote systems |
| Session content (terminal output, clipboard, transferred files) | Screen, optional session logs, SFTP transfers |
| Library password | Users' local databases; colleagues |
| HostDeck binaries and updates | Install folder, update source (GitHub Releases or a company share) |

## 2. Actors

- **User** – trusted for their own data; may make mistakes (wrong paste, wrong target, weak settings).
- **Colleague with write access to a team library** – trusted to edit entries, but a mistake or a compromised
  account can push changed targets or snippets to everyone.
- **Someone with read access to a library file or a backup** (share admin, former colleague, stolen laptop).
- **Network attacker** between HostDeck and the target (Wi-Fi, compromised router).
- **Malicious or compromised server** (SSH/RDP/VNC/Telnet endpoint).
- **Local malware running as the user** – out of scope for prevention: it can read the screen, keystrokes and
  process memory. HostDeck limits what is stored unencrypted on disk.
- **Supply-chain attacker** (dependency, build system, update source).

## 3. Trust boundaries

1. HostDeck process ↔ local disk (database, settings, logs, backups).
2. HostDeck ↔ team library file on a share (other writers, file share permissions).
3. HostDeck ↔ remote servers (network, server-controlled data such as prompts, terminal output, host keys).
4. HostDeck ↔ update source.
5. HostDeck ↔ administrator's machine policy file (M4).

## 4. Threats and mitigations

| # | Threat | Mitigation in 1.2.6 | Residual risk |
|---|---|---|---|
| T1 | Stolen laptop or backup reveals credentials | SQLCipher database, Argon2id key file, encrypted backups (HD-09), restore is transactional and validated (HD-16) | Weak master password; device unlock trades security for convenience (shown in the security overview) |
| T2 | Someone with read access to a team file reads all passwords | Own library password with full-file encryption; DPAPI files are never downgraded (HD-17); password change re-encrypts library, snippets and backups (HD-18) | Library password is shared; former members may keep copies – rotate secrets when people leave. Without an own password the mRemoteNG default key applies (overview warns) |
| T3 | Colleague changes a target so that personal credentials go elsewhere | Personal vault logins require confirmation when a team entry's target changes; re-checked on every reconnect (HD-02) | Users can confirm without reading |
| T4 | Malicious shared snippet runs harmful commands | Full preview with line numbers and markers for invisible characters before running (HD-14); paste confirmation, Multi-Exec rules (HD-08) | User approves a harmful command |
| T5 | Lost or overwritten team changes | Locked, hash-checked writes; per-entry three-way merge; conflicts are kept and shown (HD-05); version history and in-app restore (M3) | Per-entry (not per-field) conflicts; SMB behaviour NOT TESTED |
| T6 | Man-in-the-middle on SSH | Host-key prompt; changed keys are refused unless accepted explicitly; decisions are logged (M4) | User accepts a changed key |
| T7 | Man-in-the-middle on RDP | Certificate check after import (HD-04); overview flags "server authentication: none" | Connections configured without server authentication |
| T8 | Plaintext protocols leak credentials | Consent before a stored password is sent over Telnet/HTTP; overview warns; policy can block Telnet/Rlogin/Raw/HTTP (M4) | VNC has no transport encryption |
| T9 | Server-controlled input abuses the client (MFA prompts, terminal sequences, file names) | Keyboard-interactive: password only to a password prompt, one-time codes always asked (HD-15); terminal filters; safe local file names; log sanitising | Unknown parser bugs |
| T10 | RDP redirection exposes local data | Restricted drive selection honoured on Linux (HD-06); policy can turn off drive/clipboard/printer/port redirection (M4) | Users without a policy can enable redirection |
| T11 | Unattended unlocked HostDeck | Auto-lock, lock with Windows session / logind lock and suspend (HD-19); dialogs blocked while locked (HD-07); policy can force lock settings | Sessions keep running behind the lock screen by design |
| T12 | Data loss through failed import/restore | Rebuild without loss (HD-01), transactional restore with recovery after a crash (HD-16), drastic-loss guard | — |
| T13 | Tampered update or installer | HTTPS, SHA-256 checksums, build provenance attestations (`RELEASE_VERIFICATION.md`); "auto-update off" means no download (HD-13) | **No code signing** (no certificate); update packages are not signature-checked; a compromised update source or repository is trusted |
| T14 | Repudiation – "who did what" | Local security event log (M4) | **Not tamper-proof**; no central audit (see ADR 0001) |
| T15 | Secrets in logs | Error log and security event log never contain passwords, keys, tokens, one-time codes, clipboard or terminal content (tested in M4) | Session logging (opt-in) writes full terminal output by design; policy can disable it |
| T16 | Policy bypass | Policy is documented as client-side only | Any user who controls the machine can bypass it |
| T17 | Dependency vulnerability | Central package management, pinned versions, pinned GitHub Action SHAs | No automated vulnerability scan in CI documented here |

## 5. Out of scope

- Malware running as the user or as an administrator.
- Security of the remote systems themselves.
- Physical attacks on an unlocked screen.
- Role-based access control: HostDeck has none today. See `docs/adr/0001-central-team-service.md`.
