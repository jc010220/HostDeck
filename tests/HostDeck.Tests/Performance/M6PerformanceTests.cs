using System.Diagnostics;
using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Performance;

/// <summary>
/// M6: timings for large synthetic libraries. Budgets are generous on purpose (shared CI runners vary a lot); the
/// measured values are written to the test output and recorded in docs/SECURITY_TESTS.md.
/// </summary>
[Collection(nameof(PerformanceCollection))]
public sealed class M6PerformanceTests : IDisposable
{
    private const int Count = 5000;
    private const string Password = "Perf-Team#2026";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-m6p-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static void Report(string what, Stopwatch sw) =>
        TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {sw.ElapsedMilliseconds} ms");

    private static ConnectionTree LargeTree(int count)
    {
        var tree = new ConnectionTree();
        for (var f = 0; f < count / 100; f++)
        {
            var folder = new FolderNode($"site-{f:D3}") { Settings = { Protocol = ProtocolKind.Ssh2, Username = "op" } };
            tree.Root.Add(folder);
            for (var i = 0; i < 100; i++)
                folder.Add(new ConnectionNode($"host-{f:D3}-{i:D2}") { Hostname = $"10.{f % 250}.{i}.1", Settings = { Password = "Synthetic#Pw" } });
        }
        return tree;
    }

    [Fact]
    public void M6_team_file_with_5000_entries_writes_reads_and_merges_quickly()
    {
        var file = Path.Combine(_dir, "confCons.xml");
        var tree = LargeTree(Count);

        var sw = Stopwatch.StartNew();
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = Password }).ExportFile(tree, file);
        Report("export 5000 (own password)", sw);

        sw.Restart();
        var snapshot = HostDeck.Presentation.Team.TeamLibraryFile.Read(file, Password, null);
        Report("read 5000", sw);
        Assert.Equal(Count, snapshot.Children.OfType<FolderNode>().Sum(f => f.Descendants().OfType<ConnectionNode>().Count()));

        var baseline = TreeMerge.Snapshot(snapshot.Children);
        var mine = HostDeck.Presentation.Team.TeamLibraryFile.Read(file, Password, null).Children;
        var theirs = HostDeck.Presentation.Team.TeamLibraryFile.Read(file, Password, null).Children;
        ((ConnectionNode)((FolderNode)mine[0]).Children[0]).Hostname = "10.99.0.1";
        ((ConnectionNode)((FolderNode)theirs[1]).Children[0]).Hostname = "10.98.0.1";

        sw.Restart();
        var merge = TreeMerge.Merge(baseline, mine, theirs);
        Report("three-way merge 5000", sw);
        Assert.Empty(merge.Conflicts);

        sw.Restart();
        HostDeck.Presentation.Team.TeamLibraryFile.Write(file, merge.Children, snapshot.Info, Password, snapshot.Hash, null);
        Report("locked, hash-checked write 5000", sw);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task M6_two_users_sync_a_5000_entry_library()
    {
        var file = Path.Combine(_dir, "share", "confCons.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = Password }).ExportFile(LargeTree(Count), file);

        async Task<MainViewModel> User(string name)
        {
            var (vm, dialogs, _, store) = Create();
            store.Location = Path.Combine(_dir, name, "hostdeck.db");
            dialogs.Passwords.Enqueue(Password);
            var sw = Stopwatch.StartNew();
            Assert.True(await vm.ConnectTeamLibraryAsync(file, false));
            Report($"{name}: connect 5000", sw);
            return vm;
        }

        var alice = await User("alice");
        var bob = await User("bob");

        alice.TeamContainer!.Add(new ConnectionNode("added-by-alice") { Hostname = "192.0.2.1" });
        alice.Persist();
        var sw = Stopwatch.StartNew();
        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Report("alice: sync with write", sw);

        sw.Restart();
        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Report("bob: sync (read + merge)", sw);
        Assert.Contains(bob.TeamContainer!.Descendants().OfType<ConnectionNode>(), c => c.Name == "added-by-alice");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void M6_search_and_security_overview_on_5000_entries()
    {
        using var _ = SecurityPolicy.Use(SecurityPolicy.None);
        var (vm, _, _, _) = Create();
        foreach (var folder in LargeTree(Count).Root.Children.ToList()) vm.SessionTree.Add(folder);

        var sw = Stopwatch.StartNew();
        var checks = vm.BuildSecurityOverview();
        Report("security overview 5000", sw);
        Assert.Contains(checks, c => c.Area == "Connections" && c.Detail.StartsWith($"{Count} connection(s)", StringComparison.Ordinal));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));

        var palette = vm.Palette;
        sw.Restart();
        palette.Query = "host 042 17";
        Report("palette search 5000", sw);
        Assert.NotEmpty(palette.Results);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }
}

[CollectionDefinition(nameof(PerformanceCollection), DisableParallelization = true)]
public sealed class PerformanceCollection;
