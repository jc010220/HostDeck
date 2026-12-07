using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Presentation;

public sealed class UndoDiscardTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-undo-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Undo_restores_deleted_and_renamed_entries_step_by_step()
    {
        var (vm, dialogs, _, _) = Create();
        var a = new ConnectionNode("srv-a") { Hostname = "10.0.0.1" };
        vm.SessionTree.Add(a);
        vm.Persist();
        Assert.True(vm.CanUndo);                       // Hinzufügen ist rückgängig machbar

        a.Name = "renamed";
        vm.Persist();
        dialogs.ConfirmAnswer = true;
        vm.SessionTree.Tree.Root.Remove(a);
        vm.SessionTree.Load(vm.SessionTree.Tree);
        vm.Persist();
        Assert.DoesNotContain(vm.SessionTree.Tree.Connections, c => c.Id == a.Id);

        vm.UndoCommand.Execute(null);                  // Löschen zurück
        Assert.Equal("renamed", vm.SessionTree.Tree.Connections.Single(c => c.Id == a.Id).Name);
        vm.UndoCommand.Execute(null);                  // Umbenennen zurück
        Assert.Equal("srv-a", vm.SessionTree.Tree.Connections.Single(c => c.Id == a.Id).Name);
        vm.UndoCommand.Execute(null);                  // Hinzufügen zurück
        Assert.Empty(vm.SessionTree.Tree.Connections);
        Assert.False(vm.CanUndo);

        vm.RedoCommand.Execute(null);                  // Hinzufügen wieder da
        Assert.Equal("srv-a", vm.SessionTree.Tree.Connections.Single().Name);
        vm.RedoCommand.Execute(null);
        Assert.Equal("renamed", vm.SessionTree.Tree.Connections.Single().Name);
        vm.SessionTree.Tree.Connections.Single().Name = "new change";
        vm.Persist();
        Assert.False(vm.CanRedo);                      // neue Änderung ⇒ Wiederholen verfällt
    }

    [Fact]
    public async Task Unsaved_library_changes_can_be_discarded()
    {
        var file = Path.Combine(_dir, "team.xml");
        var t = new ConnectionTree();
        t.Root.Add(new ConnectionNode("sw01") { Hostname = "10.0.0.1" });
        new ConfConsExporter().ExportFile(t, file);
        var (vm, _, _, store) = Create();
        store.Location = Path.Combine(_dir, "me", "db");
        Assert.True(await vm.ConnectTeamLibraryAsync(file, false));
        var radius = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "RADIUS", Username = "me", Password = "x" });
        var sw01 = vm.TeamContainer!.Children.OfType<ConnectionNode>().Single();
        sw01.Settings.CredentialId = radius.Id;        // persönlich – bleibt
        sw01.Hostname = "10.9.9.9";                   // Team-Änderung – wird verworfen
        vm.TeamContainer.Add(new ConnectionNode("new") { Hostname = "1.2.3.4" });
        vm.Persist();
        Assert.Equal(2, vm.TeamPendingChanges);

        Assert.True(await vm.DiscardLibraryChangesAsync(vm.Libraries.Single(), ask: false));
        Assert.Equal(0, vm.TeamPendingChanges);
        var restored = vm.TeamContainer!.Children.OfType<ConnectionNode>().Single();
        Assert.Equal("10.0.0.1", restored.Hostname);
        Assert.Equal(radius.Id, restored.Settings.CredentialId);
    }
}

public sealed class SplitViewCycleTests
{
    [Fact]
    public void Ctrl_tab_cycles_visible_sessions_in_split_view()
    {
        var ws = new WorkspaceViewModel();
        ws.SetLayout(WorkspaceLayout.TwoColumns);
        var left = ws.Open(new SessionTabViewModel(new ConnectionNode("left") { Hostname = "l" }, new CredentialVault(), isTransient: false), ws.Panes[0]);
        var right = ws.Open(new SessionTabViewModel(new ConnectionNode("right") { Hostname = "r" }, new CredentialVault(), isTransient: false), ws.Panes[1]);
        Assert.Same(right, ws.ActiveTab);
        ws.SelectNextTab();
        Assert.Same(left, ws.ActiveTab);
        ws.SelectNextTab(backwards: true);
        Assert.Same(right, ws.ActiveTab);
    }
}

public sealed class SftpFilterTests
{
    [Theory]
    [InlineData("syslog.1", "*.1", true)]
    [InlineData("syslog.1", "*.log", false)]
    [InlineData("app.log", "APP", true)]
    [InlineData("a.txt", "", true)]
    public void Name_filter_supports_text_and_wildcards(string name, string filter, bool expected) =>
        Assert.Equal(expected, SftpBrowserViewModel.NameMatches(name, filter));
}

public sealed class MultiSelectLoginTests
{
    [Fact]
    public void Login_can_be_assigned_to_several_selected_entries_at_once()
    {
        var (vm, dialogs, _, _) = MainViewModelTests.Create();
        var a = new ConnectionNode("a") { Hostname = "10.0.0.1" };
        var b = new ConnectionNode("b") { Hostname = "10.0.0.2" };
        var c = new ConnectionNode("c") { Hostname = "10.0.0.3" };
        vm.SessionTree.Add(a); vm.SessionTree.Add(b); vm.SessionTree.Add(c);
        var cred = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "AD", Username = "me", Password = "x" });

        vm.SessionTree.SelectedItem = vm.SessionTree.FindByNode(a);
        vm.SessionTree.ToggleMultiSelect(vm.SessionTree.FindByNode(c)!);   // Strg+Klick ⇒ a + c
        Assert.Equal(2, vm.SessionTree.MultiSelection.Count);

        dialogs.ChooseAnswer = options => options.ToList().FindIndex(o => o.StartsWith("AD"));
        vm.AssignLoginToSelectionCommand.Execute(null);
        Assert.Equal(cred.Id, a.Settings.CredentialId);
        Assert.Equal(cred.Id, c.Settings.CredentialId);
        Assert.Null(b.Settings.CredentialId);

        vm.SessionTree.SelectRange(vm.SessionTree.FindByNode(a)!);           // Umschalt+Klick von c bis a
        Assert.Equal(3, vm.SessionTree.MultiSelection.Count);
        dialogs.ChooseAnswer = _ => 0;                                       // „(none …)“
        vm.AssignLoginToSelectionCommand.Execute(null);
        Assert.All(new[] { a, b, c }, n => Assert.Null(n.Settings.CredentialId));
    }
}

public sealed class RdpUserSplitTests
{
    [Theory]
    [InlineData("CORP\\jc", "", "jc", "CORP")]
    [InlineData("CORP\\jc", "CORP", "jc", "CORP")]
    [InlineData("jc@corp.local", "CORP", "jc@corp.local", "")]
    [InlineData("jc", "CORP", "jc", "CORP")]
    public void Domain_in_username_is_not_doubled(string user, string domain, string expectedUser, string expectedDomain) =>
        Assert.Equal((expectedUser, expectedDomain), HostDeck.Protocols.Rdp.RdpPlanBuilder.SplitUser(user, domain));
}

public sealed class SshPasswordPromptTests
{
    [Theory]
    [InlineData("Password:", true)]
    [InlineData("Passwort:", true)]
    [InlineData("Kennwort für jc:", true)]
    [InlineData("Verification code:", false)]
    public void Localized_password_prompts_are_recognized(string prompt, bool expected) =>
        Assert.Equal(expected, HostDeck.Protocols.Ssh.SshConnectionFactory.IsPasswordPrompt(prompt));

    [Fact]
    public void Quick_connect_with_ssh_uses_the_ssh1_tree_entry_and_its_vault_login()
    {
        var (vm, _, _, _) = MainViewModelTests.Create();
        var cred = vm.SessionTree.Tree.Vault.Add(new Credential { Name = "AD", Username = "me", Password = "pw" });
        var folder = new FolderNode("Linux") { Settings = { CredentialId = cred.Id } };
        var conn = new ConnectionNode("soyuz") { Hostname = "10.0.0.5", Settings = { Protocol = ProtocolKind.Ssh1 } };
        folder.Add(conn);
        vm.SessionTree.Add(folder);
        vm.QuickConnectProtocol = vm.QuickConnectProtocols.Single(p => p.Value == ProtocolKind.Ssh2);
        vm.QuickConnectText = "soyuz";
        vm.QuickConnectCommand.Execute(null);
        Assert.Same(conn, vm.Workspace.ActiveTab!.Connection);
        Assert.Equal("pw", vm.Workspace.ActiveTab.Credentials.Password);
    }
}

public sealed class BulkEditTests
{
    [Fact]
    public void Properties_of_several_selected_connections_change_together_but_only_touched_fields()
    {
        var (vm, dialogs, _, _) = MainViewModelTests.Create();
        var a = new ConnectionNode("a") { Hostname = "10.0.0.1", Settings = { Protocol = ProtocolKind.Rdp, Description = "A", Rdp = { ResolutionMode = RdpResolutionMode.Fixed } } };
        var b = new ConnectionNode("b") { Hostname = "10.0.0.2", Settings = { Protocol = ProtocolKind.Rdp, Description = "B", Rdp = { ResolutionMode = RdpResolutionMode.FitToWindow } } };
        var c = new ConnectionNode("c") { Hostname = "10.0.0.3", Settings = { Protocol = ProtocolKind.Rdp, Description = "C", Rdp = { RedirectClipboard = false } } };
        vm.SessionTree.Add(a); vm.SessionTree.Add(b); vm.SessionTree.Add(c);

        vm.SessionTree.SelectedItem = vm.SessionTree.FindByNode(a);
        vm.SessionTree.SelectRange(vm.SessionTree.FindByNode(c)!);
        Assert.Equal(3, vm.SessionTree.MultiSelection.Count);

        var calls = 0;
        dialogs.EditAnswer = e =>
        {
            calls++;
            Assert.True(e.IsBulk);
            e.Resolution = e.ResolutionOptions[0];            // „(inherited …)“
            return e.Apply() is null;
        };
        vm.EditItemCommand.Execute(vm.SessionTree.FindByNode(b));
        Assert.Equal(1, calls);

        foreach (var n in new[] { a, b, c }) Assert.Null(n.Settings.Rdp.ResolutionMode);
        Assert.Equal(["A", "B", "C"], new[] { a, b, c }.Select(n => n.Settings.Description));   // nicht angefasst ⇒ bleibt
        Assert.Equal(["a", "b", "c"], new[] { a, b, c }.Select(n => n.Name));
        Assert.Equal("10.0.0.2", b.Hostname);
        Assert.False(c.Settings.Rdp.RedirectClipboard);
    }
}

public sealed class BulkEditCheckboxTests
{
    [Fact]
    public void A_ticked_option_is_effective_for_every_selected_connection_whatever_its_folder_passes_on()
    {
        var (vm, dialogs, _, _) = MainViewModelTests.Create();
        var on = new FolderNode("clipboard on") { Settings = { Rdp = { RedirectClipboard = true } } };
        var off = new FolderNode("clipboard off") { Settings = { Rdp = { RedirectClipboard = false } } };
        var a = new ConnectionNode("a") { Hostname = "10.0.0.1", Settings = { Protocol = ProtocolKind.Rdp, Rdp = { RedirectClipboard = false } } };
        var b = new ConnectionNode("b") { Hostname = "10.0.0.2", Settings = { Protocol = ProtocolKind.Rdp } };
        on.Add(a); off.Add(b);
        vm.SessionTree.Add(on); vm.SessionTree.Add(off);

        vm.SessionTree.SelectedItem = vm.SessionTree.FindByNode(a);
        vm.SessionTree.ToggleMultiSelect(vm.SessionTree.FindByNode(b)!);
        dialogs.EditAnswer = e => { e.IsRedirectClipboard = true; return e.Apply() is null; };
        vm.EditItemCommand.Execute(vm.SessionTree.FindByNode(a));

        Assert.True(HostDeck.Core.Inheritance.SettingsResolver.Resolve(a).Rdp.RedirectClipboard);
        Assert.True(HostDeck.Core.Inheritance.SettingsResolver.Resolve(b).Rdp.RedirectClipboard);   // früher: geerbtes „aus“
    }
}
