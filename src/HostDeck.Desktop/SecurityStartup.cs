using HostDeck.Presentation.Services;

namespace HostDeck.Desktop;

/// <summary>
/// M4 start-up wiring shared by the Windows and the Linux app: local security event log and machine policy.
/// </summary>
public static class SecurityStartup
{
    public static SecurityEventLog? EventLog { get; private set; }

    /// <summary>
    /// Connects the security event log, loads the machine policy and records both. Returns a warning for the user when
    /// a policy file exists but cannot be used (then no rules apply – see <see cref="SecurityPolicy.Load"/>).
    /// </summary>
    public static string? Initialize(string? eventLogPath = null, string? policyPath = null)
    {
        var log = EventLog = new SecurityEventLog(eventLogPath ?? SecurityEventLog.DefaultPath);
        SecurityEvents.Sink = e =>
        {
            try { log.Append(e); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Security event log", ex); }
        };
        SecurityEvents.Record(SecurityEventKind.AppStarted, $"version={typeof(SecurityStartup).Assembly.GetName().Version}");

        var policy = SecurityPolicy.LoadMachinePolicy(policyPath);
        if (policy.Error is { } error)
        {
            Log.Info($"Policy file {policy.Path} ignored: {error}");
            SecurityEvents.Record(SecurityEventKind.PolicyInvalid, $"file={policy.Path} error={error}");
            return $"The HostDeck policy file of this computer could not be read and is ignored – none of its rules apply:\n\n{policy.Path}\n{error}\n\nPlease tell your administrator.";
        }
        if (policy.Path is not null)
        {
            var rules = policy.Policy.Describe();
            Log.Info($"Policy loaded from {policy.Path}: {(rules.Count == 0 ? "no rules" : string.Join("; ", rules))}");
            SecurityEvents.Record(SecurityEventKind.PolicyLoaded, $"file={policy.Path} rules={rules.Count}");
        }
        return null;
    }

    /// <summary>Records an unlock attempt (never the password) and returns <paramref name="success"/>.</summary>
    public static bool RecordUnlock(bool success, string context)
    {
        SecurityEvents.Record(success ? SecurityEventKind.UnlockSucceeded : SecurityEventKind.UnlockFailed, $"context={context}");
        return success;
    }
}
