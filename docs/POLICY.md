# HostDeck machine policy (administrators)

Since 1.2.6 an administrator can set a few security rules for every user of a computer with one JSON file.

> **Important – client-side only.** HostDeck reads and enforces the file itself. A user who can change the file,
> replace the program or edit its memory can bypass every rule. The policy keeps honest users on safe defaults;
> it is **not** a security boundary and does not replace server-side controls (RDP/SSH server configuration,
> group policies, firewall rules, file share permissions).

## Location

| System | File |
|---|---|
| Windows | `%ProgramData%\HostDeck\policy.json` (usually `C:\ProgramData\HostDeck\policy.json`) |
| Linux | `/etc/hostdeck/policy.json` |

Protect the file so that only administrators can change it:

- Windows: users read-only (e.g. `icacls "%ProgramData%\HostDeck\policy.json" /inheritance:r /grant:r Administrators:F SYSTEM:F Users:R`).
- Linux: owned by root, mode `0644` (`chown root:root /etc/hostdeck/policy.json && chmod 0644 /etc/hostdeck/policy.json`).

HostDeck reads the file once at start. Changes take effect after HostDeck is restarted.

## Rules

| Key | Type | Effect |
|---|---|---|
| `BlockedProtocols` | list of protocol names | These connections cannot be opened. The tab shows the reason. Names: `Rdp`, `Ssh2`, `Ssh1`, `Telnet`, `Rlogin`, `Raw`, `Vnc`, `Http`, `Https`, `PowerShell`, `Wsl`, `Ard`, `Terminal`, `AnyDesk`, `Ica`, `ExternalApp`, `Serial`. |
| `AutoUpdate` | `true` / `false` | Forces "Install updates automatically" on or off. The switch is locked. |
| `MaxAutoLockMinutes` | number ≥ 1 | Auto-lock is always on, after at most this many minutes. Users can choose a shorter time. |
| `LockWithSession` | `true` / `false` | Forces "Lock when the computer is locked / sleeps". |
| `DisableRdpDriveRedirection` | `true` | RDP never shares local drives, whatever the connection says. |
| `DisableRdpClipboardRedirection` | `true` | RDP never shares the clipboard. |
| `DisableRdpDeviceRedirection` | `true` | RDP never shares printers and serial/parallel ports. |
| `DisablePasswordExport` | `true` | "Export as mRemoteNG file" only exports without passwords. |
| `DisableSessionLogging` | `true` | Terminal session logging (full output to text files) is off and locked. |

Missing keys mean "the user decides". Stored connection entries are never changed; the RDP rules apply to each
connection when it is opened and on every reconnect.

## Example

```json
{
  // comments and trailing commas are allowed
  "BlockedProtocols": ["Telnet", "Rlogin", "Raw", "Http"],
  "AutoUpdate": true,
  "MaxAutoLockMinutes": 15,
  "LockWithSession": true,
  "DisableRdpDriveRedirection": true,
  "DisablePasswordExport": true
}
```

## Errors

- A file that cannot be read, has an unknown key (e.g. a typo such as `BlockedProtocol`), an unknown protocol name
  or `MaxAutoLockMinutes` below 1 is **ignored as a whole**. HostDeck then shows a warning at start, writes it to the
  log and the security event log, and reports it in **Security overview**. A broken file never blocks HostDeck –
  so check the overview after deploying a policy.
- The active rules are listed in **Settings → Behavior** and in **Security overview** (settings menu).

## What the policy does not do

- It cannot stop a user from using another RDP/SSH client.
- It does not apply to library files on a share; who may change a library is decided by the share's permissions.
- It does not encrypt, sign or hide anything.
