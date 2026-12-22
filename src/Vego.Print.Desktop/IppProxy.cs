using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Vego.Print.Desktop;

// Keeps the Windows IPP URL stable when the host changes its network address.
public sealed class IppProxy : IDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim slots = new(8);
    private readonly Action<string> log;
    private readonly int remotePort;
    private volatile IPAddress? target;
    public int Port { get; }

    public IppProxy(int port, Action<string> log, int remotePort = IppHost.DefaultPort)
    {
        this.log = log;
        this.remotePort = remotePort;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Server.ExclusiveAddressUse = true;
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Listen();
    }

    public void Update(IPAddress? address) => target = address;

    private async Task Listen()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (!slots.Wait(0)) { client.Dispose(); continue; }
                _ = Relay(client);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("Proxy IPP: " + e.Message); }
    }

    private async Task Relay(TcpClient client)
    {
        using (client)
        using (var remote = new TcpClient(AddressFamily.InterNetwork))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                var address = target;
                if (address is null) throw new IOException("Host ainda não encontrado.");
                await remote.ConnectAsync(address, remotePort, timeout.Token);
                var a = client.GetStream(); var b = remote.GetStream();
                Task up = a.CopyToAsync(b, timeout.Token), down = b.CopyToAsync(a, timeout.Token);
                await Task.WhenAny(up, down);
                timeout.Cancel();
                try { await Task.WhenAll(up, down); } catch (OperationCanceledException) { }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            { if (!stop.IsCancellationRequested) log("Proxy IPP: " + e.Message); }
            finally { slots.Release(); }
        }
    }

    public void Dispose() { stop.Cancel(); listener.Stop(); }
}
