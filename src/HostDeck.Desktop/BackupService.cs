using System.IO;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;

namespace HostDeck.Desktop;

/// <summary>
/// Automatische Sicherungen: einmal täglich (beim Start und stündlich geprüft, solange HostDeck läuft) eine
/// verschlüsselte Kopie von Datenbank + Schlüsseldatei; danach Aufräumen nach Großvater-Vater-Sohn-Regel.
/// Gelöscht werden ausschließlich von HostDeck erzeugte Sicherungen (fester Dateinamen-Präfix) – nie fremde Dateien.
/// </summary>
public sealed class BackupService(MainViewModel vm, IConnectionStore store, string defaultFolder) : IBackupManager, IDisposable
{
    // aktuelle + frühere Namen automatischer Sicherungen (1.0.23: „HostDeck-Backup_yyyyMMdd-HHmmss“, davor deutsch).
    // Manuelle Sicherungen („HostDeck-Backup_yyyyMMdd.hdk“, ohne Uhrzeit) passen auf keines dieser Muster.
    private static readonly string[] Patterns =
    [
        $"{EncryptedConnectionStore.BackupPrefix}*.hdk",
        "HostDeck-AutoBackup_*.hdk",                 // 1.0.24
        "HostDeck-Backup_????????-??????.hdk",       // 1.0.23
        "HostDeck-Sicherung-*.hdk",
    ];
    private Timer? _timer;

    public string Folder => string.IsNullOrWhiteSpace(vm.Settings.BackupFolder) ? defaultFolder : vm.Settings.BackupFolder!.Trim();

    public void Start()
    {
        RunIfDue();
        _timer = new Timer(_ => RunIfDue(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    private void RunIfDue()
    {
        try
        {
            // Keine leeren Sicherungen anhäufen – aber auch reine Vault-Datenbanken sichern (HD-09)
            if (!vm.Settings.AutoBackup || store.CountConnections() + store.CountCredentials() == 0) return;
            var latest = List().Select(b => b.Time).DefaultIfEmpty(DateTime.MinValue).Max();
            if (DateTime.Now - latest < TimeSpan.FromHours(23)) return;
            BackupNow();
        }
        catch (Exception ex)
        {
            AppLog.Error("Automatic backup", ex);
        }
    }

    /// <summary>Sofort sichern und aufräumen; liefert den Pfad der neuen Sicherung.</summary>
    public string BackupNow()
    {
        var file = store.Backup(Folder);
        AppLog.Info($"Backup: {file}");
        ApplyRetention();
        return file;
    }

    public void ApplyRetention()
    {
        var backups = List();
        var keep = BackupRetention.SelectToKeep(backups, Policy);
        foreach (var (path, _) in backups.Where(b => !keep.Contains(b.Path)))
        {
            try
            {
                File.Delete(path);
                File.Delete(path + ".key");
                File.Delete(path + "-wal");
                AppLog.Info($"Backup removed by retention policy: {path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Remove old backup", ex);
            }
        }
    }

    public BackupRetentionPolicy Policy => new(vm.Settings.BackupKeepDaily, vm.Settings.BackupKeepWeekly, vm.Settings.BackupKeepMonthly);

    /// <summary>
    /// Automatische Sicherungen mit Schlüsseldatei (nur vollständige Paare zählen – HD-09). Zeitpunkt aus dem Dateinamen,
    /// nicht aus dem Änderungsdatum: Kopieren übernimmt unter Windows das Datum der Quelle, dann gälte eine frische
    /// Sicherung als alt (stündlich neue Sicherungen, falsche Aufbewahrung).
    /// </summary>
    public List<(string Path, DateTime Time)> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return Patterns.SelectMany(p => Directory.EnumerateFiles(Folder, p))
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .Where(p => File.Exists(p + ".key"))
                       .Select(p => (p, TimeOf(p))).ToList();
    }

    internal static DateTime TimeOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var stamp = name[(name.LastIndexOf('_') + 1)..];
        return DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : File.GetLastWriteTime(path);
    }

    /// <summary>Kurzbeschreibung für die Einstellungen („12 backups, newest 22.11.2026 09:15“).</summary>
    public string Summary()
    {
        var list = List();
        return list.Count == 0 ? "No automatic personal backups yet."
            : $"{list.Count} backup(s), newest {list.Max(b => b.Time):g}, oldest {list.Min(b => b.Time):d}.";
    }

    public IReadOnlyList<BackupInfo> AllBackups()
    {
        if (!Directory.Exists(Folder)) return [];
        var automatic = List().Select(b => b.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(Folder, "*.hdk")
            .Where(p => File.Exists(p + ".key"))
            .Select(p => new BackupInfo(p, TimeOf(p), new FileInfo(p).Length, automatic.Contains(p)))
            .OrderByDescending(b => b.Time).ToList();
    }

    public void Dispose() => _timer?.Dispose();
}
