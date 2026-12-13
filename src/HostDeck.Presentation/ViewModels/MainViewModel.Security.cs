using CommunityToolkit.Mvvm.Input;
using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Presentation.Services;

namespace HostDeck.Presentation.ViewModels;

public enum SecurityCheckStatus { Ok, Info, Warning }
public enum SessionLockSupport { Checking, Available, SuspendOnly, Unavailable }

/// <summary>One line of the security overview.</summary>
public sealed record SecurityCheck(string Area, SecurityCheckStatus Status, string Detail);

/// <summary>M4: security overview – what protects this installation and where it is weak. Read-only; changes nothing.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Security event log (set by the app) – the overview shows recent failed unlocks from it.</summary>
    public SecurityEventLog? SecurityEventLog { get; set; }

    /// <summary>Runtime status queried when the overview opens, including loss of the Linux system bus.</summary>
    public Func<SessionLockSupport> GetSessionLockSupport { get; set; } = static () =>
        OperatingSystem.IsWindows() ? SessionLockSupport.Available : SessionLockSupport.Checking;

    /// <summary>Plaintext protocols: credentials and session content travel unencrypted.</summary>
    internal static readonly ProtocolKind[] PlaintextProtocols = [ProtocolKind.Telnet, ProtocolKind.Rlogin, ProtocolKind.Raw, ProtocolKind.Http];

    internal IReadOnlyList<SecurityCheck> BuildSecurityOverview()
    {
        var checks = new List<SecurityCheck>
        {
            new("Local database", SecurityCheckStatus.Ok,
                "Encrypted with SQLCipher; the key is derived from your master password (Argon2id). Passwords never leave it unencrypted."),
        };
        checks.Add(_store.HasDeviceUnlock
            ? new("Unlock without password", SecurityCheckStatus.Info,
                "On – anyone signed in as you on this computer can open HostDeck without the master password.")
            : new("Unlock without password", SecurityCheckStatus.Ok, "Off – the master password is required at start."));

        checks.Add(Settings.AutoLockMinutes > 0
            ? new("Auto-lock", SecurityCheckStatus.Ok, $"After {Settings.AutoLockMinutes} minute(s) without input.")
            : new("Auto-lock", SecurityCheckStatus.Warning, "Off – an unattended HostDeck stays open. Turn it on in Settings → Behavior."));
        const string lockArea = "Lock with the computer";
        checks.Add(!Settings.LockWithWindows
            ? new SecurityCheck(lockArea, SecurityCheckStatus.Info, "Off – locking the computer does not lock HostDeck.")
            : GetSessionLockSupport() switch
            {
                SessionLockSupport.Available => new(lockArea, SecurityCheckStatus.Ok, "Monitoring session lock and suspend events."),
                SessionLockSupport.SuspendOnly => new(lockArea, SecurityCheckStatus.Warning,
                    "Only suspend is monitored. HostDeck could not identify the desktop session. Use manual lock or auto-lock."),
                SessionLockSupport.Checking => new(lockArea, SecurityCheckStatus.Info, "Checking system support. Open this overview again to verify."),
                _ => new(lockArea, SecurityCheckStatus.Warning,
                    "Enabled, but session monitoring is unavailable. Check logind and D-Bus, then restart HostDeck. Use manual lock or auto-lock."),
            });

        checks.Add(Settings.AutoUpdate && !string.IsNullOrWhiteSpace(Settings.UpdateSource)
            ? new("Updates", SecurityCheckStatus.Ok, "Installed automatically from " + Settings.UpdateSource + ".")
            : new("Updates", SecurityCheckStatus.Warning, string.IsNullOrWhiteSpace(Settings.UpdateSource)
                ? "No update source – security fixes are not installed."
                : "Automatic updates are off – install security fixes yourself (Settings → Updates)."));
        checks.Add(new("Update integrity", SecurityCheckStatus.Info,
            "Packages are fetched over HTTPS from the configured source. Release files are not code-signed; " +
            "compare downloads with the published SHA256SUMS file (see docs/RELEASE_VERIFICATION.md)."));

        checks.Add(Settings.SessionLogging
            ? new("Session logging", SecurityCheckStatus.Info,
                "On – terminal output is written to text files and can contain secrets that a server shows.")
            : new("Session logging", SecurityCheckStatus.Ok, "Off."));

        // Machine policy
        var load = SecurityPolicy.LoadResult;
        var policy = SecurityPolicy.Current;
        if (load.Warning is { } warning)
            checks.Add(new("Machine policy", SecurityCheckStatus.Warning,
                policy.IsEmpty ? warning : warning + " " + string.Join(". ", policy.Describe()) + "."));
        else if (load.Path is null && policy.IsEmpty)
            checks.Add(new("Machine policy", SecurityCheckStatus.Info, $"None ({SecurityPolicy.DefaultPath} does not exist)."));
        else
            checks.Add(new("Machine policy", SecurityCheckStatus.Ok,
                (policy.IsEmpty ? "Loaded, no rules." : string.Join("; ", policy.Describe()) + ".") +
                " Enforced by this client only – not a security boundary."));

        // Libraries
        foreach (var lib in Libraries)
        {
            var name = NameOf(lib);
            var ownPassword = !string.IsNullOrEmpty(_store.ReadDocument(lib.Doc(TeamPasswordDocument)));
            var mode = lib.ReadOnly ? "read-only" : "read/write";
            checks.Add(ownPassword
                ? new($"Library “{name}”", SecurityCheckStatus.Ok, $"Own file password, {mode}. Who can open it is decided by the file share permissions.")
                : new($"Library “{name}”", SecurityCheckStatus.Warning,
                    $"No own file password ({mode}) – stored passwords use mRemoteNG's publicly known default key; anyone who can read the file can read them."));
        }
        if (Libraries.Any())
            checks.Add(new("Library roles", SecurityCheckStatus.Info,
                "“Read-only” is a client setting, not access control: only the permissions of the file share decide who can change a library."));

        // Connections
        var connections = SessionTree.Tree.Root.Descendants().OfType<ConnectionNode>().Select(c => (c, s: SettingsResolver.Resolve(c))).ToList();
        var plaintext = connections.Count(x => PlaintextProtocols.Contains(x.s.Protocol ?? ProtocolKind.Rdp));
        if (plaintext > 0)
            checks.Add(new("Unencrypted protocols", SecurityCheckStatus.Warning,
                $"{plaintext} connection(s) use Telnet, Rlogin, Raw or HTTP – user names, passwords and all content travel unencrypted."));
        var rdp = connections.Where(x => (x.s.Protocol ?? ProtocolKind.Rdp) == ProtocolKind.Rdp).ToList();
        var noServerAuth = rdp.Count(x => x.s.Rdp.AuthenticationLevel == RdpAuthenticationLevel.NoAuth);
        if (noServerAuth > 0)
            checks.Add(new("RDP server authentication", SecurityCheckStatus.Warning,
                $"{noServerAuth} RDP connection(s) connect without checking the server's identity (“Server authentication: none”)."));
        var drives = rdp.Count(x => x.s.Rdp.RedirectDiskDrives is RdpDiskDrives.All or RdpDiskDrives.Local or RdpDiskDrives.Custom);
        if (drives > 0)
            checks.Add(new("RDP drive redirection", SecurityCheckStatus.Info,
                $"{drives} RDP connection(s) share local drives with the remote computer" +
                (policy.DisableRdpDriveRedirection ? " – blocked by the machine policy." : ".")));
        var vnc = connections.Count(x => x.s.Protocol == ProtocolKind.Vnc);
        if (vnc > 0)
            checks.Add(new("VNC", SecurityCheckStatus.Info, $"{vnc} VNC connection(s): VNC itself does not encrypt the session – use it only inside a VPN or SSH tunnel."));
        if (plaintext == 0 && noServerAuth == 0)
            checks.Add(new("Connections", SecurityCheckStatus.Ok, $"{connections.Count} connection(s), none with an unencrypted protocol or RDP without server authentication."));

        // Security event log
        if (SecurityEventLog is { } log)
        {
            var since = DateTimeOffset.Now.AddDays(-7);
            var recent = log.ReadRecent(1000).Where(e => e.Time >= since).ToList();
            var failed = recent.Count(e => e.Kind == SecurityEventKind.UnlockFailed);
            checks.Add(new("Security event log", failed > 0 ? SecurityCheckStatus.Warning : SecurityCheckStatus.Info,
                $"{log.Path} – {recent.Count} event(s) in the last 7 days" + (failed > 0 ? $", {failed} failed unlock attempt(s)" : "") +
                ". Local file, NOT tamper-proof: it can be edited or deleted by you and by programs running as you."));
        }
        return checks;
    }

    internal static string FormatSecurityOverview(IReadOnlyList<SecurityCheck> checks)
    {
        static string Mark(SecurityCheckStatus s) => s switch
        {
            SecurityCheckStatus.Ok => "[OK]  ",
            SecurityCheckStatus.Warning => "[WARN]",
            _ => "[INFO]",
        };
        var warnings = checks.Count(c => c.Status == SecurityCheckStatus.Warning);
        var header = warnings == 0 ? "No warnings." : $"{warnings} warning(s).";
        return header + "\n\n" + string.Join("\n\n", checks.Select(c => $"{Mark(c.Status)} {c.Area}\n        {c.Detail}"));
    }

    [RelayCommand]
    private void ShowSecurityOverview() => _dialogs.ShowInfo("Security overview", FormatSecurityOverview(BuildSecurityOverview()));
}
