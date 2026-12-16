using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Team;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

public sealed class TeamVaultSeparationTests : IDisposable
{
    private const string TeamPassword = "Test-Team-File#2026";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-team-vault-").FullName;
    private string TeamFile => Path.Combine(_dir, "Team.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<(MainViewModel Vm, Credential Login)> JoinAsync(string user)
    {
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, user, "hostdeck.db");
        dialogs.Passwords.Enqueue(TeamPassword);
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        var login = vm.SessionTree.Tree.Vault.Add(new Credential
        {
            Name = $"RADIUS-{user}", Username = $"admin-{user}", Password = $"Test-{user}-Secret!"
        });
        Assert.Single(vm.TeamContainer!.Children).Settings.CredentialId = login.Id;
        Assert.True(vm.Persist());
        Assert.Equal(0, vm.TeamPendingChanges);
        return (vm, login);
    }

    private static ConnectionNode Switch(MainViewModel vm) =>
        Assert.Single(vm.TeamContainer!.Descendants().OfType<ConnectionNode>());

    [Fact]
    public async Task Personal_folder_logins_survive_both_writers_but_stay_out_of_team_backups_and_versions()
    {
        var seed = new ConnectionTree();
        seed.Root.Add(new FolderNode("Network")).Add(new ConnectionNode("sw01")
            { Hostname = "192.0.2.1", Settings = { Protocol = ProtocolKind.Ssh2 } });
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = TeamPassword }).ExportFile(seed, TeamFile);
        var alice = await JoinAsync("alice");
        var bob = await JoinAsync("bob");

        Switch(alice.Vm).Hostname = "192.0.2.2";
        Assert.True(alice.Vm.Persist());
        Assert.True(await alice.Vm.SyncTeamAsync(write: true, interactive: false));
        var first = File.ReadAllText(TeamFile);
        Assert.True(await bob.Vm.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal("192.0.2.2", Switch(bob.Vm).Hostname);
        Switch(bob.Vm).Hostname = "192.0.2.3";
        Assert.True(bob.Vm.Persist());
        Assert.True(await bob.Vm.SyncTeamAsync(write: true, interactive: false));
        var second = File.ReadAllText(TeamFile);
        Assert.True(await alice.Vm.SyncTeamAsync(write: false, interactive: false));

        var users = new[] { alice, bob };
        foreach (var (vm, login) in users)
        {
            Assert.Equal("192.0.2.3", Switch(vm).Hostname);
            var resolved = CredentialResolver.Resolve(Switch(vm), vm.SessionTree.Tree.Vault);
            Assert.Equal(login.Id, resolved.VaultEntry?.Id);
            Assert.Equal(login.Username, resolved.Username);
            Assert.Equal(login.Password, resolved.Password);
        }

        Assert.Contains(bob.Vm.TeamBackups(), b => b.Content == first);
        // Sicherung gezielt auslösen, damit der Test nicht auf Hintergrundaufgaben warten muss.
        var backup = TeamBackup.FolderFor(TeamFile);
        Assert.True(TeamBackup.RunIfDue(TeamFile, DateTime.Now, force: true));
        Assert.Contains(second, Directory.GetFiles(Path.Combine(backup, "daily"), "*.xml").Select(File.ReadAllText));
        TeamBackup.WritePolicy(TeamFile, new TeamBackupPolicy { Enabled = true });
        var version = TeamBackup.SaveVersion(TeamFile, previous: null, DateTime.Now);
        Assert.NotNull(version);
        Assert.Equal(second, File.ReadAllText(version));

        // Auch die verschlüsselten Kennwortfelder nach dem Einlesen prüfen.
        var importer = new ConfConsImporter(new ConfConsImportOptions { MasterPassword = TeamPassword });
        foreach (var xml in new[] { first, second })
        {
            foreach (var (_, login) in users)
            {
                Assert.DoesNotContain(login.Id.ToString(), xml, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(login.Name, xml);
                Assert.DoesNotContain(login.Username, xml);
                Assert.DoesNotContain(login.Password, xml);
            }
            var tree = importer.Import(xml).Tree;
            Assert.Empty(tree.Vault.Items);
            Assert.All(tree.Root.Descendants(), node =>
            {
                Assert.Null(node.Settings.CredentialId);
                Assert.True(string.IsNullOrEmpty(node.Settings.Username));
                Assert.True(string.IsNullOrEmpty(node.Settings.Password));
            });
        }
    }
}
