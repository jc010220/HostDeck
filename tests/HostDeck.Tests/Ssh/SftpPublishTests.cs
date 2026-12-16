using System.Reflection;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Ssh;

/// <summary>Simuliert die SFTP-Operationen der Veröffentlichung mit echten lokalen Testdateien.</summary>
public sealed class SftpPublishTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-sftp-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    public class FileServer : DispatchProxy
    {
        public bool AtomicRename { get; set; }
        /// <summary>Server ohne posix-rename@openssh.com (SSH.NET meldet NotSupportedException).</summary>
        public bool AtomicRenameUnsupported { get; set; }
        /// <summary>Das Einsetzen der neuen Datei unter dem Zielnamen schlägt fehl.</summary>
        public bool FailPublishRename { get; set; }
        public bool CreateDuringRename { get; set; }
        public int OrdinaryRenames { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var path = (string)args![0]!;
            switch (targetMethod!.Name)
            {
                case nameof(ISftpClient.ExistsAsync):
                    return Task.FromResult(File.Exists(path));
                case nameof(ISftpClient.RenameFile):
                    Assert.True((bool)args[2]!);
                    if (AtomicRenameUnsupported) throw new NotSupportedException("Operation is not supported.");
                    if (!AtomicRename) throw new SshException("Atomic rename unavailable");
                    File.Move(path, (string)args[1]!, overwrite: true);
                    return null;
                case nameof(ISftpClient.RenameFileAsync):
                    OrdinaryRenames++;
                    var target = (string)args[1]!;
                    if (FailPublishRename && Path.GetFileName(path).EndsWith(".hostdeck-part", StringComparison.Ordinal))
                        throw new SftpPermissionDeniedException("Permission denied");
                    if (CreateDuringRename) File.WriteAllText(target, "concurrent upload");
                    File.Move(path, target, overwrite: false);
                    return Task.CompletedTask;
                case nameof(ISftpClient.DeleteFileAsync):
                    File.Delete(path);
                    return Task.CompletedTask;
                default:
                    throw new InvalidOperationException($"Unexpected operation {targetMethod.Name}");
            }
        }
    }

    [Fact]
    public async Task Existing_target_is_kept_if_the_server_rejects_atomic_replacement()
    {
        var client = DispatchProxy.Create<ISftpClient, FileServer>();
        var temp = Path.Combine(_dir, SftpSession.NewTransferName());
        var target = Path.Combine(_dir, "document.txt");
        File.WriteAllBytes(target, [0, 1, 2, 255]);
        File.WriteAllText(temp, "new");

        await Assert.ThrowsAsync<SshException>(() =>
            SftpSession.PublishUploadAsync(client, temp, target, TestContext.Current.CancellationToken));

        Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(target));
        Assert.Equal(0, ((FileServer)client).OrdinaryRenames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Existing_files_require_atomic_replace_and_new_files_use_standard_rename(bool exists)
    {
        var client = DispatchProxy.Create<ISftpClient, FileServer>();
        var server = (FileServer)client;
        server.AtomicRename = exists;
        var temp = Path.Combine(_dir, SftpSession.NewTransferName());
        var target = Path.Combine(_dir, "document.txt");
        if (exists) File.WriteAllText(target, "previous");
        File.WriteAllText(temp, "new");

        await SftpSession.PublishUploadAsync(client, temp, target, TestContext.Current.CancellationToken);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.False(File.Exists(temp));
        Assert.Equal(exists ? 0 : 1, server.OrdinaryRenames);
    }

    [Fact]
    public async Task A_file_created_after_the_existence_check_is_not_deleted_or_replaced()
    {
        var client = DispatchProxy.Create<ISftpClient, FileServer>();
        ((FileServer)client).CreateDuringRename = true;
        var temp = Path.Combine(_dir, SftpSession.NewTransferName());
        var target = Path.Combine(_dir, "document.txt");
        File.WriteAllText(temp, "new");

        await Assert.ThrowsAnyAsync<IOException>(() =>
            SftpSession.PublishUploadAsync(client, temp, target, TestContext.Current.CancellationToken));

        Assert.Equal("concurrent upload", File.ReadAllText(target));
    }

    [Fact]
    public async Task Without_atomic_rename_the_previous_file_is_set_aside_and_removed_only_after_success()
    {
        var client = DispatchProxy.Create<ISftpClient, FileServer>();
        ((FileServer)client).AtomicRenameUnsupported = true;
        var temp = Path.Combine(_dir, SftpSession.NewTransferName());
        var target = Path.Combine(_dir, "document.txt");
        File.WriteAllText(target, "previous");
        File.WriteAllText(temp, "new");

        await SftpSession.PublishUploadAsync(client, temp, target, TestContext.Current.CancellationToken);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(["document.txt"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Without_atomic_rename_a_failed_replacement_puts_the_previous_file_back()
    {
        var client = DispatchProxy.Create<ISftpClient, FileServer>();
        var server = (FileServer)client;
        server.AtomicRenameUnsupported = true;
        server.FailPublishRename = true;
        var temp = Path.Combine(_dir, SftpSession.NewTransferName());
        var target = Path.Combine(_dir, "document.txt");
        File.WriteAllText(target, "previous");
        File.WriteAllText(temp, "new");

        // Die eigentliche Ursache (hier: keine Berechtigung) wird gemeldet, nicht eine allgemeine Rename-Meldung
        await Assert.ThrowsAsync<SftpPermissionDeniedException>(() =>
            SftpSession.PublishUploadAsync(client, temp, target, TestContext.Current.CancellationToken));

        Assert.Equal("previous", File.ReadAllText(target));
        Assert.DoesNotContain(Directory.GetFiles(_dir), f => f.EndsWith(".hostdeck-old", StringComparison.Ordinal));
    }

    [Fact]
    public void Temporary_names_are_independent_per_transfer()
    {
        var name = SftpSession.NewTransferName();
        Assert.EndsWith(".hostdeck-part", name);
        Assert.Equal(name, Path.GetFileName(name));
        Assert.NotEqual(name, SftpSession.NewTransferName());
    }

    [Fact]
    public async Task Download_command_reports_selected_directories_without_asking_for_a_target()
    {
        var dialogs = new FakeDialogs();
        await using var terminal = new SshTerminalSession(new SshEndpoint("example.invalid", 22, "test"), new MemoryStore());
        await using var browser = new SftpBrowserViewModel(terminal, dialogs, null);
        var folder = new RemoteEntry("docs", "/docs", true, false, 0, DateTime.UtcNow, "drwx------");
        await browser.DownloadCommand.ExecuteAsync(new List<object> { folder });

        Assert.Contains("1 skipped", browser.Status);
        Assert.Contains("docs", Assert.Single(dialogs.Errors));
    }
}
