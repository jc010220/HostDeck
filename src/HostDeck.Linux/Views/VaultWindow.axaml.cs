using Avalonia.Input;
using Avalonia.Interactivity;
using HostDeck.Linux.Services;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

public partial class VaultWindow : ModalWindow
{
    private readonly CredentialVaultViewModel _vm;

    public VaultWindow() : this(null!) { }

    public VaultWindow(CredentialVaultViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Opened += (_, _) => SearchBox.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        if (vm is not null)
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CredentialVaultViewModel.Selected)) { PasswordInput.Text = ""; PassphraseInput.Text = ""; }
            };
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Text ?? "";
        var passphrase = PassphraseInput.Text ?? "";
        _vm.NewPassword = password.Length > 0 ? password : null;
        _vm.NewPassphrase = passphrase.Length > 0 ? passphrase : null;
        _vm.Save();
        PasswordInput.Text = "";
        PassphraseInput.Text = "";
    }

    /// <summary>Aufräumen: gleiche Zugangsdaten zusammenführen, danach optional ungenutzte Einträge löschen.</summary>
    private void OnCleanUp(object? sender, RoutedEventArgs e)
    {
        var groups = _vm.DuplicateGroups();
        var duplicates = groups.Sum(g => g.Count - 1);
        if (duplicates > 0 && new MessageDialog("Clean up vault",
                $"{duplicates} credential(s) are exact duplicates of others (same user, domain, password and key) in {groups.Count} group(s).\n\n" +
                "Merge them? One entry per group is kept and all folders/connections are switched to it – nothing has to be re-assigned.",
                question: true).ShowModal(this) == true)
            _vm.MergeDuplicates();

        var unused = _vm.Unused();
        if (unused.Count > 0 && new MessageDialog("Clean up vault",
                $"{unused.Count} credential(s) are not used by any folder or connection:\n\n" +
                string.Join("\n", unused.Take(12).Select(c => $"• {c.Name}  ({c.DisplayUser})")) + (unused.Count > 12 ? $"\n… and {unused.Count - 12} more" : "") +
                "\n\nDelete them?", question: true).ShowModal(this) == true)
            _vm.RemoveMany(unused);

        if (duplicates == 0 && unused.Count == 0)
            new MessageDialog("Clean up vault", "No duplicates and no unused credentials found.").ShowModal(this);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        OnRemove(sender, e);
        e.Handled = true;
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        var selected = VaultList.SelectedItems?.OfType<HostDeck.Core.Model.Credential>().ToList() ?? [];
        if (selected.Count == 0 && _vm.Selected is { } single) selected.Add(single);
        if (selected.Count == 0) return;
        var uses = selected.Sum(_vm.UsageCount);
        var what = selected.Count == 1 ? $"“{selected[0].Name}”" : $"{selected.Count} credentials";
        var msg = (uses > 0 ? $"{what} {(selected.Count == 1 ? "is" : "are")} used by {uses} folder(s)/connection(s). They will ask for a login again (or use their folder's login).\n\n" : "")
                  + $"Delete {what}?";
        if (new MessageDialog("Delete credentials", msg, question: true).ShowModal(this) == true)
            _vm.RemoveMany(selected);
    }

    private void OnLoadKey(object? sender, RoutedEventArgs e)
    {
        if (new LinuxDialogService().OpenFile("Load private key", "All files|*") is not { } file) return;
        try
        {
            if (new FileInfo(file).Length > 64 * 1024) { new MessageDialog("Load private key", "This file is too large for a private key.", isError: true).ShowModal(this); return; }
            _vm.PrivateKey = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            new MessageDialog("Load private key", ex.Message, isError: true).ShowModal(this);
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
