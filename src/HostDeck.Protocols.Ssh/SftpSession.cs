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
            try
            {
                // UploadFileAsync hält mehrere Schreibanfragen gleichzeitig offen (wichtig bei hoher Latenz).
                // canOverride: false ⇒ exklusives Anlegen (CreateNew) des temporären Namens.
                await _client.UploadFileAsync(stream, temp, canOverride: false,
                    new Progress<UploadFileProgressReport>(r => progress?.Report(new TransferProgress(name, (long)r.TotalBytesUploaded, total))), ct)
                    .ConfigureAwait(false);
                if (stream.Position != total) throw new IOException("The local file changed during upload.");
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

    /// <summary>
    /// Veröffentlicht die vollständig hochgeladene temporäre Datei unter dem Zielnamen. Eine vorhandene Datei wird
    /// bevorzugt atomar per posix-rename@openssh.com ersetzt; Rechte und – soweit erlaubt – Besitzer/Gruppe der alten
    /// Datei werden vorher übernommen. Ohne die Erweiterung wird die alte Datei erst beiseitegelegt und nur nach
    /// erfolgreichem Umbenennen gelöscht (bei einem Fehler zurückgelegt). Harte Links auf die alte Datei bleiben
    /// dabei nicht erhalten.
    /// </summary>
    internal static async Task PublishUploadAsync(ISftpClient client, string temp, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await client.ExistsAsync(target, ct).ConfigureAwait(false))
        {
            // SFTP v3 RENAME darf ein inzwischen angelegtes Ziel nicht ersetzen.
            await client.RenameFileAsync(temp, target, ct).ConfigureAwait(false);
            return;
        }

        await CopyAttributesAsync(client, target, temp, ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() => client.RenameFile(temp, target, isPosix: true), ct).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (IsUnsupported(ex)) { }

        await ReplaceWithBackupAsync(client, temp, target, ct).ConfigureAwait(false);
    }

    private static bool IsUnsupported(Exception ex) =>
        ex is NotSupportedException || ex is SftpException { StatusCode: Renci.SshNet.Sftp.StatusCode.OperationUnsupported };

    /// <summary>Ohne atomares Ersetzen: Original beiseitelegen, neue Datei einsetzen, Original erst danach löschen.</summary>
    private static async Task ReplaceWithBackupAsync(ISftpClient client, string temp, string target, CancellationToken ct)
    {
        // Im selben Ordner wie das Ziel (Rename über Ordnergrenzen ist nicht überall erlaubt).
        var cut = target.LastIndexOfAny(['/', '\\']);
        var backup = target[..(cut + 1)] + $".{Guid.NewGuid():N}.hostdeck-old";
        await client.RenameFileAsync(target, backup, ct).ConfigureAwait(false); // schlägt fehl ⇒ Original unverändert
        try
        {
            await client.RenameFileAsync(temp, target, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { await client.RenameFileAsync(backup, target, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception restore) when (restore is SshException or InvalidOperationException or IOException)
            {
                throw new SshException($"“{Path.GetFileName(target)}” could not be replaced, and the previous version could not be put back. " +
                    $"It is kept on the server as {Path.GetFileName(backup)}.", ex);
            }
            throw;
        }
        try { await client.DeleteFileAsync(backup, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or IOException) { } // Rest bleibt versteckt liegen
    }

    /// <summary>
    /// Rechte (inkl. setuid/setgid/sticky) und, wenn der Server es erlaubt, Besitzer und Gruppe der bisherigen Datei auf
    /// die neue übertragen – sonst wäre z. B. ein überschriebenes Skript danach nicht mehr ausführbar. Best effort:
    /// Fehler verhindern das Hochladen nicht.
    /// </summary>
    private static async Task CopyAttributesAsync(ISftpClient client, string from, string to, CancellationToken ct)
    {
        Renci.SshNet.Sftp.SftpFileAttributes original;
        try { original = await client.GetAttributesAsync(from, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException) { return; }

        try
        {
            var attributes = await client.GetAttributesAsync(to, ct).ConfigureAwait(false);
            attributes.SetPermissions(PermissionDigits(original));
            client.SetAttributes(to, attributes);
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException or ArgumentException) { }

        try
        {
            var attributes = await client.GetAttributesAsync(to, ct).ConfigureAwait(false);
            if (attributes.UserId == original.UserId && attributes.GroupId == original.GroupId) return;
            attributes.UserId = original.UserId;
            attributes.GroupId = original.GroupId;
            client.SetAttributes(to, attributes);
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException) { } // chown meist nur als root
    }

    /// <summary>Modus als „Oktalziffern“ für <c>SftpFileAttributes.SetPermissions</c> (z. B. 755, 2775).</summary>
    internal static short PermissionDigits(Renci.SshNet.Sftp.SftpFileAttributes a)
    {
        static int Digit(bool r, bool w, bool x) => (r ? 4 : 0) + (w ? 2 : 0) + (x ? 1 : 0);
        var special = (a.IsUIDBitSet ? 4 : 0) + (a.IsGroupIDBitSet ? 2 : 0) + (a.IsStickyBitSet ? 1 : 0);
        return (short)(special * 1000 + Digit(a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute) * 100
                       + Digit(a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute) * 10
                       + Digit(a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute));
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
