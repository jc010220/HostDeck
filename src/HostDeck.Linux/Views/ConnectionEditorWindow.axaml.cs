using Avalonia.Interactivity;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

public partial class ConnectionEditorWindow : ModalWindow
{
    private readonly ConnectionEditorViewModel _vm;

    public ConnectionEditorWindow() : this(null!) { } // für den XAML-Loader

    public ConnectionEditorWindow(ConnectionEditorViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Opened += (_, _) => { if (!vm.IsBulk) { NameBox.Focus(); NameBox.SelectAll(); } };
        // Vault-Eintrag gewählt und eigene Felder geleert ⇒ auch ein bereits getipptes Passwort verwerfen
        if (vm is not null)
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ConnectionEditorViewModel.Credential) && vm.InheritPassword && !vm.IsSharedLibraryEntry) PasswordInput.Text = "";
            };
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Text ?? "";
        _vm.NewPassword = password.Length > 0 ? password : null;
        if (_vm.Apply() is { } error)
        {
            ErrorText.Text = error;
            return;
        }
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
