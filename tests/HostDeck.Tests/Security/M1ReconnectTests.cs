using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Rdp;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-02: Nach dem Bearbeiten eines Eintrags verbindet ein offener Tab nie mit neuem Ziel + alten Zugangsdaten.</summary>
public sealed class M1ReconnectTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd02-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void HD02_reconnect_uses_target_and_credentials_of_the_current_entry()
    {
        var (vm, _, _, _) = Create();
        var oldLogin = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "old", Username = "old-admin", Password = "Old-Secret-1" });
        var newLogin = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "new", Username = "new-admin", Password = "New-Secret-2" });
        var conn = new ConnectionNode("dc") { Hostname = "192.0.2.10", Settings = { Protocol = ProtocolKind.Rdp, CredentialId = oldLogin.Id } };
        vm.SessionTree.Add(conn);
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(conn));
        var tab = vm.Workspace.ActiveTab!;

        var first = tab.Rdp!.CreatePlan(100);
        Assert.Equal(("192.0.2.10", "old-admin", "Old-Secret-1"), (first.Server, first.UserName, first.Password));

        // Eintrag bearbeiten, während der Tab offen ist: neues Ziel UND neues Login
        conn.Hostname = "192.0.2.20";
        conn.Settings.CredentialId = newLogin.Id;
        conn.Settings.Port = 3390;
        vm.Persist();

        var second = tab.Rdp.CreatePlan(100);
        Assert.Equal(("192.0.2.20", 3390, "new-admin", "New-Secret-2"), (second.Server, second.Port, second.UserName, second.Password));
        Assert.Equal("192.0.2.20:3390", tab.Endpoint);
    }

    [Fact]
    public void HD02_removed_password_is_not_reused_on_reconnect()
    {
        var (vm, _, _, _) = Create();
        var conn = new ConnectionNode("srv") { Hostname = "192.0.2.30", Settings = { Protocol = ProtocolKind.Rdp, Username = "u", Password = "Inline-Secret-3" } };
        vm.SessionTree.Add(conn);
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(conn));
        var tab = vm.Workspace.ActiveTab!;
        Assert.Equal("Inline-Secret-3", tab.Rdp!.CreatePlan(100).Password);

        conn.Hostname = "192.0.2.31";
        conn.Settings.Password = null;
        Assert.Null(tab.Rdp.CreatePlan(100).Password);
    }

    [Fact]
    public void HD02_protocol_change_blocks_reconnect_of_the_old_engine()
    {
        var (vm, _, _, _) = Create();
        var conn = new ConnectionNode("srv") { Hostname = "192.0.2.40", Settings = { Protocol = ProtocolKind.Rdp } };
        vm.SessionTree.Add(conn);
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(conn));
        var tab = vm.Workspace.ActiveTab!;
        tab.Rdp!.CreatePlan(100);

        conn.Settings.Protocol = ProtocolKind.Vnc;
        var ex = Assert.Throws<RdpPlanException>(() => tab.Rdp.CreatePlan(100));
        Assert.Contains("open the entry again", ex.Message);
        Assert.Equal(ProtocolKind.Rdp, tab.Protocol);
    }

    [Fact]
    public async Task HD02_reconnect_after_team_target_change_asks_before_sending_the_personal_login()
    {
        var team = Path.Combine(_dir, "confCons.xml");
        var t = new ConnectionTree();
        var net = new FolderNode("Network");
        net.Add(new ConnectionNode("sw01") { Hostname = "192.0.2.1", Settings = { Protocol = ProtocolKind.Rdp } });
        t.Root.Add(net);
        new ConfConsExporter().ExportFile(t, team);

        var (me, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "me", "db");
        Assert.True(await me.ConnectTeamLibraryAsync(team, false));
        var personal = me.SessionTree.Tree.Vault.Add(new Credential { Name = "RADIUS", Username = "me", Password = "Personal-Secret-4" });
        me.TeamContainer!.Children.OfType<FolderNode>().Single().Settings.CredentialId = personal.Id;
        me.Persist();

        dialogs.ConfirmAnswer = true;
        me.OpenCommand.Execute(me.SessionTree.AllItems.Single(i => i.Node.Name == "sw01"));
        var tab = me.Workspace.ActiveTab!;
        Assert.Equal("Personal-Secret-4", tab.Rdp!.CreatePlan(100).Password);

        // Kollege biegt das Ziel um, während mein Tab offen ist
        var (other, _, _, otherStore) = Create();
        otherStore.Location = Path.Combine(_dir, "other", "db");
        Assert.True(await other.ConnectTeamLibraryAsync(team, false));
        ((ConnectionNode)other.TeamContainer!.Descendants().Single(n => n.Name == "sw01")).Hostname = "203.0.113.66";
        other.Persist();
        Assert.True(other.SyncTeam(write: true));
        Assert.True(me.SyncTeam(write: false));

        dialogs.ConfirmAnswer = false; // „Login an neues Ziel senden?“ ⇒ Nein
        dialogs.ConfirmTitles.Clear();
        var plan = tab.Rdp.CreatePlan(100);
        Assert.Contains("Library entry target changed", dialogs.ConfirmTitles);
        Assert.Equal("203.0.113.66", plan.Server);
        Assert.NotEqual("Personal-Secret-4", plan.Password);
    }
}
