using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Team;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>M3: Version der Team-Bibliothek in HostDeck wiederherstellen – geprüft, für alle, ohne Schutz zurückzudrehen.</summary>
public sealed class M3RestoreVersionTests : IDisposable
{
    private const string Password = "Team-Secret#2026";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-m3r-").FullName;
    private string TeamFile => Path.Combine(_dir, "share", "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<(MainViewModel Vm, FakeDialogs Dialogs)> UserAsync(string name, string? password)
    {
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, name, "hostdeck.db");
        if (password is not null) dialogs.Passwords.Enqueue(password);
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        return (vm, dialogs);
    }

    private void Seed(string? password, params string[] names)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TeamFile)!);
        var tree = new ConnectionTree();
        foreach (var n in names) tree.Root.Add(new ConnectionNode(n) { Hostname = "192.0.2.1" });
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = password }).ExportFile(tree, TeamFile);
    }

    private static HashSet<string> Names(MainViewModel vm) =>
        vm.TeamContainer!.Descendants().OfType<ConnectionNode>().Select(c => c.Name).ToHashSet();

    [Fact]
    public async Task M3_a_saved_version_is_restored_for_everyone_and_the_current_state_is_kept_as_a_version()
    {
        Seed(Password, "a", "b");
        TeamBackup.WritePolicy(TeamFile, new TeamBackupPolicy { Enabled = true });
        var (alice, dialogs) = await UserAsync("alice", Password);
        var (bob, _) = await UserAsync("bob", Password);
        var version = Path.Combine(_dir, "a-and-b.xml");
        File.Copy(TeamFile, version);

        // Jemand löscht versehentlich „b“ und legt „c“ an
        alice.TeamContainer!.Remove(alice.TeamContainer.Children.OfType<ConnectionNode>().Single(c => c.Name == "b"));
        alice.TeamContainer.Add(new ConnectionNode("c") { Hostname = "192.0.2.3" });
        alice.Persist();
        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        var versionsBefore = TeamBackup.VersionCount(TeamFile);

        dialogs.FileToOpen = version;
        dialogs.ConfirmAnswer = true;
        await alice.RestoreLibraryVersionCommand.ExecuteAsync(null);

        Assert.Equal(["a", "b"], Names(alice).Order());
        Assert.True(await bob.SyncTeamAsync(write: false, interactive: false));
        Assert.Equal(["a", "b"], Names(bob).Order());
        Assert.Throws<ConfConsAuthenticationException>(() => new ConfConsImporter().ImportFile(TeamFile)); // Schutz bleibt
        Assert.True(TeamBackup.VersionCount(TeamFile) > versionsBefore);
        Assert.Contains(alice.TeamBackups(), b => b.Content.Length > 0);
    }

    [Fact]
    public async Task M3_restoring_an_unprotected_old_version_keeps_the_current_password()
    {
        Seed(null, "a");
        var oldUnprotected = Path.Combine(_dir, "old.xml");
        File.Copy(TeamFile, oldUnprotected);
        var (alice, dialogs) = await UserAsync("alice", null);
        dialogs.PromptAnswer = _ => Password;
        await alice.SetTeamPasswordCommand.ExecuteAsync(null);
        Assert.Throws<ConfConsAuthenticationException>(() => new ConfConsImporter().ImportFile(TeamFile));

        dialogs.FileToOpen = oldUnprotected;
        dialogs.ConfirmAnswer = true;
        await alice.RestoreLibraryVersionCommand.ExecuteAsync(null);

        Assert.Throws<ConfConsAuthenticationException>(() => new ConfConsImporter().ImportFile(TeamFile));
        var reread = new ConfConsImporter(new ConfConsImportOptions { MasterPassword = Password }).ImportFile(TeamFile);
        Assert.True(reread.File.CustomMasterPassword);
    }

    [Fact]
    public async Task M3_restore_is_refused_while_there_are_unsaved_changes_and_on_cancel_nothing_changes()
    {
        Seed(null, "a");
        var version = Path.Combine(_dir, "v.xml");
        File.Copy(TeamFile, version);
        var (alice, dialogs) = await UserAsync("alice", null);
        var before = File.ReadAllBytes(TeamFile);

        alice.TeamContainer!.Add(new ConnectionNode("unsaved") { Hostname = "192.0.2.9" });
        alice.Persist();
        dialogs.FileToOpen = version;
        dialogs.ConfirmAnswer = true;
        await alice.RestoreLibraryVersionCommand.ExecuteAsync(null);
        Assert.Contains(dialogs.Infos, i => i.Contains("unsaved change"));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));

        Assert.True(await alice.SyncTeamAsync(write: true, interactive: false));
        before = File.ReadAllBytes(TeamFile);
        dialogs.ConfirmAnswer = false;
        await alice.RestoreLibraryVersionCommand.ExecuteAsync(null);
        Assert.Equal(before, File.ReadAllBytes(TeamFile));
    }
}
