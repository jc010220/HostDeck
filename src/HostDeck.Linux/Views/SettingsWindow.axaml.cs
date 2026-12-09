using Avalonia.Interactivity;
using Avalonia.Threading;
using HostDeck.Linux.Services;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

public partial class SettingsWindow : ModalWindow
{
    private SettingsViewModel Vm => (SettingsViewModel)DataContext!;

    public SettingsWindow() : this(null!) { }

    public SettingsWindow(SettingsViewModel vm)
    {
        DataContext = vm;
        if (vm is not null) vm.PickLibraryFile = PickLibraryFile;
        InitializeComponent();
    }

    /// <summary>Direkt einen Bereich öffnen (z. B. „Libraries“).</summary>
    public void ShowSection(string header)
    {
        foreach (var item in Sections.Items.OfType<Avalonia.Controls.TabItem>())
            if (item.Header as string == header) { Sections.SelectedItem = item; break; }
    }

    private string? PickLibraryFile(string current) =>
        new LinuxDialogService().OpenFile("Choose library file (.xml)", "mRemoteNG connection file (*.xml)|*.xml|All files|*.*");

    private void OnTeamBackupNow(object? sender, RoutedEventArgs e)
    {
        if (Vm.TeamFile is not { } file) return;
        try
        {
            HostDeck.Presentation.Team.TeamBackup.RunIfDue(file, DateTime.Now, force: true);
            Vm.RefreshTeamBackupSummary();
            new MessageDialog("Library backups", $"Library backed up.\n\n{Vm.TeamBackupSummary}").ShowModal(this);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HostDeck.Presentation.Team.TeamFileLockedException)
        {
            new MessageDialog("Team backups", $"Team backup failed: {ex.Message}", isError: true).ShowModal(this);
        }
    }

    private void OnOpenTeamBackupFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm.TeamFile is not { } file) return;
        try
        {
            var folder = HostDeck.Presentation.Team.TeamBackup.FolderFor(file);
            Directory.CreateDirectory(folder);
            DesktopIntegration.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            new MessageDialog("Team backups", ex.Message, isError: true).ShowModal(this);
        }
    }

    private void OnCheckForUpdates(object? sender, RoutedEventArgs e) => Vm.CheckForUpdates?.Invoke();

    private void OnBrowseBackupFolder(object? sender, RoutedEventArgs e)
    {
        if (new LinuxDialogService().PickFolder("Folder for automatic backups") is { } folder) Vm.BackupFolder = folder;
    }

    private void OnBrowseSessionLogFolder(object? sender, RoutedEventArgs e)
    {
        if (new LinuxDialogService().PickFolder("Folder for session logs") is { } folder) Vm.SessionLogFolder = folder;
    }

    private void OnOpenSessionLogFolder(object? sender, RoutedEventArgs e)
    {
        var folder = Vm.EffectiveSessionLogFolder;
        try
        {
            HostDeck.Core.Platform.AppPaths.EnsurePrivateDirectory(folder);
            DesktopIntegration.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            new MessageDialog("Session logs", ex.Message, isError: true).ShowModal(this);
        }
    }

    private void OnOpenBackupFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm.Backups?.Folder is not { } folder) return;
        try
        {
            HostDeck.Core.Platform.AppPaths.EnsurePrivateDirectory(folder);
            DesktopIntegration.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            new MessageDialog("Backups", ex.Message, isError: true).ShowModal(this);
        }
    }

    private void OnRestoreBackup(object? sender, RoutedEventArgs e)
    {
        if (Vm.Backups is null || Vm.RestoreBackup is null) return;
        var picker = new RestoreBackupWindow(Vm.Backups.AllBackups());
        if (picker.ShowModal(this) != true || picker.SelectedFile is not { } file) return;
        var restore = Vm.RestoreBackup;
        Close(false); // Einstellungen schließen, dann wiederherstellen (startet HostDeck neu)
        Dispatcher.UIThread.Post(() => restore(file));
    }

    private void OnBackupNow(object? sender, RoutedEventArgs e)
    {
        if (Vm.Backups is null) return;
        try
        {
            var file = Vm.Backups.BackupNow();
            new MessageDialog("Personal backups", $"Backup created:\n{file}\n\n{Vm.Backups.Summary()}").ShowModal(this);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            new MessageDialog("Backups", $"Backup failed: {ex.Message}", isError: true).ShowModal(this);
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        Vm.UpdateToken = TokenBox.Text ?? "";
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
