using System.Globalization;
using System.Text.Json;

namespace HostDeck.Presentation.Team;

/// <summary>Team-weite Sicherungsregel – liegt als <c>Bibliotheksname.xml.policy.json</c> im Sicherungsordner neben der Team-Datei.</summary>
public sealed class TeamBackupPolicy
{
    public bool Enabled { get; set; }
    public int KeepDaily { get; set; } = 14;
    public int KeepWeekly { get; set; } = 8;
    public int KeepMonthly { get; set; } = 12;
    /// <summary>Jede gespeicherte Version so viele Tage aufheben (0 = aus). Danach greifen die Tages-/Wochen-/Monatsstände.</summary>
    public int KeepVersionsDays { get; set; } = 30;
    public DateTime? ChangedUtc { get; set; }
    public string? ChangedBy { get; set; }
}

/// <summary>
/// Sicherungen der Team-Bibliothek im selben Ordner wie die Team-Datei:
/// <code>
/// HostDeck-Backups\
///   confCons.xml.policy.json          (gilt für diese Bibliothek)
///   daily\   confCons_2026-11-22.xml   (+ confCons.hostdeck-snippets_2026-11-22.json)
///   weekly\  confCons_2026-W47.xml
///   monthly\ confCons_2026-11.xml
/// </code>
/// Großvater-Vater-Sohn über Unterordner: die erste Sicherung eines Tages/einer Woche/eines Monats landet im jeweiligen
/// Ordner, je Ordner bleiben die neuesten N. Wer im Team zuerst HostDeck öffnet, erstellt die Tagessicherung – die anderen
/// sehen, dass sie existiert. Die Dateien sind 1:1-Kopien (mit Team-Passwort verschlüsselt, falls gesetzt).
/// </summary>
public static class TeamBackup
{
    public const string FolderName = "HostDeck-Backups";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FolderFor(string teamFile) => Path.Combine(Path.GetDirectoryName(teamFile) ?? ".", FolderName);

    public static TeamBackupPolicy ReadPolicy(string teamFile)
    {
        var folder = FolderFor(teamFile);
        var path = Path.Combine(folder, Path.GetFileName(teamFile) + ".policy.json");
        // Bis zur ersten eigenen Änderung bleiben bisherige gemeinsame Regeln gültig.
        if (!File.Exists(path)) path = Path.Combine(folder, "policy.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<TeamBackupPolicy>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public static void WritePolicy(string teamFile, TeamBackupPolicy policy)
    {
        var folder = FolderFor(teamFile);
        Directory.CreateDirectory(folder);
        policy.ChangedUtc = DateTime.UtcNow;
        policy.ChangedBy = Environment.UserName;
        var path = Path.Combine(folder, Path.GetFileName(teamFile) + ".policy.json");
        ReplaceAtomically(path, JsonSerializer.SerializeToUtf8Bytes(policy, Json));
        UpdateLegacyPolicy(folder, policy);
    }

    /// <summary>
    /// HostDeck bis 1.2.6 liest nur die gemeinsame <c>policy.json</c> und bereinigt danach. Solange diese Datei existiert
    /// (Teams mit älteren Versionen), wird sie so angehoben, dass ältere Versionen nie weniger aufheben als die neue Regel
    /// dieser Bibliothek: jeweils der größere Wert, Sicherungen an, wenn eine der beiden Regeln sie verlangt.
    /// Sie wird nie neu angelegt und nie abgesenkt.
    /// </summary>
    private static void UpdateLegacyPolicy(string folder, TeamBackupPolicy policy)
    {
        var legacyPath = Path.Combine(folder, "policy.json");
        if (!File.Exists(legacyPath)) return;
        try
        {
            var legacy = JsonSerializer.Deserialize<TeamBackupPolicy>(File.ReadAllText(legacyPath)) ?? new();
            static int Max(int a, int b) => Math.Max(a, b);
            var merged = new TeamBackupPolicy
            {
                Enabled = legacy.Enabled || policy.Enabled,
                KeepDaily = Max(legacy.KeepDaily, policy.KeepDaily),
                KeepWeekly = Max(legacy.KeepWeekly, policy.KeepWeekly),
                KeepMonthly = Max(legacy.KeepMonthly, policy.KeepMonthly),
                KeepVersionsDays = Max(legacy.KeepVersionsDays, policy.KeepVersionsDays),
                ChangedUtc = legacy.ChangedUtc,
                ChangedBy = legacy.ChangedBy,
            };
            if (merged.Enabled == legacy.Enabled && merged.KeepDaily == legacy.KeepDaily && merged.KeepWeekly == legacy.KeepWeekly
                && merged.KeepMonthly == legacy.KeepMonthly && merged.KeepVersionsDays == legacy.KeepVersionsDays) return;
            merged.ChangedUtc = policy.ChangedUtc;
            merged.ChangedBy = policy.ChangedBy;
            ReplaceAtomically(legacyPath, JsonSerializer.SerializeToUtf8Bytes(merged, Json));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Services.AppLog.Error("Update shared backup policy for older HostDeck versions", ex);
        }
    }

    /// <summary>Tages-/Wochen-/Monatssicherung anlegen, falls für heute noch keine existiert; danach aufräumen.</summary>
    /// <returns>true, wenn eine neue Sicherung erstellt wurde.</returns>
    public static bool RunIfDue(string teamFile, DateTime now, bool force = false)
    {
        var policy = ReadPolicy(teamFile);
        if (!force && !policy.Enabled) return false;
        if (!File.Exists(teamFile)) return false;

        var folder = FolderFor(teamFile);
        var stem = Path.GetFileNameWithoutExtension(teamFile);
        var periods = new (string Sub, string Stamp)[]
        {
            ("daily", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("weekly", $"{ISOWeek.GetYear(now)}-W{ISOWeek.GetWeekOfYear(now):00}"),
            ("monthly", now.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
        };
        if (!force && File.Exists(Path.Combine(folder, "daily", $"{stem}_{periods[0].Stamp}.xml"))) return false;

        Directory.CreateDirectory(folder);
        using (TeamLibraryFile.AcquireLock(Path.Combine(folder, "backup"))) // nur ein Teammitglied sichert gleichzeitig
        {
            var snippets = TeamSnippetFile.PathFor(teamFile);
            var created = false;
            foreach (var (sub, stamp) in periods)
            {
                var target = Path.Combine(folder, sub, $"{stem}_{stamp}.xml");
                if (File.Exists(target) && !(force && sub == "daily")) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ReplaceAtomically(target, TeamLibraryFile.ReadShared(teamFile));
                if (File.Exists(snippets))
                    ReplaceAtomically(Path.Combine(folder, sub, $"{Path.GetFileNameWithoutExtension(snippets)}_{stamp}.json"), TeamLibraryFile.ReadShared(snippets));
                created = true;
            }
            ApplyRetention(folder, stem, policy);
            return created;
        }
    }

    // ---- Versionsverlauf: jede Speicherung ----------------------------------------------------------
    // Wie der Versionsverlauf von SharePoint/OneDrive: Nach jedem Speichern (Strg+S) liegt der neue Stand als eigene Datei
    // in „versions“ – mit Zeitpunkt und wer gespeichert hat. Aufgehoben werden alle Versionen der letzten N Tage (mindestens
    // die letzten 20, höchstens 1000); ältere Stände decken die Tages-/Wochen-/Monatssicherungen ab.

    public const int MinVersions = 20, MaxVersions = 1000;

    // Die alten Verzeichnisse bleiben lesbar. Niemals aus einem bloßen Präfix auf die
    // Bibliothek schließen (z. B. Team.xml und Team_EU.xml im selben Sicherungsordner).
    private static IEnumerable<string> OwnFiles(string dir, string stem, string period, string extension = ".xml")
    {
        if (!Directory.Exists(dir)) yield break;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = stem + "_";
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(prefix, comparison) || !name.EndsWith(extension, comparison)
                || name.Length <= prefix.Length + extension.Length) continue;
            var stamp = name[prefix.Length..^extension.Length];
            if (ValidStamp(stamp, period)) yield return file;
        }
    }

    private static bool ValidStamp(string stamp, string period)
    {
        static bool Date(string value, string format) =>
            DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        if (period == "daily") return Date(stamp, "yyyy-MM-dd");
        if (period == "monthly") return Date(stamp, "yyyy-MM");
        if (period == "weekly")
            return stamp.Length == 8 && stamp[4..6] == "-W"
                && int.TryParse(stamp[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year > 0
                && int.TryParse(stamp[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var week)
                && week > 0 && week <= ISOWeek.GetWeeksInYear(year);

        if (period != "versions" || stamp.Length < 17 || stamp[15] != '_' ||
            !Date(stamp[..15], "yyyyMMdd-HHmmss")) return false;
        var user = stamp[16..];
        // Ein weiterer Versionsstempel deutet auf einen längeren Bibliotheksnamen hin.
        for (var i = 0; i + 15 < user.Length; i++)
            if ((i == 0 || user[i - 1] == '_') && user[i + 15] == '_' &&
                Date(user.Substring(i, 15), "yyyyMMdd-HHmmss")) return false;
        if (user.Length > 32)
        {
            var suffix = user.LastIndexOf('_');
            if (suffix is < 1 or > 32 || !int.TryParse(user[(suffix + 1)..], NumberStyles.None,
                CultureInfo.InvariantCulture, out var index) || index < 2) return false;
            user = user[..suffix];
        }
        return user.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    /// <summary>
    /// Nach einem erfolgreichen Speichern: aktuellen Stand der Datei als Version ablegen (beim ersten Mal zusätzlich den
    /// Stand davor). Liefert den Pfad der neuen Version oder null, wenn Versionen aus sind.
    /// </summary>
    public static string? SaveVersion(string teamFile, byte[]? previous, DateTime now)
    {
        var policy = ReadPolicy(teamFile);
        if (!policy.Enabled || policy.KeepVersionsDays <= 0 || !File.Exists(teamFile)) return null;
        var dir = Path.Combine(FolderFor(teamFile), "versions");
        Directory.CreateDirectory(dir);
        var stem = Path.GetFileNameWithoutExtension(teamFile);
        var user = new string(Environment.UserName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').Take(32).ToArray());
        if (user.Length == 0) user = "user";
        if (previous is { Length: > 0 } && !OwnFiles(dir, stem, "versions").Any())
            File.WriteAllBytes(Path.Combine(dir, $"{stem}_{now.AddSeconds(-1):yyyyMMdd-HHmmss}_before.xml"), previous);
        var target = Path.Combine(dir, $"{stem}_{now:yyyyMMdd-HHmmss}_{user}.xml");
        for (var i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{stem}_{now:yyyyMMdd-HHmmss}_{user}_{i}.xml");
        File.WriteAllBytes(target, TeamLibraryFile.ReadShared(teamFile));
        ApplyVersionRetention(dir, stem, policy.KeepVersionsDays, now);
        return target;
    }

    public static void ApplyVersionRetention(string dir, string stem, int keepDays, DateTime now)
    {
        // Dateinamen beginnen mit yyyyMMdd-HHmmss ⇒ lexikografisch = zeitlich sortiert
        var files = OwnFiles(dir, stem, "versions").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        var cutoff = now.AddDays(-keepDays).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var i = 0; i < files.Count; i++)
        {
            var stamp = Path.GetFileName(files[i])[(stem.Length + 1)..];
            var tooOld = string.CompareOrdinal(stamp, cutoff) < 0;
            if (i >= MaxVersions || (i >= MinVersions && tooOld)) TryDelete(files[i]);
        }
    }

    public static int VersionCount(string teamFile)
    {
        var dir = Path.Combine(FolderFor(teamFile), "versions");
        return OwnFiles(dir, Path.GetFileNameWithoutExtension(teamFile), "versions").Count();
    }

    /// <summary>Je Unterordner die neuesten N behalten (nur von HostDeck angelegte Dateien dieser Team-Datei).</summary>
    public static void ApplyRetention(string folder, string stem, TeamBackupPolicy policy)
    {
        foreach (var (sub, keep) in new[] { ("daily", policy.KeepDaily), ("weekly", policy.KeepWeekly), ("monthly", policy.KeepMonthly) })
        {
            var dir = Path.Combine(folder, sub);
            if (!Directory.Exists(dir)) continue;
            // Datei-Stamps sortieren lexikografisch korrekt (yyyy-MM-dd, yyyy-Www, yyyy-MM)
            var stamps = OwnFiles(dir, stem, sub)
                .Select(f => Path.GetFileNameWithoutExtension(f)[(stem.Length + 1)..])
                .OrderByDescending(s => s, StringComparer.Ordinal).ToList();
            foreach (var stamp in stamps.Skip(Math.Max(keep, 1))) // die neueste bleibt immer
            {
                TryDelete(Path.Combine(dir, $"{stem}_{stamp}.xml"));
                TryDelete(Path.Combine(dir, $"{stem}.hostdeck-snippets_{stamp}.json"));
            }
        }
    }

    public static string Summary(string teamFile)
    {
        var folder = FolderFor(teamFile);
        var stem = Path.GetFileNameWithoutExtension(teamFile);
        int Count(string sub) => OwnFiles(Path.Combine(folder, sub), stem, sub).Count();
        var policy = ReadPolicy(teamFile);
        var by = policy.ChangedBy is { } who ? $" Policy last changed by {who} ({policy.ChangedUtc?.ToLocalTime():g})." : "";
        return $"{VersionCount(teamFile)} saved version(s), {Count("daily")} daily, {Count("weekly")} weekly, {Count("monthly")} monthly backup(s) in {folder}.{by}";
    }

    /// <summary>Ergebnis von <see cref="ReencryptAll"/>: Dateien, die neu verschlüsselt wurden bzw. unverändert blieben.</summary>
    public sealed record ReencryptResult(int Reencrypted, IReadOnlyList<string> NotReencrypted);

    /// <summary>
    /// HD-18: Nach einem Passwortwechsel alle Sicherungen und Versionen dieser Team-Datei (Bibliothek + Snippets) mit dem
    /// neuen Passwort verschlüsseln. Dateien, die sich mit dem bisherigen Passwort nicht öffnen lassen (noch älteres
    /// Passwort, beschädigt), bleiben unverändert und werden gemeldet – nie stillschweigend übergangen.
    /// </summary>
    public static ReencryptResult ReencryptAll(string teamFile, string? oldPassword, string newPassword, int minKdfIterations)
    {
        var folder = FolderFor(teamFile);
        if (!Directory.Exists(folder)) return new ReencryptResult(0, []);
        var stem = Path.GetFileNameWithoutExtension(teamFile);
        var snippetStem = Path.GetFileNameWithoutExtension(TeamSnippetFile.PathFor(teamFile));
        var done = 0;
        var failed = new List<string>();
        using (TeamLibraryFile.AcquireLock(Path.Combine(folder, "backup")))
        {
            foreach (var sub in new[] { "daily", "weekly", "monthly", "versions" })
            {
                var dir = Path.Combine(folder, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in OwnFiles(dir, stem, sub).ToList())
                {
                    try
                    {
                        ReplaceAtomically(file, TeamLibraryFile.ReencryptContent(TeamLibraryFile.ReadShared(file), oldPassword, newPassword, minKdfIterations));
                        done++;
                    }
                    catch (Exception ex) when (ex is Import.MRemoteNG.ConfConsAuthenticationException or Import.MRemoteNG.ConfConsFormatException
                                                   or TeamFileProtectionException or IOException or UnauthorizedAccessException)
                    {
                        failed.Add(Path.Combine(sub, Path.GetFileName(file)));
                    }
                }
                foreach (var file in OwnFiles(dir, snippetStem, sub, ".json").ToList())
                {
                    try
                    {
                        TeamSnippetFile.Reencrypt(file, oldPassword, newPassword);
                        done++;
                    }
                    catch (Exception ex) when (ex is TeamSnippetPasswordException or JsonException or TeamFileLockedException or Import.MRemoteNG.ConfConsFormatException
                                                   or IOException or UnauthorizedAccessException)
                    {
                        failed.Add(Path.Combine(sub, Path.GetFileName(file)));
                    }
                }
            }
        }
        return new ReencryptResult(done, failed);
    }

    private static void ReplaceAtomically(string path, byte[] content)
    {
        var temp = path + $".{Guid.NewGuid():N}.hostdeck-tmp";
        try
        {
            File.WriteAllBytes(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        finally { TryDelete(temp); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
