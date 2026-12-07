using System.Text;

namespace HostDeck.Presentation.Services;

/// <summary>
/// Sitzungsprotokoll eines Terminal-Tabs (SSH, Telnet, seriell) als lesbare Textdatei – wie PuTTY „Printable output“:
/// Farben und Steuersequenzen werden entfernt, Rücktaste und Wagenrücklauf wie im Terminal angewendet, je Zeile geschrieben.
/// Nur wenn in den Einstellungen eingeschaltet (Standard aus). Achtung: enthält alles, was der Server ausgibt.
/// </summary>
public sealed class SessionLog : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly PrintableText _text = new();
    private readonly object _lock = new();
    private bool _disposed;

    private SessionLog(StreamWriter writer, string path)
    {
        _writer = writer;
        Path = path;
    }

    public string Path { get; }

    /// <summary>Standardordner: Dokumente\HostDeck\Session logs.</summary>
    public static string DefaultFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HostDeck", "Session logs");

    public static string FolderFor(AppSettings settings) =>
        string.IsNullOrWhiteSpace(settings.SessionLogFolder) ? DefaultFolder : settings.SessionLogFolder.Trim();

    /// <summary>Neue Datei „Name_2026-12-06_14-30-05.log“ anlegen; null, wenn das nicht geht (Ordner fehlt, keine Rechte …).</summary>
    public static SessionLog? TryOpen(string folder, string connectionName, string target, out string? error)
    {
        error = null;
        try
        {
            // Linux: neuer Ordner 0700, Dateien 0600 – Protokolle können Konfigurationen und Schlüssel enthalten
            HostDeck.Core.Platform.AppPaths.EnsurePrivateDirectory(folder);
            var now = DateTime.Now;
            var baseName = $"{SafeName(connectionName)}_{now:yyyy-MM-dd_HH-mm-ss}";
            var path = System.IO.Path.Combine(folder, baseName + ".log");
            for (var i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(folder, $"{baseName}_{i}.log");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var stream = new FileStream(path, options);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = Environment.NewLine };
            writer.WriteLine($"=== HostDeck session log: {connectionName} ({target}) – started {now:yyyy-MM-dd HH:mm:ss} ===");
            return new SessionLog(writer, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Terminal-Ausgabe (mit Escape-Sequenzen) protokollieren. Fehler beim Schreiben beenden nur das Protokoll.</summary>
    public void Write(string terminalOutput)
    {
        lock (_lock)
        {
            if (_disposed) return;
            try
            {
                foreach (var line in _text.Feed(terminalOutput)) _writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _disposed = true;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_text.Pending is { Length: > 0 } rest) _writer.WriteLine(rest);
                _writer.WriteLine($"=== ended {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
            }
            catch (IOException) { }
            _writer.Dispose();
        }
    }

    private static string SafeName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray()).Trim(' ', '.');
        if (safe.Length > 80) safe = safe[..80];
        return safe.Length == 0 ? "session" : safe;
    }
}

/// <summary>
/// Wandelt Terminal-Ausgabe in druckbare Zeilen: entfernt CSI/OSC/ESC-Sequenzen (auch über Blockgrenzen hinweg),
/// wendet Rücktaste und Wagenrücklauf an und gibt fertige Zeilen beim Zeilenumbruch zurück.
/// </summary>
public sealed class PrintableText
{
    private enum State { Normal, Esc, Csi, Osc, OscEsc, Charset }
    private State _state;
    private readonly StringBuilder _line = new();
    private bool _carriageReturn;

    /// <summary>Angefangene, noch nicht abgeschlossene Zeile.</summary>
    public string Pending => _line.ToString();

    public IEnumerable<string> Feed(string text)
    {
        var lines = new List<string>();
        foreach (var c in text)
        {
            switch (_state)
            {
                case State.Esc:
                    _state = c switch
                    {
                        '[' => State.Csi,
                        ']' or 'P' or '_' or '^' or 'X' => State.Osc, // OSC, DCS, APC, PM, SOS: bis BEL bzw. ESC \
                        '(' or ')' or '*' or '+' or '#' or '%' => State.Charset, // ein weiteres Zeichen folgt
                        _ => State.Normal,
                    };
                    continue;
                case State.Charset:
                    _state = State.Normal;
                    continue;
                case State.Csi:
                    if (c is >= '@' and <= '~') _state = State.Normal;
                    continue;
                case State.Osc:
                    if (c == '\a') _state = State.Normal;
                    else if (c == '\u001b') _state = State.OscEsc;
                    continue;
                case State.OscEsc:
                    _state = c == '\\' ? State.Normal : State.Osc;
                    continue;
            }

            switch (c)
            {
                case '\u001b':
                    _state = State.Esc;
                    break;
                case '\n':
                    lines.Add(_line.ToString());
                    _line.Clear();
                    _carriageReturn = false;
                    break;
                case '\r':
                    _carriageReturn = true;
                    break;
                case '\b':
                    if (_line.Length > 0) _line.Length--;
                    break;
                case '\t':
                    Append(c);
                    break;
                default:
                    if (c >= ' ' && c != '\u007f' && !(c is >= '\u0080' and <= '\u009f')) Append(c);
                    break;
            }
        }
        return lines;
    }

    private void Append(char c)
    {
        // Wagenrücklauf ohne Zeilenumbruch: Zeile wird neu geschrieben (Fortschrittsanzeigen, Prompt-Neuaufbau)
        if (_carriageReturn) { _line.Clear(); _carriageReturn = false; }
        _line.Append(c);
    }
}
