using System.Windows;
using Wpf.Ui.Controls;

namespace HostDeck.App.Views;

/// <summary>Einfache Auswahl aus einer Liste (z. B. Login für mehrere markierte Einträge).</summary>
public partial class ChoiceDialog : FluentWindow
{
    public ChoiceDialog(string title, string message, IReadOnlyList<string> options, int selected)
    {
        InitializeComponent();
        Title = title;
        TitleBar.Title = title;
        Message.Text = message;
        Options.ItemsSource = options;
        Options.SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, options.Count - 1));
        Loaded += (_, _) => Options.Focus();
    }

    public int SelectedIndex => Options.SelectedIndex;

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
