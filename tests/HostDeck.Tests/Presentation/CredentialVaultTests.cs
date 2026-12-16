using System.Collections.Specialized;
using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Credential Manager: Liste nach dem Speichern sofort aktuell, nach dem Aufräumen kein ungefragt geöffnetes Formular.</summary>
public sealed class CredentialVaultTests
{
    private static (ConnectionTree Tree, Credential A, Credential B, Credential C) Vault()
    {
        var tree = new ConnectionTree();
        var a = tree.Vault.Add(new Credential { Name = "alpha", Username = "a", Password = "synthetic-a" });
        var b = tree.Vault.Add(new Credential { Name = "bravo", Username = "b", Password = "synthetic-b" });
        var c = tree.Vault.Add(new Credential { Name = "charlie", Username = "c", Password = "synthetic-c" });
        return (tree, a, b, c);
    }

    [Fact]
    public void Saving_puts_a_fresh_row_into_the_list_in_sorted_order()
    {
        var (tree, a, _, _) = Vault();
        var vm = new CredentialVaultViewModel(tree);
        vm.Selected = a;
        var changes = new List<NotifyCollectionChangedEventArgs>();
        vm.VisibleItems.CollectionChanged += (_, e) => changes.Add(e);

        vm.Name = "zulu";
        vm.Username = "z";
        vm.Save();

        // Die Liste bekommt eine neue Zeile (Entfernen + Einfügen), nicht nur „dasselbe Objekt an derselben Stelle“
        Assert.Contains(changes, e => e.Action == NotifyCollectionChangedAction.Remove);
        Assert.Contains(changes, e => e.Action == NotifyCollectionChangedAction.Add && e.NewItems![0] == a);
        Assert.DoesNotContain(changes, e => e.Action == NotifyCollectionChangedAction.Replace);
        Assert.Equal(["bravo", "charlie", "zulu"], vm.VisibleItems.Select(c => c.Name));
        Assert.Equal(["bravo", "charlie", "zulu"], vm.Items.Select(c => c.Name));
        Assert.Same(a, vm.Selected);
        Assert.Equal(("zulu", "z"), (vm.Name, vm.Username));
        Assert.Contains("zulu", vm.SaveStatus);

        vm.Notes = "edited again";
        Assert.Equal("", vm.SaveStatus);               // weiterbearbeitet ⇒ nicht mehr „gespeichert“
    }

    [Fact]
    public void A_new_entry_is_sorted_in_after_saving_and_stays_visible_with_a_filter()
    {
        var (tree, _, _, _) = Vault();
        var vm = new CredentialVaultViewModel(tree);
        vm.Add();
        vm.Name = "backup";
        vm.Save();
        Assert.Equal(["alpha", "backup", "bravo", "charlie"], vm.VisibleItems.Select(c => c.Name));

        vm.Filter = "back";
        vm.Name = "backup-2";
        vm.Save();
        Assert.Equal(["backup-2"], vm.VisibleItems.Select(c => c.Name));
    }

    [Fact]
    public void Cleaning_up_unused_entries_does_not_open_another_entry()
    {
        var (tree, a, b, c) = Vault();
        tree.Root.Add(new ConnectionNode("srv") { Hostname = "192.0.2.1", Settings = { CredentialId = b.Id } });
        var vm = new CredentialVaultViewModel(tree);
        vm.Selected = a;

        vm.RemoveMany(vm.Unused());                     // a und c werden gelöscht, a war gewählt

        Assert.Equal(["bravo"], vm.VisibleItems.Select(x => x.Name));
        Assert.Null(vm.Selected);
        Assert.True(vm.HasNoSelection);
        Assert.False(vm.HasSelection);
        Assert.Contains("Select an entry", vm.EmptyText);
        Assert.Equal("", vm.Name);
    }

    [Fact]
    public void Cleaning_up_keeps_the_selected_entry_when_it_survives()
    {
        var (tree, a, b, _) = Vault();
        tree.Root.Add(new ConnectionNode("srv") { Hostname = "192.0.2.1", Settings = { CredentialId = b.Id } });
        var vm = new CredentialVaultViewModel(tree);
        vm.Selected = b;

        vm.RemoveMany(vm.Unused());

        Assert.Same(b, vm.Selected);
        Assert.DoesNotContain(a, vm.VisibleItems);
    }

    [Fact]
    public void Merging_duplicates_selects_the_kept_entry_or_nothing()
    {
        var tree = new ConnectionTree();
        var dup = tree.Vault.Add(new Credential { Name = "admin (import 2)", Username = "admin", Password = "synthetic" });
        var keep = tree.Vault.Add(new Credential { Name = "admin", Username = "admin", Password = "synthetic" });
        var other = tree.Vault.Add(new Credential { Name = "other", Username = "x", Password = "synthetic-x" });
        var vm = new CredentialVaultViewModel(tree);

        vm.Selected = dup;
        Assert.Equal(1, vm.MergeDuplicates());
        Assert.Same(keep, vm.Selected);                 // zusammengeführt ⇒ der behaltene Eintrag

        var tree2 = new ConnectionTree();
        tree2.Vault.Add(new Credential { Name = "a", Username = "u", Password = "synthetic" });
        tree2.Vault.Add(new Credential { Name = "b", Username = "u", Password = "synthetic" });
        var vm2 = new CredentialVaultViewModel(tree2);
        vm2.Selected = null;
        vm2.MergeDuplicates();
        Assert.Null(vm2.Selected);                      // nichts gewählt ⇒ bleibt so
        Assert.Contains(other, vm.VisibleItems);
    }

    [Fact]
    public void An_empty_vault_shows_a_hint_instead_of_an_input_form()
    {
        var vm = new CredentialVaultViewModel(new ConnectionTree());
        Assert.True(vm.HasNoSelection);
        Assert.Contains("vault is empty", vm.EmptyText);

        vm.Add();
        Assert.True(vm.HasSelection);
        Assert.False(vm.HasNoSelection);

        Assert.Equal(0, vm.Remove());
        Assert.True(vm.HasNoSelection);
        Assert.Contains("vault is empty", vm.EmptyText);
    }
}
