using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace HostDeck.Linux.Views;

/// <summary>
/// Grundgerüst der kleinen Dialoge (Code statt XAML): Überschrift, Inhalt, Schaltflächen rechts unten.
/// <see cref="ShowModal"/> blockiert wie WPF <c>ShowDialog()</c> – über einen verschachtelten Dispatcher-Frame,
/// denn <c>IDialogService</c> ist synchron (wird auch aus SSH-/VNC-Threads per SynchronizationContext.Send gerufen).
/// </summary>
public class ModalWindow : Window
{
    public bool? DialogResult { get; private set; }

    public ModalWindow()
    {
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    public void Close(bool? result)
    {
        DialogResult = result;
        Close();
    }

    /// <summary>Modal anzeigen und warten (verschachtelter Frame). Ohne Besitzer zentriert auf dem Bildschirm.</summary>
    public bool? ShowModal(Window? owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        var frame = new DispatcherFrame();
        Closed += (_, _) => frame.Continue = false;
        if (owner is { IsVisible: true })
        {
            _ = ShowDialog(owner);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Show();
        }
        Dispatcher.UIThread.PushFrame(frame);
        return DialogResult;
    }
}

/// <summary>Kleiner Dialog aus Code: Überschrift, Inhalt, Schaltflächen rechts unten.</summary>
public class DialogWindow : ModalWindow
{
    protected readonly StackPanel Body = new() { Spacing = 10 };
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    public DialogWindow(string title, double width = 460)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
        DockPanel.SetDock(Buttons, Dock.Bottom);
        Buttons.Margin = new Thickness(0, 16, 0, 0);
        root.Children.Add(Buttons);
        Body.Children.Add(_error);
        root.Children.Add(Body);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(false); e.Handled = true; }
        };
    }

    protected void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
        // Fehler oben anzeigen (direkt unter der Überschrift)
        Body.Children.Remove(_error);
        Body.Children.Insert(Math.Min(1, Body.Children.Count), _error);
    }

    protected static TextBlock Heading(string text) => new() { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold };
    protected static TextBlock Text(string text, double opacity = 1) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };
    protected static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 4, 0, -6), Opacity = 0.8 };

    protected Button AddButton(string content, Action onClick, bool isDefault = false, bool isCancel = false, bool accent = false)
    {
        var b = new Button { Content = content, MinWidth = 90, IsDefault = isDefault, IsCancel = isCancel, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => onClick();
        Buttons.Children.Add(b);
        return b;
    }

}

/// <summary>Meldung oder Ja/Nein-Frage.</summary>
public sealed class MessageDialog : DialogWindow
{
    public MessageDialog(string title, string message, bool isError = false, bool question = false) : base(title, 480)
    {
        var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        if (isError) Body.Children.Add(new TextBlock { Text = "⚠ " + title, FontWeight = FontWeight.SemiBold, Foreground = Brushes.IndianRed });
        Body.Children.Add(new ScrollViewer { Content = text, MaxHeight = 480 });
        if (question)
        {
            AddButton("Yes", () => Close(true), isDefault: true, accent: true);
            AddButton("No", () => Close(false), isCancel: true);
        }
        else
        {
            AddButton("OK", () => Close(true), isDefault: true, accent: true);
        }
    }
}

/// <summary>Freie Eingabe (Ordnername, OTP-Code, Passwort …).</summary>
public sealed class InputDialog : DialogWindow
{
    private readonly TextBox _box;

    public InputDialog(string title, string message, string defaultValue, bool secret) : base(title)
    {
        Body.Children.Add(Text(message));
        _box = new TextBox { Text = defaultValue };
        if (secret) _box.PasswordChar = '•';
        Body.Children.Add(_box);
        AddButton("OK", () => Close(true), isDefault: true, accent: true);
        AddButton("Cancel", () => Close(false), isCancel: true);
        Opened += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public string Value => _box.Text ?? "";
}

public enum MasterKeyDialogMode { Unlock, Create, Change }

/// <summary>Entsperren, Ersteinrichtung und Ändern des Master-Passworts (wie unter Windows).</summary>
public sealed class MasterKeyDialog : DialogWindow
{
    private const int MinLength = 8;
    private readonly MasterKeyDialogMode _mode;
    private readonly TextBox _current = Secret();
    private readonly TextBox _new = Secret();
    private readonly TextBox _confirm = Secret();
    private readonly TextBlock _strength = new() { FontSize = 12, Opacity = 0.8 };
    private readonly CheckBox _remember = new() { Content = "Remember on this PC (unlock with your desktop login keyring, no password needed)" };

    private static TextBox Secret() => new() { PasswordChar = '•' };

    public MasterKeyDialog(MasterKeyDialogMode mode, string? error = null, bool deviceUnlockSupported = false)
        : base(mode == MasterKeyDialogMode.Change ? "Change master password" : "HostDeck", 440)
    {
        _mode = mode;
        var (heading, info, ok) = mode switch
        {
            MasterKeyDialogMode.Unlock => ("Unlock HostDeck", "Your connections and credentials are stored encrypted.", "Unlock"),
            MasterKeyDialogMode.Create => ("Set master password", "It protects all connections and passwords (AES-256). Without this password the data cannot be recovered.", "Create"),
            _ => ("Change master password", "The database is not re-encrypted – only its key is re-wrapped.", "Change"),
        };
        Body.Children.Add(Heading(heading));
        Body.Children.Add(Text(info, 0.8));
        if (mode == MasterKeyDialogMode.Change)
        {
            Body.Children.Add(Label("Current master password"));
            Body.Children.Add(_current);
        }
        Body.Children.Add(Label(mode == MasterKeyDialogMode.Change ? "New master password" : "Master password"));
        Body.Children.Add(_new);
        if (mode != MasterKeyDialogMode.Unlock)
        {
            Body.Children.Add(_strength);
            Body.Children.Add(Label("Repeat"));
            Body.Children.Add(_confirm);
            _new.TextChanged += (_, _) => UpdateStrength();
        }
        if (mode != MasterKeyDialogMode.Change && deviceUnlockSupported) Body.Children.Add(_remember);

        if (mode == MasterKeyDialogMode.Unlock)
        {
            var forgot = new Button { Content = "Forgot password?", Classes = { "link" }, HorizontalAlignment = HorizontalAlignment.Left };
            forgot.Click += (_, _) => OnForgot();
            Buttons.Children.Add(forgot);
        }
        AddButton(ok, OnOk, isDefault: true, accent: true);
        AddButton(mode == MasterKeyDialogMode.Create ? "Exit" : "Cancel", () => Close(false), isCancel: true);
        if (error is not null) ShowError(error);
        Opened += (_, _) => (mode == MasterKeyDialogMode.Change ? _current : _new).Focus();
    }

    public string CurrentPassword => _current.Text ?? "";
    public string Password => _new.Text ?? "";
    public bool Remember => _remember.IsChecked == true && _remember.Parent is not null;
    /// <summary>Benutzer hat „Passwort vergessen → neu beginnen“ bestätigt.</summary>
    public bool ResetRequested { get; private set; }

    private void UpdateStrength()
    {
        var pw = Password;
        var classes = new[] { pw.Any(char.IsLower), pw.Any(char.IsUpper), pw.Any(char.IsDigit), pw.Any(c => !char.IsLetterOrDigit(c)) }.Count(x => x);
        _strength.Text = pw.Length switch
        {
            0 => "",
            < MinLength => $"Too short (at least {MinLength} characters)",
            _ when pw.Length >= 16 || (pw.Length >= 12 && classes >= 3) => "Strong",
            _ when classes >= 3 => "Medium – longer is better (passphrase of several words)",
            _ => "Weak – use a longer password or mixed characters",
        };
    }

    private void OnOk()
    {
        if (_mode == MasterKeyDialogMode.Unlock)
        {
            if (Password.Length > 0) Close(true);
            return;
        }
        if (_mode == MasterKeyDialogMode.Change && CurrentPassword.Length == 0) { ShowError("Please enter the current password."); return; }
        if (Password.Length < MinLength) { ShowError($"The password must be at least {MinLength} characters long."); return; }
        if (Password != (_confirm.Text ?? "")) { ShowError("The passwords do not match."); return; }
        Close(true);
    }

    private void OnForgot()
    {
        var answer = new MessageDialog("Forgot password",
            "The master password cannot be recovered – by design.\n\n" +
            "You can start over: the existing encrypted database is NOT deleted but " +
            "renamed (backup), and you set a new master password.\n\nStart over?", question: true).ShowModal(this);
        if (answer != true) return;
        ResetRequested = true;
        Close(false);
    }
}

/// <summary>Master-Passwort einer importierten Datei / Bibliothek / Sicherung.</summary>
public sealed class MasterPasswordDialog : DialogWindow
{
    private readonly TextBox _box = new() { PasswordChar = '•' };

    public MasterPasswordDialog(string? sourceName, bool previousAttemptFailed, int attempt, int maxAttempts) : base("Master password")
    {
        Body.Children.Add(Text($"“{sourceName ?? "Connection file"}” is protected with a master password."));
        Body.Children.Add(_box);
        AddButton("OK", () => { if (Password.Length > 0) Close(true); }, isDefault: true, accent: true);
        AddButton("Cancel", () => Close(false), isCancel: true);
        if (previousAttemptFailed) ShowError($"Wrong password – attempt {attempt} of {maxAttempts}.");
        Opened += (_, _) => _box.Focus();
    }

    public string Password => _box.Text ?? "";
}

/// <summary>Unbekannter oder geänderter SSH-Host-Key.</summary>
public sealed class HostKeyDialog : DialogWindow
{
    public HostDeck.Protocols.Ssh.HostKeyDecision Decision { get; private set; } = HostDeck.Protocols.Ssh.HostKeyDecision.Reject;

    public HostKeyDialog(HostDeck.Protocols.Ssh.HostKeyInfo info) : base("SSH host key", 560)
    {
        if (info.Changed)
            Body.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x40, 0xE8, 0x11, 0x23)), CornerRadius = new CornerRadius(4), Padding = new Thickness(10),
                Child = Text("WARNING: The host key has changed! This can mean the server was reinstalled – or a man-in-the-middle attack. Only continue if you know about the change."),
            });
        Body.Children.Add(Text(info.Changed
            ? "The server presents a different key than on the last connection."
            : "First connection to this server. Compare the fingerprint (e.g. with “ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub” on the server)."));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        void Row(int r, string label, string? value)
        {
            var l = new TextBlock { Text = label, Opacity = 0.8, Margin = new Thickness(0, 2, 12, 2) };
            var v = new SelectableTextBlock { Text = value ?? "", FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2) };
            Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
            grid.Children.Add(l); grid.Children.Add(v);
        }
        Row(0, "Host", $"{info.Host}:{info.Port}");
        Row(1, "Key type", info.KeyType);
        Row(2, "Fingerprint", info.Fingerprint);
        if (info.Changed) Row(3, "Previous", info.PreviousFingerprint);
        Body.Children.Add(grid);
        AddButton("Cancel", () => Close(false), isCancel: true);
        AddButton("Only this time", () => { Decision = HostDeck.Protocols.Ssh.HostKeyDecision.AcceptOnce; Close(true); });
        var save = AddButton(info.Changed ? "Save new key" : "Trust and save",
            () => { Decision = HostDeck.Protocols.Ssh.HostKeyDecision.AcceptAndSave; Close(true); }, isDefault: !info.Changed, accent: !info.Changed);
        if (info.Changed) save.Classes.Add("danger");
    }
}

/// <summary>Rückfrage beim Einfügen ins Terminal: ganzer Text, scroll- und bearbeitbar; eingefügt wird, was im Feld steht.</summary>
public sealed class PasteConfirmDialog : DialogWindow
{
    private readonly TextBox _editor;
    private readonly CheckBox _dontAsk = new() { Content = "Don't ask again for multi-line text" };

    public PasteConfirmDialog(string intro, string text, bool canSkip) : base("Paste into terminal", 640)
    {
        Body.Children.Add(new ScrollViewer { Content = Text(intro), MaxHeight = 150 });
        _editor = new TextBox
        {
            Text = text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("monospace"), Height = 260,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        Body.Children.Add(_editor);
        if (canSkip) Body.Children.Add(_dontAsk);
        AddButton("Paste", () => Close(true), accent: true);
        var cancel = AddButton("Cancel", () => Close(false), isCancel: true);
        // Fokus auf „Cancel“: Y/N wirken sofort; zum Bearbeiten ins Textfeld klicken (wie unter Windows)
        Opened += (_, _) => { _editor.CaretIndex = 0; cancel.Focus(); };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Y = einfügen, N = abbrechen (außerhalb des Textfelds); Strg+Enter = einfügen (überall).</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control) { Close(true); e.Handled = true; return; }
        if (_editor.IsKeyboardFocusWithin || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Y) { Close(true); e.Handled = true; }
        else if (e.Key == Key.N) { Close(false); e.Handled = true; }
    }

    public bool DontAskAgain => _dontAsk.IsChecked == true && _dontAsk.Parent is not null;
    public string EditedText => HostDeck.Presentation.Terminal.PastePolicy.FromDialog(_editor.Text ?? "");
}

/// <summary>Einfache Auswahl aus einer Liste (z. B. Login für mehrere markierte Einträge).</summary>
public sealed class ChoiceDialog : DialogWindow
{
    private readonly ListBox _options;

    public ChoiceDialog(string title, string message, IReadOnlyList<string> options, int selected) : base(title, 480)
    {
        Body.Children.Add(new ScrollViewer { Content = Text(message), MaxHeight = 280 });
        _options = new ListBox { ItemsSource = options, MaxHeight = 360, SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, options.Count - 1)) };
        _options.DoubleTapped += (_, _) => { if (_options.SelectedIndex >= 0) Close(true); };
        Body.Children.Add(_options);
        AddButton("OK", () => Close(true), isDefault: true, accent: true);
        AddButton("Cancel", () => Close(false), isCancel: true);
        Opened += (_, _) => _options.Focus();
    }

    public int SelectedIndex => _options.SelectedIndex;
}

/// <summary>Snippet anlegen/bearbeiten.</summary>
public sealed class SnippetDialog : DialogWindow
{
    private readonly HostDeck.Presentation.Snippets.Snippet _snippet;
    private readonly TextBox _name = new();
    private readonly TextBox _category = new();
    private readonly TextBox _command = new() { AcceptsReturn = true, Height = 120, FontFamily = new FontFamily("monospace") };
    private readonly CheckBox _execute = new() { Content = "Send Enter automatically (run immediately)" };
    private readonly CheckBox _share = new() { Content = "Share with the team – saved in the library right away, visible to everyone using it" };

    public bool Shared { get; private set; }

    public SnippetDialog(HostDeck.Presentation.Snippets.Snippet snippet, bool teamAvailable) : base("Snippet", 560)
    {
        _snippet = snippet;
        Body.Children.Add(Label("Name"));
        Body.Children.Add(_name);
        Body.Children.Add(Label("Category (optional)"));
        Body.Children.Add(_category);
        Body.Children.Add(Label("Command – may span multiple lines, placeholders {{Name}} are asked for when run"));
        Body.Children.Add(_command);
        Body.Children.Add(_execute);
        if (teamAvailable) Body.Children.Add(_share);
        _name.Text = snippet.Name;
        _category.Text = snippet.Category;
        _command.Text = snippet.Command.Replace("\r", "\n");
        _execute.IsChecked = snippet.Execute;
        _share.IsChecked = snippet.IsTeam;
        AddButton("Save", OnOk, accent: true);
        AddButton("Cancel", () => Close(false), isCancel: true);
        Opened += (_, _) => _name.Focus();
    }

    private void OnOk()
    {
        if (string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_command.Text)) return;
        _snippet.Name = _name.Text.Trim();
        _snippet.Category = (_category.Text ?? "").Trim();
        _snippet.Command = _command.Text.Replace("\r\n", "\n").TrimEnd('\n');
        _snippet.Execute = _execute.IsChecked == true;
        Shared = _share.IsChecked == true && _share.Parent is not null;
        Close(true);
    }
}

/// <summary>Zertifikat eines RDP-Servers bestätigen (Antwort für FreeRDP: Y dauerhaft, T einmalig, N ablehnen).</summary>
public sealed class RdpCertificateDialog : DialogWindow
{
    public char Answer { get; private set; } = 'N';

    public RdpCertificateDialog(string host, HostDeck.Protocols.Rdp.FreeRdpCertificatePrompt prompt) : base("RDP server certificate", 620)
    {
        if (prompt.Changed)
            Body.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x40, 0xE8, 0x11, 0x23)), CornerRadius = new CornerRadius(4), Padding = new Thickness(10),
                Child = Text("WARNING: The certificate of this server has changed or does not match its name. This can mean the server was reinstalled – or a man-in-the-middle attack. Only continue if you know about the change."),
            });
        Body.Children.Add(Text($"The certificate of {host} could not be verified. Compare the fingerprint with the one shown on the server before trusting it."));
        Body.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            Content = new SelectableTextBlock { Text = prompt.Details, FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap },
        });
        AddButton("Cancel", () => { Answer = 'N'; Close(false); }, isCancel: true);
        AddButton("Only this time", () => { Answer = 'T'; Close(true); });
        var trust = AddButton("Trust and remember", () => { Answer = 'Y'; Close(true); }, isDefault: !prompt.Changed, accent: !prompt.Changed);
        if (prompt.Changed) trust.Classes.Add("danger");
    }
}
