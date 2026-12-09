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

        string summary;
        var temp = Directory.CreateTempSubdirectory("hostdeck-restore-").FullName;
        try
        {
            var probe = Path.Combine(temp, "probe.hdk");
            File.Copy(backupFile, probe);
            File.Copy(backupFile + ".key", probe + ".key");
            EncryptedConnectionStore? opened = null;
            for (var attempt = 1; opened is null && attempt <= 3; attempt++)
            {
                var dialog = new MasterPasswordDialog($"Backup {Path.GetFileName(backupFile)}", attempt > 1, attempt, 3);
                if (dialog.ShowModal(owner) != true) return;
                try { opened = EncryptedConnectionStore.Open(probe, dialog.Password); }
                catch (WrongMasterPasswordException) { }
            }
            if (opened is null)
            {
                new MessageDialog(Title, "The master password of this backup was entered incorrectly three times. Nothing was changed.").ShowModal(owner);
                return;
            }
            using (opened)
            {
                var tree = opened.Load();
                summary = $"{tree.Connections.Count()} connections in {tree.Folders.Count()} folders, {tree.Vault.Count} vault entries";
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Error("Check backup", ex);
            new MessageDialog(Title, $"This backup cannot be opened: {ex.Message}\n\nNothing was changed.", isError: true).ShowModal(owner);
            return;
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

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
            foreach (var leftover in new[] { target + "-wal", target + "-shm" })
                if (File.Exists(leftover)) File.Delete(leftover);
            File.Copy(backupFile, target, overwrite: true);
            File.Copy(backupFile + ".key", target + ".key", overwrite: true);
            Log.Info($"Restore: {backupFile} restored");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Restore backup", ex);
            new MessageDialog(Title, $"Restoring failed: {ex.Message}\n\nYour previous state is saved here:\n{safety}\n\nHostDeck will now close.", isError: true).ShowModal(owner);
            lifetime?.Shutdown();
            return;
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
