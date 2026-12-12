using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Presentation.ViewModels;

/// <summary>
/// RDP-Session eines Tabs. Das ActiveX-Control lebt in der Windows-View; dieses ViewModel liefert den
/// geprüften <see cref="RdpPlan"/> und nimmt Zustandsmeldungen der View entgegen.
/// </summary>
public sealed partial class RdpSessionViewModel(SessionTabViewModel tab) : ObservableObject
{
    public SessionTabViewModel Tab { get; } = tab;

    /// <summary>Letzte Fehlermeldung (für die Anzeige im Tab).</summary>
    [ObservableProperty] private string? _message;

    /// <summary>Die View soll (neu) verbinden.</summary>
    public event EventHandler? ConnectRequested;
    /// <summary>Die View soll trennen.</summary>
    public event EventHandler? DisconnectRequested;
    /// <summary>Die View soll den laufenden Verbindungsaufbau abbrechen.</summary>
    public event EventHandler? CancelRequested;

    public void CancelConnect()
    {
        if (Tab.State != SessionState.Connecting) return;
        CancelRequested?.Invoke(this, EventArgs.Empty);
        Tab.State = SessionState.Disconnected;
        Message = "Connecting cancelled.";
    }

    /// <summary>Die View soll in den Vollbildmodus wechseln.</summary>
    public event EventHandler? FullScreenRequested;

    /// <exception cref="RdpPlanException">Unvollständige Verbindung (z. B. kein Hostname).</exception>
    /// <remarks>Wird vor jedem Verbindungsaufbau aufgerufen ⇒ Einstellungen/Zugangsdaten werden dabei neu aufgelöst (HD-02).</remarks>
    public RdpPlan CreatePlan(int dpiScalePercent)
    {
        if (Tab.PrepareConnect() is { } blocked) throw new RdpPlanException(blocked);
        return RdpPlanBuilder.Build(Tab.Connection, Tab.Settings, Tab.Credentials, dpiScalePercent);
    }

    [RelayCommand] private void Connect() => ConnectRequested?.Invoke(this, EventArgs.Empty);
    [RelayCommand] private void Disconnect() => DisconnectRequested?.Invoke(this, EventArgs.Empty);
    [RelayCommand] private void FullScreen() => FullScreenRequested?.Invoke(this, EventArgs.Empty);

    // ---- Rückmeldungen der View -----------------------------------------------------------------------

    public void ReportConnecting()
    {
        Tab.State = SessionState.Connecting;
        Message = $"Connecting to {Tab.Connection.Hostname} …";
    }

    public void ReportConnected()
    {
        Tab.State = SessionState.Connected;
        Message = null;
    }

    public void ReportDisconnected(int reason, string? description)
    {
        var normal = RdpPlanBuilder.IsNormalDisconnect(reason);
        Tab.State = normal ? SessionState.Disconnected : SessionState.Failed;
        Message = normal ? "Connection closed." : $"Disconnected: {description ?? $"Code 0x{reason:X}"}";
        // 2 = in der Sitzung abgemeldet/getrennt, 0xB08 = Abmeldung durch den Benutzer ⇒ Tab schließen (falls eingestellt).
        // 1 (lokal getrennt, z. B. beim Verschieben in ein anderes Fenster) und Serverabbrüche lassen den Tab offen.
        if (reason is 2 or 0xB08) Tab.ReportEndedNormally();
    }

    /// <summary>Tab wurde in ein anderes Fenster verschoben – die neue Ansicht verbindet neu.</summary>
    public void ReportMoved()
    {
        Tab.State = SessionState.Disconnected;
        Message = "Reconnecting in the new window …";
    }

    public void ReportError(string message)
    {
        Tab.State = SessionState.Failed;
        Message = message;
    }
}
