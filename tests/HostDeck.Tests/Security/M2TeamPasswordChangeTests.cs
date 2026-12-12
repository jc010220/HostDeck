using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Team;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-18: Ein Team-Passwortwechsel erfasst Bibliothek, Snippets und alle Sicherungen/Versionen – Lücken werden gemeldet.</summary>
public sealed class M2TeamPasswordChangeTests : IDisposable
{
    private const string OldPassword = "Old-Team-Secret#2026";
    private const string NewPassword = "New-Team-Secret#2026";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd18-").FullName;
    private string TeamFile => Path.Combine(_dir, "share", "confCons.xml");
    private string SnippetFile => TeamSnippetFile.PathFor(TeamFile);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(MainViewModel Vm, FakeDialogs Dialogs)> AliceWithProtectedLibraryAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TeamFile)!);
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("sw01") { Hostname = "192.0.2.21", Settings = { Password = "synthetic-device-pw" } });
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = OldPassword }).ExportFile(tree, TeamFile);
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "alice", "db");
        dialogs.Passwords.Enqueue(OldPassword);
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        vm.Snippets.Add("HD18 snippet", "echo synthetic-snippet-body", "Team", team: true);
        await vm.SyncTeamSnippetsAsync();
        Assert.True(File.Exists(SnippetFile));
        return (vm, dialogs);
    }

    private async Task ChangePasswordAsync(MainViewModel vm, FakeDialogs dialogs)
    {
        dialogs.PromptAnswer = _ => NewPassword;
        await vm.SetTeamPasswordCommand.ExecuteAsync(null);
    }

    private static bool Opens(byte[] xml, string password)
    {
        try
        {
            new ConfConsImporter(new ConfConsImportOptions { MasterPassword = password }).Import(System.Text.Encoding.UTF8.GetString(xml));
            return true;
        }
        catch (ConfConsAuthenticationException) { return false; }
    }

    [Fact]
    public async Task HD18_backups_and_versions_on_the_share_are_reencrypted()
    {
        var (alice, dialogs) = await AliceWithProtectedLibraryAsync();
        TeamBackup.WritePolicy(TeamFile, new TeamBackupPolicy { Enabled = true });
        Assert.True(TeamBackup.RunIfDue(TeamFile, DateTime.Now, force: true));
        Assert.NotNull(TeamBackup.SaveVersion(TeamFile, null, DateTime.Now));
        var copies = Directory.EnumerateFiles(TeamBackup.FolderFor(TeamFile), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xml") || f.EndsWith(".json") && !f.EndsWith("policy.json")).ToList();
        Assert.Contains(copies, f => f.EndsWith(".json"));
        Assert.All(copies.Where(f => f.EndsWith(".xml")), f => Assert.True(Opens(File.ReadAllBytes(f), OldPassword)));

        await ChangePasswordAsync(alice, dialogs);

        Assert.All(copies.Where(f => f.EndsWith(".xml")), f =>
        {
            Assert.True(Opens(File.ReadAllBytes(f), NewPassword), f);
            Assert.False(Opens(File.ReadAllBytes(f), OldPassword), f);
        });
        Assert.All(copies.Where(f => f.EndsWith(".json")), f =>
        {
            Assert.NotEmpty(TeamSnippetFile.Read(f, NewPassword));
            Assert.Throws<TeamSnippetPasswordException>(() => TeamSnippetFile.Read(f, OldPassword));
        });
        Assert.NotEmpty(TeamSnippetFile.Read(SnippetFile, NewPassword));
        Assert.Contains(dialogs.Infos, i => i.Contains($"{copies.Count} re-encrypted"));
    }

    [Fact]
    public async Task HD18_a_backup_with_an_even_older_password_is_reported_not_silently_skipped()
    {
        var (alice, dialogs) = await AliceWithProtectedLibraryAsync();
        var daily = Path.Combine(TeamBackup.FolderFor(TeamFile), "daily");
        Directory.CreateDirectory(daily);
        var stale = Path.Combine(daily, "confCons_2020-01-01.xml");
        new ConfConsExporter(new ConfConsExportOptions { MasterPassword = "Ancient-Password#1" }).ExportFile(new ConnectionTree(), stale);

        await ChangePasswordAsync(alice, dialogs);

        var info = Assert.Single(dialogs.Infos, i => i.Contains("NOT re-encrypted"));
        Assert.Contains("confCons_2020-01-01.xml", info);
    }

    [Fact]
    public async Task HD18_a_locked_snippet_file_is_reported_and_reencrypted_at_the_next_sync()
    {
        var (alice, dialogs) = await AliceWithProtectedLibraryAsync();
        using (TeamLibraryFile.AcquireLock(SnippetFile)) // ein Kollege schreibt gerade
            await ChangePasswordAsync(alice, dialogs);

        Assert.Contains(dialogs.Infos, i => i.Contains("Shared snippets: NOT re-encrypted yet"));
        Assert.NotEmpty(TeamSnippetFile.Read(SnippetFile, OldPassword)); // noch alt – aber gemeldet

        await alice.SyncTeamSnippetsAsync();
        Assert.NotEmpty(TeamSnippetFile.Read(SnippetFile, NewPassword));
        Assert.Throws<TeamSnippetPasswordException>(() => TeamSnippetFile.Read(SnippetFile, OldPassword));
    }
}
