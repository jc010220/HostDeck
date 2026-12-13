using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using HostDeck.Desktop;
using HostDeck.Linux.Views;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;

namespace HostDeck.Linux.Services;

/// <summary>
/// Persönliche Sicherung wiederherstellen (wie unter Windows): 1) in einer Kopie prüfen und Inhalt anzeigen,
/// 2) bestätigen, 3) aktuellen Stand als „HostDeck-Personal-BeforeRestore_…“ sichern, 4) Datenbank ersetzen, 5) neu starten.
/// </summary>
public sealed class BackupRestore(MainViewModel vm, StoreAdapter store, BackupService? backups, Action storeClosed)
{
    private const string Title = "Restore personal backup";

    public void Run(string backupFile)
    {
        var owner = LinuxDialogService.Owner;
        if (!File.Exists(backupFile) || !File.Exists(backupFile + ".key"))
        {
            new MessageDialog(Title, "The backup or its key file (.hdk.key) is missing.", isError: true).ShowModal(owner);
            return;
        }

        // HD-16: in einer Kopie neben der Datenbank prüfen – genau diese Kopie wird installiert
        string summary;
        RestoreStaging? staged = null;
        try
        {
            staged = RestoreStaging.Create(backupFile, EncryptedConnectionStore.DefaultPath);
            EncryptedConnectionStore? opened = null;
            for (var attempt = 1; opened is null && attempt <= 3; attempt++)
            {
                var dialog = new MasterPasswordDialog($"Backup {Path.GetFileName(backupFile)}", attempt > 1, attempt, 3);
                if (dialog.ShowModal(owner) != true) { staged.Dispose(); return; }
                try { opened = EncryptedConnectionStore.Open(staged.Database, dialog.Password); }
                catch (WrongMasterPasswordException) { }
            }
            if (opened is null)
            {
                staged.Dispose();
                new MessageDialog(Title, "The master password of this backup was entered incorrectly three times. Nothing was changed.").ShowModal(owner);
                return;
            }
            using (opened)
            {
                var tree = opened.Load();
                summary = $"{tree.Connections.Count()} connections in {tree.Folders.Count()} folders, {tree.Vault.Count} vault entries";
            }
            staged.Seal();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            staged?.Dispose();
            Log.Error("Check backup", ex);
            new MessageDialog(Title, $"This backup cannot be opened: {ex.Message}\n\nNothing was changed.", isError: true).ShowModal(owner);
            return;
        }

        using var stagedCopy = staged;
        if (new MessageDialog(Title,
                $"Restore this personal backup?\n\n{Path.GetFileName(backupFile)}  ({File.GetLastWriteTime(backupFile):g})\nContains {summary}.\n\n" +
                "The current state is saved as a backup first. HostDeck then restarts – unlock it with the master password that was valid at backup time. " +
                "The team library is not affected; it is synchronized again after the restart.", question: true).ShowModal(owner) != true)
            return;

        string safety;
        try
        {
            vm.Shutdown();
            var folder = backups?.Folder ?? Path.Combine(Path.GetDirectoryName(EncryptedConnectionStore.DefaultPath)!, "backups");
            safety = store.BackupTo(Path.Combine(folder, $"HostDeck-Personal-BeforeRestore_{DateTime.Now:yyyyMMdd-HHmmss}.hdk"));
            Log.Info($"Restore: current state saved as {safety}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Backup before restore", ex);
            new MessageDialog(Title, $"The current state could not be backed up ({ex.Message}). Nothing was changed.", isError: true).ShowModal(owner);
            return;
        }

        var target = EncryptedConnectionStore.DefaultPath;
        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        try
        {
            backups?.Dispose();
            store.Dispose();
            storeClosed();
            RestoreTransaction.Commit(stagedCopy, target); // HD-16: bei Fehler liegt der alte Stand wieder an seinem Platz
            Log.Info($"Restore: {Path.GetFileName(backupFile)} restored");
            HostDeck.Presentation.Services.SecurityEvents.Record(HostDeck.Presentation.Services.SecurityEventKind.BackupRestored, $"file={Path.GetFileName(backupFile)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("Restore backup", ex);
            new MessageDialog(Title, $"Restoring failed: {ex.Message}\n\nThe previous database was put back. A copy of it is also saved here:\n{safety}\n\nHostDeck will now restart.", isError: true).ShowModal(owner);
        }

        // Neu starten: Einzelinstanz-Sperre wird mit dem Beenden frei – die neue Instanz wartet kurz darauf
        if (Environment.ProcessPath is { } exe)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.Environment["HOSTDECK_WAIT_FOR_INSTANCE"] = "1";
            lock (FreeRdpProcess.StartGate) Process.Start(start)?.Dispose();
        }
        lifetime?.Shutdown();
    }
}
