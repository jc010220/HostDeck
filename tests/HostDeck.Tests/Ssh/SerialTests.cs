using System.Runtime.InteropServices;
using System.Text;
using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.QuickConnect;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;

namespace HostDeck.Tests.Ssh;

public sealed class SerialConnectionTests
{
    [Fact]
    public void Serial_entries_survive_the_library_file_and_look_like_raw_to_mRemoteNG()
    {
        var tree = new ConnectionTree();
        var folder = tree.Root.Add(new FolderNode("Console"));
        var serial = folder.Add(new ConnectionNode("core-sw01 console") { Hostname = "COM3" });
        serial.Settings.Protocol = ProtocolKind.Serial;
        serial.Settings.Serial.BaudRate = 115200;
        serial.Settings.Serial.Parity = SerialParity.Even;
        serial.Settings.Serial.FlowControl = SerialFlowControl.XonXoff;
        folder.Add(new ConnectionNode("core-sw01") { Hostname = "10.0.0.2", Settings = { Protocol = ProtocolKind.Ssh2 } });

        var xml = new ConfConsExporter().Export(tree);
        Assert.Contains("Protocol=\"RAW\"", xml);                    // mRemoteNG kennt kein „Serial“
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(xml, "HostDeckSerial=")); // nur am seriellen Eintrag

        var back = new ConfConsImporter().Import(xml).Tree;
        var s = SettingsResolver.Resolve(back.FindByPath("Console/core-sw01 console")!);
        Assert.Equal(ProtocolKind.Serial, s.Protocol);
        Assert.Equal(115200, s.Serial.BaudRate);
        Assert.Equal(8, s.Serial.DataBits);
        Assert.Equal(SerialParity.Even, s.Serial.Parity);
        Assert.Equal(SerialStopBits.One, s.Serial.StopBits);
        Assert.Equal(SerialFlowControl.XonXoff, s.Serial.FlowControl);
        Assert.Equal(ProtocolKind.Ssh2, SettingsResolver.Resolve(back.FindByPath("Console/core-sw01")!).Protocol);
        Assert.DoesNotContain(back.FindByPath("Console/core-sw01 console")!.Extensions.Keys, k => k.Contains("HostDeckSerial"));
    }

    [Theory]
    [InlineData("COM3", "COM3", null)]
    [InlineData("com12 115200", "COM12", 115200)]
    [InlineData("serial COM1 9600", "COM1", 9600)]
    [InlineData("/dev/ttyUSB0 115200", "/dev/ttyUSB0", 115200)]
    [InlineData("serial /dev/ttyACM1", "/dev/ttyACM1", null)]
    public void Quick_connect_understands_com_ports(string input, string port, int? baud)
    {
        Assert.True(QuickConnectParser.TryParse(input, ProtocolKind.Ssh2, out var target));
        Assert.Equal(ProtocolKind.Serial, target!.Protocol);
        Assert.Equal(port, target.Host);
        Assert.Equal(baud, target.BaudRate);
        var node = target.ToConnection();
        Assert.Equal(baud, node.Settings.Serial.BaudRate);
        Assert.True(QuickConnectParser.TryParse(target.HistoryText, ProtocolKind.Ssh2, out var again));
        Assert.Equal(target with { }, again);
    }

    [Fact]
    public void Editor_saves_serial_settings_and_rejects_nonsense_speeds()
    {
        var node = new ConnectionNode("fw console") { Hostname = "COM4" };
        new FolderNode("root").Add(node);
        var editor = new ConnectionEditorViewModel(node, new CredentialVault());
        editor.Protocol = editor.ProtocolOptions.Single(o => o.Value == ProtocolKind.Serial);
        Assert.True(editor.IsSerial);
        Assert.False(editor.ShowPort);
        Assert.Equal("", editor.Port);                               // kein Port bei seriell

        editor.BaudRate = "fast";
        Assert.NotNull(editor.Apply());
        editor.BaudRate = "38400";
        editor.Parity = editor.ParityOptions.Single(o => o.Value == SerialParity.Odd);
        editor.StopBits = editor.StopBitsOptions.Single(o => o.Value == SerialStopBits.Two);
        Assert.Null(editor.Apply());
        Assert.Equal(ProtocolKind.Serial, node.Settings.Protocol);
        Assert.Equal(38400, node.Settings.Serial.BaudRate);
        Assert.Equal(SerialParity.Odd, node.Settings.Serial.Parity);
        Assert.Equal(SerialStopBits.Two, node.Settings.Serial.StopBits);
        Assert.Null(node.Settings.Serial.DataBits);                  // geerbt ⇒ 8
        Assert.Equal("38400 8O2", SettingsResolver.Resolve(node).Serial.Describe());
    }
}

public sealed class SessionLogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-log-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Printable_text_drops_colors_and_applies_backspace_and_carriage_return()
    {
        var p = new PrintableText();
        var lines = new List<string>();
        lines.AddRange(p.Feed("\u001b[1;32muser@host\u001b[0m:~$ lss\b \b"));
        lines.AddRange(p.Feed(" -l\r\n"));
        lines.AddRange(p.Feed("\u001b]0;title\u0007Progress 10%\rProgress 100%\r\n"));
        lines.AddRange(p.Feed("split \u001b["));                     // Sequenz über zwei Blöcke verteilt
        lines.AddRange(p.Feed("31mred\u001b[0m\n"));
        lines.AddRange(p.Feed("Switch#"));
        Assert.Equal(["user@host:~$ ls -l", "Progress 100%", "split red"], lines);
        Assert.Equal("Switch#", p.Pending);
    }

    [Fact]
    public void Log_file_gets_a_safe_name_header_lines_and_footer()
    {
        var log = SessionLog.TryOpen(_dir, "core/sw01: console", "COM3 9600 8N1", out var error);
        Assert.Null(error);
        Assert.NotNull(log);
        log!.Write("\u001b[90mOpening COM3\u001b[0m\r\nSwitch>enable\r\nSwitch#");
        log.Dispose();
        var file = Assert.Single(Directory.GetFiles(_dir));
        Assert.StartsWith("core_sw01_ console_", Path.GetFileName(file));
        var text = File.ReadAllLines(file);
        Assert.Contains("HostDeck session log: core/sw01: console (COM3 9600 8N1)", text[0]);
        Assert.Equal(["Opening COM3", "Switch>enable", "Switch#"], text[1..4]);
        Assert.StartsWith("=== ended", text[4]);
    }

    [Fact]
    public async Task Terminal_tabs_only_log_when_the_setting_is_on()
    {
        foreach (var enabled in new[] { false, true })
        {
            var folder = Path.Combine(_dir, enabled ? "on" : "off");
            var (vm, _, _, _) = Presentation.MainViewModelTests.Create();
            vm.Settings.SessionLogging = enabled;
            vm.Settings.SessionLogFolder = folder;
            // seriell auf einen Port, den es nicht gibt: Verbindung scheitert, die Statuszeilen landen im Protokoll
            vm.QuickConnectText = "COM250";
            vm.QuickConnectCommand.Execute(null);
            var tab = vm.Workspace.ActiveTab!;
            for (var i = 0; i < 100 && tab.State is not SessionState.Failed; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(SessionState.Failed, tab.State);
            vm.Workspace.Close(tab);
            await Task.Delay(200, TestContext.Current.CancellationToken);
            if (!enabled) Assert.False(Directory.Exists(folder));
            else Assert.Contains("COM250", File.ReadAllText(Assert.Single(Directory.GetFiles(folder))));
        }
    }
}

/// <summary>Echte serielle Verbindung über ein Linux-Pseudoterminal (der „Kabel“-Gegenpart ist der Master).</summary>
public sealed class SerialSessionPtyTests
{
    [DllImport("libc", SetLastError = true)] private static extern int posix_openpt(int flags);
    [DllImport("libc", SetLastError = true)] private static extern int grantpt(int fd);
    [DllImport("libc", SetLastError = true)] private static extern int unlockpt(int fd);
    [DllImport("libc", SetLastError = true)] private static extern IntPtr ptsname(int fd);

    [Fact]
    public async Task Data_flows_both_ways_over_the_serial_line()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Pseudoterminal nur unter Linux.");
        const int ORdWr = 2, ONoCtty = 0x100;
        var master = posix_openpt(ORdWr | ONoCtty);
        Assert.True(master >= 0 && grantpt(master) == 0 && unlockpt(master) == 0);
        var slave = Marshal.PtrToStringAnsi(ptsname(master))!;
        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(master, ownsHandle: true);
        await using var cable = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: false);

        var output = new StringBuilder();
        await using var session = new SerialSession(new SerialLine(slave, 9600, 8, System.IO.Ports.Parity.None, System.IO.Ports.StopBits.One, System.IO.Ports.Handshake.None));
        session.HighlightingEnabled = false;
        session.Output += s => { lock (output) output.Append(s); };
        await session.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.True(session.IsConnected);

        // Gerät → HostDeck
        var banner = Encoding.ASCII.GetBytes("\r\nUser Access Verification\r\nSwitch>");
        cable.Write(banner);
        cable.Flush();
        for (var i = 0; i < 100 && !output.ToString().Contains("Switch>"); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Contains("Switch>", output.ToString());

        // HostDeck → Gerät
        session.SendInput("enable\r");
        var buffer = new byte[64];
        var received = new StringBuilder();
        var read = Task.Run(() =>
        {
            while (!received.ToString().Contains("enable\r"))
            {
                var n = cable.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                received.Append(Encoding.ASCII.GetString(buffer, 0, n));
            }
        }, TestContext.Current.CancellationToken);
        Assert.True(await Task.WhenAny(read, Task.Delay(3000, TestContext.Current.CancellationToken)) == read, received.ToString());
        Assert.Contains("enable\r", received.ToString());
    }
}
