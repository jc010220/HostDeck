namespace HostDeck.App.Rdp;

/// <summary>
/// Einzelne Laufwerke freigeben (Local/Custom) über die Laufwerksliste des RDP-Controls – wie mRemoteNG
/// (RdpProtocol.SetDriveRedirection). Typisiert über <see cref="IMsRdpDriveCollection"/>/<see cref="IMsRdpDrive"/>;
/// die Datei ist auch im Testprojekt eingebunden und wird dort unter Windows gegen das echte Control geprüft.
/// </summary>
internal static class RdpDriveSelection
{
    /// <param name="ocx">Das RDP-ActiveX (muss IMsRdpClientNonScriptable5 unterstützen).</param>
    /// <param name="decide">Je Laufwerksname (z. B. „C:“ oder „Data (D:)“): freigeben, nicht freigeben oder unverändert (null).</param>
    /// <returns>Alle Laufwerke mit dem danach vom Control gemeldeten Zustand.</returns>
    public static IReadOnlyList<(string Name, bool Shared)> Apply(object ocx, Func<string, bool?> decide)
    {
        var drives = ((IMsRdpClientNonScriptable5)ocx).GetDriveCollection();
        var count = drives.GetDriveCount();
        var result = new List<(string, bool)>((int)Math.Min(count, 64));
        for (uint i = 0; i < count; i++)
        {
            var drive = drives.GetDriveByIndex(i);
            var name = drive.GetName() ?? "";
            if (decide(name) is { } share) drive.SetRedirectionState(share);
            result.Add((HostDeck.Protocols.Rdp.RdpPlan.CleanDriveName(name), drive.GetRedirectionState()));
        }
        return result;
    }
}
