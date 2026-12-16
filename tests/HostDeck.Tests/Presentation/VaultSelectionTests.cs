using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Vault-Eintrag bei einer Verbindung gewählt ⇒ eigene (ohnehin wirkungslose) Login-Felder werden entfernt – außer in Team-Bibliotheken.</summary>
public sealed class VaultSelectionTests
{
    private static (ConnectionTree Tree, ConnectionNode Conn, Credential Vault) Setup()
    {
        var tree = new ConnectionTree();
        var vault = tree.Vault.Add(new Credential { Name = "admin", Username = "vault-user", Password = "synthetic-vault" });
        var folder = new FolderNode("f");
        var conn = new ConnectionNode("srv") { Hostname = "192.0.2.1", Settings = { Username = "root", Domain = "corp", Password = "synthetic-own" } };
        folder.Add(conn);
        tree.Root.Add(folder);
        return (tree, conn, vault);
    }

    private static CredentialOption Option(ConnectionEditorViewModel e, Guid? id) => e.CredentialOptions.Single(o => o.Id == id);

    [Fact]
    public void Choosing_a_vault_entry_removes_the_own_username_domain_and_password()
    {
        var (tree, conn, vault) = Setup();
        var e = new ConnectionEditorViewModel(conn, tree.Vault);

        e.Credential = Option(e, vault.Id);
        Assert.Equal(("", ""), (e.Username, e.Domain));
        Assert.True(e.InheritPassword);
        Assert.True(e.HasCredentialNotice);
        Assert.Contains("removed", e.CredentialNotice);

        Assert.Null(e.Apply());
        Assert.Equal(vault.Id, conn.Settings.CredentialId);
        Assert.Null(conn.Settings.Username);
        Assert.Null(conn.Settings.Domain);
        Assert.Null(conn.Settings.Password);                                  // kein altes Passwort bleibt liegen
        var resolved = CredentialResolver.Resolve(conn, tree.Vault);
        Assert.Equal(("vault-user", "synthetic-vault"), (resolved.Username, resolved.Password));
    }

    [Fact]
    public void Switching_back_to_none_before_saving_restores_the_own_fields()
    {
        var (tree, conn, vault) = Setup();
        var e = new ConnectionEditorViewModel(conn, tree.Vault);
        e.Credential = Option(e, vault.Id);
        e.Credential = Option(e, null);

        Assert.Equal(("root", "corp"), (e.Username, e.Domain));
        Assert.False(e.InheritPassword);
        Assert.False(e.HasCredentialNotice);
        Assert.Null(e.Apply());
        Assert.Equal(("root", "corp", "synthetic-own"), (conn.Settings.Username, conn.Settings.Domain, conn.Settings.Password));
        Assert.Null(conn.Settings.CredentialId);
    }

    [Fact]
    public void In_a_shared_library_the_fields_of_the_team_are_kept()
    {
        var (tree, conn, vault) = Setup();
        var e = new ConnectionEditorViewModel(conn, tree.Vault) { IsSharedLibraryEntry = true };

        e.Credential = Option(e, vault.Id);
        Assert.Equal(("root", "corp"), (e.Username, e.Domain));
        Assert.Contains("stay for the others", e.CredentialNotice);
        Assert.Null(e.Apply());
        Assert.Equal(("root", "synthetic-own"), (conn.Settings.Username, conn.Settings.Password));
        Assert.Equal(vault.Id, conn.Settings.CredentialId);
    }

    [Fact]
    public void Without_own_fields_nothing_is_removed_and_no_notice_is_shown()
    {
        var (tree, _, vault) = Setup();
        var plain = new ConnectionNode("plain") { Hostname = "192.0.2.2" };
        tree.Root.Add(plain);
        var e = new ConnectionEditorViewModel(plain, tree.Vault);
        e.Credential = Option(e, vault.Id);
        Assert.False(e.HasCredentialNotice);
    }

    [Fact]
    public void Bulk_edit_does_not_carry_the_automatic_clearing_over_to_a_team_entry()
    {
        var (tree, personal, vault) = Setup();
        var team = new ConnectionNode("team-srv") { Hostname = "192.0.2.3", Settings = { Username = "shared", Password = "synthetic-team" } };
        tree.Root.Add(team);

        var source = new ConnectionEditorViewModel(personal, tree.Vault) { BulkCount = 2 };
        source.Credential = Option(source, vault.Id);
        Assert.Null(source.Apply());

        var target = new ConnectionEditorViewModel(team, tree.Vault) { IsSharedLibraryEntry = true };
        source.CopyChangesTo(target);
        Assert.Null(target.Apply());
        Assert.Equal(vault.Id, team.Settings.CredentialId);
        Assert.Equal(("shared", "synthetic-team"), (team.Settings.Username, team.Settings.Password)); // Team-Login bleibt

        var other = new ConnectionNode("other") { Hostname = "192.0.2.4", Settings = { Username = "old", Password = "synthetic-old" } };
        tree.Root.Add(other);
        var personalTarget = new ConnectionEditorViewModel(other, tree.Vault);
        source.CopyChangesTo(personalTarget);
        Assert.Null(personalTarget.Apply());
        Assert.Equal(vault.Id, other.Settings.CredentialId);
        Assert.Null(other.Settings.Username);                                 // eigener Eintrag: wird ebenfalls bereinigt
        Assert.Null(other.Settings.Password);
    }

    [Fact]
    public async Task Editing_a_team_entry_in_the_app_keeps_the_shared_login_in_the_library_file()
    {
        var dir = Directory.CreateTempSubdirectory("hostdeck-vaultsel-").FullName;
        try
        {
            var file = Path.Combine(dir, "confCons.xml");
            var shared = new ConnectionTree();
            shared.Root.Add(new ConnectionNode("dc01") { Hostname = "192.0.2.1", Settings = { Username = "shared", Password = "synthetic-team" } });
            new HostDeck.Import.MRemoteNG.ConfConsExporter().ExportFile(shared, file);

            var (vm, dialogs, _, store) = MainViewModelTests.Create();
            store.Location = Path.Combine(dir, "alice", "hostdeck.db");
            Assert.True(await vm.ConnectTeamLibraryAsync(file, false));
            var mine = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "mine", Username = "me", Password = "synthetic-me" });

            ConnectionEditorViewModel? seen = null;
            dialogs.EditAnswer = e => { seen = e; e.Credential = e.CredentialOptions.Single(o => o.Id == mine.Id); return e.Apply() is null; };
            vm.EditItemCommand.Execute(vm.SessionTree.AllItems.Single(i => i.Node.Name == "dc01"));
            Assert.True(seen!.IsSharedLibraryEntry);

            Assert.True(await vm.SyncTeamAsync(write: true, interactive: false));
            var node = new HostDeck.Import.MRemoteNG.ConfConsImporter().ImportFile(file).Tree.Connections.Single();
            Assert.Equal(("shared", "synthetic-team"), (node.Settings.Username, node.Settings.Password));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
