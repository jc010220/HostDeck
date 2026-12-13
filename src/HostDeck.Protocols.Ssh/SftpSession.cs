using Renci.SshNet;
using Renci.SshNet.Common;

namespace HostDeck.Protocols.Ssh;

public sealed record RemoteEntry(string Name, string FullPath, bool IsDirectory, bool IsSymbolicLink, long Size, DateTime LastWriteTime, string Permissions);

public sealed record TransferProgress(string Name, long Transferred, long Total);

/// <summary>SFTP-Dateizugriff für den Seitenleisten-Browser (eigene Verbindung, Host-Key bereits bestätigt).</summary>
public sealed class SftpSession : IAsyncDisposable
{
    private readonly SftpClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1); // SFTP-Kanal nicht parallel nutzen
    private readonly string _endpointHost;

    internal SftpSession(SshEndpoint endpoint, string expectedFingerprint, TimeSpan timeout)
    {
        _endpointHost = endpoint.Host;
        _client = new SftpClient(SshConnectionFactory.Create(endpoint, timeout, interactivePrompt: null));
        _client.HostKeyReceived += (_, e) => e.CanTrust = "SHA256:" + e.FingerPrintSHA256 == expectedFingerprint;
    }

    public string? HomeDirectory { get; private set; }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await _client.ConnectAsync(ct).ConfigureAwait(false);
        HomeDirectory = _client.WorkingDirectory;
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = new List<RemoteEntry>();
            await foreach (var f in _client.ListDirectoryAsync(path, ct).ConfigureAwait(false))
            {
                if (f.Name is "." or "..") continue;
                var isDir = f.IsDirectory;
                if (f.IsSymbolicLink)
                {
                    try { isDir = (await _client.GetAttributesAsync(f.FullName, ct).ConfigureAwait(false)).IsDirectory; }
                    catch (SftpPathNotFoundException) { /* toter Link */ }
                    catch (SftpPermissionDeniedException) { }
                }
                list.Add(new RemoteEntry(f.Name, f.FullName, isDir, f.IsSymbolicLink, f.Length, f.LastWriteTime, Permissions(f.Attributes)));
            }
            return list.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally { _gate.Release(); }
    }

    // Pro Übertragung ein eigener kurzer Name im Zielordner, auch für gleichzeitige Sitzungen.
    internal static string NewTransferName() => $".{Guid.NewGuid():N}.hostdeck-part";

    /// <summary>Der Zielname wird erst nach vollständig abgeschlossenem Upload veröffentlicht.</summary>
    public async Task UploadAsync(string localFile, string remoteDirectory, IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var name = Path.GetFileName(localFile);
        var target = Combine(remoteDirectory, name);
        var temp = Combine(remoteDirectory, NewTransferName());
        await using var stream = File.OpenRead(localFile);
        var total = stream.Length;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Erst nach erfolgreichem exklusivem Öffnen gehört uns die temporäre Datei.
            var output = await _client.OpenAsync(temp, FileMode.CreateNew, FileAccess.Write, ct).ConfigureAwait(false);
            try
            {
                await using (output.ConfigureAwait(false))
                {
                    var buffer = new byte[64 * 1024];
                    int count;
                    while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                        progress?.Report(new TransferProgress(name, stream.Position, total));
                    }
                    if (stream.Position != total) throw new IOException("The local file changed during upload.");
                }
                await PublishUploadAsync(_client, temp, target, ct).ConfigureAwait(false);
            }
            catch
            {
                try { await _client.DeleteFileAsync(temp, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is SshException or InvalidOperationException or IOException) { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    internal static async Task PublishUploadAsync(ISftpClient client, string temp, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await client.ExistsAsync(target, ct).ConfigureAwait(false))
        {
            // SFTP v3 RENAME darf ein inzwischen angelegtes Ziel nicht ersetzen.
            await client.RenameFileAsync(temp, target, ct).ConfigureAwait(false);
            return;
        }

        // Bestehende Dateien nur atomar per posix-rename@openssh.com ersetzen.
        // Auch bei fehlender Serverunterstützung niemals das Original vorab löschen.
        try
        {
            await Task.Run(() => client.RenameFile(temp, target, isPosix: true), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NotSupportedException || ex is SshException and not SshConnectionException)
        {
            throw new SshException($"Cannot safely replace “{Path.GetFileName(target)}”. " +
                "The server did not allow an atomic rename. Try a different file name.", ex);
        }
    }

    public async Task DownloadAsync(RemoteEntry entry, string localDirectory, IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(localDirectory);
            var target = LocalFileNames.UniqueTarget(localDirectory, LocalFileNames.Sanitize(entry.Name));
            var temp = Path.Combine(localDirectory, NewTransferName());
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            try
            {
                await using (stream.ConfigureAwait(false))
                {
                    await _client.DownloadFileAsync(entry.FullPath, stream,
                        new Progress<DownloadFileProgressReport>(r => progress?.Report(new TransferProgress(entry.Name, (long)r.TotalBytesDownloaded, entry.Size))), ct)
                        .ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                LocalFileNames.MarkAsDownloaded(temp, $"sftp://{_endpointHost}{entry.FullPath}");
                File.Move(temp, target, overwrite: false);
            }
            catch
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Locked(() => _client.CreateDirectoryAsync(path, ct), ct);
    public Task RenameAsync(string from, string to, CancellationToken ct = default) => Locked(() => _client.RenameFileAsync(from, to, ct), ct);

    public Task DeleteAsync(RemoteEntry entry, CancellationToken ct = default) => Locked(() => entry.IsDirectory && !entry.IsSymbolicLink
        ? _client.DeleteDirectoryAsync(entry.FullPath, ct)
        : _client.DeleteFileAsync(entry.FullPath, ct), ct);

    public static string Combine(string directory, string name) => directory.EndsWith('/') ? directory + name : directory + "/" + name;

    public static string Parent(string path)
    {
        var trimmed = path.TrimEnd('/');
        var i = trimmed.LastIndexOf('/');
        return i <= 0 ? "/" : trimmed[..i];
    }

    private async Task Locked(Func<Task> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await action().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private static string Permissions(Renci.SshNet.Sftp.SftpFileAttributes a)
    {
        char P(bool b, char c) => b ? c : '-';
        return string.Concat(
            a.IsDirectory ? 'd' : a.IsSymbolicLink ? 'l' : '-',
            P(a.OwnerCanRead, 'r'), P(a.OwnerCanWrite, 'w'), P(a.OwnerCanExecute, 'x'),
            P(a.GroupCanRead, 'r'), P(a.GroupCanWrite, 'w'), P(a.GroupCanExecute, 'x'),
            P(a.OthersCanRead, 'r'), P(a.OthersCanWrite, 'w'), P(a.OthersCanExecute, 'x'));
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Run(() =>
        {
            if (_client.IsConnected) _client.Disconnect();
            _client.Dispose();
        }).ConfigureAwait(false);
        _gate.Dispose();
    }
}
