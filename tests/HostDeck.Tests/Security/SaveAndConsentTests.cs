using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

public sealed class SaveAndConsentTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("hostdeck-save-review-");
    public void Dispose() { try { _dir.Delete(true); } catch (IOException) { } }

    private string Library()
    {
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("one") { Hostname = "a.invalid" });
        var file = Path.Combine(_dir.FullName, "Team.xml");
        new ConfConsExporter().ExportFile(tree, file);
        return file;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_failure_restores_the_tree_and_vault_and_reports_failure(bool empty)
    {
        var (vm, dialogs, _, store) = Create();
        if (!empty)
        {
            vm.SessionTree.Add(new ConnectionNode("original"));
            vm.SessionTree.Tree.Vault.Add(new Credential { Name = "local" });
        }
        var original = vm.SessionTree.Tree;
        store.LastSavedCount = 100;
        store.BackupFailure = new IOException("backup unavailable");
        Assert.False(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));
        Assert.Contains(dialogs.Errors, m => m.Contains("backup unavailable"));
        Assert.Same(original, vm.SessionTree.Tree);
        Assert.Equal(empty ? 0 : 1, original.Root.Children.Count);
        Assert.Equal(empty ? 0 : 1, original.Vault.Count);
        Assert.Null(vm.Settings.LastImportPath);
        Assert.Contains("Import failed", vm.StatusText);
    }

    [Fact]
    public async Task A_quick_connection_stays_transient_until_saved_to_a_writable_folder()
    {
        var (vm, _, _, store) = Create();
        store.Location = Path.Combine(_dir.FullName, "local.hdk");
        Assert.True(await vm.ConnectTeamLibraryAsync(Library(), true));
        vm.SessionTree.SelectedItem = vm.SessionTree.FindByNode(vm.TeamContainer!);
        vm.QuickConnectText = "rdp test.invalid";
        vm.QuickConnectCommand.Execute(null);
        var tab = vm.Workspace.ActiveTab!;
        tab.RequestSaveCommand.Execute(null);
        Assert.True(tab.IsTransient);
        Assert.Null(tab.Connection.Parent);
        Assert.True(await vm.SyncTeamAsync(false, false));
        vm.SessionTree.ClearSelection();
        tab.RequestSaveCommand.Execute(null);
        Assert.False(tab.IsTransient);
        Assert.Same(vm.SessionTree.Tree.Root, tab.Connection.Parent);
    }

    [Fact]
    public void A_failed_save_keeps_the_quick_connection_available_for_retry()
    {
        var (vm, _, _, store) = Create();
        vm.QuickConnectText = "rdp test.invalid";
        vm.QuickConnectCommand.Execute(null);
        var tab = vm.Workspace.ActiveTab!;
        store.LastSavedCount = 100;
        store.BackupFailure = new IOException("backup unavailable");
        tab.RequestSaveCommand.Execute(null);
        Assert.True(tab.IsTransient);
        Assert.Null(tab.Connection.Parent);
        Assert.Empty(vm.SessionTree.AllItems);
        store.BackupFailure = null;
        tab.RequestSaveCommand.Execute(null);
        Assert.False(tab.IsTransient);
        Assert.Single(vm.SessionTree.AllItems);
    }

    [Fact]
    public async Task Shared_snippet_approval_for_one_session_never_approves_broadcasts()
    {
        var file = Library();
        var (author, _, _, sa) = Create();
        var (vm, dialogs, _, sb) = Create();
        sa.Location = Path.Combine(_dir.FullName, "a", "local.hdk");
        sb.Location = Path.Combine(_dir.FullName, "b", "local.hdk");
        Assert.True(await author.ConnectTeamLibraryAsync(file, false));
        Assert.True(await vm.ConnectTeamLibraryAsync(file, false));
        author.Snippets.Add("Test", "date", team: true);
        await author.SyncTeamSnippetsAsync();
        await vm.SyncTeamSnippetsAsync();
        var snippet = vm.Snippets.Items.Single(s => s.Name == "Test");
        dialogs.ConfirmAnswer = true;
        dialogs.ConfirmMessages.Clear();
        vm.Snippets.Run(snippet);
        vm.Snippets.Run(snippet);
        Assert.Single(dialogs.ConfirmMessages);
        vm.IsMultiExecutionEnabled = true;
        vm.Snippets.Run(snippet);
        vm.Snippets.Run(snippet);
        Assert.Equal(3, dialogs.ConfirmMessages.Count);
        Assert.Contains("Multi-exec recipients (0)", dialogs.ConfirmMessages.Last());
    }
}
