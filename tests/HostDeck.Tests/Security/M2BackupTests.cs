using HostDeck.Core.Model;
using HostDeck.Desktop;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-09: automatische Sicherungen – reine Vault-Datenbanken, Paarbildung Datenbank/Schlüsseldatei, Zeitpunkt.</summary>
public sealed class M2BackupTests : IDisposable
{
    private const string Password = "Synthetic-Pass-2026!";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("hostdeck-hd09-");
    private string Db => Path.Combine(_dir.FullName, "connections.hdk");
    private string BackupFolder => Path.Combine(_dir.FullName, "backups");
    public void Dispose() => _dir.Delete(recursive: true);

    private (BackupService Service, StoreAdapter Store) Service(ConnectionTree content)
    {
        var raw = EncryptedConnectionStore.Create(Db, Password, KdfParameters.FastForTests);
        raw.Save(content);
        var store = new StoreAdapter(raw, null);
        var settings = new MemorySettings();
        settings.Stored.AutoBackup = true;
        settings.Stored.BackupFolder = BackupFolder;
        var vm = new MainViewModel(new FakeDialogs(), settings, new NoTheme(), store);
        return (new BackupService(vm, store, BackupFolder), store);
    }

    [Fact]
    public void HD09_vault_only_database_is_backed_up_automatically()
    {
        var tree = new ConnectionTree();
        tree.Vault.Add(new Credential { Name = "only-vault", Username = "u", Password = "synthetic" });
        var (service, store) = Service(tree);
        using (store)
        using (service) service.Start();

        var backup = Assert.Single(Directory.GetFiles(BackupFolder, "*.hdk"));
        Assert.True(File.Exists(backup + ".key"));
        using var opened = EncryptedConnectionStore.Open(backup, Password);
        Assert.Equal(1, opened.CountCredentials());
    }

    [Fact]
    public void HD09_empty_database_is_not_backed_up()
    {
        var (service, store) = Service(new ConnectionTree());
        using (store)
        using (service) service.Start();
        Assert.False(Directory.Exists(BackupFolder) && Directory.GetFiles(BackupFolder, "*.hdk").Length > 0);
    }

    [Fact]
    public void HD09_failed_key_copy_leaves_no_backup_without_key()
    {
        using var store = EncryptedConnectionStore.Create(Db, Password, KdfParameters.FastForTests);
        var target = Path.Combine(BackupFolder, "manual.hdk");
        Directory.CreateDirectory(target + ".key.partial"); // Schlüsseldatei kann nicht geschrieben werden
        Assert.ThrowsAny<Exception>(() => store.BackupTo(target, overwrite: false));
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".partial"));
    }

    [Fact]
    public void HD09_backup_time_comes_from_the_name_not_from_the_copied_file_date()
    {
        Directory.CreateDirectory(BackupFolder);
        var path = Path.Combine(BackupFolder, $"{EncryptedConnectionStore.BackupPrefix}20261201-101500.hdk");
        File.WriteAllText(path, "x");
        File.SetLastWriteTime(path, new DateTime(2020, 1, 1));
        Assert.Equal(new DateTime(2026, 12, 1, 10, 15, 0), BackupService.TimeOf(path));
    }

    [Fact]
    public void HD09_fresh_backup_counts_as_today_even_if_the_database_was_last_changed_long_ago()
    {
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("a") { Hostname = "192.0.2.1" });
        var (service, store) = Service(tree);
        using (store)
        {
            File.SetLastWriteTime(Db, DateTime.Now.AddDays(-30));
            using (service)
            {
                service.Start();
                service.Start(); // zweiter Durchlauf am selben Tag ⇒ keine weitere Sicherung
            }
        }
        Assert.Single(Directory.GetFiles(BackupFolder, "*.hdk"));
    }
}
