using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>Favoriten in Team-Bibliotheken sind persönlich: keine Team-Änderung, nicht in der Datei, bleiben beim Abgleich.</summary>
public sealed class PersonalFavoriteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-fav-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void WriteTeamFile(bool? fileFavorite = false)
    {
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("srv1") { Hostname = "192.0.2.1", Settings = { Favorite = fileFavorite } });
        tree.Root.Add(new ConnectionNode("srv2") { Hostname = "192.0.2.2", Settings = { Favorite = false } });
        new ConfConsExporter().ExportFile(tree, TeamFile);
    }

    private async Task<(MainViewModel Vm, FakeDialogs Dialogs)> UserAsync(string name, bool readOnly = false)
    {
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, name, "hostdeck.db");
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, readOnly));
        return (vm, dialogs);
    }

    private static ConnectionNode Conn(MainViewModel vm, string name) =>
        vm.TeamContainer!.Descendants().OfType<ConnectionNode>().Single(c => c.Name == name);

    private ConnectionNode FileConn(string name) =>
        new ConfConsImporter().ImportFile(TeamFile).Tree.Connections.Single(c => c.Name == name);

    private static void Favorite(MainViewModel vm, string name, bool value)
    {
        Conn(vm, name).Settings.Favorite = value;
        vm.Persist();
    }

    [Fact]
    public async Task A_favorite_is_no_team_change_and_stays_only_with_the_user_who_set_it()
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        var (bob, _) = await UserAsync("bob");
        var before = File.ReadAllBytes(TeamFile);

        Favorite(alice, "srv1", true);
        Assert.Equal(0, alice.TeamPendingChanges);                       // nichts zu speichern

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));              // Datei unverändert
        Assert.True(Conn(alice, "srv1").Settings.Favorite);             // Alice behält ihren Favoriten

        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Assert.NotEqual(true, Conn(bob, "srv1").Settings.Favorite);     // Bob sieht ihn nicht
    }

    [Fact]
    public async Task Saving_other_changes_writes_the_file_favorite_and_keeps_the_own_one()
    {
        WriteTeamFile(fileFavorite: true);                                // z. B. von einem mRemoteNG-Kollegen gesetzt
        var (alice, _) = await UserAsync("alice");
        Assert.True(Conn(alice, "srv1").Settings.Favorite);              // anfangs wie in der Datei

        Favorite(alice, "srv1", false);                                  // Alice will ihn nicht als Favoriten
        Favorite(alice, "srv2", true);
        Conn(alice, "srv2").Hostname = "192.0.2.20";                    // echte Team-Änderung
        alice.Persist();
        Assert.Equal(1, alice.TeamPendingChanges);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.True(FileConn("srv1").Settings.Favorite);                 // Datei behält ihren Favoriten
        Assert.NotEqual(true, FileConn("srv2").Settings.Favorite);       // Alices Favorit kommt nicht hinein
        Assert.Equal("192.0.2.20", FileConn("srv2").Hostname);
        Assert.False(Conn(alice, "srv1").Settings.Favorite);             // lokal bleibt alles wie von Alice gewählt
        Assert.True(Conn(alice, "srv2").Settings.Favorite);
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public async Task A_favorite_changed_in_the_file_does_not_override_the_own_choice()
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        Favorite(alice, "srv2", true);

        // Ein mRemoteNG-Kollege ändert Favoriten direkt in der Datei
        var tree = new ConfConsImporter().ImportFile(TeamFile).Tree;
        foreach (var c in tree.Connections) c.Settings.Favorite = c.Name == "srv1";
        new ConfConsExporter().ExportFile(tree, TeamFile);

        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.NotEqual(true, Conn(alice, "srv1").Settings.Favorite);
        Assert.True(Conn(alice, "srv2").Settings.Favorite);
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public async Task On_a_read_only_library_a_favorite_can_be_set_and_is_kept()
    {
        WriteTeamFile();
        var (alice, dialogs) = await UserAsync("alice", readOnly: true);
        dialogs.EditAnswer = e => { e.IsFavorite = true; return e.Apply() is null; };
        alice.EditItemCommand.Execute(alice.SessionTree.AllItems.Single(i => i.Node.Name == "srv1"));
        Assert.True(Conn(alice, "srv1").Settings.Favorite);
        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.True(Conn(alice, "srv1").Settings.Favorite);
    }

    [Fact]
    public void A_baseline_saved_by_an_older_version_shows_no_change_for_favorites()
    {
        var node = new ConnectionNode("srv") { Hostname = "h", Settings = { Favorite = false } };
        // So hat die alte Version gerechnet: Favorit in der Prüfsumme
        var legacy = typeof(TreeMerge).GetMethod("Fingerprint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [node, (bool?)false, true])!;
        var baseline = new Dictionary<Guid, BaseEntry> { [node.Id] = new(null, (string)legacy, 0) };

        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));
        node.Settings.Favorite = true;                                    // nur der Favorit ⇒ keine Team-Änderung
        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));
        node.Hostname = "other";                                          // echte Änderung wird weiter erkannt
        Assert.Equal(1, TreeMerge.CountChanges([node], baseline));

        var remote = TreeMerge.CopyWithIds(node, includePersonal: false);
        ((ConnectionNode)remote).Hostname = "h";
        remote.Settings.Favorite = false;
        var merge = TreeMerge.Merge(baseline, [node], [remote]);
        Assert.Empty(merge.Conflicts);                                    // kein Schein-Konflikt aus dem alten Stand
        Assert.Equal(1, merge.LocalChanges);
    }
}
