using HostDeck.Core.Model;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Tests.Security;

/// <summary>HD-06: Eine eingeschränkte Laufwerksfreigabe (einzelne Windows-Buchstaben) darf unter Linux nicht den ganzen Benutzerordner freigeben.</summary>
public sealed class M1FreeRdpDriveTests
{
    private static readonly FreeRdpOptions Options = new() { HomeDirectory = "/home/synthetic-user" };

    private static RdpPlan Plan(RdpDiskDrives drives, string custom = "")
    {
        var c = new ConnectionNode("ts01") { Hostname = "192.0.2.5" };
        c.Settings.Protocol = ProtocolKind.Rdp;
        c.Settings.Rdp.RedirectDiskDrives = drives;
        c.Settings.Rdp.RedirectDiskDrivesCustom = custom;
        var tree = new ConnectionTree();
        tree.Root.Add(c);
        return RdpPlanBuilder.Build(c, tree.Vault);
    }

    [Theory]
    [InlineData("C")]
    [InlineData("D;E")]
    public void HD06_custom_drive_letters_never_share_the_home_directory(string letters)
    {
        var plan = Plan(RdpDiskDrives.Custom, letters);
        Assert.NotEmpty(plan.RedirectDriveLetters);
        var args = FreeRdpArguments.Build(plan, Options);
        Assert.DoesNotContain(args, a => a.StartsWith("/drive", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("/home/synthetic-user", StringComparison.Ordinal));
        Assert.NotNull(FreeRdpArguments.DriveNotice(plan));
    }

    [Fact]
    public void HD06_no_redirection_shares_nothing()
    {
        var plan = Plan(RdpDiskDrives.None);
        Assert.DoesNotContain(FreeRdpArguments.Build(plan, Options), a => a.StartsWith("/drive", StringComparison.Ordinal));
        Assert.Null(FreeRdpArguments.DriveNotice(plan));
    }

    [Theory]
    [InlineData(RdpDiskDrives.Local)]
    [InlineData(RdpDiskDrives.All)]
    public void HD06_explicit_all_drives_maps_to_the_home_directory_only(RdpDiskDrives drives)
    {
        var args = FreeRdpArguments.Build(Plan(drives), Options);
        Assert.Equal(["/drive:home,/home/synthetic-user"], args.Where(a => a.StartsWith("/drive", StringComparison.Ordinal)));
    }
}
