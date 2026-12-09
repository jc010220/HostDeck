using System.Diagnostics;

namespace HostDeck.Linux.Services;

/// <summary>Öffnen von Ordnern und Links über die Desktop-Umgebung (xdg-open). Argumente nie über eine Shell.</summary>
public static class DesktopIntegration
{
    public static void OpenFolder(string folder) => XdgOpen(folder);

    /// <summary>Eigene Datei (z. B. Sitzungsprotokoll) mit der Standardanwendung öffnen – nur vorhandene, absolute Pfade.</summary>
    public static void OpenFile(string path)
    {
        if (Path.IsPathFullyQualified(path) && File.Exists(path)) XdgOpen(path);
    }

    /// <summary>Nur http/https – nie file:, javascript: oder fremde Schemata aus Terminal-/Server-Texten.</summary>
    public static bool OpenUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        XdgOpen(uri.AbsoluteUri);
        return true;
    }

    private static void XdgOpen(string target)
    {
        try
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(target);
            lock (FreeRdpProcess.StartGate) // nie während ein FreeRDP-Start die Passwort-Pipe vererbbar hat
            {
                using var process = Process.Start(start);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            HostDeck.Desktop.Log.Error("xdg-open", ex);
        }
    }
}
