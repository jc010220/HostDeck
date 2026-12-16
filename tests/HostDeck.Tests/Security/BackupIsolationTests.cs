using HostDeck.Core.Model;
using HostDeck.Desktop;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Team;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

public sealed class BackupIsolationTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("hostdeck-backups-");
    private string Shared => Path.Combine(_directory.FullName, "shared");
    public void Dispose() => _directory.Delete(true);

    private StoreAdapter Database(string name)
    {
        var store = EncryptedConnectionStore.Create(Path.Combine(_directory.FullName, name + ".hdk"),
            "test-only-credentials", KdfParameters.FastForTests);
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode(name) { Hostname = $"{name}.invalid" });
        store.Save(tree);
        return new StoreAdapter(store, null);
    }

    private BackupService Backups(StoreAdapter store)
    {
        var settings = new MemorySettings();
        settings.Stored.AutoBackup = true;
        settings.Stored.BackupFolder = Shared;
        return new BackupService(new MainViewModel(new FakeDialogs(), settings, new NoTheme(), store), store, Shared);
    }

    [Fact]
    public void Personal_backups_sharing_a_folder_have_independent_schedules_and_retention()
    {
        using var first = Database("one");
        using var second = Database("two");
        using var a = Backups(first);
        using var b = Backups(second);
        a.Start();
        var other = Assert.Single(a.List()).Path;
        var bytes = File.ReadAllBytes(other);
        var key = File.ReadAllBytes(other + ".key");
        b.Start();
        Assert.NotEqual(other, Assert.Single(b.List()).Path);
        Assert.Equal(2, Directory.GetFiles(Shared, "*.hdk").Length);
        b.BackupNow();
        b.ApplyRetention();
        Assert.Equal(bytes, File.ReadAllBytes(other));
        Assert.Equal(key, File.ReadAllBytes(other + ".key"));
        using var reopened = Backups(first);
        reopened.Start();
        Assert.Equal(other, Assert.Single(reopened.List()).Path);
    }

    [Fact]
    public void Missing_or_replaced_components_never_suppress_a_new_backup_or_get_deleted()
    {
        using var store = Database("one");
        using var service = Backups(store);
        var invalid = service.BackupNow();
        File.WriteAllText(invalid + ".key", "modified");
        var incomplete = service.BackupNow();
        File.Delete(incomplete + ".key");
        var legacy = store.Backup(Shared);
        service.Start();
        var current = Assert.Single(service.List()).Path;
        Assert.NotEqual(legacy, current);
        Assert.Equal("modified", File.ReadAllText(invalid + ".key"));
        Assert.True(File.Exists(incomplete));
        Assert.Contains(service.AllBackups(), item => item.Path == legacy);
    }

    [Fact]
    public void Retention_deletes_only_after_a_full_hash_check_even_if_size_and_time_still_match()
    {
        using var store = Database("one");
        using var service = Backups(store);
        var older = service.BackupNow();
        var untouched = service.BackupNow();
        Assert.False(File.Exists(older)); // gleicher Tag ⇒ nur die neueste bleibt (unverändert ⇒ gelöscht)

        var tampered = service.BackupNow();
        var time = File.GetLastWriteTimeUtc(tampered + ".key");
        var key = File.ReadAllBytes(tampered + ".key");
        key[^1] ^= 0xFF; // gleiche Größe, gleiche Änderungszeit, anderer Inhalt
        File.WriteAllBytes(tampered + ".key", key);
        File.SetLastWriteTimeUtc(tampered + ".key", time);

        // Anzeige und Tagesprüfung lesen nur Größe/Zeit …
        Assert.Contains(service.List(), b => b.Path == tampered);
        service.BackupNow();
        // … gelöscht wird aber nur nach vollständiger Prüfung
        Assert.True(File.Exists(tampered));
        Assert.Equal(key, File.ReadAllBytes(tampered + ".key"));
        Assert.False(File.Exists(untouched));
    }

    [Fact]
    public void Similar_team_library_names_do_not_share_retention_or_password_rotation()
    {
        Directory.CreateDirectory(Shared);
        var path = Path.Combine(Shared, "Team.xml");
        var sibling = Path.Combine(Shared, "Team_EU.xml");
        var now = new DateTime(2026, 10, 12, 10, 0, 0);
        foreach (var file in new[] { path, sibling })
        {
            var tree = new ConnectionTree();
            tree.Root.Add(new ConnectionNode(Path.GetFileName(file)) { Hostname = "host.invalid" });
            new ConfConsExporter().ExportFile(tree, file);
            TeamBackup.WritePolicy(file, new TeamBackupPolicy { Enabled = true, KeepDaily = file == path ? 1 : 3 });
            Assert.True(TeamBackup.RunIfDue(file, now));
            Assert.NotNull(TeamBackup.SaveVersion(file, null, now));
        }
        Assert.Equal(1, TeamBackup.ReadPolicy(path).KeepDaily);
        Assert.Equal(3, TeamBackup.ReadPolicy(sibling).KeepDaily);
        Assert.Equal(1, TeamBackup.VersionCount(path));
        var snapshot = Directory.GetFiles(TeamBackup.FolderFor(sibling), "Team_EU_*.xml", SearchOption.AllDirectories)
            .ToDictionary(f => f, File.ReadAllBytes);
        Assert.Equal(4, snapshot.Count);
        Assert.True(TeamBackup.RunIfDue(path, now.AddDays(1)));
        var result = TeamBackup.ReencryptAll(path, null, "new-test-password", 1000);
        Assert.Empty(result.NotReencrypted);
        Assert.Equal(4, result.Reencrypted);
        foreach (var (file, original) in snapshot) Assert.Equal(original, File.ReadAllBytes(file));
    }
}
