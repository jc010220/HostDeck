using HostDeck.Core.Model;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>M4: local security event log (NOT tamper-proof) and the security overview.</summary>
public sealed class M4SecurityEventTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-m4e-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // ---- log file ---------------------------------------------------------------------------------

    [Fact]
    public void M4_log_writes_json_lines_reads_newest_first_and_skips_edited_lines()
    {
        var log = new SecurityEventLog(Path.Combine(_dir, "logs", "security-events.jsonl"));
        log.Append(new SecurityEvent(DateTimeOffset.Now.AddMinutes(-2), SecurityEventKind.UnlockFailed, "context=startup"));
        File.AppendAllText(log.Path, "{ this line was edited by hand\n");
        log.Append(new SecurityEvent(DateTimeOffset.Now, SecurityEventKind.UnlockSucceeded, "context=startup method=password"));

        var events = log.ReadRecent();
        Assert.Equal([SecurityEventKind.UnlockSucceeded, SecurityEventKind.UnlockFailed], events.Select(e => e.Kind));
        Assert.Contains("\"Kind\":\"UnlockFailed\"", File.ReadAllText(log.Path));
    }

    [Fact]
    public void M4_log_rotates_at_one_megabyte_and_keeps_the_previous_file()
    {
        var log = new SecurityEventLog(Path.Combine(_dir, "security-events.jsonl"));
        var detail = new string('x', SecurityEvents.MaxDetailLength);
        var lines = (int)(SecurityEventLog.MaxBytes / 300) + 50;
        for (var i = 0; i < lines; i++) log.Append(new SecurityEvent(DateTimeOffset.Now, SecurityEventKind.Locked, detail));

        Assert.True(File.Exists(log.PreviousPath));
        Assert.True(new FileInfo(log.Path).Length < SecurityEventLog.MaxBytes);
        Assert.Equal(lines, log.ReadRecent(int.MaxValue).Count);
    }

    [Fact]
    public void M4_details_lose_control_characters_and_are_capped()
    {
        var events = new List<SecurityEvent>();
        using (SecurityEvents.Capture(events))
            SecurityEvents.Record(SecurityEventKind.Import, "file=a.xml\n{\"Kind\":\"UnlockSucceeded\"}\u2028" + new string('y', 1000));
        var detail = Assert.Single(events).Detail!;
        Assert.DoesNotContain('\n', detail);
        Assert.DoesNotContain('\u2028', detail);
        Assert.True(detail.Length <= SecurityEvents.MaxDetailLength + 2);
    }

    // ---- what gets recorded – and never the secrets -----------------------------------------------

    [Fact]
    public void M4_master_password_change_and_export_are_recorded_without_any_secret()
    {
        const string current = "altes-passwort", next = "New-Master#2026", export = "Export-Pass#123", inline = "InlineSecret!7";
        var events = new List<SecurityEvent>();
        using var _ = SecurityEvents.Capture(events);
        var (vm, dialogs, _, _) = Create();
        vm.SessionTree.Add(new ConnectionNode("srv") { Hostname = "192.0.2.40", Settings = { Username = "op", Password = inline } });

        dialogs.PasswordChange = ("wrong", next);
        vm.ChangeMasterPasswordCommand.Execute(null);
        dialogs.PasswordChange = (current, next);
        vm.ChangeMasterPasswordCommand.Execute(null);
        dialogs.PromptAnswer = _ => export;
        dialogs.SaveFileAnswer = Path.Combine(_dir, "export.xml");
        vm.ExportMRemoteNGCommand.Execute(null);
        vm.IsDeviceUnlockEnabled = true;

        Assert.Equal(
            [SecurityEventKind.UnlockFailed, SecurityEventKind.MasterPasswordChanged, SecurityEventKind.Export, SecurityEventKind.DeviceUnlockChanged],
            events.Select(e => e.Kind));
        Assert.Contains("passwords=protected", events[2].Detail);
        foreach (var secret in new[] { current, next, export, inline, "wrong" })
            Assert.DoesNotContain(events, e => (e.Detail ?? "").Contains(secret, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HostKeyDecision.AcceptAndSave, false, SecurityEventKind.HostKeyAccepted)]
    [InlineData(HostKeyDecision.AcceptOnce, true, SecurityEventKind.HostKeyChanged)]
    [InlineData(HostKeyDecision.Reject, true, SecurityEventKind.HostKeyRejected)]
    [InlineData(HostKeyDecision.Reject, false, SecurityEventKind.HostKeyRejected)]
    public void M4_host_key_decisions_are_recorded(HostKeyDecision decision, bool changed, SecurityEventKind expected)
    {
        var events = new List<SecurityEvent>();
        using var _ = SecurityEvents.Capture(events);
        var info = new HostKeyInfo("192.0.2.50", 22, "ssh-ed25519", "SHA256:new", changed ? "SHA256:old" : null);

        Assert.Equal(decision, TerminalSessionViewModel.RecordHostKeyDecision(info, decision));

        var e = Assert.Single(events);
        Assert.Equal(expected, e.Kind);
        Assert.Contains("host=192.0.2.50:22", e.Detail);
        Assert.Contains("fingerprint=SHA256:new", e.Detail);
        Assert.Equal(changed, e.Detail!.Contains("previous=SHA256:old"));
    }

    [Fact]
    public void M4_blocked_protocol_is_recorded()
    {
        var events = new List<SecurityEvent>();
        using var _ = SecurityEvents.Capture(events);
        using var __ = SecurityPolicy.Use(new SecurityPolicy { BlockedProtocols = [ProtocolKind.Rlogin] });
        var (vm, _, _, _) = Create();
        var conn = new ConnectionNode("old") { Hostname = "192.0.2.60", Settings = { Protocol = ProtocolKind.Rlogin } };
        vm.SessionTree.Add(conn);
        vm.OpenCommand.Execute(vm.SessionTree.FindByNode(conn));
        Assert.Contains(events, e => e.Kind == SecurityEventKind.PolicyBlocked && e.Detail == "protocol=Rlogin");
    }

    [Fact]
    public void M4_events_without_a_sink_are_dropped_silently()
    {
        // No capture and (in tests) no app sink: recording must never throw
        SecurityEvents.Record(SecurityEventKind.Locked, "trigger=user");
    }

    // ---- security overview ------------------------------------------------------------------------

    [Fact]
    public void M4_overview_warns_about_weak_spots_and_never_calls_the_log_tamper_proof()
    {
        using var _ = SecurityPolicy.Use(SecurityPolicy.None);
        var (vm, dialogs, _, _) = Create();
        vm.Settings.AutoLockMinutes = 0;
        vm.Settings.UpdateSource = null;
        vm.SessionTree.Add(new ConnectionNode("switch") { Hostname = "192.0.2.70", Settings = { Protocol = ProtocolKind.Telnet } });
        vm.SessionTree.Add(new ConnectionNode("rdp") { Hostname = "192.0.2.71", Settings = { Protocol = ProtocolKind.Rdp, Rdp = { AuthenticationLevel = RdpAuthenticationLevel.NoAuth } } });
        var log = new SecurityEventLog(Path.Combine(_dir, "security-events.jsonl"));
        log.Append(new SecurityEvent(DateTimeOffset.Now, SecurityEventKind.UnlockFailed, "context=lock-screen"));
        vm.SecurityEventLog = log;

        var checks = vm.BuildSecurityOverview();
        string Status(string area) => checks.Single(c => c.Area == area).Status.ToString();
        Assert.Equal("Warning", Status("Auto-lock"));
        Assert.Equal("Warning", Status("Updates"));
        Assert.Equal("Warning", Status("Unencrypted protocols"));
        Assert.Equal("Warning", Status("RDP server authentication"));
        Assert.Equal("Warning", Status("Security event log"));
        Assert.Contains("NOT tamper-proof", checks.Single(c => c.Area == "Security event log").Detail);
        Assert.DoesNotContain(checks, c => c.Detail.Contains("tamper-proof", StringComparison.Ordinal) && !c.Detail.Contains("NOT tamper-proof", StringComparison.Ordinal));

        vm.ShowSecurityOverviewCommand.Execute(null);
        var text = Assert.Single(dialogs.Infos);
        Assert.StartsWith("5 warning(s).", text);
    }

    [Fact]
    public void M4_overview_reports_the_policy_as_client_side_only()
    {
        using var _ = SecurityPolicy.Use(new SecurityPolicy { BlockedProtocols = [ProtocolKind.Telnet] });
        var (vm, _, _, _) = Create();
        var policy = vm.BuildSecurityOverview().Single(c => c.Area == "Machine policy");
        Assert.Contains("Telnet", policy.Detail);
        Assert.Contains("not a security boundary", policy.Detail);
    }

    [Theory]
    [InlineData(SessionLockSupport.Available, SecurityCheckStatus.Ok)]
    [InlineData(SessionLockSupport.Checking, SecurityCheckStatus.Info)]
    [InlineData(SessionLockSupport.SuspendOnly, SecurityCheckStatus.Warning)]
    [InlineData(SessionLockSupport.Unavailable, SecurityCheckStatus.Warning)]
    public void Session_lock_overview_uses_runtime_support_when_requested(SessionLockSupport state, SecurityCheckStatus expected)
    {
        var (vm, _, _, _) = Create();
        vm.GetSessionLockSupport = () => state;
        SecurityCheck Check() => vm.BuildSecurityOverview().Single(c => c.Area == "Lock with the computer");
        vm.Settings.LockWithWindows = true;
        Assert.Equal(expected, Check().Status);
        state = SessionLockSupport.Unavailable;
        Assert.Equal(SecurityCheckStatus.Warning, Check().Status);
        vm.Settings.LockWithWindows = false;
        Assert.Equal(SecurityCheckStatus.Info, Check().Status);
    }

    [Fact]
    public void M4_overview_with_good_settings_has_no_warnings()
    {
        using var _ = SecurityPolicy.Use(SecurityPolicy.None);
        var (vm, _, _, _) = Create();
        vm.Settings.AutoLockMinutes = 10;
        vm.Settings.AutoUpdate = true;
        vm.Settings.UpdateSource = "https://github.com/example/hostdeck";
        vm.SessionTree.Add(new ConnectionNode("ssh") { Hostname = "192.0.2.80", Settings = { Protocol = ProtocolKind.Ssh2 } });
        var checks = vm.BuildSecurityOverview();
        Assert.DoesNotContain(checks, c => c.Status == SecurityCheckStatus.Warning);
        Assert.StartsWith("No warnings.", MainViewModel.FormatSecurityOverview(checks));
    }
}
