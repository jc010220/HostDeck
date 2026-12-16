using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>M4: machine policy (client-side only) – loading, protocol block, RDP redirection, settings, export.</summary>
public sealed class M4PolicyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-m4p-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string WritePolicy(string json)
    {
        var path = Path.Combine(_dir, "policy.json");
        File.WriteAllText(path, json);
        return path;
    }

    // ---- loading ----------------------------------------------------------------------------------

    [Fact]
    public void M4_missing_policy_file_means_no_rules()
    {
        var result = SecurityPolicy.Load(Path.Combine(_dir, "nope.json"));
        Assert.Null(result.Error);
        Assert.Null(result.Path);
        Assert.True(result.Policy.IsEmpty);
    }

    [Fact]
    public void M4_valid_policy_file_is_read_with_comments_and_protocol_names()
    {
        var result = SecurityPolicy.Load(WritePolicy("""
            {
              // synthetic test policy
              "BlockedProtocols": ["Telnet", "Rlogin", "Telnet"],
              "AutoUpdate": true,
              "MaxAutoLockMinutes": 15,
              "LockWithSession": true,
              "DisableRdpDriveRedirection": true,
              "DisablePasswordExport": true,
            }
            """));
        Assert.Null(result.Error);
        var p = result.Policy;
        Assert.Equal([ProtocolKind.Telnet, ProtocolKind.Rlogin], p.BlockedProtocols);
        Assert.True(p.AutoUpdate);
        Assert.Equal(15, p.MaxAutoLockMinutes);
        Assert.True(p.DisableRdpDriveRedirection);
        Assert.False(p.DisableRdpClipboardRedirection);
        Assert.NotEmpty(p.Describe());
    }

    [Theory]
    [InlineData("""{ "BlockedProtocol": ["Telnet"] }""")]          // typo must not silently drop the rule
    [InlineData("""{ "BlockedProtocols": ["Gopher"] }""")]         // unknown protocol
    [InlineData("""{ "BlockedProtocols": [1] }""")]                // numbers are ambiguous
    [InlineData("""{ "MaxAutoLockMinutes": 0 }""")]
    [InlineData("""not json""")]
    [InlineData("""null""")]
    [InlineData("""{ "BlockedProtocols": null }""")]
    [InlineData("""{ "BlockedProtocols": [null] }""")]
    [InlineData("""{ "DisablePasswordExport": true, "DisablePasswordExport": false }""")]
    public void M4_invalid_policy_file_is_reported_and_not_half_applied(string json)
    {
        var result = SecurityPolicy.Load(WritePolicy(json));
        Assert.NotNull(result.Error);
        Assert.True(result.Policy.IsEmpty);
    }

    [Fact]
    public void Repeated_invalid_reloads_keep_the_previous_valid_rules_for_the_same_file_only()
    {
        var path = WritePolicy("""{ "BlockedProtocols": ["Telnet"], "DisablePasswordExport": true }""");
        var valid = SecurityPolicy.LoadWithFallback(path, null);
        WritePolicy("""{ "BlockedProtocols": null, "DisablePasswordExport": false }""");
        var broken = SecurityPolicy.LoadWithFallback(path, valid);
        Assert.NotNull(broken.Error);
        Assert.Contains("last valid policy", broken.Warning);
        Assert.True(broken.Policy.DisablePasswordExport);
        Assert.NotNull(broken.Policy.BlockReason(ProtocolKind.Telnet));
        WritePolicy("invalid");
        Assert.Same(valid.Policy, SecurityPolicy.LoadWithFallback(path, broken).Policy);

        var different = Path.Combine(_dir, "other.json");
        File.WriteAllText(different, "null");
        Assert.Contains("No machine policy", SecurityPolicy.LoadWithFallback(different, broken).Warning);
        WritePolicy("""{ "AutoUpdate": true }""");
        var repaired = SecurityPolicy.LoadWithFallback(path, broken);
        Assert.Null(repaired.Warning);
        Assert.True(repaired.Policy.AutoUpdate);
        Assert.False(repaired.Policy.DisablePasswordExport);
    }

    [Fact]
    public void Invalid_startup_policy_can_use_an_admin_backup_but_removal_disables_the_policy()
    {
        var path = WritePolicy("invalid");
        var copy = Path.Combine(_dir, "policy.last-good.json");
        File.WriteAllText(copy, """{ "DisableSessionLogging": true }""");
        var backup = SecurityPolicy.LoadWithFallback(path, null);
        Assert.True(backup.Policy.DisableSessionLogging);
        Assert.Contains(copy, backup.Warning);
        File.WriteAllText(copy, "null");
        var invalid = SecurityPolicy.LoadWithFallback(path, null);
        Assert.True(invalid.Policy.IsEmpty);
        Assert.Contains("backup policy is invalid", invalid.Warning);
        File.Delete(path);
        var removed = SecurityPolicy.LoadWithFallback(path, backup);
        Assert.True(removed.Policy.IsEmpty);
        Assert.Null(removed.Warning);
    }

    [Fact]
    public void An_unreadable_policy_is_not_reported_as_missing()
    {
        var result = SecurityPolicy.Load(_dir);
        Assert.Equal(_dir, result.Path);
        Assert.NotNull(result.Warning);
    }

    // ---- protocols --------------------------------------------------------------------------------

    [Fact]
    public void M4_blocked_protocol_opens_a_tab_without_engine_that_never_connects()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy { BlockedProtocols = [ProtocolKind.Telnet] });
        var (vm, _, _, _) = Create();
        var conn = new ConnectionNode("legacy switch") { Hostname = "192.0.2.10", Settings = { Protocol = ProtocolKind.Telnet, Password = "Synthetic#1" } };
        vm.SessionTree.Add(conn);

        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(conn));

        var tab = vm.Workspace.ActiveTab!;
        Assert.False(tab.HasEngine);
        Assert.Equal(SessionState.Failed, tab.State);
        Assert.Contains("blocked", tab.PlaceholderMessage);
        Assert.Equal(tab.PolicyBlock, tab.PrepareConnect());
        Assert.Equal(tab.PolicyBlock, tab.PrepareConnect()); // also on every retry
    }

    [Fact]
    public void M4_protocols_not_in_the_policy_are_not_blocked()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy { BlockedProtocols = [ProtocolKind.Telnet] });
        var tab = new SessionTabViewModel(new ConnectionNode("ssh") { Hostname = "192.0.2.11", Settings = { Protocol = ProtocolKind.Ssh2 } }, new CredentialVault(), false);
        Assert.Null(tab.PolicyBlock);
        Assert.Null(tab.PrepareConnect());
    }

    // ---- RDP redirection --------------------------------------------------------------------------

    private static ConnectionNode RdpWithRedirection() => new("rdp")
    {
        Hostname = "192.0.2.20",
        Settings =
        {
            Protocol = ProtocolKind.Rdp,
            Rdp = { RedirectDiskDrives = RdpDiskDrives.Custom, RedirectDiskDrivesCustom = "C:", RedirectClipboard = true, RedirectPrinters = true, RedirectPorts = true },
        },
    };

    [Fact]
    public void M4_policy_strips_rdp_redirection_on_open_and_on_reconnect()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy
        {
            DisableRdpDriveRedirection = true, DisableRdpClipboardRedirection = true, DisableRdpDeviceRedirection = true,
        });
        var conn = RdpWithRedirection();
        var tab = new SessionTabViewModel(conn, new CredentialVault(), false);
        AssertNoRedirection(tab.Settings.Rdp);

        Assert.Null(tab.PrepareConnect()); // first connect
        Assert.Null(tab.PrepareConnect()); // reconnect resolves again – still restricted
        AssertNoRedirection(tab.Settings.Rdp);
        // the stored entry itself is not changed
        Assert.Equal(RdpDiskDrives.Custom, conn.Settings.Rdp.RedirectDiskDrives);
        Assert.True(conn.Settings.Rdp.RedirectClipboard);
    }

    private static void AssertNoRedirection(RdpSettings rdp)
    {
        Assert.Equal(RdpDiskDrives.None, rdp.RedirectDiskDrives);
        Assert.Null(rdp.RedirectDiskDrivesCustom);
        Assert.False(rdp.RedirectClipboard);
        Assert.False(rdp.RedirectPrinters);
        Assert.False(rdp.RedirectPorts);
    }

    [Fact]
    public void M4_without_policy_rdp_redirection_stays_as_configured()
    {
        using var _ = SecurityPolicy.Use(SecurityPolicy.None);
        var tab = new SessionTabViewModel(RdpWithRedirection(), new CredentialVault(), false);
        Assert.Equal(RdpDiskDrives.Custom, tab.Settings.Rdp.RedirectDiskDrives);
        Assert.True(tab.Settings.Rdp.RedirectClipboard);
    }

    // ---- app settings -----------------------------------------------------------------------------

    [Fact]
    public void M4_policy_wins_over_stored_settings_at_start_and_in_the_settings_dialog()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy
        {
            AutoUpdate = true, MaxAutoLockMinutes = 15, LockWithSession = true, DisableSessionLogging = true,
        });
        var dialogs = new FakeDialogs();
        var settings = new MemorySettings { Stored = new AppSettings { AutoUpdate = false, AutoLockMinutes = 0, LockWithWindows = false, SessionLogging = true } };
        var vm = new MainViewModel(dialogs, settings, new NoTheme(), new MemoryStore());

        Assert.True(vm.Settings.AutoUpdate);
        Assert.Equal(15, vm.Settings.AutoLockMinutes);
        Assert.True(vm.Settings.LockWithWindows);
        Assert.False(vm.Settings.SessionLogging);

        // The dialog offers only allowed values, locks the rest – and even a forced change is undone on apply
        dialogs.SettingsAnswer = editor =>
        {
            Assert.False(editor.CanChangeAutoUpdate);
            Assert.False(editor.CanChangeLockWithSession);
            Assert.False(editor.CanChangeSessionLogging);
            Assert.True(editor.HasPolicyNotice);
            Assert.All(editor.AutoLockOptions, o => Assert.InRange(o.Minutes, 1, 15));
            editor.AutoUpdate = false;
            editor.LockWithWindows = false;
            editor.SessionLogging = true;
            editor.AutoLock = new SettingsViewModel.LockOption(60, "after 1 hour");
            return true;
        };
        vm.OpenSettingsCommand.Execute(null);

        Assert.True(vm.Settings.AutoUpdate);
        Assert.Equal(15, vm.Settings.AutoLockMinutes);
        Assert.True(vm.Settings.LockWithWindows);
        Assert.False(vm.Settings.SessionLogging);
        Assert.True(settings.Stored.AutoUpdate);
    }

    [Fact]
    public void M4_a_shorter_auto_lock_than_the_maximum_is_kept()
    {
        var settings = new AppSettings { AutoLockMinutes = 5 };
        Assert.False(new SecurityPolicy { MaxAutoLockMinutes = 15 }.Apply(settings));
        Assert.Equal(5, settings.AutoLockMinutes);
    }

    [Fact]
    public void M4_lock_options_with_an_unusual_maximum_include_that_maximum()
    {
        var options = SettingsViewModel.LockOptionsFor(20);
        Assert.Equal([5, 10, 15, 20], options.Select(o => o.Minutes));
        Assert.Equal(6, SettingsViewModel.LockOptionsFor(null).Count);
    }

    // ---- export -----------------------------------------------------------------------------------

    [Fact]
    public void M4_policy_allows_exports_only_without_passwords()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy { DisablePasswordExport = true });
        var (vm, dialogs, _, _) = Create();
        vm.SessionTree.Add(new ConnectionNode("srv") { Hostname = "192.0.2.30", Settings = { Username = "op", Password = "InlineSecret!7" } });
        var path = Path.Combine(_dir, "export.xml");
        var prompted = 0;
        dialogs.PromptAnswer = _ => { prompted++; return "Export-Pass#123"; };
        dialogs.SaveFileAnswer = path;
        dialogs.ConfirmAnswer = true;

        vm.ExportMRemoteNGCommand.Execute(null);

        Assert.Equal(0, prompted); // no way to enter an export password
        Assert.Contains(dialogs.ConfirmMessages, m => m.Contains("does not allow exporting passwords"));
        var result = new ConfConsImporter().ImportFile(path);
        Assert.All(result.Tree.Connections, c => Assert.True(string.IsNullOrEmpty(c.Settings.Password)));
        Assert.DoesNotContain("InlineSecret", File.ReadAllText(path));
    }

    [Fact]
    public void M4_declining_the_password_free_export_writes_nothing()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy { DisablePasswordExport = true });
        var (vm, dialogs, _, _) = Create();
        var path = Path.Combine(_dir, "export.xml");
        dialogs.SaveFileAnswer = path;
        dialogs.ConfirmAnswer = false;
        vm.ExportMRemoteNGCommand.Execute(null);
        Assert.False(File.Exists(path));
    }
}
