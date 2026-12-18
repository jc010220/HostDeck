using System.Runtime.InteropServices;
using HostDeck.App.Rdp;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Tests.Rdp;

/// <summary>
/// Laufwerksliste des echten Windows-RDP-Controls (mstscax.dll): Die Schnittstellen sind reine IUnknown-Schnittstellen.
/// Bis 1.2.11 wurden sie per Name (IDispatch) angesprochen ⇒ „COM target does not implement IDispatch“ und die
/// Verbindung startete nicht. Läuft nur unter Windows (CI: windows-latest), sonst übersprungen.
/// </summary>
public sealed class RdpDriveInteropTests
{
    private readonly ITestOutputHelper _output;
    public RdpDriveInteropTests(ITestOutputHelper output) => _output = output;

    /// <summary>Im STA-Thread ausführen (das Control ist apartment-threaded, die Schnittstellen haben keinen Proxy).</summary>
    private static T OnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() => { try { result = action(); } catch (Exception ex) { error = ex; } });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("RDP control test failed: " + error.Message, error);
        return result;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (int Version, object Ocx)? CreateControl()
    {
        foreach (var (version, clsid) in RdpClsid.Candidates)
        {
            try
            {
                if (Type.GetTypeFromCLSID(new Guid(clsid), throwOnError: false) is { } type && Activator.CreateInstance(type) is { } ocx)
                    return (version, ocx);
            }
            catch (COMException) { } // nicht registriert
        }
        return null;
    }

    [Fact]
    public void The_drive_collection_of_the_real_rdp_control_can_be_read_and_set()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only (mstscax.dll).");
        if (OperatingSystem.IsWindows()) CheckOnWindows();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void CheckOnWindows()
    {
        var result = OnSta(() =>
        {
            if (CreateControl() is not { } control) return null;
            try
            {
                var all = RdpDriveSelection.Apply(control.Ocx, _ => null);           // nur lesen
                var none = RdpDriveSelection.Apply(control.Ocx, _ => false);         // nichts freigeben
                var first = RdpDriveSelection.Apply(control.Ocx, name => RdpPlan.CleanDriveName(name) == all.FirstOrDefault().Name);
                // Ursache des Fehlers bis 1.2.11: Late Binding per Name auf der Laufwerksliste
                var collection = ((IMsRdpClientNonScriptable5)control.Ocx).GetDriveCollection();
                string? lateBinding = null;
                try { Dispatch.Get(collection, "DriveCount"); } catch (Exception ex) { lateBinding = ex.Message; }
                return new { control.Version, All = all, None = none, First = first, LateBinding = lateBinding };
            }
            finally { Marshal.FinalReleaseComObject(control.Ocx); }
        });
        Assert.SkipWhen(result is null, "No RDP ActiveX control registered.");

        _output.WriteLine($"Client version {result!.Version}, drives: {string.Join(", ", result.All.Select(d => $"{d.Name}={d.Shared}"))}");
        _output.WriteLine($"Late binding: {result.LateBinding ?? "worked"}");
        Assert.NotNull(result.LateBinding);                                         // per Name geht es nicht (alter Fehler)
        Assert.NotEmpty(result.All);                                                // Windows hat immer mindestens C:
        Assert.All(result.All, d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
        // Jeder gemeldete Name ergibt den richtigen Buchstaben (Format des Controls, z. B. „C:“ oder „Windows (C:)“)
        var names = string.Join(" | ", result.All.Select(d => d.Name));
        var letters = result.All.Select(d => RdpPlan.DriveLetterOf(d.Name)).ToList();
        Assert.True(letters.All(l => l is not null), $"Unrecognized drive name(s): {names}");
        var real = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        Assert.True(letters.All(l => real.Contains(l!.Value)), $"Names {names} vs. drives {string.Join(" ", real)}");
        Assert.Contains('C', letters.Select(l => l!.Value));
        Assert.All(result.None, d => Assert.False(d.Shared));
        Assert.True(result.First[0].Shared);
        Assert.All(result.First.Skip(1), d => Assert.False(d.Shared));
    }
}
