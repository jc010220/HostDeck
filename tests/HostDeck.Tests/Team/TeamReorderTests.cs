using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>Umsortieren im Baum ist eine Team-Änderung: wird angezeigt, gespeichert und kommt bei den anderen an.</summary>
public sealed class TeamReorderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-reorder-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void WriteTeamFile()
    {
        var tree = new ConnectionTree();
        var folder = new FolderNode("Server");
        foreach (var n in new[] { "a", "b", "c", "d" }) folder.Add(new ConnectionNode(n) { Hostname = "192.0.2.1" });
        tree.Root.Add(folder);
        tree.Root.Add(new ConnectionNode("top") { Hostname = "192.0.2.9" });
        new ConfConsExporter().ExportFile(tree, TeamFile);
    }

    private async Task<MainViewModel> UserAsync(string name)
    {
        var (vm, _, _, store) = Create();
        store.Location = Path.Combine(_dir, name, "hostdeck.db");
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        return vm;
    }

    private static TreeItemViewModel Item(MainViewModel vm, string name) =>
        vm.SessionTree.AllItems.Single(i => i.Node.Name == name && vm.TeamContainer!.Descendants().Contains(i.Node));

    private static string[] Order(MainViewModel vm) =>
        vm.TeamContainer!.Descendants().OfType<FolderNode>().Single(f => f.Name == "Server").Children.Select(c => c.Name).ToArray();

    private string[] FileOrder() =>
        new ConfConsImporter().ImportFile(TeamFile).Tree.Root.Children.OfType<FolderNode>().Single().Children.Select(c => c.Name).ToArray();

    [Fact]
    public async Task Moving_within_a_folder_is_shown_as_a_change_saved_and_received_by_others()
    {
        WriteTeamFile();
        var alice = await UserAsync("alice");
        var bob = await UserAsync("bob");
        Assert.Equal(0, alice.TeamPendingChanges);

        Assert.True(alice.SessionTree.Move(Item(alice, "d"), Item(alice, "a"), DropPosition.Before));
        Assert.Equal(["d", "a", "b", "c"], Order(alice));
        Assert.Equal(1, alice.TeamPendingChanges);                       // ein verschobener Eintrag = eine Änderung
        Assert.Contains("1 unsaved", alice.TeamStatus);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(["d", "a", "b", "c"], FileOrder());
        Assert.Equal(0, alice.TeamPendingChanges);

        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(["d", "a", "b", "c"], Order(bob));
        Assert.Equal(0, bob.TeamPendingChanges);
    }

    [Fact]
    public async Task A_local_order_is_not_reset_by_a_background_sync_and_merges_with_new_entries_from_others()
    {
        WriteTeamFile();
        var alice = await UserAsync("alice");
        var bob = await UserAsync("bob");

        // Bob legt einen neuen Eintrag hinter „b“ an und speichert
        bob.TeamContainer!.Descendants().OfType<FolderNode>().Single().Insert(2, new ConnectionNode("new") { Hostname = "192.0.2.5" });
        bob.Persist();
        Assert.True(await bob.SyncTeamAsync(write: true, interactive: false));

        // Alice sortiert um und gleicht erst im Hintergrund ab (nur lesen): ihre Reihenfolge bleibt, Bobs Eintrag kommt dazu
        Assert.True(alice.SessionTree.Move(Item(alice, "a"), Item(alice, "c"), DropPosition.After));
        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(["b", "new", "c", "a", "d"], Order(alice));
        Assert.Equal(1, alice.TeamPendingChanges);                       // noch nicht gespeichert

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(["b", "new", "c", "a", "d"], FileOrder());
    }

    [Fact]
    public async Task If_both_sides_reordered_the_same_folder_the_file_order_wins_without_a_conflict()
    {
        WriteTeamFile();
        var alice = await UserAsync("alice");
        var bob = await UserAsync("bob");

        Assert.True(bob.SessionTree.Move(Item(bob, "c"), Item(bob, "a"), DropPosition.Before));
        Assert.True(await bob.SyncTeamAsync(write: true, interactive: false));

        Assert.True(alice.SessionTree.Move(Item(alice, "d"), Item(alice, "a"), DropPosition.Before));
        Assert.True(await alice.SyncTeamAsync(write: true, interactive: true));
        Assert.Equal(["c", "a", "b", "d"], Order(alice));
        Assert.Equal(["c", "a", "b", "d"], FileOrder());
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public void One_moved_entry_counts_once_and_new_or_deleted_entries_are_not_counted_as_moved()
    {
        var folder = new FolderNode("f");
        var nodes = new[] { "a", "b", "c", "d", "e" }.Select(n => new ConnectionNode(n) { Hostname = "h" }).ToArray();
        foreach (var n in nodes) folder.Add(n);
        var baseline = TreeMerge.Snapshot([folder]);

        folder.Remove(nodes[4]);
        folder.Insert(0, nodes[4]);                                       // „e“ nach vorn
        Assert.Equal(1, TreeMerge.CountChanges([folder], baseline));
        Assert.Equal(TreeMerge.ChangeKind.Moved, TreeMerge.Changes(TreeMerge.Snapshot([folder]), baseline)[nodes[4].Id]);

        folder.Remove(nodes[4]);
        folder.Add(nodes[4]);                                             // zurück
        folder.Insert(2, new ConnectionNode("x") { Hostname = "h" });    // neu dazwischen
        folder.Remove(nodes[0]);                                          // gelöscht
        Assert.Equal(2, TreeMerge.CountChanges([folder], baseline));    // genau: 1 neu + 1 gelöscht, keine „Verschiebung“
    }

    [Fact]
    public void A_baseline_saved_by_an_older_version_shows_no_reorder_changes()
    {
        var folder = new FolderNode("f");
        foreach (var n in new[] { "a", "b", "c" }) folder.Add(new ConnectionNode(n) { Hostname = "h" });
        var old = TreeMerge.Snapshot([folder]).ToDictionary(kv => kv.Key, kv => kv.Value with { Position = null });
        var json = System.Text.Json.JsonSerializer.Serialize(old);
        Assert.DoesNotContain("\"Position\":0", json);
        var restored = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, BaseEntry>>(
            json.Replace(",\"Position\":null", ""))!;                    // so sieht der alte gespeicherte Stand aus

        Assert.Equal(0, TreeMerge.CountChanges([folder], restored));
        var c = folder.Children[2];
        folder.Remove(c);
        folder.Insert(0, c);
        Assert.Equal(0, TreeMerge.CountChanges([folder], restored));    // Reihenfolge unbekannt ⇒ keine Schein-Änderung
    }
}
