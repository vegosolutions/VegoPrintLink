using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Vego.Print.Desktop;

public sealed record BridgeConfig(string HostId, string Printer, string Driver, string Address,
    int Port, string PortName, string WindowsName, bool Lpr = false, bool Ipp = false);

public sealed record SavedSettings(string Key, bool NetworkEnabled, string? SharedPrinter, List<BridgeConfig> Bridges);

public static class SettingsStore
{
    private static string Location => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vego", "ImpressoraNaRede", "settings.bin");

    public static SavedSettings? Load()
    {
        if (!File.Exists(Location)) return null;
        byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(Location), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<SavedSettings>(bytes);
    }

    public static void Save(SavedSettings settings)
    {
        byte[] bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(settings), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(Location)!);
        string temp = Location + ".new";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, Location, true);
    }
}

public interface ILpdQueue
{
    string QueueName { get; }
    Task<string?> StageLpr(Stream input, long length, CancellationToken ct);
    Task DeliverLpr(string path);
    void RejectLpr(string path);
}

public sealed class NativeBridge : IDisposable, ILpdQueue
{
    private readonly TcpListener? listener;
    private readonly CancellationTokenSource stop = new();
    private readonly NetworkNode node;
    private readonly BridgeConfig config;
    private readonly Action<string> log;
    private readonly SemaphoreSlim connections = new(4);
    private readonly SemaphoreSlim delivery = new(1);
    private static readonly object QuotaLock = new();
    private static long reserved;
    private volatile Peer peer;
    private static string Outbox => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Vego", "ImpressoraNaRede", "outbox");
    private string Folder => Path.Combine(Outbox, config.PortName);
    public string QueueName => config.PortName;
    public bool IsLpr => config.Lpr;

    public NativeBridge(NetworkNode node, BridgeConfig config, Action<string> log)
    {
        this.node = node;
        this.config = config;
        this.log = log;
        peer = new Peer(config.HostId, "", config.Printer, IPAddress.Parse(config.Address), DateTime.UtcNow, config.Driver);
        if (!config.Lpr)
        {
            listener = new TcpListener(IPAddress.Loopback, config.Port);
            listener.Start(8);
            _ = Listen();
        }
    }

    public void Update(Peer found)
    {
        if (found.HostId == config.HostId && found.Printer == config.Printer && found.Driver == config.Driver) peer = found;
    }

    private async Task Listen()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener!.AcceptTcpClientAsync(stop.Token);
                if (!connections.Wait(0)) { client.Dispose(); log("Limite de conexões locais atingido."); continue; }
                _ = Forward(client);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("Porta local: " + e.Message); }
        catch (ObjectDisposedException) { }
    }

    private async Task Forward(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                var stream = client.GetStream();
                string? pending = await Stage(stream, timeout.Token);
                if (pending is null) return; // Status-only connection.
                await Deliver(pending, timeout.Token);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or CryptographicException or UnauthorizedAccessException)
            {
                if (!stop.IsCancellationRequested) log("Falha no envio de " + config.WindowsName + ": " + e.Message +
                    " Verifique a fila do host antes de repetir.");
            }
            finally { connections.Release(); }
        }
    }

    public void Dispose() { stop.Cancel(); listener?.Stop(); }

    public Task<string?> StageLpr(Stream input, long length, CancellationToken ct) => Stage(input, ct, length);
    public void RejectLpr(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async Task DeliverLpr(string path)
    {
        try { await Deliver(path, stop.Token); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or CryptographicException or UnauthorizedAccessException)
        { log("Falha no envio de " + config.WindowsName + ". Trabalho mantido nas pendências: " + e.Message); }
    }

    private async Task<string?> Stage(Stream input, CancellationToken ct, long? expected = null)
    {
        if (expected is <= 0 || expected > Vego.Print.Core.SecureTransfer.MaxJobBytes)
            throw new InvalidDataException("Tamanho LPR inválido.");
        lock (QuotaLock)
        {
            Directory.CreateDirectory(Folder);
            long used = 0;
            foreach (string file in Directory.EnumerateFiles(Outbox, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                if (info.Extension == ".partial" && info.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                { info.Delete(); continue; }
                used += info.Length;
            }
            if (used + reserved + Vego.Print.Core.SecureTransfer.MaxJobBytes > 1024L * 1024 * 1024)
                throw new IOException("Quota de trabalhos locais atingida.");
            reserved += Vego.Print.Core.SecureTransfer.MaxJobBytes;
        }
        string path = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            long total = 0;
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536];
                while (expected is null || total < expected)
                {
                    int limit = expected is null ? buffer.Length : (int)Math.Min(buffer.Length, expected.Value - total);
                    int n = await input.ReadAsync(buffer.AsMemory(0, limit), ct);
                    if (n == 0)
                    {
                        if (expected is not null && total != expected) throw new EndOfStreamException();
                        break;
                    }
                    total += n;
                    if (total > Vego.Print.Core.SecureTransfer.MaxJobBytes) throw new IOException("Trabalho excede 100 MB.");
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (total == 0) { File.Delete(path); return null; }
            string pending = Path.ChangeExtension(path, ".pending");
            File.Move(path, pending);
            return pending;
        }
        catch
        {
            try { File.Delete(path); } catch (IOException) { }
            throw;
        }
        finally { lock (QuotaLock) reserved -= Vego.Print.Core.SecureTransfer.MaxJobBytes; }
    }

    private async Task Deliver(string path, CancellationToken ct)
    {
        await delivery.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) return;
            using (var source = File.OpenRead(path))
                await node.SendRaw(peer, config.Driver, source, ct);
            File.Delete(path);
            log("Trabalho enviado à fila do host: " + config.WindowsName);
        }
        finally { delivery.Release(); }
    }

    public async Task RetryPending()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (string path in Directory.EnumerateFiles(Folder, "*.pending"))
        {
            try { await Deliver(path, stop.Token); }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or CryptographicException)
            { log("Pendência mantida em " + config.WindowsName + ": " + e.Message); }
        }
    }

    public async Task DiscardPending()
    {
        await delivery.WaitAsync(stop.Token);
        try
        {
            if (Directory.Exists(Folder))
                foreach (string path in Directory.EnumerateFiles(Folder, "*.pending")) File.Delete(path);
        }
        finally { delivery.Release(); }
    }
}
