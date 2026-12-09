using System.IO.Ports;
using System.Text;

namespace HostDeck.Protocols.Ssh;

/// <summary>Einstellungen einer seriellen Verbindung (wie PuTTY „Serial“).</summary>
public sealed record SerialLine(string PortName, int BaudRate, int DataBits, Parity Parity, StopBits StopBits, Handshake Handshake);

/// <summary>
/// Serielle Konsole über einen COM-Port (z. B. USB-Konsolenkabel an Switch, Firewall, Router). Kein Auto-Login:
/// Konsolen fragen je Gerät sehr unterschiedlich, und ein falsch gesendetes Passwort landet sonst sichtbar in der CLI.
/// </summary>
public sealed class SerialSession : ITerminalBackend
{
    private readonly SerialLine _line;
    private readonly TerminalHighlighter _highlighter = new();
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private SerialPort? _port;
    private Stream? _stream;
    private CancellationTokenSource? _cts;

    public SerialSession(SerialLine line) => _line = line;

    public event Action<string>? Output;
    public event Action<string>? WorkingDirectoryChanged { add { } remove { } }
    public event Action<string?>? Closed;

    public bool IsConnected => _port?.IsOpen == true;
    public bool HighlightingEnabled { get => _highlighter.Enabled; set => _highlighter.Enabled = value; }

    /// <summary>
    /// COM-Ports dieses PCs (sortiert: COM2 vor COM10). Linux: USB-Adapter (ttyUSB, ttyACM) zuerst –
    /// die eingebauten /dev/ttyS* gibt es fast immer, auch ohne echte Schnittstelle.
    /// </summary>
    public static IReadOnlyList<string> AvailablePorts()
    {
        try
        {
            return SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.StartsWith("/dev/ttyS", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        SerialPort port;
        try
        {
            port = await OpenAsync(modemLines: true, ct).ConfigureAwait(false);
        }
        catch (IOException) when (!ct.IsCancellationRequested)
        {
            // Virtuelle Ports (Netzwerk-COM, Pseudoterminals …) kennen oft kein DTR/RTS ⇒ ohne Steuerleitungen erneut
            port = await OpenAsync(modemLines: false, ct).ConfigureAwait(false);
        }
        if (ct.IsCancellationRequested)
        {
            port.Dispose();
            ct.ThrowIfCancellationRequested();
        }
        var stream = port.BaseStream;
        var cts = new CancellationTokenSource();
        _port = port;
        _stream = stream;
        _cts = cts;
        // Stream und Token als lokale Werte übergeben: DisposeAsync setzt die Felder parallel auf null
        _ = Task.Run(() => ReadLoopAsync(stream, cts.Token));
    }

    private async Task<SerialPort> OpenAsync(bool modemLines, CancellationToken ct)
    {
        var port = new SerialPort(_line.PortName, _line.BaudRate, _line.Parity, _line.DataBits, _line.StopBits)
        {
            Handshake = _line.Handshake,
            Encoding = Encoding.UTF8,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 5000,
            DtrEnable = modemLines, // wie PuTTY: DTR an (manche Geräte senden sonst nichts)
        };
        if (modemLines && _line.Handshake is not (Handshake.RequestToSend or Handshake.RequestToSendXOnXOff)) port.RtsEnable = true;
        try
        {
            // Open kann bei manchen USB-Treibern kurz blockieren
            await Task.Run(port.Open, ct).ConfigureAwait(false);
            return port;
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    private async Task ReadLoopAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        string reason;
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n == 0) { reason = "the port was closed"; break; }
                var chars = new char[_decoder.GetCharCount(buffer, 0, n)];
                _decoder.GetChars(buffer, 0, n, chars, 0);
                Output?.Invoke(_highlighter.Process(new string(chars)));
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (ct.IsCancellationRequested) return;
            reason = $"{ex.Message.TrimEnd('.')} (cable or USB adapter unplugged?)";
        }
        // Nie „null“ melden: das hieße „regulär beendet“ und könnte den Tab schließen – eine Konsole endet nicht von selbst
        Closed?.Invoke(reason);
    }

    public void SendInput(string text)
    {
        if (_stream is null || text.Length == 0) return;
        var bytes = Encoding.UTF8.GetBytes(text);
        _ = WriteAsync(bytes);
    }

    private async Task WriteAsync(byte[] bytes)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_stream is { } stream) await stream.WriteAsync(bytes).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ObjectDisposedException)
        {
            // Lesen meldet den Abbruch
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Break-Signal senden (z. B. Cisco ROMMON / Passwort-Wiederherstellung), wie PuTTY „Send Break“.</summary>
    /// <returns>false, wenn die Leitung geschlossen ist oder der Treiber das Signal ablehnt.</returns>
    public async Task<bool> SendBreakAsync()
    {
        if (_port is not { IsOpen: true } port) return false;
        try
        {
            port.BreakState = true;
            await Task.Delay(300).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            try { if (port.IsOpen) port.BreakState = false; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }

    public void Resize(uint columns, uint rows) { } // eine serielle Leitung kennt keine Fenstergröße

    public async ValueTask DisposeAsync()
    {
        var cts = _cts;
        var port = _port;
        _cts = null;
        _port = null;
        _stream = null;
        if (cts is not null) await cts.CancelAsync().ConfigureAwait(false);
        await Task.Run(() =>
        {
            try { port?.Close(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            port?.Dispose();
        }).ConfigureAwait(false);
        cts?.Dispose();
    }
}
