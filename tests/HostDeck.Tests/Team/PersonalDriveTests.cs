using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>
/// RDP-Laufwerksfreigabe in Team-Bibliotheken ist persönlich (welche eigenen Laufwerke man freigibt, entscheidet jeder selbst):
/// keine Team-Änderung, nicht in der Datei, bleibt beim Abgleich – wie Favoriten.
/// </summary>
public sealed class PersonalDriveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-drives-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void WriteTeamFile(RdpDiskDrives? fileDrives = null, string? fileLetters = null)
    {
        var tree = new ConnectionTree();
        var a = tree.Root.Add(new ConnectionNode("ts1") { Hostname = "192.0.2.1" });
        a.Settings.Protocol = ProtocolKind.Rdp;
        a.Settings.Rdp.RedirectDiskDrives = fileDrives;
        a.Settings.Rdp.RedirectDiskDrivesCustom = fileLetters;
        var b = tree.Root.Add(new ConnectionNode("ts2") { Hostname = "192.0.2.2" });
        b.Settings.Protocol = ProtocolKind.Rdp;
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

    private static void Drives(MainViewModel vm, string name, RdpDiskDrives? drives, string? letters = null)
    {
        Conn(vm, name).Settings.Rdp.RedirectDiskDrives = drives;
        Conn(vm, name).Settings.Rdp.RedirectDiskDrivesCustom = letters;
        vm.Persist();
    }

    private static (RdpDiskDrives?, string?) DrivesOf(ConnectionNode c) => (c.Settings.Rdp.RedirectDiskDrives, c.Settings.Rdp.RedirectDiskDrivesCustom);

    [Fact]
    public async Task Sharing_drives_is_no_team_change_and_stays_only_with_the_user()
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        var (bob, _) = await UserAsync("bob");
        var before = File.ReadAllBytes(TeamFile);

        Drives(alice, "ts1", RdpDiskDrives.Custom, "C,E");
        Assert.Equal(0, alice.TeamPendingChanges);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));                       // Datei unverändert
        Assert.Equal((RdpDiskDrives.Custom, "C,E"), DrivesOf(Conn(alice, "ts1")));

        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Assert.NotEqual(RdpDiskDrives.Custom, Conn(bob, "ts1").Settings.Rdp.RedirectDiskDrives);   // Bob gibt nichts frei
        Assert.True(string.IsNullOrEmpty(Conn(bob, "ts1").Settings.Rdp.RedirectDiskDrivesCustom));
    }

    [Fact]
    public async Task Saving_other_changes_keeps_the_file_drives_and_the_own_ones()
    {
        WriteTeamFile(RdpDiskDrives.Local);                                       // z. B. von einem mRemoteNG-Kollegen
        var (alice, _) = await UserAsync("alice");
        Assert.Equal(RdpDiskDrives.Local, Conn(alice, "ts1").Settings.Rdp.RedirectDiskDrives);     // anfangs wie in der Datei

        Drives(alice, "ts1", RdpDiskDrives.None);
        Drives(alice, "ts2", RdpDiskDrives.All);
        Conn(alice, "ts2").Hostname = "192.0.2.20";                               // echte Team-Änderung
        alice.Persist();
        Assert.Equal(1, alice.TeamPendingChanges);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(RdpDiskDrives.Local, FileConn("ts1").Settings.Rdp.RedirectDiskDrives);   // Datei behält ihren Wert
        Assert.NotEqual(RdpDiskDrives.All, FileConn("ts2").Settings.Rdp.RedirectDiskDrives);  // Alices Wahl kommt nicht hinein
        Assert.Equal("192.0.2.20", FileConn("ts2").Hostname);
        Assert.Equal(RdpDiskDrives.None, Conn(alice, "ts1").Settings.Rdp.RedirectDiskDrives);
        Assert.Equal(RdpDiskDrives.All, Conn(alice, "ts2").Settings.Rdp.RedirectDiskDrives);
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public async Task Drives_changed_in_the_file_do_not_override_the_own_choice()
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        Drives(alice, "ts2", RdpDiskDrives.Custom, "D");

        // Kollege mit älterer HostDeck-Version oder mRemoteNG ändert die Laufwerke in der Datei
        var tree = new ConfConsImporter().ImportFile(TeamFile).Tree;
        foreach (var c in tree.Connections) c.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.All;
        new ConfConsExporter().ExportFile(tree, TeamFile);

        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(((RdpDiskDrives?)RdpDiskDrives.Custom, (string?)"D"), DrivesOf(Conn(alice, "ts2")));
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public async Task On_a_read_only_library_drive_sharing_can_be_set_and_is_kept()
    {
        WriteTeamFile();
        var (alice, dialogs) = await UserAsync("alice", readOnly: true);
        dialogs.EditAnswer = e =>
        {
            Assert.Contains("Only for you", e.DriveHint);
            e.Drives = e.DriveOptions.Single(o => o.Value == RdpDiskDrives.Local);
            return e.Apply() is null;
        };
        alice.EditItemCommand.Execute(alice.SessionTree.AllItems.Single(i => i.Node.Name == "ts1"));
        Assert.Equal(RdpDiskDrives.Local, Conn(alice, "ts1").Settings.Rdp.RedirectDiskDrives);
        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(RdpDiskDrives.Local, Conn(alice, "ts1").Settings.Rdp.RedirectDiskDrives);
    }

    [Fact]
    public void A_baseline_from_1_2_10_or_older_shows_no_change_for_drives()
    {
        var node = new ConnectionNode("ts") { Hostname = "h" };
        node.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.Local;
        // So hat 1.2.8–1.2.10 gerechnet: Laufwerke in der Prüfsumme, Favorit nicht
        var baseline = new Dictionary<Guid, BaseEntry> { [node.Id] = new(null, TreeMerge.LegacyFingerprint(node, (null, false), withDrives: true), 0) };

        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));
        node.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.Custom;
        node.Settings.Rdp.RedirectDiskDrivesCustom = "C";
        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));               // nur Laufwerke ⇒ keine Team-Änderung
        node.Hostname = "other";
        Assert.Equal(1, TreeMerge.CountChanges([node], baseline));               // echte Änderung wird erkannt
    }

    [Fact]
    public void A_baseline_with_old_letters_shows_no_change_after_switching_the_mode()
    {
        var node = new ConnectionNode("ts") { Hostname = "h", Settings = { Favorite = true } };
        node.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.Custom;
        node.Settings.Rdp.RedirectDiskDrivesCustom = "";
        // Stand bis 1.2.7: Favorit und Laufwerke mitgerechnet
        var baseline = new Dictionary<Guid, BaseEntry> { [node.Id] = new(null, TreeMerge.LegacyFingerprint(node, (true, true), withDrives: true), 0) };
        node.Settings.Favorite = false;
        node.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.All;
        node.Settings.Rdp.RedirectDiskDrivesCustom = null;
        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));
    }

    [Fact]
    public void Personal_fields_are_the_vault_assignment_favorite_and_drives()
    {
        var s = new ConnectionSettings { CredentialId = Guid.NewGuid(), Favorite = true };
        s.Rdp.RedirectDiskDrives = RdpDiskDrives.Custom;
        s.Rdp.RedirectDiskDrivesCustom = "C";
        s.Rdp.UseCredSsp = true;                                                  // gemeinsames Feld (Zwischenablage ist seit 1.2.11 persönlich)
        var node = new ConnectionNode("x") { Hostname = "h", Settings = s };
        var plain = new ConnectionNode("x", node.Id) { Hostname = "h", Settings = { Rdp = { UseCredSsp = true } } };
        Assert.Equal(TreeMerge.Fingerprint(plain), TreeMerge.Fingerprint(node));   // Persönliches zählt nicht
        plain.Settings.Rdp.UseCredSsp = false;
        Assert.NotEqual(TreeMerge.Fingerprint(plain), TreeMerge.Fingerprint(node)); // Gemeinsames schon
    }
}
