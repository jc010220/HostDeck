using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using HostDeck.Protocols.Vnc;

namespace HostDeck.Tests.Security;

/// <summary>HD-11: Eingaben dürfen nicht hängen, während der Empfang auf Serverdaten wartet.</summary>
public sealed class M2VncInputTests
{
    /// <summary>Minimaler RFB-3.8-Server (Sicherheitstyp None), der nach dem Handshake schweigt und nur mitliest.</summary>
    private static async Task<(int Port, Task<List<byte>> Received, TcpListener Listener)> SilentServer(TaskCompletionSource keySeen, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            var s = client.GetStream();
            async Task<byte[]> Read(int n) { var b = new byte[n]; await s.ReadExactlyAsync(b, ct); return b; }
            await s.WriteAsync("RFB 003.008\n"u8.ToArray(), ct);
            await Read(12);
            await s.WriteAsync(new byte[] { 1, 1 }, ct);        // ein Sicherheitstyp: None
            await Read(1);
            await s.WriteAsync(new byte[4], ct);                // SecurityResult OK
            await Read(1);                                      // ClientInit
            var init = new byte[24 + 4];
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(0), 64);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2), 48);
            init[4] = 32; init[5] = 24; init[7] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(init.AsSpan(20), 4);
            "test"u8.CopyTo(init.AsSpan(24));
            await s.WriteAsync(init, ct);
            // Ab hier nichts mehr senden; alles Empfangene mitschreiben
            var all = new List<byte>();
            var buffer = new byte[256];
            while (!ct.IsCancellationRequested)
            {
                var n = await s.ReadAsync(buffer, ct);
                if (n == 0) break;
                lock (all) all.AddRange(buffer.AsSpan(0, n).ToArray());
                // KeyEvent: Typ 4, down-flag, 2 Füllbytes, Keysym
                lock (all) if (ContainsKeyEvent(all)) keySeen.TrySetResult();
            }
            return all;
        }, ct);
        await Task.Yield();
        return (port, received, listener);
    }

    private static bool ContainsKeyEvent(List<byte> data)
    {
        for (var i = 0; i + 8 <= data.Count; i++)
            if (data[i] == 4 && data[i + 1] == 1 && data[i + 4] == 0 && data[i + 5] == 0 && data[i + 6] == 0 && data[i + 7] == 0x61) return true;
        return false;
    }

    [Fact]
    public async Task HD11_key_event_is_sent_while_the_receive_loop_waits_for_the_server()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var keySeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (port, _, listener) = await SilentServer(keySeen, cts.Token);
        try
        {
            await using var client = new RfbClient();
            await client.ConnectAsync("127.0.0.1", port, () => null, ct: cts.Token);
            await Task.Delay(300, cts.Token);                      // Empfangsschleife wartet jetzt auf den Server

            var send = client.SendKeyAsync(0x61, down: true);       // „a“
            var finished = await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(3), cts.Token));
            Assert.Same(send, finished);                            // Senden kehrt zurück, ohne auf Serverdaten zu warten
            var seen = await Task.WhenAny(keySeen.Task, Task.Delay(TimeSpan.FromSeconds(3), cts.Token));
            Assert.Same(keySeen.Task, seen);                        // und kommt beim Server an
        }
        finally
        {
            await cts.CancelAsync();
            listener.Stop();
        }
    }
}
