# Security migration guide

## Changes in 1.2.7

These changes come with 1.2.7 (fixes from [PR #3](https://github.com/jc010220/HostDeck/pull/3) and its review).
1.2.6 installers still have the earlier behaviour described below.

- Deploy the same build to all writers of a shared library. A conflict between deletion and editing
  now stays open until someone chooses a version. Review all conflicts in that library before confirming.
- Personal vault assignments remain local. Check existing entries for credentials typed directly into
  shared fields. Those fields travel with the library and its backups.
- Keep old personal backups until you have tested recovery of each database. Automatic cleanup only
  covers verified pairs tracked by that database. Manage older copies separately.
- SFTP uploads use a unique temporary name. An existing file is replaced atomically and keeps its
  permissions (and owner, where the server allows it). On servers without atomic rename the old file
  is set aside first and put back if the replacement fails.
- A shared library with a password that cannot be decrypted is still read, and the affected entries
  are named. HostDeck does not save to that file until the password is fixed (for example re-entered
  in mRemoteNG).
- SSH password autofill requires an unambiguous hidden password prompt. Linux asks before sharing
  the home directory over RDP for each session. The default keeps the directory private.
- Read [the release verification notes](RELEASE_VERIFICATION.md) before distributing updates.
  They explain the 1.2.6 metadata discrepancies and the checks performed on future release drafts.

For a two-client deployment test, see [Team-Abnahme mit SMB und NPS](TEAM_ABNAHME.md) (German).

## Upgrading from 1.2.5 to 1.2.6

No action is needed for most users: the database format, settings file and team library format are unchanged,
and 1.2.6 opens everything 1.2.5 wrote. The changes below alter behaviour that users or administrators may notice.

### Behaviour changes in 1.2.6

| Change | What users notice | Reference |
|---|---|---|
| Team files protected with Windows DPAPI are no longer rewritten in a weaker format | Such a library opens **read-only** with a notice. Re-protect it with an own library password on a workstation to edit it again. | HD-17 |
| Library password change covers snippets, backups and versions | The result dialog lists what was re-encrypted and what could not be (older backups with another password). | HD-18 |
| Restore of a personal backup is a transaction | A crash during restore is rolled back at the next start; the log says so. | HD-16 |
| Backups include vault-only databases and keep database and key together | Backup folders may contain one more file per backup. | HD-09 |
| "Install updates automatically" off means no update check and no download at start | Use "Check for updates now" to update manually. | HD-13 |
| SSH keyboard-interactive recognises common one-time code prompts | 1.2.6 can still autofill visible or combined prompts. | HD-15 |
| SFTP upload writes `.<name>.hostdeck-part` first, then renames | Avoid overwriting files in 1.2.6. A failed rename can leave the original missing. | HD-20 |
| Multi-Exec paste with a trailing line break asks for confirmation | One more confirmation in Multi-Exec mode. | HD-08 |
| Linux: "Lock when the desktop session is locked or the computer suspends" now works through systemd-logind | HostDeck locks with the desktop. | HD-19 |
| Linux: a restricted RDP drive selection no longer shares the whole home folder | Windows drive letters are skipped. Selecting local or all drives in 1.2.6 shares the home directory automatically. | HD-06 |
| Library folders that were moved into another folder go back to the top level | One-time move at start; nothing is disconnected. | HD-10 |
| New: "Restore library version …" | Library menu and tree context menu. | M3 |
| New: security event log | `logs/security-events.jsonl` in the state folder (Windows `%LOCALAPPDATA%\HostDeck`, Linux `~/.local/state/HostDeck`), max. about 2 MB. Not tamper-proof. | M4 |
| New: machine policy | Only active if an administrator creates `policy.json` (see `POLICY.md`). | M4 |
| New: "Security overview …" | Settings menu and command palette. | M4 |

### Recommended steps for administrators

1. Read `RELEASE_VERIFICATION.md` and exclude the affected 1.2.6 feed files from automatic distribution.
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

### Downgrade from 1.2.6 to 1.2.5

1.2.6 does not change the database, settings or library format, so 1.2.5 should open its data; a downgrade was
**not tested**. 1.2.5 ignores the security event log and `policy.json`. Downgrading removes the protections listed
above. Keep a backup before downgrading.
