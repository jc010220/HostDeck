using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HostDeck.Presentation.Services;

public enum SecurityEventKind
{
    AppStarted,
    UnlockSucceeded,
    UnlockFailed,
    Locked,
    MasterPasswordChanged,
    DeviceUnlockChanged,
    Import,
    Export,
    BackupRestored,
    TeamPasswordChanged,
    TeamPasswordRemoved,
    LibraryConnected,
    LibraryDisconnected,
    LibraryVersionRestored,
    HostKeyAccepted,
    HostKeyChanged,
    HostKeyRejected,
    PolicyLoaded,
    PolicyInvalid,
    PolicyBlocked,
}

/// <summary>One line of the security event log. <see cref="Detail"/> never contains secrets.</summary>
public sealed record SecurityEvent(DateTimeOffset Time, SecurityEventKind Kind, string? Detail);

/// <summary>
/// Local security event log (M4). Records security-relevant actions – unlock, lock, password changes, import/export,
/// restore, library changes, host keys, policy – so a user or administrator can review them. It is a plain local file
/// that the user (and any program running as the user) can edit or delete: it is NOT tamper-proof and not an audit
/// trail in the compliance sense. It never contains passwords, keys, tokens, one-time codes, clipboard or terminal
/// content, or snippet parameters – callers pass only fixed key=value details, and <see cref="Record"/> strips
/// control characters and caps the length.
/// </summary>
public static class SecurityEvents
{
    /// <summary>Receiver (set by the app: <see cref="SecurityEventLog.Append"/>). Null = events are dropped.</summary>
    public static Action<SecurityEvent>? Sink { get; set; }

    private static readonly AsyncLocal<Action<SecurityEvent>?> TestSink = new();

    /// <summary>Tests only: receive the events of the current async flow.</summary>
    internal static IDisposable Capture(List<SecurityEvent> into)
    {
        var previous = TestSink.Value;
        TestSink.Value = e => { lock (into) into.Add(e); };
        return new Restore(() => TestSink.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    public const int MaxDetailLength = 300;

    public static void Record(SecurityEventKind kind, string? detail = null)
    {
        var e = new SecurityEvent(DateTimeOffset.Now, kind, detail is null ? null : Clean(detail));
        try
        {
            (TestSink.Value ?? Sink)?.Invoke(e);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // never break the action that is being recorded
        }
    }

    internal static string Clean(string detail)
    {
        var clean = new string(detail.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray()).Trim();
        return clean.Length > MaxDetailLength ? clean[..MaxDetailLength] + " …" : clean;
    }
}

/// <summary>
/// File behind <see cref="SecurityEvents"/>: JSON Lines in the app's state directory, rotated at 1 MB (one previous
/// file is kept). Plain text, readable and writable by the user – NOT tamper-proof.
/// </summary>
public sealed class SecurityEventLog(string path)
{
    public const long MaxBytes = 1024 * 1024;
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public string Path { get; } = path;
    public string PreviousPath => Path + ".1";

    /// <summary>Windows: %LOCALAPPDATA%\HostDeck\logs\security-events.jsonl, Linux: ~/.local/state/HostDeck/logs/….</summary>
    public static string DefaultPath => System.IO.Path.Combine(HostDeck.Core.Platform.AppPaths.StateDirectory, "logs", "security-events.jsonl");

    public void Append(SecurityEvent e)
    {
        lock (_gate)
        {
            HostDeck.Core.Platform.AppPaths.EnsurePrivateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            if (File.Exists(Path) && new FileInfo(Path).Length >= MaxBytes) File.Move(Path, PreviousPath, overwrite: true);
            File.AppendAllText(Path, JsonSerializer.Serialize(e, Options) + "\n", Encoding.UTF8);
        }
    }

    /// <summary>Newest events first (at most <paramref name="max"/>). Lines that cannot be read are skipped.</summary>
    public IReadOnlyList<SecurityEvent> ReadRecent(int max = 200)
    {
        var events = new List<SecurityEvent>();
        lock (_gate)
        {
            foreach (var file in new[] { PreviousPath, Path })
            {
                if (!File.Exists(file)) continue;
                try
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        if (line.Length == 0) continue;
                        try
                        {
                            if (JsonSerializer.Deserialize<SecurityEvent>(line, Options) is { } e) events.Add(e);
                        }
                        catch (JsonException) { /* edited or truncated line */ }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        events.Reverse();
        return events.Take(max).ToList();
    }
}
