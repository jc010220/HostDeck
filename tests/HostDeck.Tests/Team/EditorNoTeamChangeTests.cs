using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>
/// Eigenschaften eines Team-Eintrags öffnen und nur Persönliches ändern (Vault-Login) – oder gar nichts – darf keine
/// Team-Änderung sein. mRemoteNG-Dateien enthalten ausdrücklich leere Felder (z. B. Username="" mit InheritUsername="False");
/// der Dialog machte daraus „leer = erben“ und damit eine Änderung (bei tieferen Ordnern sogar der Vererbung für alle).
/// </summary>
public sealed class EditorNoTeamChangeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-editor-team-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<(MainViewModel Vm, FakeDialogs Dialogs)> JoinAsync()
    {
        // Originaldatei aus den mRemoteNG-Tests (Fixtures/SOURCE.md), Standard-Masterpasswort
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "confCons_v2_6.xml"), TeamFile);
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "alice", "hostdeck.db");
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        Assert.Equal(0, vm.TeamPendingChanges);
        return (vm, dialogs);
    }

    private static List<TreeItemViewModel> TeamItems(MainViewModel vm) =>
        vm.SessionTree.AllItems.Where(i => vm.TeamContainer!.Descendants().Contains(i.Node)).ToList();

    [Fact]
    public async Task Assigning_a_vault_login_to_a_team_folder_in_the_dialog_is_no_team_change()
    {
        var (vm, dialogs) = await JoinAsync();
        var login = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "RADIUS-alice", Username = "alice", Password = "Test-Secret-1!" });
        var folders = TeamItems(vm).Where(i => i.Node is FolderNode).ToList();
        Assert.NotEmpty(folders);
        var before = File.ReadAllBytes(TeamFile);

        foreach (var folder in folders)
        {
            var fingerprint = TreeMerge.Fingerprint(folder.Node);
            dialogs.EditAnswer = e =>
            {
                e.Credential = e.CredentialOptions.Single(o => o.Id == login.Id);
                return e.Apply() is null;
            };
            vm.EditItemCommand.Execute(folder);
            Assert.Equal(login.Id, folder.Node.Settings.CredentialId);
            Assert.Equal(fingerprint, TreeMerge.Fingerprint(folder.Node));
        }
        Assert.Equal(0, vm.TeamPendingChanges);

        Assert.True(await vm.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));                           // Datei unverändert
        Assert.All(folders, f => Assert.Equal(login.Id, f.Node.Settings.CredentialId)); // Zuordnung bleibt
    }

    [Fact]
    public async Task Opening_and_saving_any_team_entry_unchanged_is_no_team_change()
    {
        var (vm, dialogs) = await JoinAsync();
        dialogs.EditAnswer = e => e.Apply() is null;
        foreach (var item in TeamItems(vm))
        {
            var fingerprint = TreeMerge.Fingerprint(item.Node);
            vm.EditItemCommand.Execute(item);
            Assert.True(fingerprint == TreeMerge.Fingerprint(item.Node), $"“{item.Node.Name}” changed by OK without edits");
        }
        Assert.Equal(0, vm.TeamPendingChanges);
    }

    [Fact]
    public void Explicitly_empty_fields_stay_explicitly_empty_and_inherited_ones_stay_inherited()
    {
        var tree = new ConnectionTree();
        var parent = tree.Root.Add(new FolderNode("parent") { Settings = { Username = "team-user", Domain = "CORP", Description = "p" } });
        var folder = parent.Add(new FolderNode("child") { Settings = { Username = "", Domain = "", Description = "" } });
        var inherited = parent.Add(new FolderNode("inherits"));

        Assert.Null(new ConnectionEditorViewModel(folder, tree.Vault).Apply());
        Assert.Equal(("", "", ""), (folder.Settings.Username, folder.Settings.Domain, folder.Settings.Description)); // nicht erben
        Assert.Null(new ConnectionEditorViewModel(inherited, tree.Vault).Apply());
        Assert.Equal((null, null, null), (inherited.Settings.Username, inherited.Settings.Domain, inherited.Settings.Description));

        var edit = new ConnectionEditorViewModel(folder, tree.Vault) { Username = "  bob " };
        Assert.Null(edit.Apply());
        Assert.Equal("bob", folder.Settings.Username);                               // echte Änderung wird übernommen
        var cleared = new ConnectionEditorViewModel(folder, tree.Vault) { Username = "" };
        Assert.Null(cleared.Apply());
        Assert.Null(folder.Settings.Username);                                       // geleert ⇒ erben (wie bisher)
    }
}
