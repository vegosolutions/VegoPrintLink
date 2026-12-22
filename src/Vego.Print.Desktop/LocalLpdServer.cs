using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Vego.Print.Desktop;

// RFC 1179 receiver for the Windows Standard TCP/IP port in LPR mode.
// It listens on loopback only and accepts only registered queue names.
public sealed class LocalLpdServer : IDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, ILpdQueue> queues = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim connections = new(8);
    private readonly Action<string> log;

    public LocalLpdServer(Action<string> log, int port = 515)
    {
        this.log = log;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Listen();
    }

    public int Port { get; }
    public void Register(ILpdQueue bridge) => queues[bridge.QueueName] = bridge;
    public void Unregister(string name) => queues.TryRemove(name, out _);

    private async Task Listen()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (!connections.Wait(0)) { client.Dispose(); continue; }
                _ = Handle(client);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("LPR local: " + e.Message); }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var ct = timeout.Token;
            ILpdQueue? target = null;
            string? staged = null;
            bool accepted = false;
            try
            {
                var stream = client.GetStream();
                var command = await ReadLine(stream, ct);
                if (command.Length < 2) throw new InvalidDataException("Comando LPR inválido.");
                string name = Encoding.ASCII.GetString(command, 1, command.Length - 1);
                if (!queues.TryGetValue(name, out var bridge)) { await Ack(stream, 1, ct); return; }
                target = bridge;
                if (command[0] is 3 or 4)
                {
                    await stream.WriteAsync(new byte[] { 10 }, ct);
                    return;
                }
                if (command[0] != 2) { await Ack(stream, 1, ct); return; }
                await Ack(stream, 0, ct);
                bool control = false;
                string? pending = null;
                for (int i = 0; i < 2; i++)
                {
                    var sub = await ReadLine(stream, ct);
                    if (sub.Length < 4 || sub[0] is not (2 or 3)) throw new InvalidDataException("Subcomando LPR inválido.");
                    string[] parts = Encoding.ASCII.GetString(sub, 1, sub.Length - 1).Split(' ', 2);
                    if (parts.Length != 2 || !long.TryParse(parts[0], out long size) || size <= 0 ||
                        parts[1].Length == 0 || (sub[0] == 2 && (control || size > 65536)) ||
                        (sub[0] == 3 && (pending is not null || size > Vego.Print.Core.SecureTransfer.MaxJobBytes)))
                        throw new InvalidDataException("Tamanho ou arquivo LPR inválido.");
                    await Ack(stream, 0, ct);
                    if (sub[0] == 2)
                    {
                        byte[] data = new byte[(int)size];
                        await stream.ReadExactlyAsync(data, ct);
                        control = true;
                    }
                    else staged = pending = await bridge.StageLpr(stream, size, ct);
                    byte[] end = new byte[1];
                    await stream.ReadExactlyAsync(end, ct);
                    if (end[0] != 0) throw new InvalidDataException("Final de arquivo LPR inválido.");
                    await Ack(stream, 0, ct);
                }
                if (control && pending is not null)
                {
                    accepted = true;
                    log("LPR local: trabalho recebido para " + bridge.QueueName);
                    _ = bridge.DeliverLpr(pending);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException)
            { if (!stop.IsCancellationRequested) log("Falha no LPR local: " + e.Message); }
            finally
            {
                if (!accepted && staged is not null) target?.RejectLpr(staged);
                connections.Release();
            }
        }
    }

    private static async Task<byte[]> ReadLine(Stream stream, CancellationToken ct)
    {
        using var line = new MemoryStream();
        byte[] one = new byte[1];
        while (line.Length < 1024)
        {
            await stream.ReadExactlyAsync(one, ct);
            if (one[0] == 10) return line.ToArray();
            line.WriteByte(one[0]);
        }
        throw new InvalidDataException("Linha LPR excede o limite.");
    }

    private static ValueTask Ack(Stream stream, byte status, CancellationToken ct) =>
        stream.WriteAsync(new byte[] { status }, ct);

    public void Dispose() { stop.Cancel(); listener.Stop(); }
}
