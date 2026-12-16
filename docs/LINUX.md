# HostDeck for Linux – plan

Status: **preview**, part of `main` and released separately as “HostDeck … for Linux” (tag `linux-v…`; milestones M0–M6 implemented, see "Status" at the end). The Windows app (`src/HostDeck.App`) stays unchanged in behavior; the Linux app
is an additional front end on top of the same platform-neutral libraries.

## 1. Goal and scope

Target: **Ubuntu 22.04 / 24.04 and Debian 12+** (GNOME, X11 and Wayland sessions – on Wayland through XWayland),
`linux-x64`, distributed as **.deb** and **AppImage**.

First Linux release = feature parity with Windows except where noted:

| Area | Linux | Notes |
|---|---|---|
| Connection tree, folders, inheritance, favorites, filter, drag & drop, undo/redo | ✅ | `HostDeck.Presentation` view models, unchanged |
| Libraries (shared `confCons.xml`, Ctrl+S three-way merge, read-only, passwords, snippets, backups/versions) | ✅ | same files, same encryption – Windows and Linux can share a library |
| Encrypted database, vault, master password, change password, personal backups/restore | ✅ | same `.hdk` + `.hdk.key` format – backups are interchangeable |
| Quick connect, quick search (Ctrl+K), command palette | ✅ | |
| SSH terminal, SFTP browser, Telnet/raw TCP, snippets, multi-exec, highlighting | ✅ | own terminal engine (see 3.1) |
| RDP | ✅ | FreeRDP 3 (`xfreerdp3`) embedded (see 3.2) |
| VNC | ✅ | existing `RfbClient`, Avalonia renderer |
| Tabs, split view 1/2/2/4, detached windows, workspaces | ✅ | |
| Settings, theme (System/Dark/Light), auto-lock | ✅ | "lock with Windows" → "lock with the desktop session" (logind/GNOME screensaver), later milestone |
| HTTP/HTTPS tabs | ⚠️ | open in the default browser (`xdg-open`); stored credentials are **not** passed |
| "Remember on this PC" | ⚠️ | libsecret (Secret Service / GNOME Keyring) if available, otherwise hidden |
| Global hotkeys / low-level keyboard hook | ❌ | not needed; in-app shortcuts as on Windows |
| Automatic updates | ⚠️ | AppImage: Velopack; .deb: updates via the package (in-app updater disabled) |

## 2. Architecture

```
src/
├─ HostDeck.Core / Import.MRemoteNG / Storage / Protocols.*   net10.0   (unchanged, shared)
├─ HostDeck.Presentation   net10.0   view models + platform-neutral UI logic (shared)
├─ HostDeck.Terminal       net10.0   NEW: VT/xterm emulator (parser, screen buffer, selection, search) – fully unit-tested
├─ HostDeck.App            net10.0-windows   WPF (Windows only, unchanged)
└─ HostDeck.Linux          net10.0   NEW: Avalonia shell (assembly name "hostdeck")
```

* **UI toolkit: Avalonia 12** (latest stable, pinned centrally). Binds to the existing view models; only services
  (`IDialogService`, `IThemeService`, settings/log/backup paths, lock, updates) are implemented again.
* **Synchronous dialogs:** `IDialogService` is synchronous (also called from SSH/VNC threads via
  `SynchronizationContext.Send`). Avalonia dialogs are async, so the Linux dialog service runs a nested dispatcher frame
  (`Dispatcher.PushFrame`) until the dialog closes – the same semantics as WPF `ShowDialog()`.
* **Shared logic moves down, not sideways:** anything the WPF views currently decide that is not WPF-specific (e.g. the
  paste confirmation rules in `TerminalView`) moves into `HostDeck.Presentation` with tests and is used by both front ends.
  The Windows behavior must stay byte-for-byte identical (existing tests + new tests).
* **Paths (XDG):**

  | | Windows (unchanged) | Linux |
  |---|---|---|
  | settings.json | `%APPDATA%\HostDeck` | `$XDG_CONFIG_HOME/HostDeck` (`~/.config/HostDeck`) |
  | connections.hdk (+ .key), backups | `%APPDATA%\HostDeck` | `$XDG_DATA_HOME/HostDeck` (`~/.local/share/HostDeck`) |
  | logs | `%LOCALAPPDATA%\HostDeck\logs` | `$XDG_STATE_HOME/HostDeck/logs` (`~/.local/state/HostDeck/logs`) |

  Directories are created with mode `0700`, the database, key file, settings and logs with `0600` (Linux has no
  per-user ACL on `$HOME` by default the way `%APPDATA%` has).
* **Single instance:** `flock` on a lock file in `$XDG_RUNTIME_DIR` (instead of a named mutex).
* **Windowing:** Avalonia runs on its **X11 backend** (XWayland on Wayland sessions). Reason: RDP embedding needs an X11
  window id; GNOME always provides XWayland.

## 3. Key decisions

### 3.1 Terminal: own VT engine + Avalonia renderer

Options considered:

| Option | Verdict |
|---|---|
| xterm.js in a WebView (WebKitGTK / CEF via community packages) | ❌ CEF adds ~150–200 MB and its own update/CVE burden; WebKitGTK bindings for Avalonia are unmaintained or commercial (Avalonia Accelerate). A second browser engine just for the terminal is the largest attack surface in the app. |
| XtermSharp (port of xterm.js core) | ❌ Only `1.0.0-alpha` builds, last release years ago; we would have to fork it anyway. |
| VTE (GNOME terminal widget) via native embedding | ❌ GTK inside Avalonia via XEmbed is fragile, no access to the buffer for search/highlighting/copy rules. |
| **Own engine in `HostDeck.Terminal`** (xterm-compatible subset) + custom Avalonia control | ✅ No dependency, small attack surface, runs headless in unit tests, we decide which escape sequences are honored (no OSC 52 clipboard writes, no title/terminal reports that echo attacker data). |

Engine scope (enough for bash/zsh, nano, vim, htop, mc, less, tmux, network-device CLIs):
VT500-style parser state machine (ESC, CSI, OSC, DCS ignored safely, C1), UTF-8 incl. wide/combining characters
(East Asian width, emoji), SGR (bold/dim/italic/underline/inverse/strike, 16/256/true color), cursor movement and
save/restore, erase/insert/delete chars & lines, scroll regions, origin mode, autowrap with reflow-free wrap flags,
tab stops, alternate screen (47/1047/1049), application cursor/keypad keys, bracketed paste (2004), mouse reporting
(1000/1002/1003 + SGR 1006), focus events off, DEC special graphics (line drawing), OSC 0/2 title (display only),
OSC 7 cwd (already parsed by `Protocols.Ssh`), DSR/DA replies with fixed values, 10 000 lines scrollback.
Renderer: monospace cell grid with cached glyph runs, dirty-row redraw at ≤60 fps (output is batched like on Windows),
selection = copy, double-click word rules identical to `terminal.js`, right-click menu, Ctrl+Shift+F search,
Ctrl+wheel zoom, links (http/https only, opened via `xdg-open`). Highlighting stays in `TerminalHighlighter`
(it already works on the output stream).

### 3.2 RDP: FreeRDP 3 (`xfreerdp3`) as an embedded child process

* Package relation `Recommends: freerdp3-x11`. FreeRDP 3 ships with Ubuntu 24.04 and newer; Debian 12 has it only in
  `bookworm-backports`; Ubuntu 22.04 ships only FreeRDP 2, which is not supported yet (RDP unavailable there, see Status).
* Embedding: Avalonia `NativeControlHost` creates an X11 child window; `xfreerdp3 /parent-window:<XID>` draws into it.
  When the pane is resized, the FreeRDP window is resized (`XResizeWindow`) and `+dynamic-resolution` lets the session
  follow the pane – like the live resolution on Windows. Fixed resolutions use `/size` + `/smart-sizing` where requested.
* **Credentials are never on the command line** (`ps`/`/proc/<pid>/cmdline` are world-readable): all arguments
  including `/p:` are written to a pipe passed as `/args-from:fd:<n>`; the pipe is closed right after writing.
  Stdin stays free for FreeRDP's certificate prompts, which HostDeck answers through its own dialog.
* **Certificates:** no `/cert:ignore`. Unknown/changed certificates are shown in a HostDeck dialog (fingerprint, issuer)
  and only accepted for the session or remembered in FreeRDP's own `known_hosts2` on explicit consent – mirroring the
  Windows "authentication level" setting from the RDP settings model.
* Mapping from the existing `RdpPlan`/`RdpSettings`: server/port, user/domain, gateway (`/gateway:g:…,u:…,d:…` – gateway
  password also via the fd), NLA/TLS/RDP security, restricted admin (`/restricted-admin`), colors, audio, clipboard,
  drive redirection (Windows drive letters are skipped, and local/all drives require per-session consent to share the home directory),
  printers/smart cards where FreeRDP supports them, performance flags, scale factors. The mapping is a pure function in
  `HostDeck.Protocols.Rdp` (`FreeRdpArguments`) with unit tests, including "no secret in argv".
* Target-binding rules (`ConfirmTeamTarget`, personal logins bound to a target) are enforced in `MainViewModel` before a
  plan is built – unchanged, because the Linux view uses the same `RdpSessionViewModel`.
* Ctrl+Alt (left) releases the keyboard from the session like on Windows (FreeRDP grabs the keyboard while focused).

### 3.3 VNC

Reuse `RfbClient`; render its framebuffer into an Avalonia `WriteableBitmap` (dirty rectangles), scale to fit,
X11 keysyms are what RFB uses anyway, so key mapping is direct. Ctrl+Alt+Del button as on Windows.

### 3.4 Packaging, updates, CI

* `dotnet publish -r linux-x64 --self-contained` (not single-file: Avalonia/SkiaSharp/SQLite3MC native libraries).
* **AppImage** via Velopack (`vpk pack` on Linux produces an AppImage and supports in-app updates from GitHub
  releases – the same mechanism as on Windows). Needs FUSE 2 (`libfuse2` / `libfuse2t64`) on the host – documented.
* **.deb** built with `dpkg-deb` from the same publish output into `/opt/hostdeck` + `/usr/bin/hostdeck` symlink,
  `.desktop` file, icons; `Depends:` only runtime libraries (libssl, ICU, fontconfig, X11, libice/libsm, zlib),
  `Recommends: freerdp3-x11`, `Suggests: libsecret-1-0`.
  In-app updates are disabled for .deb installs (the package manager owns the files).
* CI: an `ubuntu-24.04` job in `ci.yml` builds and tests the whole solution and publishes linux-x64.
  Release: Windows and Linux are built and released **separately**. `release.yml` builds only the Windows app (tests
  without the Linux UI); `release-linux.yml` (manual, SHA-pinned actions, minimal permissions, inputs only via `env`)
  builds .deb + AppImage, `SHA256SUMS-linux.txt` and a build provenance attestation and publishes its **own** GitHub
  release “HostDeck <version> for Linux” with tag `linux-v<version>` and Velopack channel `linux`. Linux releases are
  never marked “Latest”, so download links and the Windows updater (channel `win`) keep pointing at Windows releases.

## 4. Milestones

| # | Milestone | Content | Done when |
|---|---|---|---|
| M0 | Plan | this document | committed |
| M1 | Foundations | `HostDeck.Linux` skeleton (Avalonia), XDG paths + file modes, single instance, logging, unlock/create database dialog, main window with connection tree, properties editor, settings, vault, theme, synchronous dialog service; shared paste policy moved to Presentation; CI ubuntu job | app starts on Ubuntu, opens an existing `.hdk`, edits connections; all tests green |
| M2 | Terminal | `HostDeck.Terminal` engine + tests, Avalonia terminal control, SSH/Telnet/raw tabs, paste rules, context menu, search, zoom, highlighting, SFTP browser, snippets, multi-exec | nano/vim/htop/mc usable; engine tests cover the sequences above |
| M3 | Workspace & team | tabs, split view, detached windows, workspaces, quick connect, Ctrl+K, all shortcuts, libraries (sync/merge/read-only/versions UI), backups/restore, auto-lock | parity checklist in section 1 except RDP/VNC |
| M4 | VNC | Avalonia VNC view | connects to a test VNC server, input works |
| M5 | RDP | `FreeRdpArguments` (+tests), embedded `xfreerdp3`, certificate dialog, resize, cancel, disconnect reasons | connects to a test RDP server (xrdp/Windows), resize follows the pane |
| M6 | Packaging | .deb, AppImage (Velopack), desktop integration, CI release job (not enabled for tags without approval) | artifacts install on clean Ubuntu 22.04/24.04 |
| M7 | Polish | libsecret "remember on this PC", lock with desktop session, docs (README/SECURITY Linux sections) | draft PR ready for review |

A draft PR to `main` is opened once M2 is usable.

## 5. Risks

| Risk | Mitigation |
|---|---|
| Terminal engine correctness (edge cases in vim/htop/tmux) | Engine is headless and unit-tested with recorded escape sequences; implement against the xterm control sequence spec; manual test matrix (bash, zsh, nano, vim, htop, mc, less, tmux, Cisco/Juniper CLI). |
| FreeRDP embedding under Wayland | X11 backend + XWayland is required and documented; a pure Wayland session without XWayland is unsupported for RDP (fallback: FreeRDP in its own window). |
| FreeRDP 2 on Ubuntu 22.04 lacks `/args-from` | Detect version; for FreeRDP 2 pass the password via `/from-stdin` (prompt answered on stdin), never via argv. |
| Keyboard grab conflicts (GNOME shortcuts, Ctrl+Alt release) | FreeRDP `-grab-keyboard` off by default; explicit "release" gesture; test on GNOME X11 and Wayland. |
| Synchronous dialogs on Avalonia (nested frames) | One central helper; dialogs from background threads are marshalled via `SynchronizationContext.Send` exactly like WPF today. |
| Avalonia 12 API churn | Version pinned centrally; UI code kept thin (logic stays in view models). |
| AppImage needs FUSE 2 | Documented; .deb as the primary format for managed company machines. |
| Same libraries/backups on Windows and Linux | No format changes; cross-platform tests open files written by the other code path (same code, different paths); file names in libraries are compared case-sensitively on Linux – documented. |
| Secrets in memory/argv on Linux | No passwords in argv/env/logs; files `0600`; core dumps: `prctl(PR_SET_DUMPABLE, 0)` while unlocked is evaluated in M7. |

## 6. Status (current)

| Milestone | State | Notes |
|---|---|---|
| M0 Plan | ✅ | |
| M1 Foundations | ✅ | Avalonia 12 shell; unlock/create, tree, editor, settings, vault, snippets, SFTP sidebar, backups/restore, lock; shared services moved to `HostDeck.Desktop` (Windows unchanged) |
| M2 Terminal | ✅ | `HostDeck.Terminal` engine (tested) + Avalonia control; verified with recorded htop/colour/Unicode output |
| M3 Workspace & team | 🟡 | tabs, split view, detached windows, Ctrl+K, shortcuts, drag & drop (tree, tree → pane, tabs between panes), libraries via the shared view models; **open:** dragging a tab out of the window, icon set (currently Unicode symbols), polish |
| M4 VNC | ✅ | verified against x11vnc |
| M5 RDP | ✅ | verified against FreeRDP's shadow server (TLS, certificate dialog, password via pipe); **open:** keyboard release by hotkey (click into HostDeck works), test on GNOME/Wayland with a Windows server, FreeRDP 2 fallback for Ubuntu 22.04 (FreeRDP 3 is required for now) |
| M6 Packaging | ✅ | `.deb` (`packaging/linux/build-deb.sh`), AppImage via Velopack (in-app updates), `release-linux.yml` (manual trigger, own releases `linux-v…`) |
| M7 Polish | ⏳ | Secret Service for "remember on this PC", lock with the desktop session, keyboard-release hotkey, docs |

### Manual test checklist (real desktop)

* Ubuntu 24.04 GNOME (Wayland) and 22.04 (X11): install `.deb`, start from the app grid, unlock an existing `.hdk`
  copied from Windows, open a shared library and sync with Ctrl+S.
* SSH: bash, nano, vim, htop, mc, tmux, less; paste rules; SFTP upload/download; snippets; multi-exec.
* RDP to Windows Server (NLA, gateway, drive/clipboard redirection), resize the pane, click out/in of the session.
* VNC; quick connect; Ctrl+K; split view; detached window; lock/unlock; restore a backup made on Windows.

