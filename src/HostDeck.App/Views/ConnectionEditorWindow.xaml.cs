using System.Windows;
using HostDeck.Presentation.ViewModels;
using Wpf.Ui.Controls;

namespace HostDeck.App.Views;

public partial class ConnectionEditorWindow : FluentWindow
{
    private readonly ConnectionEditorViewModel _vm;

    public ConnectionEditorWindow(ConnectionEditorViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => { if (!vm.IsBulk) { NameBox.Focus(); NameBox.SelectAll(); } };
        // Vault-Eintrag gewählt und eigene Felder geleert ⇒ auch ein bereits getipptes Passwort verwerfen
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionEditorViewModel.Credential) && vm.InheritPassword && !vm.IsSharedLibraryEntry) PasswordInput.Clear();
        };
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _vm.NewPassword = PasswordInput.Password.Length > 0 ? PasswordInput.Password : null;
        if (_vm.Apply() is { } error)
        {
            ErrorText.Text = error;
            return;
        }
        DialogResult = true;
    }
}
