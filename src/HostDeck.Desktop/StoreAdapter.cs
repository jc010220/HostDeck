using HostDeck.Core.Model;
using HostDeck.Presentation.Services;
using HostDeck.Storage;

namespace HostDeck.Desktop;

/// <summary>Verbindet den verschlüsselten Store mit dem ViewModel (Gerätschlüssel: Windows DPAPI bzw. Linux Secret Service).</summary>
/// <remarks>
/// Thread-sicher: Host-Key-Abfragen kommen aus dem SSH-Verbindungsthread, Speichern aus dem UI-Thread –
/// eine SQLite-Verbindung darf aber nicht parallel benutzt werden.
/// </remarks>
public sealed class StoreAdapter(EncryptedConnectionStore store, IDeviceKeyProtector? deviceProtector) : IConnectionStore, IDisposable
{
    private readonly Lock _lock = new();

    public string Location => store.DatabasePath;
    public ConnectionTree Load() { lock (_lock) return store.Load(); }
    public void Save(ConnectionTree tree) { lock (_lock) store.Save(tree); }

    public int CountConnections() { lock (_lock) return store.CountConnections(); }
    public int CountCredentials() { lock (_lock) return store.CountCredentials(); }
    public void Rebuild(ConnectionTree tree) { lock (_lock) store.Rebuild(tree); }
    public string Backup(string targetDirectory) { lock (_lock) return store.Backup(targetDirectory); }
    public string BackupTo(string targetFile) { lock (_lock) return store.BackupTo(targetFile, overwrite: true); } // Dialog hat Überschreiben bestätigt
    public string? ReadDocument(string name) { lock (_lock) return store.ReadDocument(name); }
    public void WriteDocument(string name, string json) { lock (_lock) store.WriteDocument(name, json); }

    public string? Find(string host, int port, string keyType) { lock (_lock) return store.FindHostKey(host, port, keyType); }
    public void Remember(string host, int port, string keyType, string fingerprint) { lock (_lock) store.RememberHostKey(host, port, keyType, fingerprint); }
    public IReadOnlyDictionary<string, string> FindAll(string host, int port) { lock (_lock) return store.FindAllHostKeys(host, port); }

    public bool HasDeviceUnlock => store.HasDeviceUnlock;
    /// <summary>Nur mit Geräteschlüssel (Windows: DPAPI, Linux: Secret Service, falls verfügbar).</summary>
    public bool DeviceUnlockSupported => deviceProtector is not null;

    public void SetDeviceUnlock(bool enabled)
    {
        lock (_lock)
        {
            if (enabled) store.EnableDeviceUnlock(deviceProtector ?? throw new NotSupportedException("No device key store available."));
            else store.DisableDeviceUnlock();
        }
    }

    public bool VerifyMasterPassword(string password) { lock (_lock) return store.VerifyMasterPassword(password); }
    public bool CompactIfFragmented() { lock (_lock) return store.CompactIfFragmented(); }

    public void ChangeMasterPassword(string currentPassword, string newPassword)
    {
        try { lock (_lock) store.ChangeMasterPassword(currentPassword, newPassword); }
        catch (WrongMasterPasswordException) { throw new UnauthorizedAccessException(); }
    }

    public void Dispose() { lock (_lock) store.Dispose(); }
}
