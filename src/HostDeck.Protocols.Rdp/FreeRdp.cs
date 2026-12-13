using System.Globalization;
using System.Text;

namespace HostDeck.Protocols.Rdp;

/// <summary>Was die Linux-Ansicht zusätzlich zum Plan vorgibt.</summary>
public sealed record FreeRdpOptions
{
    /// <summary>X11-Fenster, in das FreeRDP zeichnet (/parent-window); null = eigenes Fenster.</summary>
    public ulong? ParentWindow { get; init; }
    /// <summary>Größe des Tab-Bereichs in Pixeln (für „an Fenster anpassen“).</summary>
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 800;
    /// <summary>Ordner für die Laufwerksumleitung (Windows-Laufwerksbuchstaben gibt es unter Linux nicht).</summary>
    public string? HomeDirectory { get; init; }
    /// <summary>Fenstertitel (Fallback ohne Einbettung).</summary>
    public string? Title { get; init; }
}

/// <summary>
/// Übersetzt einen geprüften <see cref="RdpPlan"/> in Argumente für FreeRDP 3 (xfreerdp3). Die Argumente enthalten das
/// Passwort und werden deshalb NIE auf der Kommandozeile übergeben (für alle Benutzer in ps//proc sichtbar), sondern
/// über eine Pipe (<c>/args-from:fd:N</c>), Zeile für Zeile.
/// </summary>
public static class FreeRdpArguments
{
    /// <summary>Hinweis für die Anzeige, wenn eine Einstellung unter Linux bewusst nicht umgesetzt wird; sonst <c>null</c>.</summary>
    public static string? DriveNotice(RdpPlan plan) =>
        plan.RedirectDriveLetters.Count > 0
            ? $"Drive redirection of {string.Join(", ", plan.RedirectDriveLetters.Select(d => d + ":"))} is not available on Linux – no folder is shared."
            : null;

    public static bool RequestsHomeDirectory(RdpPlan plan) =>
        plan.RedirectDriveLetters.Count == 0 && plan.Properties.Any(p => p.Name == "RedirectDrives" && p.Value is true);

    public static IReadOnlyList<string> Build(RdpPlan plan, FreeRdpOptions options)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var args = new List<string>();
        object? Prop(string name) => plan.Properties.FirstOrDefault(p => p.Name == name)?.Value;
        bool Flag(string name) => Prop(name) is true;
        int Int(string name, int fallback = 0) => Prop(name) switch { int i => i, uint u => (int)u, bool b => b ? 1 : 0, _ => fallback };
        string? Str(string name) => Prop(name) as string;

        args.Add($"/v:{FormatHost(plan.Server)}:{plan.Port}");
        if (!string.IsNullOrEmpty(plan.UserName)) args.Add($"/u:{plan.UserName}");
        if (!string.IsNullOrEmpty(plan.Domain)) args.Add($"/d:{plan.Domain}");
        if (!string.IsNullOrEmpty(plan.Password)) args.Add($"/p:{plan.Password}");
        if (options.ParentWindow is { } parent) args.Add($"/parent-window:{parent}");
        if (!string.IsNullOrEmpty(options.Title)) args.Add($"/title:{options.Title}");

        // ---- Anzeige ----
        var width = Math.Clamp(options.Width, 200, 8192);
        var height = Math.Clamp(options.Height, 200, 8192);
        switch (plan.ResolutionMode)
        {
            case Core.Model.RdpResolutionMode.Fullscreen:
                args.Add("/f");
                break;
            case Core.Model.RdpResolutionMode.Fixed when plan.FixedWidth is > 0 and <= 8192 && plan.FixedHeight is > 0 and <= 8192:
                args.Add($"/size:{plan.FixedWidth}x{plan.FixedHeight}");
                args.Add("/smart-sizing"); // im Tab einpassen (FreeRDP kann nicht scrollen)
                break;
            case Core.Model.RdpResolutionMode.SmartSize:
                args.Add($"/size:{width}x{height}");
                args.Add("/smart-sizing");
                break;
            default:
                args.Add($"/size:{width}x{height}");
                if (plan.DynamicResolution) args.Add("/dynamic-resolution");
                break;
        }
        args.Add($"/bpp:{Int("ColorDepth", 32)}");
        if (plan.DesktopScaleFactor > 100)
        {
            args.Add($"/scale-desktop:{plan.DesktopScaleFactor}");
            args.Add($"/scale-device:{plan.DeviceScaleFactor}");
        }

        // ---- Sicherheit ----
        if (!Flag("EnableCredSspSupport")) args.Add("-sec-nla");
        // Zertifikat: 0 = ohne Prüfung verbinden (ausdrücklich so eingestellt), 1 = bei Fehler abbrechen, 2 = nachfragen
        switch (Int("AuthenticationLevel", 2))
        {
            case 0: args.Add("/cert:ignore"); break;
            case 1: args.Add("/cert:deny"); break;
        }
        if (Flag("RestrictedLogon")) args.Add("/restricted-admin");
        if (Flag("RedirectedAuthentication")) args.Add("/remoteGuard");

        // ---- Verbindung ----
        if (Flag("ConnectToServerConsole")) args.Add("/admin");
        args.Add("+auto-reconnect");
        args.Add($"/auto-reconnect-max-retries:{Int("MaxReconnectAttempts", 20)}");
        if (Str("LoadBalanceInfo") is { Length: > 0 } lb) args.Add($"/load-balance-info:{lb}");
        args.Add("/network:auto");
        var perf = Int("PerformanceFlags");
        args.Add((perf & RdpPlanBuilder.PerfDisableWallpaper) != 0 ? "-wallpaper" : "+wallpaper");
        args.Add((perf & RdpPlanBuilder.PerfDisableTheming) != 0 ? "-themes" : "+themes");
        if ((perf & RdpPlanBuilder.PerfDisableFullWindowDrag) != 0) args.Add("-window-drag");
        if ((perf & RdpPlanBuilder.PerfDisableMenuAnimations) != 0) args.Add("-menu-anims");
        if ((perf & RdpPlanBuilder.PerfEnableFontSmoothing) != 0) args.Add("+fonts");
        if ((perf & RdpPlanBuilder.PerfEnableDesktopComposition) != 0) args.Add("+aero");
        if (Str("StartProgram") is { Length: > 0 } shell)
        {
            args.Add($"/shell:{shell}");
            if (Str("WorkDir") is { Length: > 0 } dir) args.Add($"/shell-dir:{dir}");
        }

        // ---- Umleitungen ----
        args.Add(Flag("RedirectClipboard") ? "+clipboard" : "-clipboard");
        // Nur „alle/lokale Laufwerke“ gibt unter Linux den Benutzerordner frei. Eine Auswahl einzelner Windows-Laufwerks-
        // buchstaben hat unter Linux keine Entsprechung und wird NICHT zur Freigabe des ganzen Benutzerordners ausgeweitet (HD-06).
        if (RequestsHomeDirectory(plan) && !string.IsNullOrEmpty(options.HomeDirectory))
            args.Add($"/drive:home,{options.HomeDirectory}");
        if (Flag("RedirectPrinters")) args.Add("/printer");
        if (Flag("RedirectSmartCards")) args.Add("/smartcard");
        switch (Int("AudioRedirectionMode"))
        {
            case 0: args.Add("/sound"); break;
            case 1: args.Add("/audio-mode:1"); break; // auf dem Server abspielen
            default: args.Add("/audio-mode:2"); break; // nicht abspielen
        }
        if (Flag("AudioCaptureRedirectionMode")) args.Add("/microphone");
        // Tastenkombinationen (Alt+Tab, Super …) an den Server nur, wenn so eingestellt
        args.Add(Int("KeyboardHookMode", 2) == 1 ? "+grab-keyboard" : "-grab-keyboard");

        // ---- RD Gateway ----
        if (Str("GatewayHostname") is { Length: > 0 } gateway)
        {
            var gw = new StringBuilder($"/gateway:g:{gateway}");
            var usage = Int("GatewayUsageMethod", 1) == 2 ? "detect" : "direct";
            switch (Prop("GatewayCredSharing"), Int("GatewayCredsSource"))
            {
                case (_, 1): break; // Smartcard
                case (1, _): // Zugangsdaten der Verbindung
                    AppendCredentials(gw, plan.UserName, plan.Domain, plan.Password);
                    break;
                default:
                    AppendCredentials(gw, Str("GatewayUsername"), Str("GatewayDomain"), Str("GatewayPassword"));
                    break;
            }
            gw.Append(",usage-method:").Append(usage);
            args.Add(gw.ToString());
        }

        // Zeilen sind die Trennzeichen der Übergabe – Umbrüche in Werten würden neue Argumente einschleusen
        foreach (var arg in args)
            if (arg.Contains('\n') || arg.Contains('\r') || arg.Contains('\0'))
                throw new RdpPlanException("A connection setting contains a line break, which is not allowed.");
        return args;
    }

    private static void AppendCredentials(StringBuilder gw, string? user, string? domain, string? password)
    {
        // Kommas trennen die Gateway-Unteroptionen – Werte mit Komma lassen sich nicht sicher übergeben
        if (!string.IsNullOrEmpty(user) && !user.Contains(',')) gw.Append(",u:").Append(user);
        if (!string.IsNullOrEmpty(domain) && !domain.Contains(',')) gw.Append(",d:").Append(domain);
        if (!string.IsNullOrEmpty(password) && !password.Contains(',')) gw.Append(",p:").Append(password);
    }

    /// <summary>IPv6-Adressen in eckigen Klammern (sonst wäre der Port nicht eindeutig).</summary>
    private static string FormatHost(string host) => host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    /// <summary>Für das Protokoll: Passwörter unkenntlich.</summary>
    public static string Redact(IEnumerable<string> args) => string.Join(' ', args.Select(a =>
        a.StartsWith("/p:", StringComparison.Ordinal) ? "/p:***" :
        a.StartsWith("/gateway:", StringComparison.Ordinal) ? System.Text.RegularExpressions.Regex.Replace(a, ",p:[^,]*", ",p:***") : a));

    /// <summary>
    /// Inhalt für <c>/args-from:fd:N</c>: eine Zeile je Argument. Liefert Bytes, damit der Aufrufer den Puffer nach dem
    /// Schreiben überschreiben kann.
    /// </summary>
    public static byte[] Serialize(IEnumerable<string> args) => Encoding.UTF8.GetBytes(string.Join('\n', args) + "\n");
}

/// <summary>Exit-Codes von xfreerdp (client/X11/xfreerdp.h) ⇒ verständliche Meldung.</summary>
public static class FreeRdpExit
{
    /// <summary>Normale Trennungen (kein Fehler): 0, 1 getrennt, 2 abgemeldet, 3 Leerlauf, 11 vom Benutzer getrennt.</summary>
    public static bool IsNormal(int code) => code is 0 or 1 or 2 or 3 or 11;

    /// <summary>Abmeldung in der Sitzung (Tab darf dann – je nach Einstellung – geschlossen werden).</summary>
    public static bool IsLogoff(int code) => code == 2;

    public static string Describe(int code) => code switch
    {
        0 or 1 or 11 => "Connection closed.",
        2 => "Signed out of the remote session.",
        3 => "Disconnected after the idle timeout.",
        4 => "The logon timed out.",
        5 => "Another user connected to this session.",
        6 or 129 => "The remote computer ran out of memory.",
        7 or 8 => "The remote computer denied the connection.",
        9 or 144 => "Your account is not allowed to log on remotely.",
        10 => "The remote computer requires fresh credentials.",
        >= 16 and <= 26 => "Licensing error on the remote computer.",
        128 => "FreeRDP rejected the connection settings.",
        130 => "RDP protocol error.",
        131 or 141 or 147 => "The remote computer cannot be reached.",
        132 or 134 or 154 => "Logon failed – check user name and password.",
        133 => "Security negotiation failed (NLA/TLS settings do not match the server).",
        135 => "The account is locked out.",
        136 => "FreeRDP could not start (no X display?).",
        139 or 140 => "The host name cannot be resolved.",
        143 => "TLS connection failed (certificate rejected?).",
        145 => "Connecting cancelled.",
        148 or 149 or 152 => "The password has expired and must be changed.",
        150 => "The Kerberos server (KDC) cannot be reached.",
        151 => "The account is disabled.",
        155 => "Access denied.",
        156 or 158 => "Account restriction: this logon type is not allowed.",
        157 => "The account has expired.",
        159 => "No or incomplete credentials.",
        _ => $"FreeRDP ended with code {code.ToString(CultureInfo.InvariantCulture)}.",
    };
}

/// <summary>Zertifikatsabfrage, die FreeRDP auf stdout stellt.</summary>
public sealed record FreeRdpCertificatePrompt(string Details, bool Changed);

/// <summary>
/// Liest die Ausgabe von xfreerdp mit und erkennt die Zertifikatsabfrage („Do you trust the above certificate? (Y/T/N)“).
/// Die Details (Subjekt, Aussteller, Fingerabdruck) stehen davor; Steuerzeichen werden entfernt.
/// </summary>
public sealed class FreeRdpOutputParser
{
    private const int MaxBuffer = 16 * 1024;
    private readonly StringBuilder _buffer = new();

    public FreeRdpCertificatePrompt? Feed(string chunk)
    {
        _buffer.Append(chunk);
        if (_buffer.Length > MaxBuffer) _buffer.Remove(0, _buffer.Length - MaxBuffer);
        var text = _buffer.ToString();
        var prompt = text.IndexOf("Do you trust the above certificate?", StringComparison.Ordinal);
        if (prompt < 0) return null;
        var before = text[..prompt];
        _buffer.Clear();
        _buffer.Append(text[(prompt + "Do you trust the above certificate?".Length)..]);
        // Nur die Zeilen des Zertifikatsblocks (ohne Log-Zeilen „[hh:mm:ss] [pid] [LEVEL]…“)
        var lines = before.Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => !l.StartsWith('[') && l.Trim().Length > 0)
            .Select(l => new string(l.Where(c => c == '\t' || !char.IsControl(c)).ToArray()).Replace('\t', ' ').TrimEnd())
            .TakeLast(24)
            .ToList();
        var details = string.Join('\n', lines);
        var changed = before.Contains("HAS CHANGED", StringComparison.OrdinalIgnoreCase)
                      || before.Contains("MISMATCH", StringComparison.OrdinalIgnoreCase)
                      || before.Contains("does not match", StringComparison.OrdinalIgnoreCase);
        return new FreeRdpCertificatePrompt(details, changed);
    }
}
