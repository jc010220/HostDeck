using System.Collections.Concurrent;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;
using Renci.SshNet;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Ssh;

/// <summary>
/// HD-20: SFTP-Teilfehler werden nicht als Erfolg gemeldet. Gegen einen echten Test-SSH-Server (HOSTDECK_TEST_SSH),
/// ausschließlich in einem eigenen Ordner unter /tmp mit synthetischen Dateien.
/// </summary>
public sealed class M2SftpPartialFailureTests : IAsyncLifetime
{
    private static readonly string? Target = Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH");
    private readonly string _local = Directory.CreateTempSubdirectory("hostdeck-hd20-").FullName;
    private readonly string _remote = $"/tmp/hostdeck-hd20-{Guid.NewGuid():N}";
    private SftpClient? _admin;
    private SshTerminalSession? _terminal;

    private sealed class MemoryKnownHosts : IKnownHosts
    {
        private readonly ConcurrentDictionary<string, string> _entries = new();
        public string? Find(string host, int port, string keyType) => _entries.GetValueOrDefault($"{host}:{port}:{keyType}");
        public void Remember(string host, int port, string keyType, string fingerprint) => _entries[$"{host}:{port}:{keyType}"] = fingerprint;
    }

    public async ValueTask InitializeAsync()
    {
        if (Target is null) return;
        var parts = Target.Split(':');
        var user = Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH_USER")!;
        var password = Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH_PASSWORD")!;
        _admin = new SftpClient(parts[0], int.Parse(parts[1]), user, password);
        _admin.Connect();
        _admin.CreateDirectory(_remote);
        _terminal = new SshTerminalSession(new SshEndpoint(parts[0], int.Parse(parts[1]), user) { Password = password }, new MemoryKnownHosts(),
            new SshSessionOptions { TrackWorkingDirectory = false });
        await _terminal.ConnectAsync(_ => HostKeyDecision.AcceptOnce);
    }

    public async ValueTask DisposeAsync()
    {
        if (_admin is { IsConnected: true })
        {
            foreach (var f in _admin.ListDirectory(_remote).Where(f => f.Name is not ("." or "..")))
            {
                if (f.IsDirectory) _admin.DeleteDirectory(f.FullName);
                else { f.SetPermissions(600); _admin.DeleteFile(f.FullName); }
            }
            _admin.DeleteDirectory(_remote);
            _admin.Dispose();
        }
        if (_terminal is not null) await _terminal.DisposeAsync();
        Directory.Delete(_local, recursive: true);
    }

    private async Task<(SftpBrowserViewModel Browser, FakeDialogs Dialogs)> BrowserAsync()
    {
        var dialogs = new FakeDialogs();
        var browser = new SftpBrowserViewModel(_terminal!, dialogs, null);
        await browser.ConnectAsync();
        await browser.NavigateAsync(_remote);
        Assert.Equal(_remote, browser.Path);
        return (browser, dialogs);
    }

    [Fact]
    public async Task HD20_upload_with_a_failing_file_and_a_folder_is_reported_as_incomplete()
    {
        Assert.SkipWhen(Target is null, "Kein Test-SSH-Server konfiguriert (HOSTDECK_TEST_SSH).");
        var ok = Path.Combine(_local, "ok.txt");
        var blocked = Path.Combine(_local, "blocked.txt");
        var folder = Directory.CreateDirectory(Path.Combine(_local, "somefolder")).FullName;
        File.WriteAllText(ok, "synthetic ok");
        File.WriteAllText(blocked, "synthetic blocked");
        _admin!.CreateDirectory(_remote + "/blocked.txt"); // Ziel ist ein Ordner ⇒ Upload dieser Datei muss scheitern
        var (browser, dialogs) = await BrowserAsync();

        await browser.UploadAsync([blocked, ok, folder]);

        Assert.StartsWith("Only 1 of 3 uploaded", browser.Status);
        var error = Assert.Single(dialogs.Errors);
        Assert.Contains("blocked.txt", error);
        Assert.Contains("somefolder", error);
        Assert.Equal("synthetic ok", _admin.ReadAllText(_remote + "/ok.txt"));
        Assert.True(_admin.GetAttributes(_remote + "/blocked.txt").IsDirectory);
        Assert.DoesNotContain(_admin.ListDirectory(_remote), f => f.Name.EndsWith(".hostdeck-part"));
        await browser.DisposeAsync();
    }

    [Fact]
    public async Task HD20_download_with_an_unreadable_file_and_a_folder_is_reported_as_incomplete()
    {
        Assert.SkipWhen(Target is null, "Kein Test-SSH-Server konfiguriert (HOSTDECK_TEST_SSH).");
        _admin!.WriteAllText(_remote + "/readable.txt", "synthetic readable");
        _admin.WriteAllText(_remote + "/secret.txt", "synthetic secret");
        _admin.ChangePermissions(_remote + "/secret.txt", 0); // auch für den Eigentümer nicht lesbar
        _admin.CreateDirectory(_remote + "/sub");
        var (browser, dialogs) = await BrowserAsync();
        var target = Path.Combine(_local, "downloads");

        await browser.DownloadToAsync(browser.Entries.ToList(), target);

        Assert.StartsWith("Only 1 of 3 downloaded", browser.Status);
        var error = Assert.Single(dialogs.Errors);
        Assert.Contains("secret.txt", error);
        Assert.Contains("sub", error);
        Assert.Equal(["readable.txt"], Directory.GetFiles(target).Select(Path.GetFileName));
        await browser.DisposeAsync();
    }

    [Fact]
    public void HD20_complete_transfers_keep_the_plain_success_message()
    {
        var report = new SftpBrowserViewModel.TransferReport(2, 2, [], [], false);
        Assert.Equal("2 file(s) uploaded to /srv", SftpBrowserViewModel.Summary("uploaded", report, " to /srv"));
        var partial = new SftpBrowserViewModel.TransferReport(3, 1, [("b", "x")], [], true);
        Assert.Equal("Only 1 of 3 uploaded – 1 failed, 1 not started (cancelled)", SftpBrowserViewModel.Summary("uploaded", partial, ""));
    }
}
