using System.Windows;
using Wpf.Ui.Controls;

namespace HostDeck.App.Views;

/// <summary>
/// Rückfrage beim Einfügen mehrerer Zeilen: zeigt den ganzen Text scroll- und bearbeitbar an (eingefügt wird, was im Feld
/// steht) – mit „Nicht mehr fragen“ direkt im Dialog.
/// </summary>
public partial class PasteConfirmDialog : FluentWindow
{
    public PasteConfirmDialog(string intro, string text, bool canSkip)
    {
        InitializeComponent();
        Intro.Text = intro;
        Editor.Text = text;
        // Sicherheitsrelevante Fälle lassen sich nicht abschalten
        DontAsk.Visibility = canSkip ? Visibility.Visible : Visibility.Collapsed;
        // Fokus auf „Cancel“: Y/N wirken sofort; zum Bearbeiten ins Textfeld klicken
        Loaded += (_, _) => { Editor.ScrollToHome(); CancelButton.Focus(); };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public bool DontAskAgain => DontAsk.IsChecked == true;

    /// <summary>Text, wie er (ggf. bearbeitet) im Feld steht – Zeilenumbrüche als \n.</summary>
    public string EditedText => Editor.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    private void OnPaste(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>Y = einfügen, N = abbrechen (außerhalb des Textfelds); Strg+Enter = einfügen (überall).</summary>
    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (e.Key == System.Windows.Input.Key.Enter && mods == System.Windows.Input.ModifierKeys.Control) { DialogResult = true; e.Handled = true; return; }
        if (Editor.IsKeyboardFocusWithin || mods != System.Windows.Input.ModifierKeys.None) return;
        if (e.Key == System.Windows.Input.Key.Y) { DialogResult = true; e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.N) { DialogResult = false; e.Handled = true; }
    }
}
