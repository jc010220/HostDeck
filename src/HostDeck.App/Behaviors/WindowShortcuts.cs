using System.Windows;
using System.Windows.Input;

namespace HostDeck.App.Behaviors;

/// <summary>
/// Fenster-Tastenkürzel (Strg+Z, Strg+N, Strg+S …), die im Terminal NICHT greifen. Ersatz für WPF-KeyBindings: Deren
/// Taste gilt auch dann als „erledigt“, wenn der Befehl gerade nicht ausführbar ist – das WebView2 gab sie dann nicht
/// mehr an das Terminal weiter (Strg+Z kam nie beim Server an, Strg+O/Strg+S nicht bei nano). Hier wird eine Taste nur
/// markiert, wenn das Kürzel wirklich ausgeführt wurde.
/// </summary>
internal sealed class WindowShortcuts
{
    private readonly List<(Key Key, ModifierKeys Modifiers, Action Action)> _items = [];

    public WindowShortcuts(Window window, Func<bool> keyboardInTerminal)
    {
        window.KeyDown += (_, e) =>
        {
            if (e.Handled || keyboardInTerminal()) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            foreach (var (k, m, action) in _items)
            {
                if (k != key || m != modifiers) continue;
                action();
                e.Handled = true;
                return;
            }
        };
    }

    public void Add(Key key, ModifierKeys modifiers, Action action) => _items.Add((key, modifiers, action));
}
