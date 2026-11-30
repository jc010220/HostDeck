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
    private static readonly Lock StartGate = new();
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
            using (var stream = new FileStream(new SafeFileHandle(writeFd, ownsHandle: true), FileAccess.Write))
                stream.Write(payload); // schließt danach ⇒ FreeRDP liest bis zum Ende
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
    public void Stop()
    {
        if (_process.HasExited) return;
        Kill(_process.Id, SigTerm);
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            try { if (!_process.HasExited) _process.Kill(); } catch (InvalidOperationException) { }
        });
    }

    public void Dispose()
    {
        Stop();
        _process.Dispose();
    }

    private const int OCloexec = 0x80000;
    private const int FSetfd = 2;
    private const int SigTerm = 15;

    [LibraryImport("libc", EntryPoint = "pipe2", SetLastError = true)] private static partial int Pipe2([Out] int[] fds, int flags);
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static partial int Fcntl(int fd, int cmd, int arg);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "kill")] private static partial int Kill(int pid, int signal);
}
