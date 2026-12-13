# ADR 0001 – Optional central team service

| | |
|---|---|
| Status | **Proposed** – design only. Nothing in this document is implemented. |
| Date | 2026-12 |
| Scope | Shared libraries (connections, snippets) for teams; roles; server-side enforcement; audit |
| Related | `SECURITY_AUDIT.md` (HD-05, HD-17, HD-18), M3 report in `SECURITY_ROADMAP.md`, `docs/POLICY.md` |

## 1. Context

Team libraries today are mRemoteNG `confCons.xml` files on a file share (or a synced folder):

- **Access control is the file share.** Whoever can write the file can change every entry; whoever can read it and
  knows the library password can read every stored password. HostDeck's "read-only" library flag is a client
  setting, not access control.
- **The library password is shared.** Removing a person means changing the password for everyone (HD-18 made that
  complete, but it is still a manual, all-or-nothing operation) – and the person may have kept a copy of the file.
- **Concurrency** is handled by a lock file and a per-entry three-way merge (M3). It works for small teams on a
  reliable share; it was not tested on SMB (BLOCKED) and conflicts are per entry, not per field.
- **Audit** is local only (M4): each client logs its own actions in a file the user can change. There is no central,
  trustworthy record of who changed or used what.
- **The machine policy** (M4) is enforced by the client and can be bypassed by its user.

Some organisations need more: per-person access, per-folder rights, revocation without re-keying the whole team,
and an audit trail that a user cannot edit. None of that can be achieved by a client working on a shared file.
It requires a server that enforces rules **before** data reaches the client.

## 2. Decision

If and when this is built, HostDeck gets an **optional, self-hosted** "HostDeck Team Service". File libraries stay
fully supported; the service is an additional library type, never a requirement.

Principles:

1. **Server-side enforcement.** Every read and write is authorised by the service. A client only ever receives
   entries – and secrets – that the person is allowed to see. Client-side checks are convenience only.
2. **No secrets where they are not needed.** The preferred model hands out credentials per connection attempt or
   delegates to an existing secrets manager (§5). Bulk download of all team passwords is not possible.
3. **Standard building blocks only.** OpenID Connect for sign-in, TLS 1.2+ for transport, an existing database,
   platform or library cryptography (no custom cryptography), an existing KMS/HSM or secrets manager for keys.
4. **Self-hosted, no telemetry.** The service runs in the customer's network. Nothing is sent to the HostDeck
   project or any third party.
5. **Honest guarantees.** Documentation must state exactly what the server protects and what it does not (§8).

## 3. Roles

Roles are assigned per library and can be narrowed per folder (inherit down, explicit deny wins).

| Role | See entries | Use stored credentials | Reveal/copy password | Edit entries | Manage members/rights | Read audit |
|---|---|---|---|---|---|---|
| Viewer | yes | no | no | no | no | no |
| Operator | yes | yes (connect) | no | no | no | own events |
| Editor | yes | yes | if allowed per folder | yes | no | own events |
| Library admin | yes | yes | if allowed per folder | yes | yes | library |
| Auditor | metadata only | no | no | no | no | library |

- "Use stored credentials" means the client may connect with them. The value is released for that connection only
  (§5); it is not shown in the UI and not written to the local database.
- Rights are evaluated by the server on each request. Removing a member takes effect on their next request; open
  sessions are not killed (the remote systems' own session limits apply).
- Break-glass access: a separate, audited role activation with a reason and an expiry – no hidden super-user.

## 4. Architecture (sketch)

```
HostDeck client ──TLS──► Team Service API ──► Database (entries, versions, ACL, audit)
      │                        │
      └── OIDC sign-in ◄── Identity provider (Entra ID, Keycloak, …)
                               └──► Secrets backend: KMS/HSM or external secrets manager
```

- **API:** HTTPS/JSON. Entries are versioned documents with an ETag. Writes use optimistic concurrency
  (`If-Match`); a conflicting write returns the current version and the client merges **per field** (improvement over
  today's per-entry merge). Change feed for near-real-time updates instead of polling a file.
- **Identity:** OIDC authorization code flow with PKCE (desktop) and device code flow (headless/Linux without
  browser). Tokens are short-lived and kept in the OS credential store (DPAPI / Secret Service), never in
  `settings.json` or the security event log.
- **Client:** a new library type next to file libraries. The tree, search, snippets and sessions stay the same.
  The local SQLCipher database caches entry metadata for offline browsing; secrets are not cached unless a
  library admin explicitly allows offline use for a folder.

## 5. Secrets – options

| Option | How | Pros | Cons |
|---|---|---|---|
| A. Server-held, envelope-encrypted | Secrets encrypted with a data key per library, wrapped by a KMS/HSM key. Released over TLS for one connection attempt after an authorisation check. | Real revocation, per-use audit, no shared password. | The server (and its operators) can decrypt; the KMS becomes critical infrastructure. |
| B. End-to-end per group | Clients encrypt secrets to the public keys of authorised members (established library, e.g. libsodium sealed boxes). Server stores ciphertext only. | Server compromise does not reveal secrets. | Revocation needs re-encryption by an admin client; key recovery and device management are hard; "use without reveal" is impossible – the client always holds the plaintext. |
| C. Delegate to an existing secrets manager | Entries reference a secret in HashiCorp Vault, CyberArk, Azure Key Vault, etc. The service checks rights and lets the client fetch a short-lived credential from there. | Reuses the organisation's PAM, rotation and approval. | Another integration per product; needs that product. |

**Recommendation:** C where a secrets manager exists, A otherwise. B is not recommended as the first step because
it cannot provide "use but do not reveal" and makes revocation an admin task again.

## 6. Audit

- The service writes one event per authorisation decision that matters: sign-in, entry read, credential release,
  reveal, edit, delete, restore, permission change, failed authorisation.
- Events never contain secret values, terminal content or clipboard content.
- Storage: append-only table, each event chained to the previous one with a SHA-256 hash, and forwarded to the
  organisation's SIEM/syslog. This makes silent edits **detectable** inside the service; it is **not** tamper-proof
  against someone with database administrator rights. Stronger guarantees need write-once storage or an external
  log service and must be documented as what they are.
- The client's local security event log (M4) stays, and remains described as not tamper-proof.

## 7. Migration

1. Admin imports a file library into the service (existing importer, synthetic dry-run first).
2. Admin assigns roles; secrets are re-wrapped (A) or replaced by references (C).
3. Clients switch the library type; the file library is set read-only, then archived.
4. The old library password is rotated and every secret that was in the file is treated as exposed and rotated
   on the target systems – people who had the file could have kept a copy.

## 8. What the service would protect – and what not

| Protects | Does not protect |
|---|---|
| Which entries and secrets a person can obtain from HostDeck | A secret the person already received (they can write it down) |
| Revocation of HostDeck access without re-keying everyone | Credentials already copied out of old file libraries |
| Central record of credential use and changes | A compromised client device (malware sees what the user sees) |
| Consistent rules for every client, server-enforced | Remote systems that accept the same password from other tools |

## 9. Consequences

- New component to build, run, patch and back up; it becomes part of the organisation's critical infrastructure.
- Needs its own threat model, penetration test, dependency and container scanning, and an operations guide before
  any production claim.
- File libraries remain for small teams; their limits stay documented.

## 10. Open questions

- Which identity providers must be supported first (Entra ID, Keycloak, ADFS)?
- Is "use without reveal" required for RDP? (FreeRDP / MSTSC need the password locally; a credential-injecting
  gateway such as an RD Gateway or a PAM proxy would be needed for true non-disclosure.)
- Offline use: may some folders keep encrypted secrets on laptops?
- Hosting: container image only, or also a Windows service?

## 11. Effort (rough, for planning only)

- Service with roles, versioned entries, audit and OIDC: several person-months.
- Client library type and per-field merge: about one person-month.
- Secrets option A or C, security review and pen test: additional, depends on the chosen backend.

No date is committed. Implementation starts only after the owner approves this ADR.
