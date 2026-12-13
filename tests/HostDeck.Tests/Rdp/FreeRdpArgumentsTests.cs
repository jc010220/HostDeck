using HostDeck.Core.Model;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Tests.Rdp;

public class FreeRdpArgumentsTests
{
    private static RdpPlan Plan(Action<ConnectionSettings>? configure = null, string host = "ts01.corp.local")
    {
        var tree = new ConnectionTree();
        var conn = tree.Root.Add(new ConnectionNode("ts01") { Hostname = host });
        conn.Settings.Protocol = ProtocolKind.Rdp;
        conn.Settings.Username = "admin";
        conn.Settings.Domain = "CORP";
        conn.Settings.Password = "Geheim!";
        configure?.Invoke(conn.Settings);
        return RdpPlanBuilder.Build(conn, tree.Vault);
    }

    private static readonly FreeRdpOptions Options = new() { ParentWindow = 0x2a00007, Width = 1600, Height = 900, HomeDirectory = "/home/u" };

    [Theory]
    [InlineData(RdpDiskDrives.All)]
    [InlineData(RdpDiskDrives.Local)]
    public void Sharing_home_requires_an_explicit_directory_from_the_session_dialog(RdpDiskDrives selection)
    {
        var plan = Plan(s => s.Rdp.RedirectDiskDrives = selection);
        Assert.True(FreeRdpArguments.RequestsHomeDirectory(plan));
        Assert.DoesNotContain(FreeRdpArguments.Build(plan, Options with { HomeDirectory = null }),
            arg => arg.StartsWith("/drive:", StringComparison.Ordinal));
        Assert.Contains("/drive:home,/home/u", FreeRdpArguments.Build(plan, Options));
    }

    [Fact]
    public void Secure_defaults()
    {
        var args = FreeRdpArguments.Build(Plan(), Options);
        Assert.Contains("/v:ts01.corp.local:3389", args);
        Assert.Contains("/u:admin", args);
        Assert.Contains("/d:CORP", args);
        Assert.Contains("/p:Geheim!", args);
        Assert.Contains("/parent-window:44040199", args);
        Assert.Contains("/size:1600x900", args);
        Assert.Contains("/dynamic-resolution", args);
        Assert.DoesNotContain(args, a => a.StartsWith("/cert:", StringComparison.Ordinal)); // nachfragen (Standard)
        Assert.DoesNotContain("-sec-nla", args);                                           // NLA erlaubt
        Assert.Contains("+clipboard", args);
        Assert.Contains("-grab-keyboard", args);
        Assert.DoesNotContain(args, a => a.StartsWith("/drive:", StringComparison.Ordinal)); // nichts umleiten ohne Auftrag
    }

    [Fact]
    public void Password_never_appears_in_redacted_text()
    {
        var args = FreeRdpArguments.Build(Plan(s =>
        {
            s.Rdp.Gateway.Usage = RdGatewayUsage.Always;
            s.Rdp.Gateway.Hostname = "gw.corp.local";
            s.Rdp.Gateway.CredentialMode = RdGatewayCredentialMode.No;
            s.Rdp.Gateway.Username = "gwuser";
            s.Rdp.Gateway.Password = "GwSecret";
        }), Options);
        var redacted = FreeRdpArguments.Redact(args);
        Assert.DoesNotContain("Geheim!", redacted);
        Assert.DoesNotContain("GwSecret", redacted);
        Assert.Contains("/gateway:g:gw.corp.local,u:gwuser,p:GwSecret,usage-method:direct", args);
    }

    [Fact]
    public void Gateway_with_connection_credentials()
    {
        var args = FreeRdpArguments.Build(Plan(s =>
        {
            s.Rdp.Gateway.Usage = RdGatewayUsage.Detect;
            s.Rdp.Gateway.Hostname = "gw";
            s.Rdp.Gateway.CredentialMode = RdGatewayCredentialMode.Yes;
        }), Options);
        Assert.Contains("/gateway:g:gw,u:admin,d:CORP,p:Geheim!,usage-method:detect", args);
    }

    [Theory]
    [InlineData(RdpAuthenticationLevel.NoAuth, "/cert:ignore")]
    [InlineData(RdpAuthenticationLevel.AuthRequired, "/cert:deny")]
    public void Certificate_level(RdpAuthenticationLevel level, string expected) =>
        Assert.Contains(expected, FreeRdpArguments.Build(Plan(s => s.Rdp.AuthenticationLevel = level), Options));

    [Fact]
    public void Options_map_to_freerdp_switches()
    {
        var args = FreeRdpArguments.Build(Plan(s =>
        {
            s.Rdp.UseCredSsp = false;
            s.Rdp.UseRestrictedAdmin = true;
            s.Rdp.UseConsoleSession = true;
            s.Rdp.RedirectClipboard = false;
            s.Rdp.RedirectDiskDrives = RdpDiskDrives.Local;
            s.Rdp.RedirectPrinters = true;
            s.Rdp.RedirectKeys = true;
            s.Rdp.RedirectSound = RdpSoundRedirection.DoNotPlay;
            s.Rdp.ColorDepth = RdpColorDepth.Colors16Bit;
            s.Port = 3390;
        }), Options);
        Assert.Contains("-sec-nla", args);
        Assert.Contains("/restricted-admin", args);
        Assert.Contains("/admin", args);
        Assert.Contains("-clipboard", args);
        Assert.Contains("/drive:home,/home/u", args);
        Assert.Contains("/printer", args);
        Assert.Contains("+grab-keyboard", args);
        Assert.Contains("/audio-mode:2", args);
        Assert.Contains("/bpp:16", args);
        Assert.Contains("/v:ts01.corp.local:3390", args);
    }

    [Fact]
    public void Fixed_resolution_and_smart_sizing()
    {
        var args = FreeRdpArguments.Build(Plan(s => { s.Rdp.ResolutionMode = RdpResolutionMode.Fixed; s.Rdp.DesktopWidth = 1024; s.Rdp.DesktopHeight = 768; }), Options);
        Assert.Contains("/size:1024x768", args);
        Assert.Contains("/smart-sizing", args);
        Assert.DoesNotContain("/dynamic-resolution", args);
    }

    [Fact]
    public void Ipv6_host_is_bracketed() =>
        Assert.Contains("/v:[fe80::1]:3389", FreeRdpArguments.Build(Plan(host: "fe80::1"), Options));

    [Fact]
    public void Line_breaks_in_values_cannot_inject_arguments() =>
        Assert.Throws<RdpPlanException>(() => FreeRdpArguments.Build(Plan(s => s.Password = "x\n/cert:ignore"), Options));

    [Fact]
    public void Serialized_one_argument_per_line()
    {
        var text = System.Text.Encoding.UTF8.GetString(FreeRdpArguments.Serialize(["/v:a:1", "/u:b c"]));
        Assert.Equal("/v:a:1\n/u:b c\n", text);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(11, true)]
    [InlineData(132, false)]
    [InlineData(141, false)]
    public void Exit_codes(int code, bool normal)
    {
        Assert.Equal(normal, FreeRdpExit.IsNormal(code));
        Assert.False(string.IsNullOrWhiteSpace(FreeRdpExit.Describe(code)));
    }

    [Fact]
    public void Certificate_prompt_is_detected_with_details()
    {
        var parser = new FreeRdpOutputParser();
        Assert.Null(parser.Feed("[12:00:00:000] [1:2] [INFO][com.freerdp] - connecting\nCertificate details for ts01:3389 (RDP-Server):\n"));
        var prompt = parser.Feed("\tCommon Name: ts01\n\tSubject:     CN = ts01\n\tIssuer:      CN = ts01\n\tThumbprint:  aa:bb:cc\nThe above X.509 certificate could not be verified\nDo you trust the above certificate? (Y/T/N) ");
        Assert.NotNull(prompt);
        Assert.Contains("Thumbprint:  aa:bb:cc", prompt.Details);
        Assert.DoesNotContain("[INFO]", prompt.Details);
        Assert.False(prompt.Changed);
        var changed = parser.Feed("@@@ WARNING: REMOTE HOST IDENTIFICATION HAS CHANGED! @@@\nDo you trust the above certificate? (Y/T/N) ");
        Assert.True(changed!.Changed);
    }
}
