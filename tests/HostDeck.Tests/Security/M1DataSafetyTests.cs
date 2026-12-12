using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;
using HostDeck.Tests.Presentation;

namespace HostDeck.Tests.Security;

/// <summary>Regressionstests HD-01 (Neuaufbau nach Ladefehler) und HD-04 (RDP-Sicherheitsprüfung beim Import).</summary>
public sealed class M1DataSafetyTests
{
    private static ConnectionTree TreeWith(int connections, int credentials = 0)
    {
        var tree = new ConnectionTree();
        var folder = tree.Root.Add(new FolderNode("Synthetic"));
        for (var i = 0; i < connections; i++) folder.Add(new ConnectionNode($"srv{i}") { Hostname = $"192.0.2.{i + 1}" });
        for (var i = 0; i < credentials; i++) tree.Vault.Add(new Credential { Name = $"cred{i}", Username = $"user{i}", Password = "synthetic" });
        return tree;
    }

    private static (MainViewModel Vm, MainViewModelTests.FakeDialogs Dialogs, MainViewModelTests.MemoryStore Store, ConnectionTree Original) BrokenDatabase()
    {
        var d = new MainViewModelTests.FakeDialogs();
        var original = TreeWith(25);
        var store = new MainViewModelTests.MemoryStore { Saved = original, LoadFailure = new IOException("damaged") };
        var vm = new MainViewModel(d, new MainViewModelTests.MemorySettings(), new MainViewModelTests.NoTheme(), store);
        vm.Initialize();
        return (vm, d, store, original);
    }

    // ---- HD-01 ---------------------------------------------------------------------------------------

    [Fact]
    public void HD01_cancelled_rebuild_import_keeps_write_protection_until_shutdown()
    {
        var (vm, d, store, original) = BrokenDatabase();
        d.Passwords.Enqueue(null); // Master-Passwort-Abfrage abgebrochen
        Assert.False(vm.TryImport(Fixture.PathOf("confCons_v2_6_passwordis_Password.xml")));

        vm.NewFolderCommand.Execute(null);
        vm.Shutdown();
        Assert.Same(original, store.Saved);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.RebuildCount);
    }

    [Fact]
    public void HD01_failed_rebuild_import_keeps_write_protection_until_shutdown()
    {
        var (vm, d, store, original) = BrokenDatabase();
        var bogus = Path.Combine(Path.GetTempPath(), $"hostdeck-missing-{Guid.NewGuid():N}.xml");
        Assert.False(vm.TryImport(bogus));
        Assert.NotEmpty(d.Errors);

        vm.Shutdown();
        Assert.Same(original, store.Saved);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void HD01_backup_failure_aborts_the_rebuild()
    {
        var (vm, d, store, original) = BrokenDatabase();
        store.BackupFailure = new IOException("disk full");
        Assert.False(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));
        Assert.Contains(d.Errors, e => e.Contains("disk full"));

        vm.Shutdown();
        Assert.Same(original, store.Saved);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.RebuildCount);
    }

    [Fact]
    public void HD01_failed_atomic_rebuild_keeps_write_protection()
    {
        var (vm, _, store, original) = BrokenDatabase();
        store.RebuildFailure = new InvalidDataException("verify failed");
        Assert.False(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));
        vm.Shutdown();
        Assert.Same(original, store.Saved);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void HD01_successful_rebuild_contains_only_the_import()
    {
        var (vm, _, store, _) = BrokenDatabase();
        vm.NewFolderCommand.Execute(null); // entsteht nach dem Ladefehler – gehört nicht in den Neuaufbau
        Assert.True(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));
        Assert.Equal(1, store.RebuildCount);
        Assert.Single(store.Backups);
        Assert.Equal(12, store.Saved.Connections.Count());
        Assert.DoesNotContain(store.Saved.Folders, f => f.Name == "New folder");
    }

    [Theory]
    [InlineData(3, 0, 0, 0)]   // kleine Datenbank komplett gelöscht
    [InlineData(0, 4, 0, 0)]   // reine Vault-Datenbank komplett gelöscht
    [InlineData(20, 0, 5, 0)]  // mehr als die Hälfte
    public void HD01_drastic_loss_is_backed_up_first(int connections, int credentials, int keepConnections, int keepCredentials)
    {
        var (vm, _, _, store) = MainViewModelTests.Create();
        store.Saved = TreeWith(connections, credentials);
        vm.SessionTree.Load(store.Saved);
        vm.Persist();
        Assert.Empty(store.Backups);

        var shrunk = TreeWith(keepConnections, keepCredentials);
        vm.SessionTree.Load(shrunk);
        Assert.True(vm.Persist());
        Assert.Single(store.Backups);
    }

    [Fact]
    public void HD01_backup_failure_blocks_a_drastic_save()
    {
        var (vm, d, _, store) = MainViewModelTests.Create();
        store.Saved = TreeWith(3, 2);
        vm.SessionTree.Load(store.Saved);
        vm.Persist();
        var saved = store.Saved;

        store.BackupFailure = new IOException("disk full");
        vm.SessionTree.Load(new ConnectionTree());
        Assert.False(vm.Persist());
        Assert.Same(saved, store.Saved);
        Assert.NotEmpty(d.Errors);
    }

    [Fact]
    public void HD01_normal_small_edits_do_not_create_backups()
    {
        Assert.False(MainViewModel.IsDrasticLoss(5, 4));
        Assert.False(MainViewModel.IsDrasticLoss(0, 0));
        Assert.False(MainViewModel.IsDrasticLoss(9, 1));
        Assert.True(MainViewModel.IsDrasticLoss(9, 0));
        Assert.True(MainViewModel.IsDrasticLoss(10, 4));
    }

    // ---- HD-01: echter Store ---------------------------------------------------------------------------

    [Fact]
    public void HD01_store_rebuild_replaces_database_atomically_and_keeps_the_key_file()
    {
        var dir = Directory.CreateTempSubdirectory("hostdeck-rebuild-");
        try
        {
            var db = Path.Combine(dir.FullName, "connections.hdk");
            using (var s = EncryptedConnectionStore.Create(db, "Synthetic-Pass-2026!", KdfParameters.FastForTests)) s.Save(TreeWith(3, 1));
            var keyBefore = File.ReadAllBytes(db + ".key");
            File.WriteAllText(db + ".rebuild", "stale leftover of an interrupted rebuild");

            using (var s = EncryptedConnectionStore.Open(db, "Synthetic-Pass-2026!"))
            {
                s.Rebuild(TreeWith(7, 2));
                Assert.Equal(7, s.CountConnections());          // Store bleibt nach dem Austausch benutzbar
                s.Save(TreeWith(8, 2));
            }
            Assert.False(File.Exists(db + ".rebuild"));
            Assert.Equal(keyBefore, File.ReadAllBytes(db + ".key"));
            using var reopened = EncryptedConnectionStore.Open(db, "Synthetic-Pass-2026!");
            Assert.Equal(8, reopened.Load().Connections.Count());
            Assert.Equal(2, reopened.CountCredentials());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void HD01_store_rebuild_failure_leaves_original_database_unchanged()
    {
        var dir = Directory.CreateTempSubdirectory("hostdeck-rebuild-");
        try
        {
            var db = Path.Combine(dir.FullName, "connections.hdk");
            using (var s = EncryptedConnectionStore.Create(db, "Synthetic-Pass-2026!", KdfParameters.FastForTests)) s.Save(TreeWith(3, 1));
            Directory.CreateDirectory(db + ".rebuild"); // Temp-Datei lässt sich nicht anlegen

            using (var s = EncryptedConnectionStore.Open(db, "Synthetic-Pass-2026!"))
            {
                Assert.ThrowsAny<Exception>(() => s.Rebuild(TreeWith(7)));
                Assert.Equal(3, s.CountConnections());
            }
            using var reopened = EncryptedConnectionStore.Open(db, "Synthetic-Pass-2026!");
            Assert.Equal(3, reopened.Load().Connections.Count());
        }
        finally { dir.Delete(true); }
    }

    // ---- HD-04 ---------------------------------------------------------------------------------------

    [Fact]
    public void HD04_merge_import_into_existing_database_still_runs_the_rdp_security_check()
    {
        var (vm, d, _, store) = MainViewModelTests.Create();
        var existing = TreeWith(2);
        var legacy = existing.Root.Add(new ConnectionNode("legacy-rdp") { Hostname = "192.0.2.50" });
        legacy.Settings.Protocol = ProtocolKind.Rdp;
        legacy.Settings.Rdp.AuthenticationLevel = RdpAuthenticationLevel.NoAuth; // bewusst so belassen
        vm.SessionTree.Load(existing);
        vm.Persist();

        d.ConfirmAnswer = true;
        Assert.True(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));   // Bestand nicht leer ⇒ Import-Ordner
        Assert.Contains("Security check", d.ConfirmTitles);

        var importFolder = store.Saved.Root.Children.OfType<FolderNode>().Single(f => f.Name.StartsWith("Import ", StringComparison.Ordinal));
        Assert.DoesNotContain(importFolder.Descendants().OfType<ConnectionNode>(), c =>
            SettingsResolver.Resolve(c) is { Protocol: ProtocolKind.Rdp, Rdp.AuthenticationLevel: RdpAuthenticationLevel.NoAuth });
        // Der vorhandene Bestand wird nicht angefasst – nur der Import
        Assert.Equal(RdpAuthenticationLevel.NoAuth, store.Saved.Connections.Single(c => c.Name == "legacy-rdp").Settings.Rdp.AuthenticationLevel);
    }
}
