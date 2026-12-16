using System.Text;
using HostDeck.Presentation.Terminal;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Ssh;

/// <summary>
/// Gegen echtes bash über den Test-SSH-Server (siehe SshIntegrationTests): ^V und danach Einfügen ergab „^[[200~text~“.
/// Der Test zeigt erst das Fehlerbild mit der alten Einrahmung, dann dass der Weg über die Sitzung richtig einfügt.
/// </summary>
public class QuotedInsertPasteIntegrationTests
{
    private static readonly string? Target = Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH");
    private static string User => Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH_USER")!;
    private static string Password => Environment.GetEnvironmentVariable("HOSTDECK_TEST_SSH_PASSWORD")!;

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (condition()) return true;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        return condition();
    }

    private sealed class Capture
    {
        private readonly StringBuilder _sb = new();
        public void Add(string s) { lock (_sb) _sb.Append(s); }
        public string Text { get { lock (_sb) return _sb.ToString(); } }
        public void Clear() { lock (_sb) _sb.Clear(); }
    }

    [Fact]
    public async Task Paste_after_ctrl_v_reaches_bash_without_literal_markers()
    {
        Assert.SkipWhen(Target is null, "Kein Test-SSH-Server konfiguriert (HOSTDECK_TEST_SSH).");
        var (vm, dialogs, _, _) = Presentation.MainViewModelTests.Create();
        dialogs.PromptAnswer = msg => msg.Contains("assword", StringComparison.OrdinalIgnoreCase) ? Password : null;
        vm.QuickConnectText = $"ssh {User}@{Target}";
        vm.QuickConnectCommand.Execute(null);
        var tab = vm.Workspace.ActiveTab!;
        Assert.True(await WaitUntil(() => tab.State == SessionState.Connected), $"Status: {tab.State}");
        var terminal = tab.Terminal!;
        var output = new Capture();
        using var _ = terminal.Subscribe(output.Add);
        Assert.True(await WaitUntil(() => output.Text.Contains("\u001b[?2004h")), "bash meldet keinen Bracketed-Paste-Modus: " + output.Text);

        // Fehlerbild (alte Einrahmung trotz offenem ^V): bash fügt die Markierung wörtlich ein
        terminal.OnUserInput("\u0016");
        Assert.True(terminal.QuotedInsertPending);
        terminal.OnUserInput(PastePolicy.ToTerminalInput("echo old-way", bracketedPaste: true));
        Assert.True(await WaitUntil(() => output.Text.Contains("^[[200~echo old-way")), output.Text);
        Assert.False(terminal.QuotedInsertPending);
        terminal.OnUserInput("\u0003");                       // Zeile verwerfen
        await Task.Delay(300, TestContext.Current.CancellationToken);
        output.Clear();

        // Mit Korrektur: gleicher Ablauf, Ergebnis wie getippt
        terminal.OnUserInput("\u0016");
        terminal.OnUserInput(PastePolicy.ToTerminalInput("echo hd-paste-$((6*7))", bracketedPaste: true, terminal.QuotedInsertPending));
        terminal.OnUserInput("\r");
        Assert.True(await WaitUntil(() => output.Text.Contains("hd-paste-42")), output.Text);
        Assert.DoesNotContain("200~", output.Text);
        Assert.DoesNotContain("201~", output.Text);

        // Ohne vorheriges ^V bleibt der Text eingerahmt und kommt ebenso an
        output.Clear();
        Assert.False(terminal.QuotedInsertPending);
        terminal.OnUserInput(PastePolicy.ToTerminalInput("echo plain-$((40+2))", bracketedPaste: true, terminal.QuotedInsertPending) + "\r");
        Assert.True(await WaitUntil(() => output.Text.Contains("plain-42")), output.Text);
        Assert.DoesNotContain("200~", output.Text);
    }
}
