# Changelog

## Unreleased

- **Fix: Ctrl+Z skipped changes to personal settings** (favorite, drives, display, audio, clipboard, printers, Windows
  keys) and undid the change before them as well, e.g. a rename. They are separate undo steps again.

## 1.2.14

- **Fix: opening the properties of a library entry and pressing OK could show a change for the team**, e.g. after only
  assigning a personal vault login to a folder. Files from mRemoteNG contain explicitly empty fields (such as an empty
  user name without inheritance); the dialog turned them into "inherit", also for user name and domain. Text fields
  are now only written if their text was changed. Vault logins themselves were never written to the library file.

## 1.2.13

- **Fix: drives picked under "Local hard drives" or "Selected drives …" were not shared** (since 1.2.9; e.g.
  `\\tsclient\T` not reachable): the Windows RDP client reports drive names as `C:\` followed by a null character,
  which HostDeck did not recognize, so no drive was shared. Names are now cleaned before the letter is read (also
  labeled forms such as "Data (T:)"). The log lists every drive the client reports and whether it is shared.

## 1.2.12

- **Fix: RDP connections with "Local hard drives" or "Selected drives …" did not start on Windows** ("COM target does
  not implement IDispatch", since 1.2.9). The drive list of the Windows RDP control is now used through its real
  (non-scriptable) interfaces. If the drive selection ever fails, the connection still starts and no drives are shared;
  the reason is written to the log.

## 1.2.11

- **Drive sharing in shared libraries is personal**, like favorites: which of your own drives you share with an RDP host
  is your choice and no longer a change for the team – it is not written to the library file and stays with you after
  syncing, also on read-only libraries. Drive settings already in the file (e.g. from mRemoteNG or an older HostDeck)
  are taken over once when you connect and stay in the file for the others. The properties dialog says so for library
  entries.
- **Display, audio, clipboard, printers and Windows keys are personal too** in shared libraries: resolution, automatic
  resize and color depth; sound playback, sound quality and microphone; clipboard and printer redirection; where Windows
  key combinations go. Like drives, your own choice is no team change, is not written to the file and survives syncing
  (also read-only). Security-relevant RDP settings (CredSSP, authentication level, gateway, restricted admin, console
  session …) stay shared. The RDP tab says which settings are personal for library entries.
  Note: if you changed one of these settings on a library entry with 1.2.10 or older and did not sync since, the entry
  may show up once as a team change; syncing clears it and keeps the library's values.

## 1.2.10

- **RDP – "Selected drives …" lists this PC's drives to tick** (Windows), like the Windows Remote Desktop client:
  e.g. "C: (local disk)", "E: (USB)". Ticking fills in the letters, no typing needed. Letters already saved for a drive
  this PC does not have (e.g. from a colleague's entry) stay in the list as "(not on this PC)"; letters of drives that
  are not connected right now can still be typed.

## 1.2.9

- **Terminal – paste after Ctrl+V:** pasting could put `^[[200~text~` into the shell line (Windows and Linux). Cause:
  with "Ctrl+V pastes" turned off (the default), Ctrl+V sends ^V to the server, which bash (and the tty, vim) take as
  "insert the next character literally". The next paste – Ctrl+Shift+V, Shift+Insert, right click – then started with
  the escape character of the bracketed-paste marker, which was inserted literally. HostDeck now notices the pending ^V
  and sends the first pasted character ahead of the marker, so the text arrives as if typed. Without a pending ^V
  nothing changes.
- **RDP – share drives with the remote computer** (like "Local devices and resources → Drives" in the Windows Remote
  Desktop client): the RDP tab of the properties dialog now has "Drives (share with the remote computer)" with
  "Don't share", "Local hard drives", "All drives (incl. network, USB, plugged in later)" and "Selected drives …".
  For selected drives you enter the letters (e.g. `C, D`); the dialog lists this PC's drives and checks the input.
  The letters are stored like mRemoteNG does (`RedirectDiskDrivesCustom`), so team files stay compatible.
- **RDP on Windows – "Local hard drives" shares only local hard drives**, like mRemoteNG: before, it shared every drive
  including network drives and USB sticks. Drive selection is now applied before connecting (as in mRemoteNG) and again
  when the connection starts. On Linux, local/all drives still share the home folder after asking; single drive letters
  have no Linux equivalent and share nothing (the dialog says so).

## 1.2.8

- **Updates:** when the update server cannot be reached (no network, DNS, VPN or proxy), the message now says so. The
  hint about a missing access token only appears when GitHub actually refuses access (401/403/404) and no token is
  stored – the default HostDeck repository is public and needs no token.
- **Shared libraries:** moving entries up or down inside a folder now counts as an unsaved change, is saved with Ctrl+S
  and reaches the others. Before, the order was neither counted nor saved and the next sync quietly put the file's order
  back. If you and someone else reorder the same folder, the file's order is kept (with a note) – no conflict dialog.
- **Credential manager:** after **Save entry** the list shows the new name right away (and sorts it in), with a short
  "Saved" confirmation. Without a selected entry – for example after **Clean up** – a hint is shown instead of an empty
  input form, and cleaning up no longer opens another entry by itself.
- **Choosing vault credentials for a connection** removes the connection's own username, domain and password – the vault
  entry takes precedence anyway, so they would only be left behind unused. Selecting "(none)" again before saving brings
  them back. In shared libraries the fields stay, because they belong to the whole team.
- **Favorites in shared libraries are personal:** marking an entry (or folder) as favorite no longer counts as a change
  for the team and is not written to the library file – it stays only with you, also after syncing and on read-only
  libraries. Favorites that already are in the file (e.g. set in mRemoteNG) are taken over once when you connect and
  stay in the file for the others.
- **Windows – checkboxes in the properties dialog** (favorite, NLA, clipboard, …) only have on/off again. A click could
  set them to "–", which looked like a third state but kept the previous value.
- **Windows – tree:** row containers are no longer recycled. Recycling could leave a stale row behind after moving
  entries between levels (an entry shown twice or at the wrong level).
- **Drag & drop in the tree:** the insertion line is always drawn in the middle between the two rows it stands for.
  Before, the same gap showed the line either at the top of the lower row or at the bottom of the upper row, depending
  on which half the mouse was over.

## 1.2.7

Hardening from pull request #3 plus the fixes from its review.

- **Shared libraries:** conflicts stay open until you choose a version; restore and RDP targets are checked again right
  before use; failed saves are reported.
- **Updates:** a pending update is bound to the source, account and consent it was found with; release assets are
  attested and verified before publishing.
- **Backups:** ownership and retention are isolated per database; encrypted fields are validated; restores recover safely.
- **Machine policy:** invalid policies are reported; the security overview shows what the Linux session lock really covers.
- Review fixes:
  - **SFTP:** overwriting a file keeps its permissions (and owner, where the server allows it); uploads are pipelined
    again; servers without atomic rename get a safe replace (the old file is set aside and put back if the replace
    fails) instead of a misleading error.
  - **Backups:** the backup list no longer hashes every backup on open – it checks size and time; a full hash is still
    checked before a backup is deleted by retention.
  - **SSH:** the stored password again answers common password prompts (e.g. `Please enter your password:`,
    `user@host password:`, `LDAP Password:`, localized prompts); change and confirmation prompts and one-time codes
    are still asked.
  - **Shared libraries:** a library file shared with 1.2.6 clients keeps its backup policy readable for them (the old
    `policy.json` is only ever raised, never lowered or newly created); restoring a version works for libraries
    connected before 1.0.35; a single password that cannot be decrypted no longer blocks the whole library – it is
    read and the affected entries are named, but nothing is saved to the file until the password is fixed.

## 1.2.6

Security and stability release (security program M1–M6, see `docs/SECURITY_AUDIT.md` and `docs/ENTERPRISE_READINESS.md`).

- **No data loss in edge cases:** a failed rebuild after an unreadable database keeps your data; restoring a personal
  backup is a transaction that is rolled back after a crash; backups also cover vault-only databases and keep the
  database and its key together.
- **Reconnect and SFTP:** a reconnect after an entry was edited (or synced) uses the new target **with** its new
  credentials; the SFTP sidebar always follows the active tab.
- **Shared libraries:** conflicts found during background sync are kept and shown instead of being lost; a library
  folder moved into another folder stays connected; DPAPI-protected mRemoteNG files are opened read-only instead of
  being re-saved with weaker protection; changing a library password also re-encrypts snippets, backups and versions.
- **Restore library version …** (library menu): roll a shared library back to a saved version for everyone – with the
  file's current password and protection.
- **SSH:** with keyboard-interactive / MFA servers the stored password only answers a password prompt; one-time codes
  are always asked.
- **SFTP:** uploads are written to a temporary file and renamed, so a failed upload never leaves a half-written file;
  partial failures are reported as "Only X of Y …".
- **Shared snippets** show the full command with line numbers and markers for invisible characters before they run.
- **Multi-Exec paste** with a trailing line break asks first.
- **Lock:** while HostDeck is locked no dialog can pop up or be used; Linux locks together with the desktop session and
  before suspend (systemd-logind); Windows also locks before sleep.
- **Updates:** with "Install updates automatically" off, HostDeck no longer checks or downloads at start.
- **Linux RDP:** a restricted drive selection no longer shares the whole home folder.
- **VNC:** keyboard and mouse input no longer waits for a pending screen update.
- **Quick connect** sessions saved as a connection behave like normal entries (no duplicates, normal reconnect checks).
- **New – Security overview** (settings menu): what protects this installation and where it is weak.
- **New – security event log** (`logs/security-events.jsonl`): unlocks, lock, password changes, import/export,
  restore, library changes, host-key decisions. No secrets; a local file and not tamper-proof.
- **New – machine policy for administrators** (`policy.json`, see `docs/POLICY.md`): block protocols, enforce updates
  and auto-lock, turn off RDP drive/clipboard/device redirection, password exports and session logging. Enforced by
  HostDeck itself, not a security boundary.
- Docs: threat model, test evidence, enterprise readiness with release matrix, upgrade notes, how to verify releases,
  and a design proposal for an optional central team service.

## 1.2.5

- **Ctrl+Alt works again** to get the keyboard out of an active session – now from every session type (RDP, SSH/Telnet
  terminal, VNC, web) and without relying on Windows' unreliable focus detection, which made it silently do nothing
  since 1.2.2.
- **Moving connections – several at once:** select entries with Ctrl+click / Shift+click and drag one of them – the
  whole selection moves together and keeps its order (a badge shows how many). Entries inside a selected folder move
  with the folder. Dragging the selection onto a pane opens all of them there.
- **Cut and paste to move:** Ctrl+X (or right-click → Cut), select a folder, Ctrl+V – also across long lists where
  dragging is awkward. Cut entries are shown faded; Esc cancels.
- **Alt+↑ / Alt+↓** moves the selected entries up or down within their folder.
- Hovering over a closed folder while dragging opens it; the status bar says what was moved (Ctrl+Z undoes it).
- Entries with an open session can be moved like any other – the session keeps running, the tab shows the new path.
- Linux: Ctrl+click / Shift+click selection is now visibly highlighted in the connection list.

## 1.2.4

- **Console servers over Telnet (e.g. AirConsole, ser2net):** the online status in the connection list no longer
  connects to an entry that has an open session. Console servers often accept only one connection per port and dropped
  the running session when the check connected (every two minutes while the entry was visible).
- **Telnet/Raw:** if the server closes the connection without a preceding `exit`, the tab stays open and shows the
  reason instead of closing as if you had logged out; unexpected errors end the session visibly instead of leaving a
  dead, seemingly connected tab.

## 1.2.3

Fixes from a code review (Windows and Linux):

- **Bulk edit:** changing the protocol of several entries no longer overwrites their own ports; fields changed and
  changed back are left alone; entries that could not be saved are listed instead of being counted as changed.
- **Credentials:** an entry that points to a credential missing from this vault (e.g. a colleague's profile in a team
  library) keeps that reference when it is edited instead of losing it silently.
- **Shared libraries:** serial settings of an entry that inherits its protocol stay inherited after saving, and only
  the entry's own serial values are written.
- **Serial:** “Send break” reports when the signal could not be sent; closing a serial tab no longer races the reader.
- **Session logs:** full-screen programs (top, menus on switch consoles) no longer produce endless lines; 8-bit control
  sequences are removed.
- **Windows:** Ctrl+Alt+L and Ctrl+Alt+→ no longer block AltGr input in other programs; Ctrl+Alt is reset after the
  lock screen or UAC prompt; shortcuts act on the window in front (detached session windows included).
- **Linux:** FreeRDP is stopped reliably when a tab closes; a crash in the UI shows a message instead of closing the
  app; terminal shortcuts also work in VNC tabs; tree drag & drop no longer sticks after a cancelled drag; opening a
  backup folder without a file manager shows an error; HostDeck no longer registers itself for all XML files.

## 1.2.2

- **RDP: Ctrl+Alt releases the keyboard again.** HostDeck now follows Windows' foreground window instead of WPF's
  activation state, which could report HostDeck as inactive while an RDP session had the keyboard – then Ctrl+Alt
  and the session shortcuts (Ctrl+Shift+K/W, Ctrl+Alt+L/→) never arrived.
- Ctrl+Alt only acts in RDP sessions; in SSH/Telnet terminals it no longer takes the keyboard away from the shell.

## 1.2.1

- **Linux version:** released separately as “HostDeck 1.2.1 for Linux” (.deb and AppImage) – same features incl.
  serial consoles (`/dev/ttyUSB0`), session logging, multi-selection and bulk edit; see docs/LINUX.md.

- **Serial connections (COM port):** new protocol “Serial (COM)” for console cables to switches, firewalls and routers –
  COM port suggestions, speed, data bits, parity, stop bits and flow control (default 9600 8N1), “Send break” in the
  right-click menu, quick connect with `COM3` or `COM3 115200`. In shared libraries they appear as RAW to mRemoteNG.
- **Session logging:** optionally write terminal sessions (SSH, Telnet, serial) to text files like PuTTY – colors and
  control sequences removed, one file per tab. Settings → Behavior, off by default.

## 1.2.0

Everything since 1.1.0 in short:

- **Editing:** Ctrl+Z / Ctrl+Y undo and redo for changes in the connection list (up to 30 steps); discard unsaved
  library changes; multi-selection in the tree (Ctrl/Shift+click) to assign a vault login or change properties of all
  selected connections at once (only the fields you change are applied).
- **Libraries:** version history – every save is kept next to the file with time and user (retention in days).
- **Vault:** clean up (merge identical credentials, remove unused ones) and delete several entries at once.
- **Terminal:** PuTTY-like right-click menu; paste confirmation showing the whole text (scrollable, editable, Y/N);
  Ctrl+V paste as a setting (off by default); Linux-style selection; smarter double-click word selection; keys like
  Ctrl+K/Z/O/S/L always go to the remote host.
- **SFTP:** filter by name/pattern and modification date, sorting, date column.
- **SSH:** asks for the password like PuTTY when none is stored or it was rejected; stored passwords also answer
  localized prompts (Passwort, Kennwort); simpler protocol choice (SSH1 entries from mRemoteNG connect as SSH).
- **RDP:** full screen uses the whole monitor; release the keyboard with left Ctrl+Alt (press and release, like VMware);
  Ctrl+Shift+K/W, Ctrl+Alt+L and Ctrl+Alt+→ work from inside a session; vault logins resolved correctly
  (DOMAIN\user / UPN, folder logins not hidden by empty imported fields).
- **Split view & tabs:** clicking a session activates its pane, Ctrl+Tab cycles the visible sessions, Alt+Tab returns
  to the same pane, layouts with Ctrl+Shift+1…4, tab closes when the session ends normally, double-click reconnects.
- **Connection editor:** protocol and default port follow each other, RDP tab only where it applies, two-state
  checkboxes showing the effective value, simpler folder properties, delete a stored password.
- **Security:** second independent security review with all findings fixed (see [SECURITY.md](SECURITY.md)).

## 1.1.0

First feature release after 1.0 – everything since 1.0.0 in short:

- **Libraries:** shared `confCons.xml` with KeePass-style sync (Ctrl+S), several libraries at once (teams or your own
  file on OneDrive), read-only mode for jump hosts, shared snippets, team backups next to the file, library passwords.
- **Security:** independent security reviews with all findings fixed (see [SECURITY.md](SECURITY.md)); personal logins
  bound to confirmed targets; auto-lock (off by default, Ctrl+Alt+L); build provenance attestations and SHA-256 checksums for every release.
- **Terminal:** right-click menu (copy, paste, find, copy all, clear, reset, reconnect, duplicate, duplicate in split
  view), paste protection, font size from settings, new sessions get the keyboard right away.
- **RDP:** Ctrl+Alt+Esc releases the keyboard from a session; Ctrl+Shift+K, Ctrl+Alt+L, Ctrl+Alt+→ work from inside a session.
- **Windows & workspace:** detached windows restored with position, window placement remembered, split view
  duplicates (Ctrl+Shift+D), collapsible sidebar that pops up for Ctrl+L / Ctrl+F.
- **Backups:** personal backups with GFS retention and restore, team backups with a team-wide rule.
- **Usability:** quick search Ctrl+K, settings with side navigation (Ctrl+,), quick connect protocol picker,
  three-state theme, English UI.
