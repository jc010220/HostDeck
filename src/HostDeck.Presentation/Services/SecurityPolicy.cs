using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HostDeck.Core.Model;

namespace HostDeck.Presentation.Services;

/// <summary>
/// Machine policy set by an administrator (M4): <c>%ProgramData%\HostDeck\policy.json</c> on Windows,
/// <c>/etc/hostdeck/policy.json</c> on Linux. All rules are enforced by this client only. A user who can change the
/// file, the program or its memory can bypass them – this is NOT a security boundary. It helps administrators keep
/// honest users on safe defaults; it does not replace server-side controls (RDP/SSH server configuration, GPOs).
/// </summary>
public sealed class SecurityPolicy
{
    /// <summary>Protocols HostDeck must not open (e.g. Telnet, Rlogin, Raw, Http).</summary>
    public List<ProtocolKind> BlockedProtocols { get; set; } = [];
    /// <summary>Forced value of “Update automatically” (null = the user decides).</summary>
    public bool? AutoUpdate { get; set; }
    /// <summary>Auto-lock must be on and at most this many minutes (null = the user decides).</summary>
    public int? MaxAutoLockMinutes { get; set; }
    /// <summary>Forced value of “Lock when the computer is locked or suspended” (null = the user decides).</summary>
    public bool? LockWithSession { get; set; }
    /// <summary>RDP: never redirect local drives.</summary>
    public bool DisableRdpDriveRedirection { get; set; }
    /// <summary>RDP: never redirect the clipboard.</summary>
    public bool DisableRdpClipboardRedirection { get; set; }
    /// <summary>RDP: never redirect printers and serial/parallel ports.</summary>
    public bool DisableRdpDeviceRedirection { get; set; }
    /// <summary>“Export as mRemoteNG file” only without passwords.</summary>
    public bool DisablePasswordExport { get; set; }
    /// <summary>Terminal session logging (full session output in a text file) is off and cannot be turned on.</summary>
    public bool DisableSessionLogging { get; set; }

    /// <summary>No rules.</summary>
    public static SecurityPolicy None { get; } = new();

    [JsonIgnore]
    public bool IsEmpty => BlockedProtocols.Count == 0 && AutoUpdate is null && MaxAutoLockMinutes is null && LockWithSession is null
                           && !DisableRdpDriveRedirection && !DisableRdpClipboardRedirection && !DisableRdpDeviceRedirection
                           && !DisablePasswordExport && !DisableSessionLogging;

    // ---- current policy --------------------------------------------------------------------------------------------

    private static readonly AsyncLocal<SecurityPolicy?> TestOverride = new();

    /// <summary>Policy in effect (set once at start-up by the app).</summary>
    public static SecurityPolicy Current => TestOverride.Value ?? LoadResult.Policy;

    /// <summary>Result of loading the machine policy (for the security overview and the start-up warning).</summary>
    public static PolicyLoadResult LoadResult { get; private set; } = new(None, null, null);

    /// <summary>Load the machine policy from <see cref="DefaultPath"/> (or <paramref name="path"/>) and make it current.</summary>
    public static PolicyLoadResult LoadMachinePolicy(string? path = null)
    {
        return LoadResult = LoadWithFallback(path ?? DefaultPath, LoadResult);
    }

    // Never cache machine rules in a user-writable profile. An administrator can keep a validated
    // copy beside the policy for cold starts. Removing the primary file still disables the policy.
    internal static PolicyLoadResult LoadWithFallback(string path, PolicyLoadResult? previous)
    {
        var result = Load(path);
        if (result.Error is null) return result;
        if (previous is not null && previous.Path == path && previous.Policy != None)
            return result with { Policy = previous.Policy, Fallback = "The last valid policy from this session remains active." };

        var backupPath = Path.ChangeExtension(path, ".last-good.json");
        var backup = Load(backupPath);
        if (backup.Error is not null)
            return result with { Error = $"{result.Error} The backup policy is invalid. {backup.Error}" };
        if (backup.Path is null) return result;
        return result with { Policy = backup.Policy, Fallback = $"Using the administrator's backup policy at {backupPath}." };
    }

    /// <summary>Tests only: policy for the current async flow.</summary>
    internal static IDisposable Use(SecurityPolicy policy)
    {
        var previous = TestOverride.Value;
        TestOverride.Value = policy;
        return new Restore(() => TestOverride.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    public static string DefaultPath => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HostDeck", "policy.json")
        : "/etc/hostdeck/policy.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // typos must not silently drop a rule
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>
    /// Validate a single policy as a whole. Missing file ⇒ no policy. All other failures are reported
    /// in <see cref="PolicyLoadResult.Error"/>. The machine policy loader handles fallback separately.
    /// </summary>
    public static PolicyLoadResult Load(string path)
    {
        try
        {
            // File.Exists also returns false on access errors. Only absence of the file is optional.
            var policy = JsonSerializer.Deserialize<SecurityPolicy>(File.ReadAllText(path), Options);
            if (policy is null) return new(None, path, "Expected a JSON object containing policy rules.");
            if (policy.BlockedProtocols is null) return new(None, path, "BlockedProtocols must be an array of protocol names.");
            policy.BlockedProtocols = [.. policy.BlockedProtocols.Distinct()];
            if (policy.MaxAutoLockMinutes is < 1)
                return new(None, path, "MaxAutoLockMinutes must be at least 1.");
            return new(policy, path, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(None, null, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new(None, path, ex.Message);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    // ---- enforcement -----------------------------------------------------------------------------------------------

    /// <summary>Reason why <paramref name="protocol"/> must not be opened, or null.</summary>
    public string? BlockReason(ProtocolKind protocol) => BlockedProtocols.Contains(protocol)
        ? $"{protocol.DisplayName()} connections are blocked by your administrator's HostDeck policy."
        : null;

    /// <summary>Forces the policy onto the app settings. Returns true if a value was changed.</summary>
    public bool Apply(AppSettings settings)
    {
        var before = (settings.AutoUpdate, settings.AutoLockMinutes, settings.LockWithWindows, settings.SessionLogging);
        if (AutoUpdate is { } autoUpdate) settings.AutoUpdate = autoUpdate;
        if (MaxAutoLockMinutes is { } max && (settings.AutoLockMinutes <= 0 || settings.AutoLockMinutes > max))
            settings.AutoLockMinutes = max;
        if (LockWithSession is { } lockWithSession) settings.LockWithWindows = lockWithSession;
        if (DisableSessionLogging) settings.SessionLogging = false;
        return before != (settings.AutoUpdate, settings.AutoLockMinutes, settings.LockWithWindows, settings.SessionLogging);
    }

    /// <summary>Removes forbidden redirections from resolved connection settings (in place).</summary>
    public ConnectionSettings Restrict(ConnectionSettings settings)
    {
        var rdp = settings.Rdp;
        if (DisableRdpDriveRedirection)
        {
            rdp.RedirectDiskDrives = RdpDiskDrives.None;
            rdp.RedirectDiskDrivesCustom = null;
        }
        if (DisableRdpClipboardRedirection) rdp.RedirectClipboard = false;
        if (DisableRdpDeviceRedirection)
        {
            rdp.RedirectPrinters = false;
            rdp.RedirectPorts = false;
        }
        return settings;
    }

    /// <summary>Human-readable list of the active rules (security overview, settings dialog).</summary>
    public IReadOnlyList<string> Describe()
    {
        var rules = new List<string>();
        if (BlockedProtocols.Count > 0) rules.Add("Blocked protocols: " + string.Join(", ", BlockedProtocols.Select(p => p.DisplayName())));
        if (AutoUpdate is { } u) rules.Add(u ? "Automatic updates are always on" : "Automatic updates are always off");
        if (MaxAutoLockMinutes is { } m) rules.Add($"Auto-lock after at most {m} minutes");
        if (LockWithSession is { } l) rules.Add(l ? "Locks together with the computer" : "Does not lock together with the computer");
        if (DisableRdpDriveRedirection) rules.Add("RDP drive redirection is off");
        if (DisableRdpClipboardRedirection) rules.Add("RDP clipboard redirection is off");
        if (DisableRdpDeviceRedirection) rules.Add("RDP printer and port redirection is off");
        if (DisablePasswordExport) rules.Add("Exports never contain passwords");
        if (DisableSessionLogging) rules.Add("Terminal session logging is off");
        return rules;
    }
}

/// <param name="Path">File that was read (null = no policy file).</param>
/// <param name="Error">Why the file could not be used (null = fine).</param>
public sealed record PolicyLoadResult(SecurityPolicy Policy, string? Path, string? Error)
{
    public string? Fallback { get; init; }
    public string? Warning => Error is null ? null
        : $"Could not use the HostDeck policy at {Path}. {Error} {Fallback ?? "No machine policy is active."}";
}
