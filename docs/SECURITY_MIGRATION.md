# Upgrading from 1.2.5 to 1.2.6 – security-relevant changes

No action is needed for most users: the database format, settings file and team library format are unchanged,
and 1.2.6 opens everything 1.2.5 wrote. The changes below alter behaviour that users or administrators may notice.

## Behaviour changes

| Change | What users notice | Reference |
|---|---|---|
| Team files protected with Windows DPAPI are no longer rewritten in a weaker format | Such a library opens **read-only** with a notice. Re-protect it with an own library password on a workstation to edit it again. | HD-17 |
| Library password change covers snippets, backups and versions | The result dialog lists what was re-encrypted and what could not be (older backups with another password). | HD-18 |
| Restore of a personal backup is a transaction | A crash during restore is rolled back at the next start; the log says so. | HD-16 |
| Backups include vault-only databases and keep database and key together | Backup folders may contain one more file per backup. | HD-09 |
| "Install updates automatically" off means no update check and no download at start | Use "Check for updates now" to update manually. | HD-13 |
| SSH keyboard-interactive: one-time codes are always asked | With MFA servers HostDeck asks for the code instead of sending the stored password to it. | HD-15 |
| SFTP upload writes `.<name>.hostdeck-part` first, then renames | The remote folder needs rename permission. Partial failures are reported as "Only X of Y …". | HD-20 |
| Multi-Exec paste with a trailing line break asks for confirmation | One more confirmation in Multi-Exec mode. | HD-08 |
| Linux: "Lock when the desktop session is locked or the computer suspends" now works through systemd-logind | HostDeck locks with the desktop. | HD-19 |
| Linux: a restricted RDP drive selection no longer shares the whole home folder | Windows drive letters are skipped. With local or all drives, Linux asks before sharing the home directory for that session. | HD-06 |
| Library folders that were moved into another folder go back to the top level | One-time move at start; nothing is disconnected. | HD-10 |
| New: "Restore library version …" | Library menu and tree context menu. | M3 |
| New: security event log | `logs/security-events.jsonl` in the state folder (Windows `%LOCALAPPDATA%\HostDeck`, Linux `~/.local/state/HostDeck`), max. about 2 MB. Not tamper-proof. | M4 |
| New: machine policy | Only active if an administrator creates `policy.json` (see `POLICY.md`). | M4 |
| New: "Security overview …" | Settings menu and command palette. | M4 |

## Recommended steps for administrators

1. Read `RELEASE_VERIFICATION.md` and verify the checksums before copying 1.2.6 to an internal update share.
2. Open **Security overview** on a typical workstation and fix the warnings that apply to your environment
   (auto-lock, update source, libraries without an own password, plaintext protocols, RDP without server
   authentication).
3. If you want enforced defaults, deploy `policy.json` (example in `POLICY.md`) and protect it with file permissions.
   Check the overview afterwards for validation warnings and confirm which rules are active.
4. Libraries without an own password: set one ("Set library file password …"). Then treat every password that was
   in the file as exposed to everyone who could read the share, and rotate it on the target systems.
5. When someone leaves a team: change the library password (HostDeck re-encrypts library, snippets and backups)
   **and** rotate the secrets they could see. Changing the library password alone does not help against a copy
   they already have.

## Downgrade

1.2.6 does not change the database, settings or library format, so 1.2.5 should open its data; a downgrade was
**not tested**. 1.2.5 ignores the security event log and `policy.json`. Downgrading removes the protections listed
above. Keep a backup before downgrading.
