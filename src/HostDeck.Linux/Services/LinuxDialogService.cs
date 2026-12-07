using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using HostDeck.Linux.Views;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;

namespace HostDeck.Linux.Services;

/// <summary>Synchrone Dialoge für die View-Models (Gegenstück zum WPF-DialogService).</summary>
public sealed class LinuxDialogService : IDialogService
{
    /// <summary>Aktives HostDeck-Fenster (Hauptfenster oder abgelöstes Fenster) als Besitzer.</summary>
    public static Window? Owner
    {
        get
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return null;
            return desktop.Windows.LastOrDefault(w => w.IsActive && w.IsVisible) ?? (desktop.MainWindow is { IsVisible: true } main ? main : null);
        }
    }

    /// <summary>Asynchrone Avalonia-API synchron abwarten, ohne die Oberfläche einzufrieren (verschachtelter Frame).</summary>
    public static T Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }

    /// <summary>„mRemoteNG (*.xml)|*.xml|All files (*.*)|*.*“ (WPF-Format) ⇒ Avalonia-Dateitypen.</summary>
    internal static List<FilePickerFileType> ParseFilter(string filter)
    {
        var parts = filter.Split('|');
        var result = new List<FilePickerFileType>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p == "*.*" ? "*" : p).ToList();
            result.Add(new FilePickerFileType(parts[i]) { Patterns = patterns });
        }
        return result;
    }

    private static IStorageProvider? Storage => (Owner ?? FallbackTopLevel())?.StorageProvider;

    private static TopLevel? FallbackTopLevel() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault();

    public string? OpenFile(string title, string filter)
    {
        if (Storage is not { } storage) return null;
        var files = Wait(storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = ParseFilter(filter) }));
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public static IReadOnlyList<string> OpenFiles(string title)
    {
        if (Storage is not { } storage) return [];
        var files = Wait(storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true }));
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public string? SaveFile(string title, string filter, string defaultFileName)
    {
        if (Storage is not { } storage) return null;
        var types = ParseFilter(filter);
        var file = Wait(storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = defaultFileName, FileTypeChoices = types, ShowOverwritePrompt = true,
            DefaultExtension = types.FirstOrDefault()?.Patterns?.FirstOrDefault()?.TrimStart('*', '.'),
        }));
        return file?.TryGetLocalPath();
    }

    public string? PickFolder(string title)
    {
        if (Storage is not { } storage) return null;
        var folders = Wait(storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false }));
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public string? AskMasterPassword(string? sourceName, bool previousAttemptFailed, int attempt, int maxAttempts)
    {
        var dialog = new MasterPasswordDialog(sourceName, previousAttemptFailed, attempt, maxAttempts);
        return dialog.ShowModal(Owner) == true ? dialog.Password : null;
    }

    public void ShowInfo(string title, string message) => new MessageDialog(title, message).ShowModal(Owner);
    public void ShowError(string title, string message) => new MessageDialog(title, message, isError: true).ShowModal(Owner);
    public bool Confirm(string title, string message) => new MessageDialog(title, message, question: true).ShowModal(Owner) == true;

    public (string Current, string New)? AskChangeMasterPassword()
    {
        var dialog = new MasterKeyDialog(MasterKeyDialogMode.Change);
        return dialog.ShowModal(Owner) == true ? (dialog.CurrentPassword, dialog.Password) : null;
    }

    public HostKeyDecision AskHostKey(HostKeyInfo info)
    {
        var dialog = new HostKeyDialog(info);
        return dialog.ShowModal(Owner) == true ? dialog.Decision : HostKeyDecision.Reject;
    }

    public string? Prompt(string title, string message, string defaultValue = "", bool secret = false)
    {
        var dialog = new InputDialog(title, message, defaultValue, secret);
        return dialog.ShowModal(Owner) == true ? dialog.Value : null;
    }

    public int? Choose(string title, string message, IReadOnlyList<string> options, int selected = 0)
    {
        var dialog = new ChoiceDialog(title, message, options, selected);
        return dialog.ShowModal(Owner) == true && dialog.SelectedIndex >= 0 ? dialog.SelectedIndex : null;
    }

    public bool EditConnection(ConnectionEditorViewModel editor) => new ConnectionEditorWindow(editor).ShowModal(Owner) == true;
    public bool EditSettings(SettingsViewModel settings) => new SettingsWindow(settings).ShowModal(Owner) == true;
    public void ManageVault(CredentialVaultViewModel vault) => new VaultWindow(vault).ShowModal(Owner);
}

public sealed class ThemeService : IThemeService
{
    public void Apply(AppTheme theme)
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default, // folgt dem Desktop (GNOME: helles/dunkles Erscheinungsbild)
        };
    }

    /// <summary>Tatsächlich verwendetes Schema (bei „System“ das des Desktops).</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
}
