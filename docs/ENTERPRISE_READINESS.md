# HostDeck 1.2.6 – Enterprise readiness and release matrix

This assessment is based on the evidence in `SECURITY_AUDIT.md` and `SECURITY_TESTS.md`. It is not a blanket
production approval: every area lists what was proven, what was not, and under which conditions it can be used.

Ratings:

- **READY** – implemented and proven by automated tests in this environment.
- **READY WITH RESTRICTIONS** – usable; the listed restrictions must be accepted or handled by the operator.
- **NOT READY** – missing or not suitable for the purpose.
- **NOT TESTED** – implemented, but not verified here (missing platform or infrastructure).

## Release matrix

| Area | Windows | Linux | Evidence / restriction |
|---|---|---|---|
| Local encrypted database, master password, backups, restore | READY | READY | HD-01, HD-09, HD-16; tests on Linux; storage code is shared |
| Device unlock (remember on this PC) | NOT TESTED | NOT READY | Windows DPAPI path not run here; Linux Secret Service not implemented |
| App lock (manual, idle) | READY WITH RESTRICTIONS | READY | HD-07 has no red baseline test; Windows lock screen not run interactively |
| Lock with session / suspend | NOT TESTED | READY WITH RESTRICTIONS | Windows: SessionSwitch/PowerModeChanged code not run; Linux: tested against a private D-Bus, not a real logind (HD-19) |
| SSH (password, key, MFA prompts, host keys) | READY | READY | Real sshd integration tests incl. PAM keyboard-interactive (HD-15); real TOTP/push MFA NOT TESTED |
| SFTP transfers | READY | READY | HD-03, HD-20 with real sshd; folders are skipped and reported |
| RDP | NOT TESTED | READY WITH RESTRICTIONS | Plan/argument tests only (HD-04, HD-06); no RDP server in this environment; Windows ActiveX path not run |
| VNC | NOT TESTED | NOT TESTED | No VNC server here; unencrypted by protocol design |
| Telnet / Rlogin / Raw / HTTP | READY WITH RESTRICTIONS | READY WITH RESTRICTIONS | Plaintext by design; consent before sending stored passwords; can be blocked by policy |
| Team libraries on one machine / local file | READY | READY | HD-05, HD-10, HD-17, HD-18, M3 parallel writers |
| Team libraries on an SMB share, several PCs | NOT TESTED | NOT TESTED | No test share; lock file and hash check are designed for it |
| Team library access control (roles) | NOT READY | NOT READY | Only file share permissions; "read-only" is a client setting. Design in ADR 0001 |
| Shared snippets | READY WITH RESTRICTIONS | READY WITH RESTRICTIONS | Full preview (HD-14); a user can still approve a harmful command |
| Machine policy | READY WITH RESTRICTIONS | READY WITH RESTRICTIONS | Client-side only, bypassable by the user; Windows settings UI not run interactively |
| Local security event log | READY WITH RESTRICTIONS | READY WITH RESTRICTIONS | Not tamper-proof; local only; no central collection |
| Central audit, SIEM export | NOT READY | NOT READY | Not implemented (ADR 0001) |
| Security overview | READY | READY | M4 tests (view model); Windows dialog not run |
| Updates (auto-update off honoured) | READY | READY WITH RESTRICTIONS | HD-13; Linux updates only for the AppImage (the .deb uses apt) |
| Update / installer authenticity | READY WITH RESTRICTIONS | READY WITH RESTRICTIONS | Checksums + build provenance; **no code signing** (BLOCKED – no certificate); updates not signature-checked |
| Performance (5,000 entries) | READY | READY | M6 measurements in `SECURITY_TESTS.md` (Linux container) |
| Interactive UI end-to-end tests | NOT TESTED | NOT TESTED | No UI automation in this program; view models are tested |

## Conditions for production use

HostDeck 1.2.6 is suitable for administrators and small teams **under these conditions**:

1. Team library files are on a share whose permissions match who may read and who may change them.
2. Every team library has an own password; secrets are rotated when members leave.
3. Auto-lock is on (or enforced by policy) and updates come from a verified source.
4. The organisation accepts that the installer is not code-signed, or signs it itself.
5. It is understood that there is no server-side access control and no tamper-proof audit trail.

It is **not** suitable where policy requires per-person access rights to shared credentials, central tamper-evident
audit, or signed software only – those need the service sketched in ADR 0001, code signing, or an existing PAM
product.

## Open items carried forward

- Code-signing certificate (BLOCKED – owner decision and purchase).
- Windows interactive test pass (settings, lock, DPAPI, RDP) before a wide Windows rollout.
- SMB test with several PCs.
- logind delay inhibitor before suspend (HD-19 follow-up).
- SFTP folder transfer (HD-20 follow-up).
- Linux "remember on this PC" (Secret Service).
- Show the Linux RDP drive notice in the UI (HD-06 follow-up).
