using HostDeck.Core.Model;
using HostDeck.Desktop;
using HostDeck.Storage;

namespace HostDeck.Tests.Security;

/// <summary>HD-16: Wiederherstellung installiert genau die geprüfte Sicherung – atomar und umkehrbar.</summary>
[Collection(nameof(RestoreTransactionCollection))]
public sealed class M2RestoreTests : IDisposable
{
    private const string Password = "Synthetic-Pass-2026!";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("hostdeck-hd16-");
    private string Db => Path.Combine(_dir.FullName, "data", "connections.hdk");
    private string Backup => Path.Combine(_dir.FullName, "share", "HostDeck-Personal_20261201-101010.hdk");

    public void Dispose()
    {
        RestoreTransaction.AfterStep = null;
        _dir.Delete(recursive: true);
    }

    private static ConnectionTree Tree(params string[] names)
    {
        var tree = new ConnectionTree();
        foreach (var n in names) tree.Root.Add(new ConnectionNode(n) { Hostname = "192.0.2.10" });
        return tree;
    }

    private void CreateStore(string path, params string[] names)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var store = EncryptedConnectionStore.Create(path, Password, KdfParameters.FastForTests);
        store.Save(Tree(names));
    }

    private static string[] Names(string path)
    {
        using var store = EncryptedConnectionStore.Open(path, Password);
        return store.Load().Connections.Select(c => c.Name).OrderBy(n => n).ToArray();
    }

    private RestoreStaging StageAndValidate()
    {
        var staged = RestoreStaging.Create(Backup, Db);
        using (var opened = EncryptedConnectionStore.Open(staged.Database, Password)) opened.Load();
        staged.Seal();
        return staged;
    }

    [Fact]
    public void HD16_the_validated_copy_is_restored_even_if_the_backup_file_changes_afterwards()
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = StageAndValidate();

        // Nach der Prüfung wird die Sicherung (z. B. auf einer Freigabe) durch einen anderen Stand ersetzt
        File.Delete(Backup);
        File.Delete(Backup + ".key");
        CreateStore(Backup, "swapped-after-validation");

        RestoreTransaction.Commit(staged, Db);
        Assert.Equal(["validated"], Names(Db));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Db)!, "restore-rollback-*"));
        Assert.False(File.Exists(Db + ".restore-journal"));
        staged.Dispose();
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Db)!, "restore-*"));
    }

    [Fact]
    public void HD16_a_tampered_staging_copy_is_refused_and_nothing_changes()
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = StageAndValidate();
        File.AppendAllText(staged.Key, " ");

        Assert.Throws<InvalidDataException>(() => RestoreTransaction.Commit(staged, Db));
        Assert.Equal(["current"], Names(Db));
    }

    [Fact]
    public void HD16_an_unvalidated_copy_cannot_be_committed()
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = RestoreStaging.Create(Backup, Db);
        Assert.Throws<InvalidOperationException>(() => RestoreTransaction.Commit(staged, Db));
        Assert.Equal(["current"], Names(Db));
    }

    [Theory]
    [InlineData("moved-old-key")]
    [InlineData("installed-db")]
    [InlineData("installed-key")]
    [InlineData("verified")]
    public void HD16_a_failure_during_the_swap_puts_the_previous_database_back(string failingStep)
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = StageAndValidate();
        RestoreTransaction.AfterStep = step => { if (step == failingStep) throw new IOException("synthetic failure at " + step); };

        Assert.Throws<IOException>(() => RestoreTransaction.Commit(staged, Db));
        RestoreTransaction.AfterStep = null;
        Assert.Equal(["current"], Names(Db));
        Assert.False(File.Exists(Db + ".restore-journal"));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Db)!, "restore-rollback-*"));
    }

    [Theory]
    [InlineData("moved-old-db")]
    [InlineData("installed-db")]
    [InlineData("installed-key")]
    public void HD16_a_crash_during_the_swap_is_rolled_back_at_the_next_start(string crashStep)
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = StageAndValidate();
        // „Absturz“: der Prozess endet mitten im Austausch – kein catch/Rollback läuft mehr
        RestoreTransaction.AfterStep = step => { if (step == crashStep) throw new RestoreTransaction.SimulatedProcessExit(); };
        Assert.Throws<RestoreTransaction.SimulatedProcessExit>(() => RestoreTransaction.Commit(staged, Db));
        RestoreTransaction.AfterStep = null;

        Assert.NotNull(RestoreTransaction.RecoverInterrupted(Db));
        Assert.Equal(["current"], Names(Db));
        Assert.False(File.Exists(Db + ".restore-journal"));
    }

    [Fact]
    public void HD16_a_crash_after_the_commit_keeps_the_restored_database()
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "validated");
        using var staged = StageAndValidate();
        RestoreTransaction.AfterStep = step => { if (step == "committed") throw new RestoreTransaction.SimulatedProcessExit(); };
        Assert.Throws<RestoreTransaction.SimulatedProcessExit>(() => RestoreTransaction.Commit(staged, Db));
        RestoreTransaction.AfterStep = null;

        Assert.Null(RestoreTransaction.RecoverInterrupted(Db));
        Assert.Equal(["validated"], Names(Db));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Db)!, "restore-rollback-*"));
    }

    [Fact]
    public void HD16_a_backup_with_a_wal_sidecar_is_restored_completely()
    {
        CreateStore(Db, "current");
        // Sicherung mit WAL-Fallback (HD-09): Datenbank + WAL + Schlüssel, Daten nur in der WAL
        var source = Path.Combine(_dir.FullName, "live", "connections.hdk");
        CreateStore(source, "base");
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        using (var live = EncryptedConnectionStore.Open(source, Password))
        {
            live.Save(Tree("base", "only-in-wal"));
            Assert.True(File.Exists(source + "-wal"));
            using (var db = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var copy = File.Create(Backup)) db.CopyTo(copy);
            using (var wal = new FileStream(source + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var copy = File.Create(Backup + "-wal")) wal.CopyTo(copy);
            File.Copy(source + ".key", Backup + ".key");
        }

        using var staged = StageAndValidate();
        RestoreTransaction.Commit(staged, Db);
        Assert.Equal(["base", "only-in-wal"], Names(Db));
    }
    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Phase\":\"unexpected\"}")]
    public void Invalid_journal_blocks_recovery_and_cannot_be_overwritten(string raw)
    {
        CreateStore(Db, "current");
        CreateStore(Backup, "backup");
        var journal = Db + ".restore-journal";
        File.WriteAllText(journal, raw);
        var before = File.ReadAllBytes(Db);
        var key = File.ReadAllBytes(Db + ".key");
        Assert.Throws<InvalidDataException>(() => RestoreTransaction.RecoverInterrupted(Db));
        using var staged = StageAndValidate();
        Assert.ThrowsAny<IOException>(() => RestoreTransaction.Commit(staged, Db));
        Assert.Equal(before, File.ReadAllBytes(Db));
        Assert.Equal(key, File.ReadAllBytes(Db + ".key"));
        Assert.Equal(raw, File.ReadAllText(journal));
    }

    [Fact]
    public void Journal_cannot_direct_cleanup_to_an_unrelated_folder()
    {
        CreateStore(Db, "current");
        var journal = Db + ".restore-journal";
        var folder = Path.Combine(_dir.FullName, "restore-rollback-20261213-120000-123456789abcdef");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "db"), "other files");
        var raw = System.Text.Json.JsonSerializer.Serialize(new
        {
            Phase = "installed", RollbackDirectory = folder, Installed = new[] { "db", "key" }
        });
        File.WriteAllText(journal, raw);
        Assert.Throws<InvalidDataException>(() => RestoreTransaction.RecoverInterrupted(Db));
        Assert.Equal("other files", File.ReadAllText(Path.Combine(folder, "db")));
        Assert.Equal(raw, File.ReadAllText(journal));
    }

}

/// <summary>RestoreTransaction.AfterStep ist statisch – Tests dieser Klasse nicht parallel ausführen.</summary>
[CollectionDefinition(nameof(RestoreTransactionCollection), DisableParallelization = true)]
public sealed class RestoreTransactionCollection;
