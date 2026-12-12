using System.Security.Cryptography;
using System.Text.Json;

namespace HostDeck.Desktop;

/// <summary>
/// HD-16: Kopie einer persönlichen Sicherung, die geprüft und danach unverändert installiert wird.
/// Die Kopie liegt im Datenordner (gleiches Laufwerk ⇒ atomare <see cref="File.Move(string,string)"/>).
/// Die Sicherungsdatei selbst wird nach dem Prüfen nie wieder gelesen – geändert oder gelöscht hat sie keinen Einfluss.
/// </summary>
public sealed class RestoreStaging : IDisposable
{
    private RestoreStaging(string directory) => Directory = directory;

    public string Directory { get; }
    /// <summary>Datenbank der geprüften Kopie – darauf wird die Prüfung (Entsperren, Laden) ausgeführt.</summary>
    public string Database => Path.Combine(Directory, "restore.hdk");
    public string Key => Database + ".key";
    internal IReadOnlyDictionary<string, string>? Hashes { get; private set; }

    /// <summary>Sicherung samt Schlüsseldatei (und ggf. WAL-Datei) in einen Staging-Ordner neben der Zieldatenbank kopieren.</summary>
    public static RestoreStaging Create(string backupFile, string targetDatabase)
    {
        if (!File.Exists(backupFile) || !File.Exists(backupFile + ".key"))
            throw new FileNotFoundException("The backup or its key file (.hdk.key) is missing.", backupFile);
        var parent = Path.GetDirectoryName(Path.GetFullPath(targetDatabase))!;
        System.IO.Directory.CreateDirectory(parent);
        var staging = new RestoreStaging(Path.Combine(parent, $"restore-staging-{Guid.NewGuid():N}"));
        try
        {
            System.IO.Directory.CreateDirectory(staging.Directory);
            File.Copy(backupFile, staging.Database);
            File.Copy(backupFile + ".key", staging.Key);
            // Sicherungen mit WAL-Fallback (HD-09) bestehen aus drei Dateien – ohne die WAL fehlten Daten.
            if (File.Exists(backupFile + "-wal")) File.Copy(backupFile + "-wal", staging.Database + "-wal");
            return staging;
        }
        catch
        {
            staging.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Nach erfolgreicher Prüfung (Datenbank geschlossen) aufrufen: hält den geprüften Stand per SHA-256 fest.
    /// Später wird nur dieser Stand installiert; jede Abweichung bricht ab.
    /// </summary>
    public void Seal()
    {
        var shm = Database + "-shm";
        if (File.Exists(shm)) File.Delete(shm); // flüchtiger Index, wird beim Öffnen neu aufgebaut
        Hashes = Files().ToDictionary(f => f.name, f => Hash(f.path));
    }

    internal IEnumerable<(string name, string path)> Files()
    {
        yield return (RestoreTransaction.DatabaseName, Database);
        yield return (RestoreTransaction.KeyName, Key);
        if (File.Exists(Database + "-wal")) yield return (RestoreTransaction.WalName, Database + "-wal");
    }

    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public void Dispose()
    {
        try { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// HD-16: Austausch der Datenbank als Transaktion mit Journal. Der alte Stand wird zuerst vollständig beiseitegelegt,
/// dann die geprüfte Kopie installiert und gegen ihre Hashes geprüft. Schlägt etwas fehl – oder bricht der Prozess ab –,
/// wird der alte Stand zurückgelegt (sofort bzw. beim nächsten Start über <see cref="RecoverInterrupted"/>).
/// </summary>
public static class RestoreTransaction
{
    internal const string DatabaseName = "db", KeyName = "key", WalName = "wal", ShmName = "shm";
    private const string JournalSuffix = ".restore-journal";

    /// <summary>Nur für Tests: wird nach jedem Schritt mit dessen Namen aufgerufen und darf werfen.</summary>
    internal static Action<string>? AfterStep;

    /// <summary>Nur für Tests: simuliert einen Prozessabbruch – kein Rollback, kein Aufräumen.</summary>
    internal sealed class SimulatedProcessExit : Exception;

    private sealed record Journal(string Phase, string RollbackDirectory, string[] Installed);

    private static Dictionary<string, string> TargetFiles(string target) => new()
    {
        [DatabaseName] = target, [KeyName] = target + ".key", [WalName] = target + "-wal", [ShmName] = target + "-shm",
    };

    /// <summary>
    /// Geprüfte Kopie installieren. Die Datenbank muss geschlossen sein. Bei einem Fehler ist der alte Stand wieder
    /// vollständig an seinem Platz, und die Ausnahme wird weitergereicht.
    /// </summary>
    public static void Commit(RestoreStaging staged, string target)
    {
        if (staged.Hashes is null) throw new InvalidOperationException("The backup copy was not validated.");
        // Die Kopie darf sich seit der Prüfung nicht verändert haben
        foreach (var (name, path) in staged.Files())
            if (!staged.Hashes.TryGetValue(name, out var expected) || Hash(path) != expected)
                throw new InvalidDataException("The validated backup copy changed before it was restored. Nothing was changed.");
        if (staged.Hashes.Count != staged.Files().Count())
            throw new InvalidDataException("The validated backup copy changed before it was restored. Nothing was changed.");

        target = Path.GetFullPath(target);
        var targets = TargetFiles(target);
        var rollback = Path.Combine(Path.GetDirectoryName(target)!, $"restore-rollback-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..48]);
        var installed = staged.Files().Select(f => f.name).ToArray();
        var journalPath = target + JournalSuffix;
        WriteJournal(journalPath, new Journal("prepared", rollback, installed));
        try
        {
            // 1) Alten Stand vollständig beiseitelegen (Move auf demselben Laufwerk – nichts wird gelöscht)
            Directory.CreateDirectory(rollback);
            foreach (var (name, path) in targets)
                if (File.Exists(path))
                {
                    File.Move(path, Path.Combine(rollback, name));
                    AfterStep?.Invoke("moved-old-" + name);
                }

            // 2) Geprüfte Kopie installieren und gegen die Hashes prüfen
            foreach (var (name, path) in staged.Files().ToList())
            {
                File.Move(path, targets[name]);
                AfterStep?.Invoke("installed-" + name);
            }
            foreach (var name in installed)
                if (Hash(targets[name]) != staged.Hashes[name])
                    throw new InvalidDataException("The restored file does not match the validated backup.");
            AfterStep?.Invoke("verified");

            // 3) Abschluss: Journal als erledigt markieren, alten Stand verwerfen (die BeforeRestore-Sicherung bleibt)
            WriteJournal(journalPath, new Journal("installed", rollback, installed));
            AfterStep?.Invoke("committed");
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or SimulatedProcessExit))
        {
            Rollback(target, new Journal("prepared", rollback, installed));
            File.Delete(journalPath);
            throw;
        }
        Cleanup(rollback);
        File.Delete(journalPath);
    }

    /// <summary>
    /// Beim Start VOR dem Öffnen der Datenbank aufrufen. Wurde eine Wiederherstellung unterbrochen, wird der alte Stand
    /// zurückgelegt (Rückgabe: Hinweis für das Log); eine abgeschlossene wird nur aufgeräumt.
    /// </summary>
    public static string? RecoverInterrupted(string target)
    {
        target = Path.GetFullPath(target);
        var journalPath = target + JournalSuffix;
        if (!File.Exists(journalPath)) return null;
        Journal? journal;
        try { journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(journalPath)); }
        catch (JsonException) { journal = null; }
        if (journal is null)
            return "A restore journal could not be read; it was left in place for manual inspection: " + journalPath;
        if (journal.Phase == "installed")
        {
            Cleanup(journal.RollbackDirectory);
            File.Delete(journalPath);
            return null;
        }
        Rollback(target, journal);
        File.Delete(journalPath);
        return "An interrupted restore was rolled back; the previous database is in place again.";
    }

    private static void Rollback(string target, Journal journal)
    {
        foreach (var (name, path) in TargetFiles(target))
        {
            var saved = Path.Combine(journal.RollbackDirectory, name);
            if (File.Exists(saved))
            {
                if (File.Exists(path)) File.Delete(path); // installierte Kopie
                File.Move(saved, path);
            }
            else if (journal.Installed.Contains(name) && name is not (DatabaseName or KeyName) && File.Exists(path))
            {
                File.Delete(path); // z. B. installierte WAL, wo es vorher keine gab
            }
            else if (name == ShmName && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        // Nur einen LEEREN Rollback-Ordner entfernen – nie alte Dateien, die nicht zurückgelegt werden konnten
        try { if (Directory.Exists(journal.RollbackDirectory)) Directory.Delete(journal.RollbackDirectory, recursive: false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Cleanup(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void WriteJournal(string path, Journal journal)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(journal));
        File.Move(temp, path, overwrite: true);
    }

    private static string Hash(string path) => RestoreStaging.Hash(path);
}
