using Tmds.DBus.Protocol;

namespace HostDeck.Desktop;

public enum SessionLockTrigger { SessionLocked, Suspending }

/// <summary>
/// HD-19: Meldet unter Linux über systemd-logind (System-D-Bus), wann HostDeck gesperrt werden soll:
/// <list type="bullet">
/// <item><c>org.freedesktop.login1.Session.Lock</c> der eigenen Sitzung (z. B. <c>loginctl lock-session</c>),</item>
/// <item><c>LockedHint = true</c> der eigenen Sitzung (GNOME/KDE setzen ihn beim Sperren des Bildschirms),</item>
/// <item><c>org.freedesktop.login1.Manager.PrepareForSleep(true)</c> (vor Standby/Ruhezustand).</item>
/// </list>
/// Nur Signale vom Eigentümer des Namens <c>org.freedesktop.login1</c> zählen (auf dem System-Bus nur logind selbst).
/// Ohne logind/D-Bus (Container, andere Init-Systeme) liefert <see cref="StartAsync"/> <c>null</c> – die Einstellung
/// wirkt dann nicht, was die App protokolliert.
/// </summary>
public sealed class LogindLockMonitor : IDisposable
{
    internal const string LogindName = "org.freedesktop.login1";
    internal const string ManagerPath = "/org/freedesktop/login1";
    internal const string ManagerInterface = "org.freedesktop.login1.Manager";
    internal const string SessionInterface = "org.freedesktop.login1.Session";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private readonly DBusConnection _connection;
    private readonly List<IDisposable> _watches = [];

    private readonly CancellationToken _ownerLost;

    private LogindLockMonitor(DBusConnection connection, string? sessionPath, CancellationToken ownerLost)
    {
        _connection = connection;
        SessionPath = sessionPath;
        _ownerLost = ownerLost;
    }

    /// <summary>Nach einem Dienstwechsel muss der Sitzungspfad neu ermittelt werden.</summary>
    public bool IsAvailable => !_ownerLost.IsCancellationRequested;

    /// <summary>Objektpfad der eigenen logind-Sitzung (<c>null</c>: nicht ermittelbar – dann nur Suspend).</summary>
    public string? SessionPath { get; }

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst.</summary>
    public event Action<SessionLockTrigger>? LockRequested;

    /// <summary>Am System-Bus anmelden; <c>null</c>, wenn kein D-Bus/logind erreichbar ist.</summary>
    public static Task<LogindLockMonitor?> StartAsync(Action<string>? log = null) =>
        StartAsync(DBusAddress.System, sessionPathOverride: null, log);

    /// <param name="address">Bus-Adresse (Tests: privater Bus).</param>
    /// <param name="sessionPathOverride">Tests: Sitzungspfad vorgeben statt bei logind zu erfragen.</param>
    internal static async Task<LogindLockMonitor?> StartAsync(string? address, string? sessionPathOverride, Action<string>? log)
    {
        if (string.IsNullOrEmpty(address)) { log?.Invoke("No D-Bus system bus – locking with the desktop session is not available."); return null; }
        DBusConnection? connection = null;
        try
        {
            connection = new DBusConnection(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            var sessionPath = sessionPathOverride ?? await ResolveSessionPathAsync(connection, log).ConfigureAwait(false);
            // A bus can accept signal subscriptions even when no logind service is running.
            var watcher = await connection.WatchNameOwnerAsync(LogindName).ConfigureAwait(false);
            if (watcher.GetCurrentOwner() is not { } owner)
            {
                watcher.Dispose();
                connection.Dispose();
                log?.Invoke("No logind service on D-Bus – locking with the desktop session is not available.");
                return null;
            }
            var monitor = new LogindLockMonitor(connection, sessionPath, watcher.GetOwnerChangedCancellationToken(owner));
            monitor._watches.Add(watcher);
            await monitor.WatchAsync().ConfigureAwait(false);
            log?.Invoke(sessionPath is null
                ? "logind: own session not found – HostDeck locks before suspend, but not with the screen lock."
                : "logind: HostDeck locks together with the desktop session and before suspend.");
            return monitor;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException or InvalidOperationException
                                       or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            log?.Invoke($"logind not reachable – locking with the desktop session is not available ({ex.GetType().Name}).");
            connection?.Dispose();
            return null;
        }
    }

    private async Task WatchAsync()
    {
        _watches.Add(await _connection.WatchSignalAsync(LogindName, ManagerPath, ManagerInterface, "PrepareForSleep",
            static (Message m, object? _) => m.GetBodyReader().ReadBool(),
            (Notification<bool> n) => { if (n.Type == NotificationType.Value && n.Value) Raise(SessionLockTrigger.Suspending); },
            ObserverFlags.None, false, null).ConfigureAwait(false));
        if (SessionPath is null) return;
        _watches.Add(await _connection.WatchSignalAsync(LogindName, SessionPath, SessionInterface, "Lock",
            (Notification n) => { if (n.Type == NotificationType.Value) Raise(SessionLockTrigger.SessionLocked); },
            ObserverFlags.None, false, null).ConfigureAwait(false));
        _watches.Add(await _connection.WatchSignalAsync(LogindName, SessionPath, PropertiesInterface, "PropertiesChanged",
            static (Message m, object? _) => LockedHintSet(m),
            (Notification<bool> n) => { if (n.Type == NotificationType.Value && n.Value) Raise(SessionLockTrigger.SessionLocked); },
            ObserverFlags.None, false, null).ConfigureAwait(false));
    }

    /// <summary>PropertiesChanged(s interface, a{sv} changed, as invalidated): LockedHint der Session auf true?</summary>
    private static bool LockedHintSet(Message message)
    {
        var reader = message.GetBodyReader();
        if (reader.ReadString() != SessionInterface) return false;
        var changed = reader.ReadDictionaryOfStringToVariantValue();
        return changed.TryGetValue("LockedHint", out var value) && value.Type == VariantValueType.Bool && value.GetBool();
    }

    private void Raise(SessionLockTrigger trigger) => LockRequested?.Invoke(trigger);

    private static async Task<string?> ResolveSessionPathAsync(DBusConnection connection, Action<string>? log)
    {
        // 1) Sitzung dieses Prozesses; 2) Fallback über XDG_SESSION_ID (z. B. wenn HostDeck als systemd-User-Dienst läuft)
        try
        {
            return await CallForPathAsync(connection, "GetSessionByPID", w => w.WriteUInt32((uint)Environment.ProcessId), "u").ConfigureAwait(false);
        }
        catch (DBusErrorReplyException ex)
        {
            log?.Invoke($"logind: GetSessionByPID failed ({ex.ErrorName}).");
        }
        if (Environment.GetEnvironmentVariable("XDG_SESSION_ID") is { Length: > 0 } id)
        {
            try { return await CallForPathAsync(connection, "GetSession", w => w.WriteString(id), "s").ConfigureAwait(false); }
            catch (DBusErrorReplyException ex) { log?.Invoke($"logind: GetSession failed ({ex.ErrorName})."); }
        }
        return null;
    }

    private static Task<string> CallForPathAsync(DBusConnection connection, string member, Action<MessageWriterBox> write, string signature)
    {
        MessageBuffer buffer;
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(destination: LogindName, path: ManagerPath, @interface: ManagerInterface, member: member, signature: signature);
            var box = new MessageWriterBox();
            write(box);
            box.Apply(writer);
            buffer = writer.CreateMessage();
        }
        return connection.CallMethodAsync(buffer, static (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString(), null);
    }

    /// <summary>MessageWriter ist ein ref struct – Argumente über diese kleine Hülle sammeln.</summary>
    private sealed class MessageWriterBox
    {
        private uint? _uint;
        private string? _string;
        public void WriteUInt32(uint value) => _uint = value;
        public void WriteString(string value) => _string = value;
        public void Apply(MessageWriter writer)
        {
            if (_uint is { } u) writer.WriteUInt32(u);
            if (_string is { } s) writer.WriteString(s);
        }
    }

    public void Dispose()
    {
        foreach (var watch in _watches) watch.Dispose();
        _watches.Clear();
        _connection.Dispose();
    }
}
