using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-12: Gespeicherte Schnellverbindung wird ein normaler Tab – kein zweites Einhängen, keine Doppelungen ohne Rückfrage.</summary>
public sealed class M2QuickConnectSaveTests
{
    private static SessionTabViewModel Quick(MainViewModel vm, string text)
    {
        vm.QuickConnectText = text;
        vm.QuickConnectCommand.Execute(null);
        var tab = vm.Workspace.ActiveTab!;
        tab.CancelConnect();
        return tab;
    }

    [Fact]
    public void HD12_saved_quick_connect_is_no_longer_transient_and_cannot_be_added_twice()
    {
        var (vm, _, _, store) = Create();
        var tab = Quick(vm, "rdp://192.0.2.77");
        Assert.True(tab.IsTransient);

        tab.RequestSaveCommand.Execute(null);
        Assert.False(tab.IsTransient);
        tab.RequestSaveCommand.Execute(null);                     // zweites Speichern ⇒ nichts passiert
        Assert.Single(vm.SessionTree.AllItems, i => i.Node == tab.Connection);
        vm.Persist();
        Assert.Single(store.Saved.Connections, c => c.Hostname == "192.0.2.77");
    }

    [Fact]
    public void HD12_saved_quick_connect_is_part_of_the_restored_workspace()
    {
        var (vm, _, _, _) = Create();
        var tab = Quick(vm, "rdp://192.0.2.78");
        tab.RequestSaveCommand.Execute(null);
        vm.Shutdown();
        var last = vm.Settings.LastWorkspace!;
        Assert.Contains(tab.Connection.Id, last.Panes.SelectMany(p => p));
    }

    [Fact]
    public void HD12_saving_a_second_entry_for_the_same_target_asks_first()
    {
        var (vm, d, _, _) = Create();
        vm.SessionTree.Add(new ConnectionNode("existing") { Hostname = "192.0.2.79", Settings = { Protocol = ProtocolKind.Ssh2 } });
        vm.SessionTree.SelectedItem = null;
        var quick = Quick(vm, "ssh://admin@192.0.2.79:22");
        d.ConfirmAnswer = false;
        d.ConfirmTitles.Clear();
        quick.RequestSaveCommand.Execute(null);
        Assert.Contains("Save connection", d.ConfirmTitles);
        Assert.True(quick.IsTransient);                                 // abgelehnt ⇒ nicht gespeichert
        Assert.Single(vm.SessionTree.Tree.Connections, c => c.Hostname == "192.0.2.79");
    }
}
