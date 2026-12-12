using HostDeck.Protocols.Ssh;

namespace HostDeck.Presentation.Services;

/// <summary>
/// HD-07: Während HostDeck gesperrt ist, darf kein Dialog erscheinen oder bedient werden – auch nicht aus Hintergrundabläufen
/// (Host-Key-Abfrage einer gerade verbindenden Sitzung, Team-Synchronisierung, Update-Prüfung, Passwortabfragen). Solche
/// Rückfragen werden während der Sperre mit der sicheren Antwort beendet (ablehnen/abbrechen); reine Meldungen werden
/// zurückgehalten und nach dem Entsperren gezeigt. Inhalte von Meldungen werden nicht protokolliert.
/// </summary>
public sealed class LockAwareDialogService(IDialogService inner, Func<bool> isLocked) : IDialogService
{
    private readonly List<(bool Error, string Title, string Message)> _deferred = [];
    private readonly Lock _gate = new();

    /// <summary>Anzahl seit dem Start während der Sperre abgewiesener Rückfragen (Diagnose/Tests).</summary>
    public int SuppressedCount { get; private set; }

    private bool Suppress(string kind)
    {
        if (!isLocked()) return false;
        SuppressedCount++;
        AppLog.Info($"Dialog suppressed while locked: {kind}");
        return true;
    }

    /// <summary>Nach dem Entsperren: zurückgehaltene Meldungen zeigen (höchstens die letzten 10).</summary>
    public void FlushDeferred()
    {
        List<(bool Error, string Title, string Message)> pending;
        lock (_gate)
        {
            pending = _deferred.TakeLast(10).ToList();
            _deferred.Clear();
        }
        foreach (var (error, title, message) in pending)
        {
            if (error) inner.ShowError(title, message);
            else inner.ShowInfo(title, message);
        }
    }

    private void Defer(bool error, string title, string message)
    {
        lock (_gate) _deferred.Add((error, title, message));
        Suppress(error ? "error message (deferred)" : "message (deferred)");
    }

    public string? OpenFile(string title, string filter) => Suppress("open file") ? null : inner.OpenFile(title, filter);
    public string? SaveFile(string title, string filter, string defaultFileName) => Suppress("save file") ? null : inner.SaveFile(title, filter, defaultFileName);

    public string? AskMasterPassword(string? sourceName, bool previousAttemptFailed, int attempt, int maxAttempts) =>
        Suppress("password prompt") ? null : inner.AskMasterPassword(sourceName, previousAttemptFailed, attempt, maxAttempts);

    public void ShowInfo(string title, string message)
    {
        if (isLocked()) Defer(false, title, message);
        else inner.ShowInfo(title, message);
    }

    public void ShowError(string title, string message)
    {
        if (isLocked()) Defer(true, title, message);
        else inner.ShowError(title, message);
    }

    public bool Confirm(string title, string message) => !Suppress("confirmation") && inner.Confirm(title, message);
    public (string Current, string New)? AskChangeMasterPassword() => Suppress("change master password") ? null : inner.AskChangeMasterPassword();
    public HostKeyDecision AskHostKey(HostKeyInfo info) => Suppress("host key") ? HostKeyDecision.Reject : inner.AskHostKey(info);

    public string? Prompt(string title, string message, string defaultValue = "", bool secret = false) =>
        Suppress("prompt") ? null : inner.Prompt(title, message, defaultValue, secret);

    public int? Choose(string title, string message, IReadOnlyList<string> options, int selected = 0) =>
        Suppress("choice") ? null : inner.Choose(title, message, options, selected);

    public string? PickFolder(string title) => Suppress("pick folder") ? null : inner.PickFolder(title);
    public bool EditConnection(ViewModels.ConnectionEditorViewModel editor) => !Suppress("edit connection") && inner.EditConnection(editor);
    public bool EditSettings(ViewModels.SettingsViewModel settings) => !Suppress("settings") && inner.EditSettings(settings);

    public void ManageVault(ViewModels.CredentialVaultViewModel vault)
    {
        if (!Suppress("vault")) inner.ManageVault(vault);
    }
}

/// <summary>Sperrzustand für Ansichten ohne Zugriff auf das ViewModel (z. B. Passwort-/Zertifikatsabfrage der Linux-RDP-Ansicht).</summary>
public static class AppLockState
{
    private static volatile bool _isLocked;
    public static bool IsLocked { get => _isLocked; set => _isLocked = value; }
}
