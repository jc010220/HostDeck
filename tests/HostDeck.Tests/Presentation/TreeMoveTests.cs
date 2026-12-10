using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Verschieben im Baum: mehrere Einträge, Ausschneiden/Einfügen, Alt+↑/↓.</summary>
public sealed class TreeMoveTests
{
    private static (SessionTreeViewModel Vm, ConnectionTree Tree) Build()
    {
        var tree = new ConnectionTree();
        var a = tree.Root.Add(new FolderNode("A"));
        a.Add(new ConnectionNode("a1") { Hostname = "h" });
        a.Add(new ConnectionNode("a2") { Hostname = "h" });
        a.Add(new ConnectionNode("a3") { Hostname = "h" });
        var b = tree.Root.Add(new FolderNode("B") { Settings = { Protocol = ProtocolKind.Ssh2 } });
        b.Add(new ConnectionNode("b1") { Hostname = "h" });
        tree.Root.Add(new ConnectionNode("top") { Hostname = "h" });
        var vm = new SessionTreeViewModel();
        vm.Load(tree);
        return (vm, tree);
    }

    private static TreeItemViewModel I(SessionTreeViewModel vm, string name) => vm.AllItems.Single(i => i.Name == name);
    private static string Names(FolderNode f) => string.Join(",", f.Children.Select(c => c.Name));
    private static string Names(IEnumerable<TreeItemViewModel> items) => string.Join(",", items.Select(c => c.Name));

    [Fact]
    public void Several_selected_entries_move_together_in_their_order()
    {
        var (vm, tree) = Build();
        vm.ToggleMultiSelect(I(vm, "a1"));
        vm.ToggleMultiSelect(I(vm, "a3"));
        var set = vm.MoveSet(I(vm, "a3"));
        Assert.Equal("a1,a3", Names(set));

        var changed = 0;
        vm.Changed += (_, _) => changed++;
        Assert.True(vm.Move(set, I(vm, "B"), DropPosition.Into));
        Assert.Equal(1, changed);                                   // ein Speicher-/Rückgängig-Schritt
        var b = (FolderNode)tree.Root.Children.Single(c => c.Name == "B");
        Assert.Equal("b1,a1,a3", Names(b));
        Assert.Equal("b1,a1,a3", Names(I(vm, "B").Children));       // Modell und Anzeige gleich
        Assert.Equal("a2", Names((FolderNode)tree.Root.Children.Single(c => c.Name == "A")));
        Assert.Equal(ProtocolKind.Ssh2, I(vm, "a1").Protocol);      // Vererbung des neuen Ordners gilt sofort
        Assert.Equal("1 entries", I(vm, "A").Subtitle);
    }

    [Fact]
    public void Before_and_after_keep_the_order_of_the_moved_entries()
    {
        var (vm, tree) = Build();
        Assert.True(vm.Move([I(vm, "a1"), I(vm, "a2")], I(vm, "top"), DropPosition.After));
        Assert.Equal("A,B,top,a1,a2", Names(tree.Root));
        Assert.True(vm.Move([I(vm, "a1"), I(vm, "a2")], I(vm, "A"), DropPosition.Before));
        Assert.Equal("a1,a2,A,B,top", Names(tree.Root));
        Assert.Equal("a1,a2,A,B,top", Names(vm.Items));
    }

    [Fact]
    public void Entries_inside_a_selected_folder_go_with_the_folder()
    {
        var (vm, _) = Build();
        vm.ToggleMultiSelect(I(vm, "A"));
        vm.ToggleMultiSelect(I(vm, "a2"));
        Assert.Equal("A", Names(vm.MoveSet(I(vm, "a2"))));
        Assert.False(vm.CanMove(vm.MoveSet(I(vm, "A")), I(vm, "a1"), DropPosition.After)); // nicht in sich selbst
    }

    [Fact]
    public void Unselected_entry_moves_alone_even_while_others_are_selected()
    {
        var (vm, _) = Build();
        vm.ToggleMultiSelect(I(vm, "a1"));
        vm.ToggleMultiSelect(I(vm, "a2"));
        Assert.Equal("b1", Names(vm.MoveSet(I(vm, "b1"))));
    }

    [Fact]
    public void Dropping_an_entry_on_its_own_place_is_not_a_change()
    {
        var (vm, _) = Build();
        Assert.False(vm.CanMove([I(vm, "a2")], I(vm, "a1"), DropPosition.After));
        Assert.False(vm.CanMove([I(vm, "a2")], I(vm, "a3"), DropPosition.Before));
        Assert.True(vm.CanMove([I(vm, "a2")], I(vm, "a3"), DropPosition.After));
    }

    [Fact]
    public void Cut_and_paste_moves_into_the_selected_folder_or_next_to_the_selected_entry()
    {
        var (vm, tree) = Build();
        Assert.True(vm.Cut([I(vm, "a1"), I(vm, "a2")]));
        Assert.True(I(vm, "a1").IsCut);
        Assert.False(vm.CanPaste(I(vm, "a1")));                    // nicht auf sich selbst
        Assert.True(vm.Paste(I(vm, "B")));
        Assert.Equal("b1,a1,a2", Names(I(vm, "B").Children));
        Assert.False(I(vm, "a1").IsCut);
        Assert.False(vm.HasCut);

        Assert.True(vm.Cut([I(vm, "b1")]));
        Assert.True(vm.Paste(I(vm, "top")));                        // neben eine Verbindung
        Assert.Equal("A,B,top,b1", Names(tree.Root));
    }

    [Fact]
    public void Alt_up_and_down_move_within_the_folder()
    {
        var (vm, tree) = Build();
        var a = (FolderNode)tree.Root.Children[0];
        Assert.True(vm.MoveDown([I(vm, "a1")]));
        Assert.Equal("a2,a1,a3", Names(a));
        Assert.False(vm.MoveUp([I(vm, "a2")]));                     // schon oben
        Assert.False(vm.MoveDown([I(vm, "a3")]));                   // schon unten
        Assert.True(vm.MoveDown([I(vm, "a2"), I(vm, "a1")]));       // Block bleibt zusammen
        Assert.Equal("a3,a2,a1", Names(a));
        Assert.Equal("a3,a2,a1", Names(I(vm, "A").Children));
        Assert.False(vm.MoveUp([I(vm, "a1"), I(vm, "b1")]));        // verschiedene Ordner ⇒ nicht per Pfeiltaste
    }

    [Fact]
    public void Read_only_library_entries_cannot_be_moved_or_cut()
    {
        var (vm, _) = Build();
        vm.IsLocked = n => n.Name == "a1";
        Assert.False(vm.CanMove([I(vm, "a1"), I(vm, "a2")], I(vm, "B"), DropPosition.Into));
        Assert.False(vm.Cut([I(vm, "a1")]));
    }
}
