using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-03: SFTP-Leiste folgt dem Tabwechsel auch innerhalb desselben Bereichs.</summary>
public sealed class M1SftpBindingTests
{
    [Fact]
    public void HD03_switching_tabs_in_the_same_pane_raises_ActiveTab()
    {
        var ws = new WorkspaceViewModel();
        var a = ws.Open(new SessionTabViewModel(new ConnectionNode("a") { Hostname = "192.0.2.1" }, new CredentialVault(), false));
        var b = ws.Open(new SessionTabViewModel(new ConnectionNode("b") { Hostname = "192.0.2.2" }, new CredentialVault(), false));
        var raised = 0;
        ws.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WorkspaceViewModel.ActiveTab)) raised++; };

        ws.ActivePane.SelectedTab = a;
        Assert.Equal(1, raised);
        Assert.Same(a, ws.ActiveTab);

        ws.SetLayout(WorkspaceLayout.TwoColumns);
        raised = 0;
        ws.Panes[1].SelectedTab = null;                 // inaktiver Bereich ⇒ kein Wechsel des aktiven Tabs
        Assert.Equal(0, raised);
        ws.ActivePane.SelectedTab = b;
        Assert.Equal(1, raised);
    }

    [Fact]
    public void HD03_sftp_sidebar_follows_the_selected_terminal_tab_in_the_same_pane()
    {
        var (vm, _, _, _) = Create();
        ConnectionNode Ssh(string name, string host)
        {
            // Port 9 auf TEST-NET: wird nie erreicht; nur die Bindung wird geprüft
            var c = new ConnectionNode(name) { Hostname = host, Settings = { Protocol = ProtocolKind.Ssh2, Port = 9, Username = "u" } };
            vm.SessionTree.Add(c);
            return c;
        }
        var one = Ssh("one", "192.0.2.11");
        var two = Ssh("two", "192.0.2.12");
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(one));
        var tabOne = vm.Workspace.ActiveTab!;
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(two));
        var tabTwo = vm.Workspace.ActiveTab!;
        Assert.Same(tabTwo.Terminal, vm.SftpSource);

        vm.Workspace.ActivePane.SelectedTab = tabOne;   // Klick auf den ersten Tab im selben Bereich
        Assert.Same(tabOne.Terminal, vm.SftpSource);

        foreach (var t in vm.AllTabs.ToList()) t.CancelConnect();
    }
}
