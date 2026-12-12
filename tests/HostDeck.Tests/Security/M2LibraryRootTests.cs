using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-10: Ein Bibliotheksordner darf nicht in einen normalen Ordner verschoben werden (Verbindung zur Datei ginge verloren).</summary>
public sealed class M2LibraryRootTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd10-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<(MainViewModel Vm, MemorySettings Settings, MemoryStore Store, FakeDialogs Dialogs)> Setup()
    {
        var t = new ConnectionTree();
        t.Root.Add(new FolderNode("Network")).Add(new ConnectionNode("sw01") { Hostname = "192.0.2.1" });
        new ConfConsExporter().ExportFile(t, TeamFile);
        var (vm, d, settings, store) = Create();
        store.Location = Path.Combine(_dir, "me", "db");
        vm.SessionTree.Add(new FolderNode("Personal"));
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        return (vm, settings, store, d);
    }

    [Fact]
    public async Task HD10_library_root_cannot_be_moved_into_a_normal_folder()
    {
        var (vm, _, _, _) = await Setup();
        var tree = vm.SessionTree;
        var library = tree.FindByNode(vm.TeamContainer!)!;
        var personal = tree.Items.Single(i => i.Node.Name == "Personal");

        Assert.False(tree.CanMove(library, personal, DropPosition.Into));
        Assert.False(tree.Move(library, personal, DropPosition.Into));
        tree.Cut([library]);
        Assert.False(tree.Paste(personal));
        Assert.Same(vm.SessionTree.Tree.Root, vm.TeamContainer!.Parent);

        var libraryFirst = tree.Items.IndexOf(library) < tree.Items.IndexOf(personal);
        Assert.True(tree.Move(library, personal, libraryFirst ? DropPosition.After : DropPosition.Before)); // Umsortieren oben bleibt erlaubt
        Assert.True(vm.SyncTeam(write: true));
        Assert.True(vm.HasTeamLibrary);
    }

    [Fact]
    public async Task HD10_library_folder_nested_by_an_older_version_is_moved_back_on_start()
    {
        var (vm, settings, store, d) = await Setup();
        var container = vm.TeamContainer!;
        var personal = (FolderNode)vm.SessionTree.Tree.Root.Children.Single(n => n.Name == "Personal");
        vm.SessionTree.Tree.Root.Remove(container);                 // wie vor 1.2.6 per Drag & Drop möglich
        personal.Add(container);
        store.Save(vm.SessionTree.Tree);

        var again = new MainViewModel(d, settings, new NoTheme(), store);
        await again.InitializeAsync();
        Assert.NotNull(again.TeamContainer);
        Assert.Same(again.SessionTree.Tree.Root, again.TeamContainer!.Parent);
        Assert.True(again.HasTeamLibrary);
        Assert.Single(again.SessionTree.Tree.Root.Descendants().OfType<ConnectionNode>(), c => c.Name == "sw01"); // keine Doppelung
    }
}
