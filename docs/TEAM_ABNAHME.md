# Team-Abnahme mit SMB und NPS

Diese Checkliste gilt für Builds mit den Änderungen aus [PR #3](https://github.com/jc010220/HostDeck/pull/3).
Haltet pro Test den Build, die Uhrzeit, den Arbeitsplatz und das Ergebnis fest. Lasst Kennwörter,
Schlüssel und vollständige Protokolle aus dem Prüfbericht heraus.

## Vorbereitung

- [ ] Zwei Windows-Arbeitsplätze A und B mit demselben Build und getrennten Testkonten einrichten.
      Auf einer separaten SMB-Freigabe eine leere Testbibliothek anlegen. Beide öffnen denselben
      vollständigen UNC-Pfad zur XML-Datei. Die produktive Bibliothek bleibt unberührt.
- [ ] Freigabe- und NTFS-Rechte mit einem berechtigten und einem unberechtigten Testkonto prüfen.
      Den persönlichen Backupordner nur für den jeweiligen Benutzer und die vorgesehenen
      Sicherungsdienste freigeben.

## Persönliche Anmeldung und Protokollierung

- [ ] A und B weisen demselben Teamordner jeweils einen eigenen Vault-Eintrag zu. Beide ändern
      nacheinander einen Hostnamen und speichern. Nach dem Neustart sieht jeder denselben Host und
      verwendet weiterhin sein eigenes Konto. Ein drittes, leeres Profil sieht beim Öffnen der XML
      und der Teamsicherung keine dieser Anmeldungen. Direkt in der Verbindung gespeicherte
      Anmeldedaten können mit der Bibliothek geteilt werden.
- [ ] Beide melden sich nacheinander an einem für RADIUS eingerichteten Testgerät an und wieder ab.
      In den NPS-Protokollen die Konten, Zeiten, RADIUS-Clients und Ergebnisse abgleichen.
      Bei aktiviertem Accounting auch Start und Ende anhand der Sitzungs-ID zuordnen.
      Prüfen, welche Meldungen das Gerät tatsächlich sendet. Eine Anmeldung am Domänencontroller
      allein belegt weder die Sitzung am Gerät noch ausgeführte Befehle.
- [ ] Bei geöffnetem RDP-Tab ein Testziel, den Port und die Zuordnung ändern. Erstverbindung,
      Wiederverbindung und Duplikat direkt und gegebenenfalls über das RD-Gateway prüfen.
      Ziel und Benutzer anhand der Windows- bzw. Gateway-Protokolle abgleichen. Nach Löschen des
      Eintrags darf der alte Tab keine neue Verbindung mit veralteten Daten herstellen.

## Gemeinsames Speichern und Wiederherstellen

- [ ] A bearbeitet eine Verbindung, B löscht sie und speichert. A wartet zwei Abgleichzyklen und
      drückt Strg+S. Abbrechen und Sperren während der Rückfrage müssen den Konflikt offenlassen.
      Nach dem Entsperren beide Entscheidungen in getrennten Durchläufen prüfen. Unabhängige
      Änderungen an anderen Einträgen müssen erhalten bleiben.
- [ ] Die Verbindung zur Testfreigabe während des Speicherns unterbrechen. Nach dem Wiederverbinden
      die XML auf Lesbarkeit und beide Arbeitsplätze auf offene Änderungen prüfen.
- [ ] Auf der Testfreigabe für `Team.xml` und `Team_EU.xml` Versionen und Sicherungen erzeugen.
      Bei einer Bibliothek Passwort und Aufbewahrung ändern. Die Sicherungen der anderen müssen
      unverändert und mit dem bisherigen Kennwort lesbar bleiben.
- [ ] Eine Version wiederherstellen. Zielpfad und Vorsicherung kontrollieren. Ändert sich das Ziel
      vor der Bestätigung oder scheitert die Vorsicherung, darf keine falsche Datei überschrieben
      werden. Eine mit Windows-DPAPI geschützte Testbibliothek zusätzlich auf Schreibschutz prüfen.
- [ ] Für beide Benutzer je ein persönliches Sicherungspaar in einem isolierten Profil zurückspielen
      und den eigenen Vault prüfen. Ältere persönliche Sicherungen separat aufbewahren und erst nach
      erfolgreicher Wiederherstellung nach eurer Aufbewahrungsregel bereinigen.

## Freigabe

Offene Abweichungen dokumentieren. Bei falscher Kontozuordnung, Datenverlust oder fehlender
Wiederherstellbarkeit den Rollout zurückstellen. Vor der Verteilung die tatsächlich verwendeten
Pakete und Updatequellen nach [Release Verification](RELEASE_VERIFICATION.md) prüfen.
