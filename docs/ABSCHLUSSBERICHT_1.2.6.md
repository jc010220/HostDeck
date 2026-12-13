# HostDeck – Abschlussbericht Sicherheits-, Stabilitäts- und Enterprise-Programm (Version 1.2.6)

Grundlage dieses Berichts sind ausschließlich die Ergebnisse, die in dieser Arbeitsumgebung (Linux-Container, .NET 10)
tatsächlich erzielt wurden. Was nicht geprüft werden konnte, ist als BLOCKED oder NOT TESTED gekennzeichnet.
Alle Tests liefen mit synthetischen Daten. Es wurden keine produktiven Datenbanken, Team-Dateien, Zugangsdaten oder
Server verwendet.

## 1. Ursprünglicher Zustand

- HostDeck 1.2.5: Verbindungsmanager mit mRemoteNG-kompatiblen Dateien, Windows-Oberfläche (WPF) und Linux-Oberfläche (Avalonia).
- Lokale Daten in einer SQLCipher-Datenbank (Argon2id-Schlüsseldatei). Team-Bibliotheken als `confCons.xml` auf einer Freigabe, Abgleich per Dreiwege-Merge je Eintrag.
- Das Sicherheitsreview vor Programmbeginn nannte 20 Befunde (HD-01 … HD-20), darunter Datenverlust beim Neuaufbau der Datenbank, alte Zugangsdaten beim Wiederverbinden, verlorene Team-Konflikte und eine zu weite Laufwerksfreigabe unter Linux.
- Es gab keine Richtlinien für Administratoren, kein Sicherheitsprotokoll und keine Sicherheitsübersicht.

## 2. Untersuchte Anwendungsversion und Commit

- Version 1.2.5, Commit `818949f6c110b9ff98aa2321c3bfc6c47a6d2255` (Tags `v1.2.5` und `linux-v1.2.5`).
- Ergebnis: Version 1.2.6. Alle Änderungen liegen auf `main` (18 Commits nach `818949f`).

## 3. Identifizierte Probleme

| ID | Problem | Priorität |
|---|---|---|
| HD-01 | Datenverlust, wenn der Neuaufbau nach einem fehlgeschlagenen Laden scheitert | Kritisch |
| HD-02 | Wiederverbinden nach einer Bearbeitung nutzt das neue Ziel mit alten Zugangsdaten | Hoch |
| HD-03 | SFTP-Leiste bleibt nach Tabwechsel an der vorherigen Sitzung | Hoch |
| HD-04 | RDP-Zertifikatsprüfung läuft nach einem Zusammenführungs-Import ins Leere | Mittel |
| HD-05 | Hintergrund-Sync verliert ungelöste Team-Konflikte | Hoch |
| HD-06 | Linux-FreeRDP gibt bei eingeschränkter Auswahl das ganze Home-Verzeichnis frei | Hoch |
| HD-07 | Aktionen trotz gesperrter App möglich | Hoch |
| HD-08 | Multi-Exec-Einfügen mit abschließendem Zeilenumbruch ohne Rückfrage | Mittel |
| HD-09 | Sicherungen lassen Nur-Vault-Datenbanken aus; Zuordnung Schlüssel/Sicherung | Mittel |
| HD-10 | In einen Ordner verschobene Bibliothek verliert die Verbindung | Mittel |
| HD-11 | VNC-Eingaben blockieren während eines Lesevorgangs | Mittel |
| HD-12 | Gespeicherte Schnellverbindung bleibt „flüchtig“; Duplikate | Niedrig |
| HD-13 | „Automatische Updates aus“ prüft und lädt trotzdem; Vertrauensmodell | Hoch |
| HD-14 | Vorschau geteilter Snippets unvollständig | Mittel |
| HD-15 | SSH-MFA: erste verdeckte Abfrage ist nicht unbedingt das Passwort | Mittel |
| HD-16 | Wiederherstellung nicht atomar und nicht umkehrbar | Hoch |
| HD-17 | DPAPI-geschützte mRemoteNG-Dateien werden still abgeschwächt | Mittel |
| HD-18 | Team-Passwortwechsel erfasst nicht alle Dateien | Hoch |
| HD-19 | Linux-Sperre bei Sitzungssperre und Ruhezustand fehlt | Mittel |
| HD-20 | SFTP-Teilfehler werden als Erfolg gemeldet | Niedrig |

Details je Befund: `docs/SECURITY_AUDIT.md`.

## 4. Tatsächlich behobene Probleme

- **19 Befunde VERIFIED.** Ein Regressionstest schlägt gegen 1.2.5 nachweislich fehl und besteht nach der Korrektur: HD-01 … HD-06 und HD-08 … HD-20.
- **HD-07 FIXED.** Korrigiert und mit grünen Tests abgesichert. Ein roter Test gegen 1.2.5 ließ sich nicht erzeugen; die Lücke ist nur durch Codeprüfung belegt.
- **Einschränkungen:**
  - HD-13: Code-Signierung BLOCKED (kein Zertifikat vorhanden, keines erfunden).
  - HD-17: Windows-DPAPI-Pfad NOT TESTED (kein Windows-Host).
  - HD-19: echtes systemd-logind NOT TESTED (geprüft gegen einen privaten D-Bus).
- Kein Befund ist offen.

## 5. Geänderte Architektur

- **Wiederherstellung als Transaktion:** Staging mit SHA-256-Prüfung, Journal und Rollback (`Desktop/RestoreTransaction.cs`). Ein abgebrochener Vorgang wird beim Start beider Apps rückgängig gemacht.
- **Sperrzustand:** Dialoge laufen über `LockAwareDialogService`. Unter Linux überwacht `LogindLockMonitor` (D-Bus) Sitzungssperre und Ruhezustand.
- **Verbindungsaufbau:** `SessionTabViewModel.PrepareConnect` löst Ziel, Einstellungen und Zugangsdaten vor jedem Verbinden neu auf. Hier greift jetzt auch die Maschinenrichtlinie.
- **Neue Querschnittsdienste:**
  - `SecurityPolicy`: Richtlinie, nur clientseitig durchgesetzt.
  - `SecurityEvents` / `SecurityEventLog`: lokales Sicherheitsprotokoll, nicht manipulationssicher.
  - `SecurityStartup`: gemeinsame Startverdrahtung beider Apps.
- **Team-Bibliotheken:**
  - Schutzprüfung vor jedem Schreiben (`TeamFileProtectionException`).
  - Neuverschlüsselung von Snippets und Sicherungen beim Passwortwechsel.
  - Wiederherstellen einer Version über den normalen gesperrten, hash-geprüften Schreibpfad.
- **Entwurf, nicht umgesetzt:** zentraler Team-Dienst mit Rollen (`docs/adr/0001-central-team-service.md`).

## 6. Geänderte Dateien

- Insgesamt 79 Dateien seit `818949f` (+5.490 / −181 Zeilen); davon 47 Quelldateien:
  - Presentation 18
  - Linux 10
  - Desktop 7
  - App (Windows) 6
  - Protocols.Ssh 2
  - Core, Storage, Protocols.Rdp, Protocols.Vnc je 1
- Neue Quelldateien:
  - `Desktop/RestoreTransaction.cs`, `Desktop/LogindLockMonitor.cs`, `Desktop/SecurityStartup.cs`
  - `Presentation/Services/LockAwareDialogService.cs`, `Presentation/Services/SecurityPolicy.cs`, `Presentation/Services/SecurityEvents.cs`
  - `Presentation/Snippets/SnippetPreview.cs`
  - `Presentation/ViewModels/MainViewModel.Security.cs`
- Neue Abhängigkeit: `Tmds.DBus.Protocol` 0.94.1 (auf Linux bereits über Avalonia vorhanden).
- Vollständige Listen je Meilenstein: `docs/DEVELOPMENT_PROGRESS.md`.

## 7. Neue Sicherheitsfunktionen

- **Maschinenrichtlinie** `policy.json` (`docs/POLICY.md`):
  - Protokolle sperren.
  - Updates und Auto-Sperre erzwingen; Sperre mit der Sitzung erzwingen.
  - RDP-Umleitung von Laufwerken, Zwischenablage, Druckern und Ports abschalten.
  - Export nur ohne Passwörter; Sitzungsprotokollierung abschalten.
  - **Nur clientseitig, keine Sicherheitsgrenze.**
- **Lokales Sicherheitsprotokoll:** JSON Lines, ohne Geheimnisse. **Nicht manipulationssicher.**
- **Sicherheitsübersicht** (Einstellungsmenü und Befehlspalette).
- **Protokollierte Hostkey-Entscheidungen**, Prüfung des Klartext-Protokolls, Warnung bei RDP ohne Serverauthentifizierung.
- **SSH-MFA-sichere Antwortlogik** (HD-15).
- **Vollständige Snippet-Vorschau** mit sichtbaren unsichtbaren Zeichen (HD-14).
- **Sperre:**
  - Linux: Sperre mit Desktop und vor dem Ruhezustand.
  - Windows: Sperre vor dem Ruhezustand.
  - Keine Dialoge, solange die App gesperrt ist.
- **Release-Prüfung:** SHA-256-Prüfsummen und Build-Provenance (vorhanden), jetzt mit Anleitung (`docs/RELEASE_VERIFICATION.md`).

## 8. Neue Teamfunktionen

- **Konflikte** aus dem Hintergrund-Sync bleiben erhalten und werden angezeigt (HD-05).
- **„Bibliotheksversion wiederherstellen …“**: für alle Benutzer. Es gilt dabei das aktuelle Passwort und Schutzformat; der vorherige Stand bleibt als Version erhalten (M3).
- **Passwortwechsel** verschlüsselt Bibliothek, Snippets, Sicherungen und Versionen neu und meldet ehrlich, was nicht ging (HD-18).
- **Kein stilles Abschwächen** von DPAPI-Dateien (HD-17).
- **Bibliotheksordner** bleiben verbunden, auch wenn sie verschoben werden (HD-10).
- **Mehrbenutzertests** mit parallelen Schreibern.

## 9. Neue Regressionstests

- **Sicherheit und Befunde:**
  - M1: 23 Testmethoden.
  - M2: 51 Testmethoden, davon 3 SFTP-Tests gegen einen echten sshd und 1 HD-15-Integrationstest.
- **Team:** M3: 6 Testmethoden.
- **Richtlinie, Protokoll und Übersicht:** M4: 22 Testmethoden.
- **Performance:** M6: 3 Testmethoden.
- Bestehende Tests wurden nicht entfernt oder abgeschwächt. Ein Test-Double wurde erweitert (`MemoryStore`, `FakeDialogs`).
- Gesamtzahl der ausgeführten Tests: 523 nach M1, 634 am Ende. Theorien zählen je Datenzeile.
- Zuordnung je Befund: `docs/SECURITY_TESTS.md`.

## 10. Ergebnisse sämtlicher Builds

| Build | Ergebnis |
|---|---|
| Windows-App `HostDeck.App` (Debug, `EnableWindowsTargeting`, auf Linux) | 0 Warnungen, 0 Fehler |
| Linux-App `HostDeck.Linux` (Release) | 0 Warnungen, 0 Fehler |
| GitHub-CI (`ci.yml`) für jeden Push bis M5 | erfolgreich |
| Release-Workflow Windows (`release.yml`, inkl. Tests auf Windows) | erfolgreich – Release `v1.2.6` veröffentlicht (Setup, Portable, Update-Pakete, `SHA256SUMS.txt`, Build-Provenance) |
| Release-Workflow Linux (`release-linux.yml`, inkl. Tests) | erfolgreich – Release `linux-v1.2.6` veröffentlicht (.deb, AppImage, Update-Pakete, `SHA256SUMS-linux.txt`, Build-Provenance) |

## 11. Ergebnisse sämtlicher Tests

| Lauf | Gesamt | Bestanden | Übersprungen | Fehlgeschlagen |
|---|---|---|---|---|
| Nach M1 | 523 | 519 | 4 | 0 |
| Nach M2 (mit beiden sshd) | 596 | 592 | 4 | 0 |
| Nach M3 (ohne sshd) | 602 | 589 | 13 | 0 |
| Nach M4 (mit beiden sshd) | 631 | 627 | 4 | 0 |
| **Final 1.2.6 (mit beiden sshd)** | **634** | **630** | **4** | **0** |

Die 4 übersprungenen Tests brauchen einen VNC-Server.

## 12. Übersprungene oder blockierte Prüfungen

| Prüfung | Status | Grund |
|---|---|---|
| Interaktive Windows-Oberfläche (Dialoge, Menüs, Einstellungen, Sperrbildschirm) | NOT TESTED | kein Windows-Host; ViewModels und Windows-Build geprüft |
| Windows-DPAPI-Dateien (HD-17), „Auf diesem PC merken“ | NOT TESTED | Windows erforderlich |
| Echtes systemd-logind (HD-19) | NOT TESTED | Container ohne logind; privater D-Bus verwendet |
| Echte TOTP/Push-MFA (HD-15) | NOT TESTED | nur PAM keyboard-interactive und Unit-Tests |
| Team-Dateien auf SMB, mehrere PCs | NOT TESTED | keine Testfreigabe |
| RDP gegen echten Server | NOT TESTED | kein RDP-Server |
| VNC-Integration | NOT TESTED | kein VNC-Server (4 Tests übersprungen) |
| Code-signierte Updates | BLOCKED | kein Zertifikat; keines erfunden |
| Richtliniendatei mit Administratorrechten in `%ProgramData%` / `/etc` | NOT TESTED | Tests mit temporären Dateien |
| Langzeittests (Tage) | NOT TESTED | nicht in einer Sitzung möglich |
| Downgrade 1.2.6 → 1.2.5 | NOT TESTED | kein Formatwechsel, aber nicht geprüft |

## 13. Ergebnisse der Abhängigkeitsprüfung

- `dotnet list package --vulnerable --include-transitive` gegen nuget.org für `HostDeck.App`, `HostDeck.Linux` und `HostDeck.Tests`:
  - **keine bekannten verwundbaren Pakete**, direkt und transitiv.
  - Die Bibliotheksprojekte sind darin transitiv enthalten.
- Versionen sind zentral gepinnt (`Directory.Packages.props`), GitHub-Actions auf Commit-SHAs.
- Gebündeltes SQLite 3.54.1 (laut `SECURITY.md` mit Fix für CVE-2025-6965).
- Eine automatische Schwachstellenprüfung in der CI ist nicht eingerichtet (verbleibendes Risiko).

## 14. Performance-Messungen

Einzelmessungen; Bedingungen: 5.000 synthetische Einträge in 50 Ordnern, Debug-Build, geteilter Container.

| Vorgang | Dauer |
|---|---|
| Team-Datei mit eigenem Passwort exportieren | 3,5 s |
| Team-Datei lesen | 1,3 s |
| Dreiwege-Merge | 0,7 s |
| Gesperrtes, hash-geprüftes Schreiben | 4,1 s |
| Bibliothek verbinden (je Benutzer) | 1,7–1,8 s |
| Sync mit Schreiben (Benutzer A) | 6,8 s |
| Sync Lesen + Merge (Benutzer B) | 2,0 s |
| Sicherheitsübersicht | 0,3 s |
| Suche in der Befehlspalette | 0,3 s |
| Speichern + Laden in der verschlüsselten DB | unter dem Testbudget von 5 s |

## 15. Verbleibende Risiken

- **Keine rollenbasierte Zugriffskontrolle.**
  - Wer die Team-Datei schreiben kann, kann alles ändern.
  - Wer sie lesen kann und das Bibliothekspasswort kennt, sieht alle Passwörter.
  - „Nur lesen“ ist eine Client-Einstellung.
- **Ausscheidende Mitarbeiter** können Kopien der Datei behalten. Nach einem Passwortwechsel müssen die Geheimnisse auf den Zielsystemen rotiert werden.
- **Installer und Updates sind nicht code-signiert.** Die Update-Quelle wird vollständig vertraut.
- **Das Sicherheitsprotokoll ist lokal und nicht manipulationssicher.** Es gibt kein zentrales Audit.
- **Die Maschinenrichtlinie ist umgehbar** und gilt nur clientseitig. Eine ungültige Datei wird als Ganzes ignoriert (mit Warnung).
- **Konflikte im Team-Abgleich** werden je Eintrag erkannt, nicht je Feld.
- **SMB-Verhalten** ist ungeprüft.
- **VNC und Telnet** sind protokollbedingt unverschlüsselt.
- **Passwörter von Verbindungen liegen im Arbeitsspeicher** als .NET-Strings, solange HostDeck läuft (`SECURITY.md`).
- **Schadsoftware unter dem Benutzerkonto** kann nicht abgewehrt werden.

## 16. Noch erforderliche externe Infrastruktur

- **Code-Signing-Zertifikat** (PFX oder Azure Trusted Signing). Der Workflow ist vorbereitet.
- **Windows-Testrechner** für einen interaktiven Testdurchgang: Einstellungen, Sperre, DPAPI, RDP.
- **SMB-Testfreigabe** mit mindestens zwei Rechnern.
- **Testserver:** RDP-Server, VNC-Server, MFA-Server (TOTP/Push).
- **Für zentrale Rechte und zentrales Audit:** Betrieb des in ADR 0001 skizzierten Dienstes oder eine bestehende PAM-Lösung. Beides gibt es heute nicht.
- **Optional:** automatisierte Abhängigkeitsprüfung in der CI.

## 17. Auswirkungen auf bestehende Installationen

- **Formate unverändert:** Datenbank, Einstellungen und Bibliotheksformat bleiben gleich. 1.2.6 öffnet alles, was 1.2.5 geschrieben hat.
- **Spürbare Änderungen:**
  - DPAPI-geschützte Team-Dateien öffnen nur lesend.
  - MFA-Codes werden immer abgefragt.
  - SFTP-Uploads brauchen Umbenennungsrecht im Zielordner.
  - Bei „Updates aus“ gibt es keine automatische Prüfung mehr.
  - Multi-Exec fragt bei abschließendem Zeilenumbruch nach.
  - Verschobene Bibliotheksordner kommen einmalig auf die oberste Ebene zurück.
- **Neue Datei** `logs/security-events.jsonl`, höchstens etwa 2 MB.
- **Die Richtlinie wirkt nur**, wenn ein Administrator `policy.json` anlegt.
- Vollständige Liste: `docs/SECURITY_MIGRATION.md`.

## 18. Migrationsanleitung

1. Downloads prüfen (Prüfsumme, `gh attestation verify`), siehe `docs/RELEASE_VERIFICATION.md`.
2. Windows: Update über den eingebauten Updater oder das Setup. Linux: AppImage (Updater) oder `.deb` installieren.
3. Nach dem Start **Sicherheitsübersicht** öffnen und Warnungen abarbeiten:
   - Auto-Sperre
   - Update-Quelle
   - Bibliotheken ohne eigenes Passwort
   - Klartextprotokolle
   - RDP ohne Serverauthentifizierung
4. Bibliotheken ohne eigenes Passwort schützen. Die Geheimnisse, die darin standen, gelten als offengelegt und sind zu rotieren.
5. Bei Bedarf `policy.json` verteilen (Beispiel in `docs/POLICY.md`) und anschließend in der Übersicht kontrollieren.

## 19. Rollback-Anleitung

1. Vorher eine persönliche Sicherung anlegen (Einstellungen → Sicherungen) und die Team-Datei sichern. Team-Versionen liegen zusätzlich im Versionsordner.
2. HostDeck 1.2.5 aus dem Release `v1.2.5` bzw. `linux-v1.2.5` installieren. Die Formate sind unverändert, ein Downgrade ist aber **nicht getestet**.
3. Falls Daten fehlen: in 1.2.5 die vor dem Update angelegte Sicherung wiederherstellen.
4. `policy.json` und `security-events.jsonl` werden von 1.2.5 ignoriert. Alle Schutzfunktionen aus Abschnitt 4 und 7 fehlen dann wieder.

## 20. Empfehlung zur Produktionsfreigabe

**Freigabe für Version 1.2.6: READY WITH RESTRICTIONS.**

- Einsatz für Einzelpersonen und kleine Administratorenteams, wenn diese Bedingungen erfüllt sind:
  - passende Freigaberechte;
  - eigenes Bibliothekspasswort;
  - Auto-Sperre an;
  - geprüfte Update-Quelle;
  - Akzeptanz des fehlenden Code-Signings.
- **Keine Freigabe** für Umgebungen, die personenbezogene Rechte an geteilten Zugangsdaten, ein manipulationssicheres zentrales Audit oder ausschließlich signierte Software verlangen.
- Vor einem breiten Windows-Rollout ist ein interaktiver Testdurchgang auf Windows nötig.
- `v1.2.6` (Windows) und `linux-v1.2.6` (Linux) wurden auf ausdrücklichen Wunsch des Eigentümers über die Release-Workflows veröffentlicht; beide Tags zeigen auf Commit `9b22b9b`.

### Freigabematrix nach Betriebsart

| Betriebsart | Bewertung | Begründung (prüfbar) |
|---|---|---|
| Privater Einzelbetrieb | READY WITH RESTRICTIONS | Verschlüsselte DB, Sicherung/Wiederherstellung, SSH/SFTP mit Tests belegt (HD-01, HD-09, HD-16, HD-03, HD-20). Einschränkungen: Installer unsigniert, Windows-UI nicht interaktiv getestet |
| Professioneller Einzelbetrieb | READY WITH RESTRICTIONS | Wie oben, plus Sperre (HD-07, HD-19), Hostkey-Protokollierung, Sicherheitsübersicht (M4). Einschränkungen: RDP und VNC nicht gegen echte Server getestet, Windows-Sperre nicht interaktiv geprüft |
| Kleine Administratorenteams | READY WITH RESTRICTIONS | Team-Sync mit Konflikterhaltung, Versionen, Passwortwechsel und Mehrbenutzertest (HD-05, HD-18, M3). Einschränkungen: keine Rollen, gemeinsames Bibliothekspasswort, Rotation beim Ausscheiden nötig |
| Gemeinsame Netzwerkbibliotheken | NOT TESTED | Sperrdatei und Hash-Prüfung sind dafür gebaut und lokal mit parallelen Schreibern belegt; SMB mit mehreren PCs wurde nicht getestet |
| Größere Unternehmen | NOT READY | Keine serverseitige Rechteprüfung, kein zentrales Audit, keine Code-Signierung; Richtlinie nur clientseitig (ADR 0001 ist nur Entwurf) |
| Verwaltung privilegierter Konten | NOT READY | Kein „Benutzen ohne Offenlegen“, keine Freigabe-Workflows, keine Rotation, kein manipulationssicheres Audit – dafür ist eine PAM-Lösung nötig |
| Domänenadministration | READY WITH RESTRICTIONS | Persönliche Admin-Logins im eigenen Vault, Zielbestätigung bei geänderten Team-Einträgen (HD-02), Sperre, Richtlinie für RDP-Umleitung (M4). Einschränkungen: RDP gegen echte Server und Windows-UI nicht getestet; Passwörter liegen während der Sitzung im Speicher |
| Linux-Arbeitsplätze | READY WITH RESTRICTIONS | Linux-Build, SSH/SFTP gegen echten sshd, Laufwerksfreigabe (HD-06), Sperre per D-Bus (HD-19). Einschränkungen: echtes logind nicht getestet; „Auf diesem PC merken“ fehlt unter Linux |
| Jump Hosts | READY WITH RESTRICTIONS | Nur-Lese-Bibliotheken, keine Rückschreibung, DPAPI-Dateien nur lesend (HD-17), Richtlinie kann Export/Protokollierung sperren. Einschränkungen: „Nur lesen“ ist keine Zugriffskontrolle; mehrere gleichzeitige Benutzer auf einem Host nicht getestet |
