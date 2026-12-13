using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Services;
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
        var dialogs = new FakeDialogs();
        var store = new MemoryStore { Location = Path.Combine(_dir, name, "hostdeck.db") };
        MainViewModel? vm = null;
        var gate = new LockAwareDialogService(dialogs, () => vm?.IsLocked == true);
        vm = new MainViewModel(gate, new MemorySettings(), new NoTheme(), store);
        vm.Initialize();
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
        aliceDialogs.Choices.Clear();
        aliceDialogs.ChooseAnswer = _ => 2;                     // „Version aus der Datei übernehmen“
        Assert.True(alice.SyncTeam(write: true));
        Assert.Contains(aliceDialogs.Choices, t => t.Title.StartsWith("Changed at the same time", StringComparison.Ordinal));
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

        aliceDialogs.Choices.Clear();
        aliceDialogs.ChooseAnswer = _ => 1;                      // bewusst „meine Version speichern“
        Assert.True(alice.SyncTeam(write: true));
        Assert.Contains(aliceDialogs.Choices, t => t.Title.StartsWith("Changed at the same time", StringComparison.Ordinal));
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

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Edit_against_delete_survives_pulls_and_needs_an_explicit_choice(bool deleteLocally, bool keepMine)
    {
        WriteTeamFile();
        var (alice, dialogs) = User("alice");
        var (bob, _) = User("bob");
        var deleted = Conn(deleteLocally ? alice : bob, "sw01");
        deleted.Parent!.Remove(deleted);
        Conn(deleteLocally ? bob : alice, "sw01").Hostname = "192.0.2.101";
        Assert.True(alice.Persist());
        Assert.True(bob.Persist());
        Assert.True(bob.SyncTeam(write: true));
        var before = File.ReadAllBytes(TeamFile);

        for (var i = 0; i < 2; i++)
        {
            Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
            Assert.Contains("conflict", alice.TeamStatus);
            Assert.Equal(1, alice.TeamPendingChanges);
            Assert.Equal(!deleteLocally, alice.TeamContainer!.Descendants().Any(n => n.Name == "sw01"));
        }
        Assert.False(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Empty(dialogs.Choices);
        Assert.Equal(before, File.ReadAllBytes(TeamFile));

        Conn(alice, "sw02").Hostname = "192.0.2.102";
        Assert.True(alice.Persist());
        dialogs.ChooseAnswer = _ => keepMine ? 1 : 2;
        Assert.True(alice.SyncTeam(write: true));
        var prompt = Assert.Single(dialogs.Choices);
        Assert.Contains("Network/sw01", prompt.Message);
        Assert.Contains(deleteLocally ? "deleted locally" : "deleted in the file", prompt.Message);
        var shouldExist = deleteLocally != keepMine;
        var file = new ConfConsImporter().ImportFile(TeamFile).Tree;
        Assert.Equal(shouldExist, file.Connections.Any(c => c.Name == "sw01"));
        Assert.Equal(shouldExist, alice.TeamContainer!.Descendants().Any(c => c.Name == "sw01"));
        if (shouldExist) Assert.Equal("192.0.2.101", FileHost("sw01"));
        Assert.Equal("192.0.2.102", FileHost("sw02"));
        Assert.Equal(0, alice.TeamPendingChanges);
        Assert.True(alice.SyncTeam(write: true));
        Assert.Single(dialogs.Choices);
    }

    [Fact]
    public async Task Lock_cancel_and_default_choice_never_resolve_a_conflict()
    {
        WriteTeamFile();
        var (alice, dialogs) = User("alice");
        var (bob, _) = User("bob");
        Conn(alice, "sw01").Hostname = "192.0.2.111";
        Conn(bob, "sw01").Hostname = "192.0.2.211";
        Assert.True(alice.Persist());
        Assert.True(bob.Persist());
        Assert.True(bob.SyncTeam(write: true));
        var before = File.ReadAllBytes(TeamFile);

        try
        {
            alice.IsLocked = true;
            Assert.False(alice.SyncTeam(write: true));
            Assert.Empty(dialogs.Choices);
            alice.IsLocked = false;
            Assert.False(alice.SyncTeam(write: true)); // dialog dismissed
            Assert.Equal(0, Assert.Single(dialogs.Choices).Selected);
            dialogs.ChooseAnswer = _ => 0;
            Assert.False(alice.SyncTeam(write: true)); // decide later
            dialogs.ChooseAnswer = _ => { alice.IsLocked = true; return 2; };
            Assert.False(alice.SyncTeam(write: true)); // locked while deciding
        }
        finally { alice.IsLocked = false; }

        Assert.Equal(before, File.ReadAllBytes(TeamFile));
        Assert.Equal("192.0.2.111", Conn(alice, "sw01").Hostname);
        Assert.Equal(1, alice.TeamPendingChanges);
        dialogs.ChooseAnswer = _ => 2;
        Assert.True(await alice.SyncTeamAsync(write: true, interactive: true));
        Assert.Equal("192.0.2.211", Conn(alice, "sw01").Hostname);
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public void A_new_edit_during_the_prompt_invalidates_the_old_decision()
    {
        WriteTeamFile();
        var (alice, dialogs) = User("alice");
        var (bob, _) = User("bob");
        Conn(alice, "sw01").Hostname = "192.0.2.101";
        Conn(bob, "sw01").Hostname = "192.0.2.201";
        Assert.True(alice.Persist());
        Assert.True(bob.Persist());
        Assert.True(bob.SyncTeam(write: true));
        var before = File.ReadAllBytes(TeamFile);
        dialogs.ChooseAnswer = _ =>
        {
            Conn(alice, "sw01").Hostname = "192.0.2.102";
            alice.Persist();
            dialogs.ChooseAnswer = _ => null;
            return 1;
        };
        Assert.False(alice.SyncTeam(write: true));
        Assert.Equal(2, dialogs.Choices.Count);
        Assert.Equal(before, File.ReadAllBytes(TeamFile));
        Assert.Equal("192.0.2.102", Conn(alice, "sw01").Hostname);
    }

    [Fact]
    public async Task Editing_during_the_write_does_not_revert_the_other_users_changes_on_retry()
    {
        WriteTeamFile();
        var (alice, _, _, store) = Create();
        store.Location = Path.Combine(_dir, "alice", "hostdeck.db");
        Assert.True(await alice.ConnectTeamLibraryAsync(TeamFile, false));
        var (bob, _) = User("bob");
        Conn(bob, "sw01").Hostname = "192.0.2.201";
        Assert.True(bob.Persist());
        Assert.True(bob.SyncTeam(write: true));
        Conn(alice, "sw02").Hostname = "192.0.2.102";
        Assert.True(alice.Persist());

        // Der Backup-Callback liegt im Schreibvorgang nach Prüfung des Dateihashes.
        store.OnWriteDocument = name =>
        {
            if (!name.StartsWith("team-backup-", StringComparison.Ordinal)) return;
            store.OnWriteDocument = null;
            Conn(alice, "sw02").Hostname = "192.0.2.103";
            alice.Persist();
        };
        Assert.True(await alice.SyncTeamAsync(write: true, interactive: true));
        Assert.Equal("192.0.2.201", FileHost("sw01"));
        Assert.Equal("192.0.2.103", FileHost("sw02"));
        Assert.Equal("192.0.2.201", Conn(alice, "sw01").Hostname);
        Assert.Equal(0, alice.TeamPendingChanges);
    }
}
