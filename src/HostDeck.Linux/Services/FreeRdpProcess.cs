using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using HostDeck.Desktop;
using HostDeck.Protocols.Rdp;
using Microsoft.Win32.SafeHandles;

namespace HostDeck.Linux.Services;

/// <summary>
/// Startet xfreerdp3. Alle Argumente (inkl. Passwort) gehen über eine Pipe (<c>/args-from:fd:N</c>) – auf der
/// Kommandozeile steht nur dieser Schalter, sichtbar in ps//proc ist also kein Geheimnis. stdin bleibt frei für die
/// Zertifikatsabfrage, die HostDeck mit einem eigenen Dialog beantwortet.
/// </summary>
public sealed partial class FreeRdpProcess : IDisposable
{
    /// <summary>
    /// Sperre für ALLE Prozessstarts der App: Solange das Lese-Ende der Argument-Pipe (mit Passwort) vererbbar ist,
    /// darf kein anderer Prozess (xdg-open, Neustart …) gestartet werden – er erbte sonst das Geheimnis.
    /// </summary>
    internal static readonly Lock StartGate = new();
    private readonly Process _process;
    private readonly FreeRdpOutputParser _parser = new();
    private int _exitCode = -1;

    private FreeRdpProcess(Process process) => _process = process;

    /// <summary>Zertifikat bestätigen? (Aufruf im Lese-Thread – Empfänger bringt es auf den UI-Thread.)</summary>
    public event Action<FreeRdpCertificatePrompt>? CertificatePrompt;
    public event Action<int>? Exited;

    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    /// <summary>xfreerdp3 im PATH (Paket freerdp3-x11)? null = nicht installiert.</summary>
    public static string? FindExecutable()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, "xfreerdp3");
            if (File.Exists(candidate)) return candidate;
        }
        return File.Exists("/usr/bin/xfreerdp3") ? "/usr/bin/xfreerdp3" : null;
    }

    public static FreeRdpProcess Start(string executable, IReadOnlyList<string> arguments)
    {
        var payload = FreeRdpArguments.Serialize(arguments);
        try
        {
            var fds = new int[2];
            if (Pipe2(fds, OCloexec) != 0) throw new IOException($"pipe2 failed ({Marshal.GetLastPInvokeError()}).");
            var (readFd, writeFd) = (fds[0], fds[1]);
            Process process;
            lock (StartGate) // kein anderer Prozessstart darf das Lese-Ende in dieser Zeit erben
            {
                try
                {
                    if (Fcntl(readFd, FSetfd, 0) != 0) throw new IOException("fcntl failed.");
                    var start = new ProcessStartInfo(executable)
                    {
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    start.ArgumentList.Add($"/args-from:fd:{readFd}");
                    process = Process.Start(start) ?? throw new IOException("FreeRDP could not be started.");
                }
                finally
                {
                    Close(readFd); // im Elternprozess nicht mehr gebraucht
                }
            }
            try
            {
                using var stream = new FileStream(new SafeFileHandle(writeFd, ownsHandle: true), FileAccess.Write);
                stream.Write(payload); // schließt danach ⇒ FreeRDP liest bis zum Ende
            }
            catch
            {
                // FreeRDP sofort beendet (EPIPE) o. Ä.: Prozess nicht verwaist zurücklassen
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                process.Dispose();
                throw;
            }
            var rdp = new FreeRdpProcess(process);
            rdp.StartReaders();
            return rdp;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    private void StartReaders()
    {
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) =>
        {
            try { _exitCode = _process.ExitCode; } catch (InvalidOperationException) { }
            Exited?.Invoke(_exitCode);
        };
        _ = Task.Run(() => ReadLoop(_process.StandardOutput, prompts: true));
        _ = Task.Run(() => ReadLoop(_process.StandardError, prompts: false));
    }

    private async Task ReadLoop(StreamReader reader, bool prompts)
    {
        var buffer = new char[4096];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buffer)) > 0)
            {
                var chunk = new string(buffer, 0, n);
                if (prompts && _parser.Feed(chunk) is { } prompt) CertificatePrompt?.Invoke(prompt);
                LogErrors(chunk);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Nur FreeRDP-Fehlerzeilen protokollieren (enthalten keine Passwörter).</summary>
    private static void LogErrors(string chunk)
    {
        foreach (var line in chunk.Split('\n'))
            if (line.Contains("[ERROR]", StringComparison.Ordinal)) Log.Info("FreeRDP: " + line.Trim());
    }

    /// <summary>Antwort auf die Zertifikatsabfrage: Y = dauerhaft vertrauen, T = nur diesmal, N = ablehnen.</summary>
    public void AnswerCertificate(char answer)
    {
        try
        {
            _process.StandardInput.Write(answer);
            _process.StandardInput.Write('\n');
            _process.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    /// <summary>Sauber trennen (SIGTERM), nach kurzer Zeit hart beenden.</summary>
    public void Stop() => Stop(disposeAfterwards: false);

    private void Stop(bool disposeAfterwards)
    {
        bool running;
        try { running = !_process.HasExited; } catch (InvalidOperationException) { running = false; }
        if (!running)
        {
            if (disposeAfterwards) _process.Dispose();
            return;
        }
        Kill(_process.Id, SigTerm);
        // Hart beenden, falls FreeRDP SIGTERM ignoriert (z. B. hängt an der Zertifikatsabfrage). Das Process-Objekt erst
        // danach freigeben – auf einem freigegebenen Objekt scheiterte HasExited, und Kill() lief nie.
        _ = Task.Run(async () =>
        {
            try
            {
                if (!_process.WaitForExit(3000)) _process.Kill(entireProcessTree: false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally
            {
                if (disposeAfterwards) _process.Dispose();
            }
        });
    }

    public void Dispose() => Stop(disposeAfterwards: true);

    private const int OCloexec = 0x80000;
    private const int FSetfd = 2;
    private const int SigTerm = 15;

    [LibraryImport("libc", EntryPoint = "pipe2", SetLastError = true)] private static partial int Pipe2([Out] int[] fds, int flags);
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static partial int Fcntl(int fd, int cmd, int arg);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "kill")] private static partial int Kill(int pid, int signal);
}
