using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Desktop;

/// <summary>
/// Automatische Sicherungen der persönlichen Datenbank. Nur die im verschlüsselten
/// Original protokollierten, unveränderten Paare dürfen die Aufbewahrungsregel auslösen.
/// </summary>
public sealed class BackupService(MainViewModel vm, IConnectionStore store, string defaultFolder) : IBackupManager, IDisposable
{
    // Neuer Präfix, damit alte HostDeck-Versionen auf derselben Freigabe diese Dateien nicht bereinigen.
    private const string Prefix = "HostDeck-Personal-Managed_";
    private readonly Lock _gate = new();
    private Timer? _timer;

    public string Folder => string.IsNullOrWhiteSpace(vm.Settings.BackupFolder) ? defaultFolder : vm.Settings.BackupFolder!.Trim();

    public void Start()
    {
        RunIfDue();
        _timer ??= new Timer(_ => RunIfDue(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    private void RunIfDue()
    {
        try
        {
            lock (_gate)
            {
                if (!vm.Settings.AutoBackup || store.CountConnections() + store.CountCredentials() == 0) return;
                var folder = Folder;
                var now = DateTime.Now;
                // Nur Größe/Änderungszeit prüfen – kein vollständiges Lesen der Sicherungen auf dem Netzlaufwerk.
                if (Verified(folder, LoadIndex(folder)).Any(b => now - b.Time < TimeSpan.FromHours(23))) return;
                BackupNow();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Automatic backup", ex);
        }
    }

    // Gleichnamige Datenbanken verschiedener Konten und Kopien an anderen Standorten
    // haben getrennte Verzeichnisse im verschlüsselten Dokumentenspeicher.
    private string IndexName(string folder)
    {
        var scope = string.Join('\0', Environment.UserDomainName, Environment.UserName,
            Path.GetFullPath(store.Location), Path.GetFullPath(folder));
        return "backup-index-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    private Dictionary<string, string> LoadIndex(string folder)
    {
        var json = store.ReadDocument(IndexName(folder));
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException ex)
        {
            // Ohne gesicherte Zuordnung keine Altbestände löschen.
            AppLog.Error("Read backup index", ex);
            return [];
        }
    }

    private static IEnumerable<string> Components(string path) =>
        File.Exists(path + "-wal") ? [path, path + ".key", path + "-wal"] : [path, path + ".key"];

    private static FileInfo Component(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length == 0 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A backup component is missing, empty or a link.");
        return info;
    }

    private static string Fingerprint(string path) => string.Concat(Components(path).Select(file =>
    {
        Component(file);
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }));

    /// <summary>Größe und Änderungszeit aller Bestandteile – günstig, auch auf einer Netzwerkfreigabe.</summary>
    private static string Signature(string path) => string.Join(';', Components(path).Select(file =>
    {
        var info = Component(file);
        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }));

    /// <summary>Indexeintrag: <c>SHA-256-Kette|Signatur</c> (ältere Einträge nur mit SHA-256-Kette).</summary>
    private static string IndexEntry(string path) => Fingerprint(path) + "|" + Signature(path);

    /// <summary>
    /// <paramref name="full"/> = false: Größe und Änderungszeit müssen zum Index passen (Anzeige, Tagesprüfung).
    /// <paramref name="full"/> = true: zusätzlich SHA-256 – vor jedem Löschen.
    /// </summary>
    private static bool Matches(string path, string expected, bool full)
    {
        try
        {
            var separator = expected.IndexOf('|');
            if (separator < 0) return Fingerprint(path) == expected; // Eintrag ohne Signatur ⇒ immer vollständig prüfen
            if (Signature(path) != expected[(separator + 1)..]) return false;
            return !full || Fingerprint(path) == expected[..separator];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static IEnumerable<(string Path, DateTime Time)> Verified(string folder, Dictionary<string, string> index)
    {
        if (!Directory.Exists(folder) || index.Count == 0) yield break;
        // Nur tatsächlich in diesem Ordner vorhandene Dateien berücksichtigen. Pfade
        // niemals aus den Schlüsseln eines importierten Sicherungsindex zusammensetzen.
        foreach (var path in Directory.EnumerateFiles(folder, Prefix + "*.hdk").OrderByDescending(TimeOf))
        {
            if (!index.TryGetValue(Path.GetFileName(path), out var expected) || !Matches(path, expected, full: false)) continue;
            yield return (path, TimeOf(path));
        }
    }

    public string BackupNow()
    {
        lock (_gate)
        {
            var folder = Folder;
            var index = LoadIndex(folder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
            var name = $"{Prefix}{Guid.NewGuid():N}_{stamp}.hdk";
            var file = store.BackupTo(Path.Combine(folder, name));
            index[name] = IndexEntry(file);
            // Die neue Sicherung zuerst registrieren. Schlägt das fehl, wird nichts gelöscht.
            store.WriteDocument(IndexName(folder), JsonSerializer.Serialize(index));
            AppLog.Info($"Backup: {file}");
            ApplyRetention(folder, index);
            return file;
        }
    }

    public void ApplyRetention()
    {
        lock (_gate)
        {
            var folder = Folder;
            ApplyRetention(folder, LoadIndex(folder));
        }
    }

    private void ApplyRetention(string folder, Dictionary<string, string> index)
    {
        var backups = Verified(folder, index).ToList();
        var keep = BackupRetention.SelectToKeep(backups, Policy);
        var changed = false;
        foreach (var (path, _) in backups.Where(b => !keep.Contains(b.Path)))
        {
            // Nur löschen, was nachweislich unverändert die eigene Sicherung ist (vollständige SHA-256-Prüfung).
            if (!Matches(path, index[Path.GetFileName(path)], full: true))
            {
                AppLog.Info($"Backup not removed – content differs from the recorded backup: {path}");
                continue;
            }
            try
            {
                File.Delete(path);
                File.Delete(path + ".key");
                File.Delete(path + "-wal");
                index.Remove(Path.GetFileName(path));
                changed = true;
                AppLog.Info($"Backup removed by retention policy: {path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Remove old backup", ex);
            }
        }
        if (changed) store.WriteDocument(IndexName(folder), JsonSerializer.Serialize(index));
    }

    public BackupRetentionPolicy Policy => new(vm.Settings.BackupKeepDaily, vm.Settings.BackupKeepWeekly, vm.Settings.BackupKeepMonthly);

    public List<(string Path, DateTime Time)> List()
    {
        lock (_gate)
        {
            var folder = Folder;
            return Verified(folder, LoadIndex(folder)).ToList();
        }
    }

    internal static DateTime TimeOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var stamp = name[(name.LastIndexOf('_') + 1)..];
        return DateTime.TryParseExact(stamp, ["yyyyMMdd-HHmmss-fffffff", "yyyyMMdd-HHmmss"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var t) ? t : File.GetLastWriteTime(path);
    }

    public string Summary()
    {
        var list = List();
        return list.Count == 0 ? "No verified automatic personal backups yet."
            : $"{list.Count} verified automatic backup(s), newest {list.Max(b => b.Time):g}, oldest {list.Min(b => b.Time):d}.";
    }

    public IReadOnlyList<BackupInfo> AllBackups()
    {
        var folder = Folder;
        if (!Directory.Exists(folder)) return [];
        // Manuelle, ältere und nach einem Restore nicht mehr im Index enthaltene
        // Paare bleiben auswählbar, ohne für die Bereinigung freigegeben zu werden.
        var automatic = List().Select(b => b.Path).ToHashSet(StringComparer.Ordinal);
        return Directory.EnumerateFiles(folder, "*.hdk")
            .Where(p => File.Exists(p + ".key"))
            .Select(p => new BackupInfo(p, TimeOf(p), new FileInfo(p).Length, automatic.Contains(p)))
            .OrderByDescending(b => b.Time).ToList();
    }

    public void Dispose() => _timer?.Dispose();
}
