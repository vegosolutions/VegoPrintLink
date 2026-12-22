using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Vego.Print.Core;

namespace Vego.Print.Desktop;

public sealed record Peer(string HostId, string HostName, string Printer, IPAddress Address, DateTime Seen, string Driver = "")
{
    public string Display => $"{Printer}  ·  {HostName} ({Address})";
}

public sealed class NetworkNode : IDisposable
{
    public const int DiscoveryPort = 49173;
    public const int PrintPort = 49172;
    public int BoundPrintPort { get; }
    private readonly int discoveryPort;
    private readonly string key;
    private readonly string hostId;
    private readonly Action<string> log;
    private readonly Action<Peer> found;
    private readonly Action<string, string, string> submitRaw;
    private readonly string spoolDirectory;
    private readonly CancellationTokenSource stop = new();
    private readonly UdpClient udp;
    private readonly TcpListener tcp;
    private readonly Channel<Work> queue = Channel.CreateBounded<Work>(32);
    private readonly ConcurrentDictionary<string, long> nonces = new();
    private readonly ConcurrentDictionary<IPAddress, string> seeds = new();
    private readonly SemaphoreSlim connections = new(8);
    private volatile string? sharedPrinter;
    private volatile string sharedDriver = "";
    private IppHost? ipp;
    private readonly int ippPort;
    private readonly ConcurrentDictionary<string, DateTime> authorizations = new();
    private sealed record Work(Message Request, TaskCompletionSource<Message> Result, string? File = null);

    public NetworkNode(string key, string hostId, Action<string> log, Action<Peer> found,
        Action<string, string, string>? submitRaw = null, string? spoolDirectory = null,
        int printPort = PrintPort, int discoveryPort = DiscoveryPort, int ippPort = IppHost.DefaultPort)
    {
        this.key = key;
        this.hostId = hostId;
        this.log = log;
        this.found = found;
        this.ippPort = ippPort;
        this.submitRaw = submitRaw ?? WindowsPrinting.SubmitRaw;
        this.spoolDirectory = spoolDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vego", "ImpressoraNaRede", "spool");
        tcp = new TcpListener(IPAddress.Any, printPort);
        udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            tcp.Start(16);
            BoundPrintPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
            this.discoveryPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        }
        catch
        {
            udp.Dispose();
            tcp.Stop();
            throw;
        }
        _ = ReceiveAnnouncements();
        _ = Announce();
        _ = AcceptClients();
        _ = ProcessQueue();
        _ = PollSeeds();
    }

    public void Share(string? printer, string driver = "")
    {
        ipp?.Dispose();
        ipp = null;
        sharedPrinter = null;
        if (printer is not null && driver.Length > 0)
            ipp = new IppHost(printer, log, ippPort);
        sharedDriver = driver;
        sharedPrinter = printer;
    }

    public async Task<bool> AuthorizeIpp(Peer peer)
    {
        string keyId = peer.HostId + "|" + peer.Address;
        if (authorizations.TryGetValue(keyId, out var last) && last > DateTime.UtcNow.AddSeconds(-30)) return true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(peer.Address, BoundPrintPort, timeout.Token);
            var stream = client.GetStream();
            string id = Guid.NewGuid().ToString();
            await WriteFrame(stream, Protocol.Encode(Protocol.Create("catalog", peer.HostId, Environment.MachineName, "", id), key), timeout.Token);
            var packet = await ReadFrame(stream, timeout.Token);
            if (Protocol.TryDecode(packet, key, out var result) && result!.Kind == "catalog-result" &&
                result.HostId == peer.HostId && result.JobId == id)
            {
                authorizations[keyId] = DateTime.UtcNow;
                return true;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
        return false;
    }

    public void AddSeed(IPAddress address) => seeds.TryAdd(address, "");
    public void RemoveSeed(IPAddress address) => seeds.TryRemove(address, out _);

    private async Task PollSeeds()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            do
            {
                await Task.WhenAll(seeds.Keys.Select(ProbeSeed));
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) { }
    }

    private async Task ProbeSeed(IPAddress address)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        string state;
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            await client.ConnectAsync(address, BoundPrintPort, timeout.Token);
            var stream = client.GetStream();
            string id = Guid.NewGuid().ToString();
            var request = Protocol.Create("catalog", "", Environment.MachineName, "", id);
            await WriteFrame(stream, Protocol.Encode(request, key), timeout.Token);
            var packet = await ReadFrame(stream, timeout.Token);
            if (!Protocol.TryDecode(packet, key, out var response) || response!.Kind != "catalog-result" ||
                response.JobId != id || response.HostId.Length == 0)
                throw new InvalidDataException("Resposta inválida ou chave diferente.");
            if (response.HostId == hostId) state = "O endereço aponta para este PC.";
            else if (response.Printer.Length == 0) state = "Host acessível, sem impressora compartilhada.";
            else if (response.Printer.Length <= 256 && response.HostName.Length <= 256)
            {
                found(new Peer(response.HostId, response.HostName, response.Printer, address, DateTime.UtcNow, response.Driver));
                state = "Host conectado.";
            }
            else throw new InvalidDataException("Catálogo inválido.");
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or InvalidDataException)
        {
            if (stop.IsCancellationRequested) return;
            state = "Sem conexão autenticada. Verifique IP, chave e firewall TCP 49172.";
        }
        if (seeds.TryGetValue(address, out var previous) && previous != state && seeds.TryUpdate(address, state, previous))
            log($"{address}: {state}");
    }

    private async Task Announce()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            do
            {
                string? printer = sharedPrinter;
                if (printer is not null)
                {
                    byte[] packet = Protocol.Encode(Protocol.Create("announce", hostId, Environment.MachineName, printer,
                        driver: sharedDriver), key);
                    foreach (var address in BroadcastAddresses())
                    {
                        try { await udp.SendAsync(packet, new IPEndPoint(address, discoveryPort), stop.Token); }
                        catch (SocketException) { /* A interface pode estar indisponível. */ }
                    }
                }
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var info in nic.GetIPProperties().UnicastAddresses)
            {
                if (info.Address.AddressFamily != AddressFamily.InterNetwork || info.IPv4Mask is null) continue;
                byte[] ip = info.Address.GetAddressBytes(), mask = info.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < 4; i++) ip[i] = (byte)(ip[i] | ~mask[i]);
                addresses.Add(new IPAddress(ip));
            }
        }
        return addresses;
    }

    private async Task ReceiveAnnouncements()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var packet = await udp.ReceiveAsync(stop.Token);
                if (Protocol.TryDecode(packet.Buffer, key, out var msg) && msg!.Kind == "announce" &&
                    msg.HostId != hostId && msg.HostId.Length > 0 && msg.Printer.Length is > 0 and <= 256 &&
                    msg.HostName.Length <= 256)
                    found(new Peer(msg.HostId, msg.HostName, msg.Printer, packet.RemoteEndPoint.Address, DateTime.UtcNow, msg.Driver));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("Descoberta: " + e.Message); }
    }

    private async Task AcceptClients()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await tcp.AcceptTcpClientAsync(stop.Token);
                if (!connections.Wait(0)) { client.Dispose(); continue; }
                _ = HandleClient(client);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("Rede: " + e.Message); }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleClient(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var stream = client.GetStream();
                byte[] packet = await ReadFrame(stream, timeout.Token);
                if (!Protocol.TryDecode(packet, key, out var request) ||
                    (request!.Kind != "test" && request.Kind != "catalog" && request.Kind != "raw") ||
                    !Guid.TryParse(request.JobId, out _)) return;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var old in nonces.Where(x => x.Value < now - 120)) nonces.TryRemove(old.Key, out _);
                if (nonces.Count >= 4096 || !nonces.TryAdd(request.Nonce, now)) return;
                if (request.Kind == "catalog")
                {
                    if (request.HostId == "" || request.HostId == hostId)
                        ipp?.Authorize(((IPEndPoint)client.Client.RemoteEndPoint!).Address);
                    var catalog = Protocol.Create("catalog-result", hostId, Environment.MachineName,
                        sharedPrinter ?? "", request.JobId, true, driver: sharedDriver);
                    await WriteFrame(stream, Protocol.Encode(catalog, key), timeout.Token);
                    return;
                }
                if (request.HostId != hostId || request.Printer != sharedPrinter ||
                    string.IsNullOrEmpty(sharedPrinter)) return;
                if (request.Kind == "raw")
                {
                    if (string.IsNullOrEmpty(sharedDriver) || request.Driver != sharedDriver) return;
                    timeout.CancelAfter(TimeSpan.FromMinutes(10));
                    await ReceiveRaw(stream, request, timeout.Token);
                    return;
                }
                var result = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!queue.Writer.TryWrite(new Work(request, result)))
                {
                    var busy = Protocol.Create("result", hostId, Environment.MachineName, request.Printer,
                        request.JobId, false, "Fila cheia.");
                    await WriteFrame(stream, Protocol.Encode(busy, key), timeout.Token);
                    return;
                }
                var response = await result.Task.WaitAsync(timeout.Token);
                await WriteFrame(stream, Protocol.Encode(response, key), timeout.Token);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or InvalidDataException or CryptographicException)
            {
                if (!stop.IsCancellationRequested) log("Conexão interrompida: " + e.Message);
            }
            finally { connections.Release(); }
        }
    }

    private static readonly SemaphoreSlim SpoolSlots = new(4);

    private async Task ReceiveRaw(NetworkStream stream, Message request, CancellationToken ct)
    {
        if (!await SpoolSlots.WaitAsync(0, ct)) throw new IOException("Limite de recebimentos simultâneos atingido.");
        string? file = null;
        try
        {
            Directory.CreateDirectory(spoolDirectory);
            long used = 0;
            foreach (string old in Directory.EnumerateFiles(spoolDirectory, "*.tmp"))
            {
                try
                {
                    var info = new FileInfo(old);
                    if (info.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) info.Delete();
                    else used += info.Length;
                }
                catch (IOException) { used += SecureTransfer.MaxJobBytes; }
            }
            // Reserve space for all concurrent transfers before accepting another.
            if (used > 1024L * 1024 * 1024 - 4 * SecureTransfer.MaxJobBytes)
                throw new IOException("Quota de arquivos temporários atingida.");
            file = Path.Combine(spoolDirectory, Guid.NewGuid().ToString("N") + ".tmp");
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var ready = Protocol.Create("ready", hostId, Environment.MachineName, request.Printer, request.JobId, true);
                await WriteFrame(stream, Protocol.Encode(ready, key), ct);
                long bytes = await SecureTransfer.ReceiveAsync(stream, output, key, request.Nonce, ct);
                if (bytes == 0) throw new InvalidDataException("Trabalho vazio.");
            }
            var result = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!queue.Writer.TryWrite(new Work(request, result, file)))
                throw new IOException("Fila cheia.");
            file = null; // The queue owns the file after enqueueing.
            var response = await result.Task.WaitAsync(ct);
            await WriteFrame(stream, Protocol.Encode(response, key), ct);
        }
        finally { if (file is not null) TryDelete(file); SpoolSlots.Release(); }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task ProcessQueue()
    {
        try
        {
            await foreach (var work in queue.Reader.ReadAllAsync(stop.Token))
            {
                string detail;
                bool success;
                try
                {
                    if (work.File is null) await Task.Run(() => PrintTestPage(work.Request.Printer), stop.Token);
                    else await Task.Run(() =>
                    {
                        log($"Diagnóstico {work.Request.JobId}: formato {PrintFormat.Identify(work.File)}; driver {work.Request.Driver}.");
                        submitRaw(work.Request.Printer, work.File, work.Request.JobId);
                    }, stop.Token);
                    success = true;
                    detail = work.File is null ? "Página enviada à fila do Windows." : "Trabalho enviado à fila do Windows.";
                }
                catch (Exception e)
                {
                    success = false;
                    detail = "Falha ao enviar à fila: " + e.Message;
                }
                finally { if (work.File is not null) TryDelete(work.File); }
                log($"{work.Request.JobId}: {detail}");
                work.Result.TrySetResult(Protocol.Create("result", hostId, Environment.MachineName,
                    work.Request.Printer, work.Request.JobId, success, detail));
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            while (queue.Reader.TryRead(out var work))
            {
                if (work.File is not null) TryDelete(work.File);
                work.Result.TrySetCanceled();
            }
        }
    }

    public async Task SendRaw(Peer peer, string driver, Stream source, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var client = new TcpClient(peer.Address.AddressFamily);
        await client.ConnectAsync(peer.Address, BoundPrintPort, timeout.Token);
        var stream = client.GetStream();
        var request = Protocol.Create("raw", peer.HostId, Environment.MachineName, peer.Printer,
            Guid.NewGuid().ToString(), driver: driver);
        await WriteFrame(stream, Protocol.Encode(request, key), timeout.Token);
        var readyPacket = await ReadFrame(stream, timeout.Token);
        if (!Protocol.TryDecode(readyPacket, key, out var ready) || ready!.Kind != "ready" ||
            ready.HostId != peer.HostId || ready.JobId != request.JobId)
            throw new InvalidDataException("Host não autorizou o trabalho ou o driver é diferente.");
        await SecureTransfer.SendAsync(source, stream, key, request.Nonce, timeout.Token);
        var packet = await ReadFrame(stream, timeout.Token);
        if (!Protocol.TryDecode(packet, key, out var result) || result!.Kind != "result" ||
            result.HostId != peer.HostId || result.JobId != request.JobId || !result.Success)
            throw new IOException(result?.Detail ?? "Sem confirmação da fila do host.");
    }

    private static void PrintTestPage(string printer)
    {
        using var document = new PrintDocument();
        document.PrinterSettings.PrinterName = printer;
        if (!document.PrinterSettings.IsValid) throw new InvalidOperationException("Impressora indisponível.");
        document.DocumentName = "Vego - Página de teste";
        document.PrintController = new StandardPrintController();
        document.PrintPage += (_, e) =>
        {
            using var title = new Font("Arial", 18, FontStyle.Bold);
            using var body = new Font("Arial", 11);
            var g = e.Graphics ?? throw new InvalidOperationException("Superfície de impressão indisponível.");
            g.DrawString("Impressora na Rede", title, Brushes.Black, e.MarginBounds.Left, e.MarginBounds.Top);
            g.DrawString($"Página de teste Vego Solutions\nHost: {Environment.MachineName}\nData: {DateTime.Now:G}",
                body, Brushes.Black, e.MarginBounds.Left, e.MarginBounds.Top + 42);
            e.HasMorePages = false;
        };
        document.Print();
    }

    public async Task<string> SendTest(Peer peer)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(peer.Address, BoundPrintPort, timeout.Token);
        string id = Guid.NewGuid().ToString();
        var request = Protocol.Create("test", peer.HostId, Environment.MachineName, peer.Printer, id);
        var stream = client.GetStream();
        await WriteFrame(stream, Protocol.Encode(request, key), timeout.Token);
        byte[] packet = await ReadFrame(stream, timeout.Token);
        if (!Protocol.TryDecode(packet, key, out var response) || response!.Kind != "result" ||
            response.HostId != peer.HostId || response.JobId != id)
            throw new InvalidDataException("Resposta inválida do host.");
        return response.Detail;
    }

    private static async Task<byte[]> ReadFrame(NetworkStream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        int size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size <= 0 || size > Protocol.MaxPacket) throw new InvalidDataException("Tamanho inválido.");
        byte[] data = new byte[size];
        await stream.ReadExactlyAsync(data, ct);
        return data;
    }

    private static async Task WriteFrame(NetworkStream stream, byte[] data, CancellationToken ct)
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(data, ct);
    }

    public void Dispose()
    {
        stop.Cancel();
        queue.Writer.TryComplete();
        tcp.Stop();
        udp.Dispose();
        ipp?.Dispose();
        // Um driver pode continuar imprimindo após o encerramento da conexão.
    }
}
