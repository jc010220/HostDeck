using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-05: Ein Hintergrund-Abgleich darf ungelöste Konflikte nicht „vergessen“.</summary>
public sealed class M1TeamConflictTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd05-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void WriteTeamFile()
    {
        var tree = new ConnectionTree();
        var net = tree.Root.Add(new FolderNode("Network"));
        net.Add(new ConnectionNode("sw01") { Hostname = "192.0.2.1", Settings = { Protocol = ProtocolKind.Ssh2 } });
        net.Add(new ConnectionNode("sw02") { Hostname = "192.0.2.2", Settings = { Protocol = ProtocolKind.Ssh2 } });
        new ConfConsExporter().ExportFile(tree, TeamFile);
    }

    private (MainViewModel Vm, FakeDialogs Dialogs) User(string name)
    {
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, name, "hostdeck.db");
        Assert.True(vm.ConnectTeamLibraryAsync(TeamFile, false).GetAwaiter().GetResult());
        return (vm, dialogs);
    }

    private static ConnectionNode Conn(MainViewModel vm, string name) =>
        vm.TeamContainer!.Descendants().OfType<ConnectionNode>().Single(c => c.Name == name);

    private string FileHost(string name) => new ConfConsImporter().ImportFile(TeamFile).Tree.Connections.Single(c => c.Name == name).Hostname;

    [Fact]
    public async Task HD05_background_pull_keeps_the_conflict_and_the_next_save_asks()
    {
        WriteTeamFile();
        var (alice, aliceDialogs) = User("alice");
        var (bob, _) = User("bob");

        Conn(alice, "sw01").Hostname = "192.0.2.101";          // Alice ändert lokal, noch nicht gespeichert
        alice.Persist();
        Conn(bob, "sw01").Hostname = "192.0.2.201";            // Bob ändert denselben Eintrag und speichert
        bob.Persist();
        Assert.True(bob.SyncTeam(write: true));

        // Hintergrund-Abgleich bei Alice (wie Dateiüberwachung/Timer): keine Rückfrage möglich
        Assert.True(await alice.SyncLibraryAsync(alice.Libraries[0], write: false, interactive: false));
        Assert.Equal("192.0.2.101", Conn(alice, "sw01").Hostname);   // Alice' Arbeit bleibt lokal erhalten
        Assert.Equal("192.0.2.201", FileHost("sw01"));               // Bobs Stand bleibt in der Datei
        Assert.Contains("conflict", alice.TeamStatus);

        // Alice speichert später etwas anderes: Der Konflikt muss erneut abgefragt werden – nicht still überschreiben
        Conn(alice, "sw02").Hostname = "192.0.2.102";
        alice.Persist();
        aliceDialogs.ConfirmTitles.Clear();
        aliceDialogs.ConfirmAnswer = false;                     // „Version aus der Datei übernehmen“
        Assert.True(alice.SyncTeam(write: true));
        Assert.Contains(aliceDialogs.ConfirmTitles, t => t.StartsWith("Changed at the same time", StringComparison.Ordinal));
        Assert.Equal("192.0.2.201", FileHost("sw01"));
        Assert.Equal("192.0.2.102", FileHost("sw02"));
        Assert.Equal("192.0.2.201", Conn(alice, "sw01").Hostname);
    }

    [Fact]
    public async Task HD05_keep_mine_after_background_pull_requires_an_explicit_decision()
    {
        WriteTeamFile();
        var (alice, aliceDialogs) = User("alice");
        var (bob, _) = User("bob");
        Conn(alice, "sw01").Hostname = "192.0.2.111";
        alice.Persist();
        Conn(bob, "sw01").Hostname = "192.0.2.211";
        bob.Persist();
        Assert.True(bob.SyncTeam(write: true));
        Assert.True(await alice.SyncLibraryAsync(alice.Libraries[0], write: false, interactive: false));

        aliceDialogs.ConfirmTitles.Clear();
        aliceDialogs.ConfirmAnswer = true;                      // bewusst „meine Version speichern“
        Assert.True(alice.SyncTeam(write: true));
        Assert.Contains(aliceDialogs.ConfirmTitles, t => t.StartsWith("Changed at the same time", StringComparison.Ordinal));
        Assert.Equal("192.0.2.111", FileHost("sw01"));
    }

    [Fact]
    public void HD05_merge_keeps_the_old_base_for_unresolved_conflicts()
    {
        var baseTree = new ConnectionTree();
        var c = baseTree.Root.Add(new ConnectionNode("x") { Hostname = "192.0.2.1" });
        var baseline = TreeMerge.Snapshot(baseTree.Root.Children);
        var mine = TreeMerge.CopyWithIds(c, includePersonal: true); ((ConnectionNode)mine).Hostname = "192.0.2.2";
        var theirs = TreeMerge.CopyWithIds(c, includePersonal: true); ((ConnectionNode)theirs).Hostname = "192.0.2.3";

        var keep = TreeMerge.Merge(baseline, [mine], [theirs]);
        Assert.Single(keep.Conflicts);
        Assert.Equal(baseline[c.Id], keep.NewBase[c.Id]);
        Assert.Single(TreeMerge.Merge(keep.NewBase, keep.Children, [theirs]).Conflicts); // bleibt ein Konflikt

        var take = TreeMerge.Merge(baseline, [mine], [theirs], MergeConflictResolution.TakeTheirs);
        Assert.Equal(TreeMerge.Fingerprint(theirs), take.NewBase[c.Id].Fingerprint);
    }
}
