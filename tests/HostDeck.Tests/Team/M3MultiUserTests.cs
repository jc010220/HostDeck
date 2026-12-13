using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Team;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>
/// M3: Mehrbenutzer-Verhalten der Team-Bibliothek mit echten parallelen Schreibern auf einer lokalen Datei
/// (Sperrdatei, Hash-Prüfung, Neu-Einlesen). SMB-spezifisches Verhalten (Oplocks, Latenz) ist hier NICHT abgedeckt.
/// </summary>
public sealed class M3MultiUserTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-m3-").FullName;
    private string TeamFile => Path.Combine(_dir, "share", "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<MainViewModel> UserAsync(string name)
    {
        var (vm, _, _, store) = Create();
        store.Location = Path.Combine(_dir, name, "hostdeck.db");
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        return vm;
    }

    private void Seed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TeamFile)!);
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("shared") { Hostname = "192.0.2.1" });
        new ConfConsExporter().ExportFile(tree, TeamFile);
    }

    private static HashSet<string> Names(MainViewModel vm) =>
        vm.TeamContainer!.Descendants().OfType<ConnectionNode>().Select(c => c.Name).ToHashSet();

    private HashSet<string> FileNames() =>
        new ConfConsImporter().ImportFile(TeamFile).Tree.Connections.Select(c => c.Name).ToHashSet();

    private static async Task SyncUntilWrittenAsync(MainViewModel vm)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (await vm.SyncTeamAsync(write: true, interactive: false) && vm.Libraries[0].Pending == 0) return;
            await Task.Delay(Random.Shared.Next(5, 40));
        }
        Assert.Fail("Sync did not succeed within 200 attempts (lock never released?)");
    }

    [Fact]
    public async Task M3_parallel_writers_lose_no_additions()
    {
        Seed();
        const int users = 4, perUser = 6;
        var vms = new List<MainViewModel>();
        for (var u = 0; u < users; u++) vms.Add(await UserAsync($"user{u}"));

        await Task.WhenAll(vms.Select((vm, u) => Task.Run(async () =>
        {
            for (var i = 0; i < perUser; i++)
            {
                vm.TeamContainer!.Add(new ConnectionNode($"u{u}-{i}") { Hostname = $"192.0.2.{10 + u}" });
                vm.Persist();
                await SyncUntilWrittenAsync(vm);
            }
        }, TestContext.Current.CancellationToken)));

        // Alle holen den Endstand
        foreach (var vm in vms) Assert.True(await vm.SyncTeamAsync(write: true, interactive: false));
        var expected = new HashSet<string> { "shared" };
        for (var u = 0; u < users; u++) for (var i = 0; i < perUser; i++) expected.Add($"u{u}-{i}");
        Assert.Equal(expected, FileNames());
        foreach (var vm in vms) Assert.Equal(expected, Names(vm));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(TeamFile)!, "*.hostdeck-lock"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(TeamFile)!, "*.hostdeck-tmp"));
    }

    [Fact]
    public async Task M3_parallel_edits_of_different_fields_of_different_entries_are_all_kept()
    {
        Seed();
        var a = await UserAsync("a");
        var b = await UserAsync("b");
        a.TeamContainer!.Add(new ConnectionNode("web") { Hostname = "192.0.2.80" });
        a.Persist();
        await SyncUntilWrittenAsync(a);
        Assert.True(await b.SyncTeamAsync(write: false, interactive: false));

        var tasks = new[]
        {
            Task.Run(async () =>
            {
                a.TeamContainer!.Descendants().OfType<ConnectionNode>().Single(c => c.Name == "shared").Hostname = "192.0.2.2";
                a.Persist();
                await SyncUntilWrittenAsync(a);
            }, TestContext.Current.CancellationToken),
            Task.Run(async () =>
            {
                b.TeamContainer!.Descendants().OfType<ConnectionNode>().Single(c => c.Name == "web").Settings.Port = 8443;
                b.Persist();
                await SyncUntilWrittenAsync(b);
            }, TestContext.Current.CancellationToken),
        };
        await Task.WhenAll(tasks);
        var file = new ConfConsImporter().ImportFile(TeamFile).Tree.Connections.ToDictionary(c => c.Name);
        Assert.Equal("192.0.2.2", file["shared"].Hostname);
        Assert.Equal(8443, file["web"].Settings.Port);
    }

    [Fact]
    public void M3_fresh_lock_is_respected_and_a_stale_lock_from_a_crashed_writer_is_taken_over()
    {
        Seed();
        var lockFile = TeamFile + ".hostdeck-lock";
        File.WriteAllText(lockFile, "colleague@pc01 2026-12-13T08:00:00Z");
        var ex = Assert.Throws<TeamFileLockedException>(() => TeamLibraryFile.AcquireLock(TeamFile).Dispose());
        Assert.Equal("colleague@pc01", ex.Holder);

        File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddMinutes(-10)); // Absturz vor 10 Minuten
        using (TeamLibraryFile.AcquireLock(TeamFile)) Assert.True(File.Exists(lockFile));
        Assert.False(File.Exists(lockFile));
    }
}
