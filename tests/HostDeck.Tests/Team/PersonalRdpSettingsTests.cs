using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>
/// Weitere persönliche RDP-Einstellungen in Team-Bibliotheken (wie die Laufwerke): Anzeige, Audio, Zwischenablage + Drucker
/// und Windows-Tastenkürzel. Jeder entscheidet selbst – keine Team-Änderung, nicht in der Datei, bleibt beim Abgleich.
/// Sicherheitsrelevantes (CredSSP, Gateway, Restricted Admin …) bleibt gemeinsam.
/// </summary>
public sealed class PersonalRdpSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-rdp-personal-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>Je Gruppe: eigene Wahl setzen, Wahl der Datei (z. B. von einem Kollegen), eigene Wahl prüfen.</summary>
    public static TheoryData<string> Groups => ["display", "audio", "clipboard+printers", "keys"];

    private static void Own(string group, RdpSettings r)
    {
        switch (group)
        {
            case "display":
                r.ResolutionMode = RdpResolutionMode.Fixed; r.DesktopWidth = 1280; r.DesktopHeight = 720;
                r.AutomaticResize = false; r.ColorDepth = RdpColorDepth.Colors16Bit; break;
            case "audio":
                r.RedirectSound = RdpSoundRedirection.BringToThisComputer; r.SoundQuality = RdpSoundQuality.High; r.RedirectAudioCapture = true; break;
            case "clipboard+printers":
                r.RedirectClipboard = false; r.RedirectPrinters = true; break;
            case "keys":
                r.RedirectKeys = true; break;
        }
    }

    private static void Colleague(string group, RdpSettings r)
    {
        switch (group)
        {
            case "display":
                r.ResolutionMode = RdpResolutionMode.Fullscreen; // mRemoteNG-Dateien kennen keine feste Auflösung
                r.AutomaticResize = true; r.ColorDepth = RdpColorDepth.Colors32Bit; break;
            case "audio":
                r.RedirectSound = RdpSoundRedirection.LeaveAtRemoteComputer; r.SoundQuality = RdpSoundQuality.Medium; r.RedirectAudioCapture = false; break;
            case "clipboard+printers":
                r.RedirectClipboard = true; r.RedirectPrinters = false; break;
            case "keys":
                r.RedirectKeys = false; break;
        }
    }

    private static string Values(string group, RdpSettings r) => group switch
    {
        "display" => $"{r.ResolutionMode}|{r.DesktopWidth}|{r.DesktopHeight}|{r.AutomaticResize}|{r.ColorDepth}",
        "audio" => $"{r.RedirectSound}|{r.SoundQuality}|{r.RedirectAudioCapture}",
        "clipboard+printers" => $"{r.RedirectClipboard}|{r.RedirectPrinters}",
        "keys" => $"{r.RedirectKeys}",
        _ => throw new ArgumentOutOfRangeException(nameof(group)),
    };

    private static string OwnValues(string group) { var r = new RdpSettings(); Own(group, r); return Values(group, r); }
    private static string ColleagueValues(string group) { var r = new RdpSettings(); Colleague(group, r); return Values(group, r); }

    private void WriteTeamFile(string? colleagueGroup = null)
    {
        var tree = new ConnectionTree();
        foreach (var (name, ip) in new[] { ("ts1", "192.0.2.1"), ("ts2", "192.0.2.2") })
        {
            var c = tree.Root.Add(new ConnectionNode(name) { Hostname = ip });
            c.Settings.Protocol = ProtocolKind.Rdp;
            if (colleagueGroup is not null) Colleague(colleagueGroup, c.Settings.Rdp);
        }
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

    [Theory, MemberData(nameof(Groups))]
    public async Task Own_choice_is_no_team_change_and_stays_only_with_the_user(string group)
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        var (bob, _) = await UserAsync("bob");
        var before = File.ReadAllBytes(TeamFile);

        Own(group, Conn(alice, "ts1").Settings.Rdp);
        alice.Persist();
        Assert.Equal(0, alice.TeamPendingChanges);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));                              // Datei unverändert
        Assert.Equal(OwnValues(group), Values(group, Conn(alice, "ts1").Settings.Rdp));

        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Assert.NotEqual(OwnValues(group), Values(group, Conn(bob, "ts1").Settings.Rdp)); // Bob bekommt Alices Wahl nicht
    }

    [Theory, MemberData(nameof(Groups))]
    public async Task Saving_other_changes_keeps_the_file_values_and_the_own_ones(string group)
    {
        WriteTeamFile(colleagueGroup: group);                                          // z. B. von einem mRemoteNG-Kollegen
        var (alice, _) = await UserAsync("alice");
        Assert.Equal(ColleagueValues(group), Values(group, Conn(alice, "ts1").Settings.Rdp));  // anfangs wie in der Datei

        Own(group, Conn(alice, "ts1").Settings.Rdp);
        Conn(alice, "ts1").Hostname = "192.0.2.10";                                     // echte Team-Änderung am selben Eintrag
        alice.Persist();
        Assert.Equal(1, alice.TeamPendingChanges);

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        Assert.Equal("192.0.2.10", FileConn("ts1").Hostname);
        Assert.Equal(ColleagueValues(group), Values(group, FileConn("ts1").Settings.Rdp));   // Datei behält ihren Wert
        Assert.Equal(OwnValues(group), Values(group, Conn(alice, "ts1").Settings.Rdp));      // eigene Wahl bleibt
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Theory, MemberData(nameof(Groups))]
    public async Task Values_changed_in_the_file_do_not_override_the_own_choice(string group)
    {
        WriteTeamFile();
        var (alice, _) = await UserAsync("alice");
        Own(group, Conn(alice, "ts2").Settings.Rdp);
        alice.Persist();

        // Kollege mit älterer HostDeck-Version oder mRemoteNG ändert die Werte in der Datei
        var tree = new ConfConsImporter().ImportFile(TeamFile).Tree;
        foreach (var c in tree.Connections) Colleague(group, c.Settings.Rdp);
        new ConfConsExporter().ExportFile(tree, TeamFile);

        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(OwnValues(group), Values(group, Conn(alice, "ts2").Settings.Rdp));
        Assert.Equal(0, alice.TeamPendingChanges);
    }

    [Fact]
    public async Task On_a_read_only_library_personal_rdp_settings_can_be_set_and_are_kept()
    {
        WriteTeamFile();
        var (alice, dialogs) = await UserAsync("alice", readOnly: true);
        dialogs.EditAnswer = e =>
        {
            Assert.Contains("Only for you", e.PersonalRdpNotice);
            e.Resolution = e.ResolutionOptions.Single(o => o.Value == RdpResolutionMode.Fullscreen);
            e.Sound = e.SoundOptions.Single(o => o.Value == RdpSoundRedirection.BringToThisComputer);
            e.RedirectClipboard = false;
            e.RedirectPrinters = true;
            e.RedirectKeys = true;
            e.UseCredSsp = false;                                                     // gemeinsam ⇒ wird zurückgesetzt
            return e.Apply() is null;
        };
        alice.EditItemCommand.Execute(alice.SessionTree.AllItems.Single(i => i.Node.Name == "ts1"));

        void Check()
        {
            var r = Conn(alice, "ts1").Settings.Rdp;
            Assert.Equal(RdpResolutionMode.Fullscreen, r.ResolutionMode);
            Assert.Equal(RdpSoundRedirection.BringToThisComputer, r.RedirectSound);
            Assert.Equal((false, true, true), (r.RedirectClipboard, r.RedirectPrinters, r.RedirectKeys));
            Assert.NotEqual(false, r.UseCredSsp);
        }
        Check();
        Assert.Contains(dialogs.Infos, i => i.Contains("personal settings are kept"));
        Assert.True(await alice.SyncTeamAsync(write: false, interactive: false));
        Check();
    }

    [Fact]
    public void The_editor_notice_appears_only_for_shared_library_entries()
    {
        var node = new ConnectionNode("ts") { Hostname = "h", Settings = { Protocol = ProtocolKind.Rdp } };
        var tree = new ConnectionTree();
        tree.Root.Add(node);
        Assert.Null(new ConnectionEditorViewModel(node, tree.Vault).PersonalRdpNotice);
        var notice = new ConnectionEditorViewModel(node, tree.Vault) { IsSharedLibraryEntry = true }.PersonalRdpNotice;
        Assert.NotNull(notice);
        foreach (var word in new[] { "display", "audio", "clipboard", "printers", "Windows keys", "drives" }) Assert.Contains(word, notice);
    }

    [Theory, MemberData(nameof(Groups))]
    public void A_baseline_from_1_2_10_or_older_shows_no_change_for_these_settings(string group)
    {
        var node = new ConnectionNode("ts") { Hostname = "h" };
        Colleague(group, node.Settings.Rdp);
        // So hat 1.2.8–1.2.10 gerechnet: alle diese RDP-Felder in der Prüfsumme, Favorit nicht
        var baseline = new Dictionary<Guid, BaseEntry> { [node.Id] = new(null, TreeMerge.LegacyFingerprint(node, (null, false), withDrives: true), 0) };

        Assert.Equal(0, TreeMerge.CountChanges([node], baseline));
        node.Hostname = "other";
        Assert.Equal(1, TreeMerge.CountChanges([node], baseline));                    // echte Änderung wird erkannt
    }

    [Fact]
    public void Known_limit_a_value_changed_under_1_2_10_shows_once_and_the_next_sync_clears_it()
    {
        var file = new ConnectionNode("ts") { Hostname = "h", Settings = { Rdp = { RedirectClipboard = true } } };
        var baseline = new Dictionary<Guid, BaseEntry> { [file.Id] = new(null, TreeMerge.LegacyFingerprint(file, (null, false), withDrives: true), 0) };
        var mine = new ConnectionNode("ts", file.Id) { Hostname = "h", Settings = { Rdp = { RedirectClipboard = false } } }; // unter 1.2.10 geändert

        Assert.Equal(1, TreeMerge.CountChanges([mine], baseline));                    // einmalig als Änderung sichtbar (dokumentiert)
        var merged = TreeMerge.Merge(baseline, [mine], [file]);
        Assert.Empty(merged.Conflicts);
        var forFile = Assert.IsType<ConnectionNode>(Assert.Single(TreeMerge.ForFile(merged.Children, [file])));
        Assert.Equal(true, forFile.Settings.Rdp.RedirectClipboard);                    // Datei behält ihren Wert
        Assert.Equal(TreeMerge.Fingerprint(file), TreeMerge.Fingerprint(forFile));
        Assert.Equal(0, TreeMerge.CountChanges([mine], merged.NewBase));               // danach keine Änderung mehr
        Assert.Equal(false, mine.Settings.Rdp.RedirectClipboard);                       // eigene Wahl bleibt
    }

    [Fact]
    public void Security_relevant_rdp_settings_stay_shared()
    {
        foreach (var change in new Action<RdpSettings>[]
                 {
                     r => r.UseCredSsp = false, r => r.UseRestrictedAdmin = true, r => r.UseConsoleSession = true,
                     r => r.AuthenticationLevel = RdpAuthenticationLevel.NoAuth, r => r.Gateway.Hostname = "gw.example.test",
                 })
        {
            var node = new ConnectionNode("ts") { Hostname = "h" };
            var before = TreeMerge.Fingerprint(node);
            change(node.Settings.Rdp);
            Assert.NotEqual(before, TreeMerge.Fingerprint(node));
        }
        foreach (var group in new[] { "display", "audio", "clipboard+printers", "keys" })
        {
            var node = new ConnectionNode("ts") { Hostname = "h" };
            var before = TreeMerge.Fingerprint(node);
            Own(group, node.Settings.Rdp);
            Assert.Equal(before, TreeMerge.Fingerprint(node));
        }
    }

    [Fact]
    public void The_personal_fields_are_exactly_these()
    {
        Assert.Equal(
            ["CredentialId", "Favorite", "RedirectDiskDrives", "RedirectDiskDrivesCustom",
             "ResolutionMode", "DesktopWidth", "DesktopHeight", "AutomaticResize", "ColorDepth",
             "RedirectSound", "SoundQuality", "RedirectAudioCapture", "RedirectClipboard", "RedirectPrinters", "RedirectKeys"],
            PersonalFields.Names);
    }
}
