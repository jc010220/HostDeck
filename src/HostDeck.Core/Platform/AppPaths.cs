namespace HostDeck.Core.Platform;

/// <summary>
/// Ablageorte je Betriebssystem. Windows: wie bisher %APPDATA%\HostDeck (Einstellungen und Datenbank) und
/// %LOCALAPPDATA%\HostDeck (Protokolle). Linux: XDG-Basisverzeichnisse (~/.config, ~/.local/share, ~/.local/state).
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "HostDeck";

    /// <summary>settings.json (nicht geheim).</summary>
    public static string ConfigDirectory => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName)
        : Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), AppFolderName);

    /// <summary>Verschlüsselte Datenbank, Schlüsseldatei und persönliche Sicherungen.</summary>
    public static string DataDirectory => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName)
        : Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(".local", "share")), AppFolderName);

    /// <summary>Protokolle und sonstiger lokaler Zustand.</summary>
    public static string StateDirectory => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName)
        : Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(".local", "state")), AppFolderName);

    /// <summary>Ordner „Downloads“ des Benutzers (XDG-Benutzerverzeichnis unter Linux, falls konfiguriert).</summary>
    public static string DownloadsDirectory
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!OperatingSystem.IsWindows() && ReadXdgUserDir("XDG_DOWNLOAD_DIR", home) is { } configured) return configured;
            return Path.Combine(home, "Downloads");
        }
    }

    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Ordner anlegen – unter Linux nur für den eigenen Benutzer (0700), denn $HOME ist auf vielen Distributionen für
    /// andere lesbar. Unter Windows schützt die ACL von %APPDATA%. Bestehende Ordner werden nur mit
    /// <paramref name="tightenExisting"/> eingeschränkt (nie fremde Ordner wie /tmp oder eine Netzfreigabe ändern).
    /// </summary>
    public static string EnsurePrivateDirectory(string path, bool tightenExisting = false)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return path;
        }
        var existed = Directory.Exists(path);
        Directory.CreateDirectory(path, PrivateMode);
        if ((!existed || tightenExisting) && (File.GetUnixFileMode(path) & ~PrivateMode) != 0)
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) & PrivateMode);
        return path;
    }

    internal static string Xdg(string variable, string fallbackBelowHome)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        // Laut XDG-Spezifikation sind nur absolute Pfade gültig, alles andere wird ignoriert
        if (!string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value)) return value;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallbackBelowHome);
    }

    /// <summary>Liest z. B. XDG_DOWNLOAD_DIR="$HOME/Downloads" aus ~/.config/user-dirs.dirs.</summary>
    internal static string? ReadXdgUserDir(string key, string home, string? file = null)
    {
        try
        {
            file ??= Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "user-dirs.dirs");
            if (!File.Exists(file)) return null;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (!line.StartsWith(key + "=", StringComparison.Ordinal)) continue;
                var value = line[(key.Length + 1)..].Trim().Trim('"');
                value = value.Replace("$HOME", home, StringComparison.Ordinal);
                return Path.IsPathRooted(value) && value.TrimEnd('/') != home.TrimEnd('/') ? value : null;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
