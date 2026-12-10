using System.Net;
using System.Net.Sockets;
using HostDeck.Core.Model;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;

namespace HostDeck.Tests.Ssh;

/// <summary>Konsolenserver mit seriellem Port über Telnet (z. B. AirConsole): eine Verbindung je Port.</summary>
public sealed class ConsoleServerTests
{
    [Fact]
    public async Task Online_check_never_connects_to_an_entry_with_an_open_session()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var tree = new ConnectionTree();
        var console = tree.Root.Add(new ConnectionNode("airconsole") { Hostname = "127.0.0.1", Settings = { Protocol = ProtocolKind.Telnet, Port = port } });
        var vm = new SessionTreeViewModel();
        vm.Load(tree);

        using var monitor = new ReachabilityMonitor(vm, () => true, null, id => id == console.Id);
        await monitor.CheckDueAsync(ct);

        Assert.Equal(Reachability.Online, vm.AllItems.Single(i => i.Name == "airconsole").Reachability);
        Assert.False(listener.Pending()); // kein Prüf-Verbindungsaufbau, der die laufende Sitzung trennen könnte
    }

    [Fact]
    public async Task Server_dropping_the_connection_is_reported_and_does_not_count_as_logout()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var closed = new TaskCompletionSource<string?>();

        await using var session = new TelnetSession("127.0.0.1", port);
        session.Closed += r => closed.TrySetResult(r);
        await session.ConnectAsync(80, 24, ct: ct);
        using (await listener.AcceptTcpClientAsync(ct)) { } // Konsolenserver trennt ohne Eingabe des Benutzers

        var reason = await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.NotNull(reason); // Tab bleibt offen und zeigt den Grund, statt zu verschwinden
    }
}
