using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Rdp;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

public sealed class RdpTargetBindingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-rdp-target-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static ConnectionNode Entry() => new("server")
    {
        Hostname = "old.invalid",
        Settings = { Protocol = ProtocolKind.Rdp }
    };

    private static SessionTabViewModel Open(MainViewModel vm, ConnectionNode entry)
    {
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(entry));
        return vm.Workspace.ActiveTab!;
    }

    [Fact]
    public void Delayed_first_plan_uses_the_current_entry_and_inherited_login()
    {
        var (vm, _, _, _) = Create();
        var vault = vm.SessionTree.Tree.Vault;
        var first = vault.Add(new Credential { Name = "old", Username = "first", Password = "first-test" });
        var second = vault.Add(new Credential { Name = "new", Username = "second", Password = "second-test" });
        var folder = new FolderNode("Lab") { Settings = { CredentialId = first.Id } };
        var node = folder.Add(Entry());
        vm.SessionTree.Add(folder);
        var tab = Open(vm, node);

        node.Hostname = "new.invalid";
        folder.Settings.Port = 3390;
        folder.Settings.CredentialId = second.Id;
        Assert.True(vm.Persist());

        var plan = tab.Rdp!.CreatePlan(100);
        Assert.Equal(("new.invalid", 3390, "second", "second-test"), (plan.Server, plan.Port, plan.UserName, plan.Password));
    }

    [Fact]
    public void Replacing_the_tree_uses_its_own_vault_even_if_ids_are_unchanged()
    {
        var (vm, _, _, _) = Create();
        var login = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "old", Password = "first-test" });
        var node = Entry();
        node.Settings.CredentialId = login.Id;
        vm.SessionTree.Add(node);
        var tab = Open(vm, node);
        Assert.Equal("first-test", tab.Rdp!.CreatePlan(100).Password);

        var replacement = new ConnectionTree();
        replacement.Vault.Add(new Credential { Id = login.Id, Name = "new", Password = "second-test" });
        var current = replacement.Root.Add(new ConnectionNode("current", node.Id)
            { Hostname = "new.invalid", Settings = { Protocol = ProtocolKind.Rdp, CredentialId = login.Id } });
        vm.SessionTree.Load(replacement);

        var plan = tab.Rdp.CreatePlan(100);
        Assert.Same(current, tab.Connection);
        Assert.Equal(("new.invalid", "second-test"), (plan.Server, plan.Password));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deleted_or_retyped_entry_blocks_the_first_plan_and_both_duplicate_commands(bool delete)
    {
        var (vm, _, _, _) = Create();
        var node = Entry();
        vm.SessionTree.Add(node);
        var tab = Open(vm, node);
        if (delete) node.Parent!.Remove(node);
        else node.Settings.Protocol = ProtocolKind.Vnc;

        Assert.Throws<RdpPlanException>(() => tab.Rdp!.CreatePlan(100));
        tab.RequestDuplicateCommand.Execute(null);
        tab.RequestDuplicateSplitCommand.Execute(null);
        Assert.Equal(1, vm.Workspace.TabCount);
        Assert.Equal(WorkspaceLayout.Single, vm.Workspace.Layout);
    }

    [Fact]
    public void A_target_changed_during_confirmation_requires_a_fresh_attempt()
    {
        var node = Entry();
        var vault = new CredentialVault();
        var tab = new SessionTabViewModel(node, vault, false, live =>
        {
            live.Hostname = "changed.invalid";
            return vault;
        });
        Assert.Throws<RdpPlanException>(() => new RdpSessionViewModel(tab).CreatePlan(100));
    }

    [Fact]
    public async Task Enabling_a_gateway_before_the_first_plan_requires_new_consent()
    {
        var path = Path.Combine(_dir, "Team.xml");
        var seed = new ConnectionTree();
        seed.Root.Add(Entry());
        new ConfConsExporter().ExportFile(seed, path);
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "local", "db");
        Assert.True(await vm.ConnectTeamLibraryAsync(path, false));
        var login = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "Personal", Username = "tester", Password = "local-test" });
        var node = Assert.Single(vm.SessionTree.Tree.Connections);
        node.Settings.CredentialId = login.Id;
        dialogs.ConfirmAnswer = true;
        var tab = Open(vm, node);

        node.Settings.Rdp.Gateway.Usage = RdGatewayUsage.Always;
        node.Settings.Rdp.Gateway.Hostname = "gateway.invalid";
        dialogs.ConfirmAnswer = false;
        dialogs.ConfirmTitles.Clear();
        var plan = tab.Rdp!.CreatePlan(100);
        Assert.Equal("Library entry target changed", Assert.Single(dialogs.ConfirmTitles));
        Assert.Contains(plan.Properties, p => p.Name == "GatewayHostname" && Equals(p.Value, "gateway.invalid"));
        Assert.Null(plan.Password);
    }

    [Theory]
    [InlineData(TabAction.Duplicate)]
    [InlineData(TabAction.DuplicateSplit)]
    public async Task Duplicate_after_a_team_pull_resolves_the_live_target_and_asks_once(TabAction action)
    {
        var path = Path.Combine(_dir, "Team.xml");
        var seed = new ConnectionTree();
        seed.Root.Add(new FolderNode("Lab")).Add(Entry());
        new ConfConsExporter().ExportFile(seed, path);
        var (vm, dialogs, _, store) = Create();
        var (other, _, _, otherStore) = Create();
        store.Location = Path.Combine(_dir, "local", "db");
        otherStore.Location = Path.Combine(_dir, "other", "db");
        Assert.True(await vm.ConnectTeamLibraryAsync(path, false));
        Assert.True(await other.ConnectTeamLibraryAsync(path, false));
        var login = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "Personal", Username = "tester", Password = "local-test" });
        Assert.Single(vm.TeamContainer!.Children).Settings.CredentialId = login.Id;
        Assert.True(vm.Persist());
        dialogs.ConfirmAnswer = true;
        var original = Open(vm, Assert.Single(vm.SessionTree.Tree.Connections));
        Assert.Equal("local-test", original.Rdp!.CreatePlan(100).Password);

        var edited = Assert.Single(other.SessionTree.Tree.Connections);
        edited.Hostname = "new.invalid";
        edited.Settings.Port = 3390;
        Assert.True(other.Persist());
        Assert.True(await other.SyncTeamAsync(write: true, interactive: true));
        Assert.True(await vm.SyncTeamAsync(write: false, interactive: false));

        dialogs.ConfirmTitles.Clear();
        dialogs.ConfirmAnswer = false;
        if (action == TabAction.Duplicate) original.RequestDuplicateCommand.Execute(null);
        else original.RequestDuplicateSplitCommand.Execute(null);
        var copy = Assert.Single(vm.Workspace.AllTabs, t => t != original);
        Assert.Same(Assert.Single(vm.SessionTree.Tree.Connections), copy.Connection);
        var plan = copy.Rdp!.CreatePlan(100);
        Assert.Equal("Library entry target changed", Assert.Single(dialogs.ConfirmTitles));
        Assert.Equal(("new.invalid", 3390), (plan.Server, plan.Port));
        Assert.Null(plan.Password);

        dialogs.ConfirmAnswer = true;
        Assert.Equal("local-test", copy.Rdp.CreatePlan(100).Password);
        Assert.Equal(2, dialogs.ConfirmTitles.Count);
    }
}
