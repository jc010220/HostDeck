using System.Diagnostics;
using HostDeck.Desktop;
using Tmds.DBus.Protocol;

namespace HostDeck.Tests.Security;

/// <summary>
/// HD-19: Linux-Sperre mit der Desktop-Sitzung und vor Suspend über logind-Signale. Getestet gegen einen privaten
/// dbus-daemon, auf dem der Test den Namen org.freedesktop.login1 übernimmt (kein echtes logind/System-Bus nötig).
/// </summary>
public sealed class M2LogindLockTests : IAsyncLifetime
{
    private const string Session = "/org/freedesktop/login1/session/_3";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd19-").FullName;
    private Process? _daemon;
    private string? _address;

    public async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/dbus-daemon")) return;
        _daemon = Process.Start(new ProcessStartInfo("/usr/bin/dbus-daemon",
            ["--session", "--nofork", "--print-address", $"--address=unix:path={Path.Combine(_dir, "bus")}"])
        { RedirectStandardOutput = true, UseShellExecute = false });
        _address = (await _daemon!.StandardOutput.ReadLineAsync())?.Trim();
    }

    public ValueTask DisposeAsync()
    {
        try { _daemon?.Kill(); _daemon?.WaitForExit(2000); } catch (InvalidOperationException) { }
        _daemon?.Dispose();
        Directory.Delete(_dir, recursive: true);
        return ValueTask.CompletedTask;
    }

    private async Task<DBusConnection> ConnectAsync(bool asLogind)
    {
        var c = new DBusConnection(_address!);
        await c.ConnectAsync();
        if (asLogind) await c.RequestNameAsync(LogindLockMonitor.LogindName, RequestNameOptions.Default);
        return c;
    }

    private static void Emit(DBusConnection c, string path, string iface, string member, bool? arg = null)
    {
        using var w = c.GetMessageWriter();
        w.WriteSignalHeader(null, path, iface, member, arg is null ? null : "b");
        if (arg is { } b) w.WriteBool(b);
        Assert.True(c.TrySendMessage(w.CreateMessage()));
    }

    private static void EmitLockedHint(DBusConnection c, bool value)
    {
        using var w = c.GetMessageWriter();
        w.WriteSignalHeader(null, Session, "org.freedesktop.DBus.Properties", "PropertiesChanged", "sa{sv}as");
        w.WriteString(LogindLockMonitor.SessionInterface);
        var dict = w.WriteDictionaryStart();
        w.WriteDictionaryEntryStart();
        w.WriteString("LockedHint");
        w.WriteVariantBool(value);
        w.WriteDictionaryEnd(dict);
        var arr = w.WriteArrayStart(DBusType.String);
        w.WriteArrayEnd(arr);
        Assert.True(c.TrySendMessage(w.CreateMessage()));
    }

    private static async Task<SessionLockTrigger?> NextAsync(System.Collections.Concurrent.BlockingCollection<SessionLockTrigger> q, int ms = 3000) =>
        await Task.Run(() => q.TryTake(out var t, ms) ? t : (SessionLockTrigger?)null);

    [Fact]
    public async Task HD19_session_lock_locked_hint_and_suspend_request_a_lock_only_from_logind()
    {
        Assert.SkipWhen(_address is null, "dbus-daemon not available.");
        using var logind = await ConnectAsync(asLogind: true);
        using var intruder = await ConnectAsync(asLogind: false);
        using var monitor = await LogindLockMonitor.StartAsync(_address, Session, null);
        Assert.NotNull(monitor);
        var q = new System.Collections.Concurrent.BlockingCollection<SessionLockTrigger>();
        monitor!.LockRequested += q.Add;

        // Fremder Absender (nicht org.freedesktop.login1) ⇒ ignoriert
        Emit(intruder, Session, LogindLockMonitor.SessionInterface, "Lock");
        Assert.Null(await NextAsync(q, 800));

        Emit(logind, Session, LogindLockMonitor.SessionInterface, "Lock");
        Assert.Equal(SessionLockTrigger.SessionLocked, await NextAsync(q));

        // Andere Sitzung ⇒ ignoriert
        Emit(logind, "/org/freedesktop/login1/session/_9", LogindLockMonitor.SessionInterface, "Lock");
        Assert.Null(await NextAsync(q, 800));

        EmitLockedHint(logind, false);
        Assert.Null(await NextAsync(q, 800));
        EmitLockedHint(logind, true);
        Assert.Equal(SessionLockTrigger.SessionLocked, await NextAsync(q));

        Emit(logind, LogindLockMonitor.ManagerPath, LogindLockMonitor.ManagerInterface, "PrepareForSleep", false);
        Assert.Null(await NextAsync(q, 800)); // Aufwachen
        Emit(logind, LogindLockMonitor.ManagerPath, LogindLockMonitor.ManagerInterface, "PrepareForSleep", true);
        Assert.Equal(SessionLockTrigger.Suspending, await NextAsync(q));
    }

    [Fact]
    public async Task HD19_a_running_bus_without_logind_does_not_count_as_lock_support()
    {
        Assert.SkipWhen(_address is null, "dbus-daemon not available.");
        using var monitor = await LogindLockMonitor.StartAsync(_address, Session, null);
        Assert.Null(monitor);
    }

    [Fact]
    public async Task HD19_losing_the_logind_owner_invalidates_lock_support()
    {
        Assert.SkipWhen(_address is null, "dbus-daemon not available.");
        using var logind = await ConnectAsync(asLogind: true);
        using var monitor = await LogindLockMonitor.StartAsync(_address, Session, null);
        Assert.NotNull(monitor);
        Assert.True(monitor.IsAvailable);
        logind.Dispose();
        for (var attempt = 0; attempt < 100 && monitor.IsAvailable; attempt++)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.False(monitor.IsAvailable);
    }

    [Fact]
    public async Task HD19_without_a_bus_the_monitor_reports_unavailable_instead_of_failing()
    {
        var log = new List<string>();
        Assert.Null(await LogindLockMonitor.StartAsync($"unix:path={Path.Combine(_dir, "missing")}", Session, log.Add));
        Assert.Contains(log, l => l.Contains("not available"));
    }
}
