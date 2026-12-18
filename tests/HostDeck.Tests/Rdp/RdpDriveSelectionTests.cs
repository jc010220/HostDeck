using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Tests.Rdp;

/// <summary>
/// Laufwerksfreigabe wie in mstsc („Local devices and resources → Drives“) und wie mRemoteNG sie umsetzt:
/// „Local“ nur feste lokale Laufwerke, „All“ alle inkl. später angeschlossener, „Custom“ nur die genannten Buchstaben.
/// </summary>
public sealed class RdpDriveSelectionTests
{
    private static RdpPlan Plan(RdpDiskDrives drives, string? custom = null)
    {
        var tree = new ConnectionTree();
        var c = tree.Root.Add(new ConnectionNode("ts01") { Hostname = "192.0.2.5" });
        c.Settings.Protocol = ProtocolKind.Rdp;
        c.Settings.Rdp.RedirectDiskDrives = drives;
        c.Settings.Rdp.RedirectDiskDrivesCustom = custom;
        return RdpPlanBuilder.Build((ConnectionNode)c, tree.Vault);
    }

    private static object? RedirectDrivesProperty(RdpPlan plan) => plan.Properties.Single(p => p.Name == "RedirectDrives").Value;
    private static bool OnlyC(char letter) => letter == 'C';

    [Fact]
    public void Local_shares_only_fixed_drives_and_not_all_drives_at_once()
    {
        var plan = Plan(RdpDiskDrives.Local);
        Assert.Equal(false, RedirectDrivesProperty(plan));         // nicht pauschal alle (Netz/USB) – wie mRemoteNG
        Assert.False(plan.NonScriptable.RedirectDynamicDrives);
        Assert.Equal(RdpDiskDrives.Local, plan.DriveMode);
        Assert.True(plan.RedirectsDrive("C:", OnlyC));
        Assert.True(plan.RedirectsDrive("c:\\", OnlyC));
        Assert.False(plan.RedirectsDrive("Z:", OnlyC));           // z. B. Netzlaufwerk
        Assert.False(plan.RedirectsDrive("E:", OnlyC));           // z. B. USB-Stick
    }

    [Fact]
    public void All_shares_every_drive_including_drives_plugged_in_later()
    {
        var plan = Plan(RdpDiskDrives.All);
        Assert.Equal(true, RedirectDrivesProperty(plan));
        Assert.True(plan.NonScriptable.RedirectDynamicDrives);
        Assert.Null(plan.RedirectsDrive("C:", OnlyC));            // keine Einzelauswahl nötig
    }

    [Fact]
    public void Custom_shares_exactly_the_listed_letters()
    {
        var plan = Plan(RdpDiskDrives.Custom, "C,E");
        Assert.Equal(false, RedirectDrivesProperty(plan));
        Assert.False(plan.NonScriptable.RedirectDynamicDrives);
        Assert.True(plan.RedirectsDrive("C:", OnlyC));
        Assert.True(plan.RedirectsDrive("E:", OnlyC));            // auch wenn nicht fest – ausdrücklich gewählt
        Assert.False(plan.RedirectsDrive("D:", OnlyC));
        Assert.False(plan.RedirectsDrive("", OnlyC));
    }

    [Fact]
    public void None_shares_nothing()
    {
        var plan = Plan(RdpDiskDrives.None);
        Assert.Equal(false, RedirectDrivesProperty(plan));
        Assert.False(plan.NonScriptable.RedirectDynamicDrives);
        Assert.Null(plan.RedirectsDrive("C:", OnlyC));
        Assert.False(FreeRdpArguments.RequestsHomeDirectory(plan));
    }

    [Theory]
    [InlineData(RdpDiskDrives.Local, true)]
    [InlineData(RdpDiskDrives.All, true)]
    [InlineData(RdpDiskDrives.Custom, false)]
    [InlineData(RdpDiskDrives.None, false)]
    public void Linux_asks_to_share_the_home_folder_only_for_local_or_all(RdpDiskDrives drives, bool asks) =>
        Assert.Equal(asks, FreeRdpArguments.RequestsHomeDirectory(Plan(drives, "C")));

    [Fact]
    public void Selected_letters_round_trip_through_an_mremoteng_file()
    {
        var tree = new ConnectionTree();
        var c = tree.Root.Add(new ConnectionNode("ts01") { Hostname = "192.0.2.5" });
        c.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.Custom;
        c.Settings.Rdp.RedirectDiskDrivesCustom = "C,E";
        var xml = new ConfConsExporter(new() { ConfVersion = 2.8 }).Export(tree);
        Assert.Contains("RedirectDiskDrives=\"Custom\"", xml);
        Assert.Contains("RedirectDiskDrivesCustom=\"C,E\"", xml);
    }
}
