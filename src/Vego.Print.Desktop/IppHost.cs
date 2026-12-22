using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Vego.Print.Core;

namespace Vego.Print.Desktop;

// Experimental IPP endpoint. Only peers recently authenticated on the control
// channel may submit. IPP itself uses HTTP, so deploy only on a trusted LAN.
public sealed class IppHost : IDisposable
{
    public const int DefaultPort = 49175;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<IPAddress, DateTime> allowed = new();
    private sealed record Job(IPAddress Owner, int State, DateTime Updated);
    private readonly ConcurrentDictionary<int, Job> jobs = new();
    private readonly SemaphoreSlim clients = new(4), printing = new(1);
    private readonly string printer;
    private readonly Action<string> log;
    private int job;
    public IppHost(string printer, Action<string> log, int port = DefaultPort)
    {
        this.printer = printer; this.log = log;
        listener = new TcpListener(IPAddress.Any, port);
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Listen();
    }
    public int Port { get; }
    public void Authorize(IPAddress address) => allowed[address] = DateTime.UtcNow.AddSeconds(90);
    private async Task Listen()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var c = await listener.AcceptTcpClientAsync(stop.Token);
                var ip = ((IPEndPoint)c.Client.RemoteEndPoint!).Address;
                if (!allowed.TryGetValue(ip, out var until) || until < DateTime.UtcNow || !clients.Wait(0))
                { c.Dispose(); continue; }
                _ = Handle(c);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException e) { if (!stop.IsCancellationRequested) log("IPP: " + e.Message); }
    }
    private async Task Handle(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = timeout.Token;
            try
            {
                var stream = client.GetStream();
                string first = await Line(stream, ct);
                if (!first.StartsWith("POST ", StringComparison.Ordinal)) throw new InvalidDataException("Requisição HTTP inválida.");
                var headers = new System.Collections.Generic.Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                while (true)
                {
                    string line = await Line(stream, ct);
                    if (line.Length == 0) break;
                    int colon = line.IndexOf(':');
                    if (colon <= 0 || headers.Count >= 64) throw new InvalidDataException("Cabeçalhos inválidos.");
                    headers[line[..colon]] = line[(colon + 1)..].Trim();
                }
                if (headers.TryGetValue("Expect", out var expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"), ct);
                using var body = new MemoryStream();
                if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                {
                    while (true)
                    {
                        string line = (await Line(stream, ct)).Split(';')[0];
                        if (!int.TryParse(line, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int n) || n < 0)
                            throw new InvalidDataException("Chunk inválido.");
                        if (n == 0) { while ((await Line(stream, ct)).Length != 0) { } break; }
                        await Copy(stream, body, n, ct);
                        if ((await Line(stream, ct)).Length != 0) throw new InvalidDataException("Chunk inválido.");
                    }
                }
                else if (headers.TryGetValue("Content-Length", out var len) && int.TryParse(len, out int size))
                    await Copy(stream, body, size, ct);
                else throw new InvalidDataException("Tamanho HTTP ausente.");
                byte[] bytes = body.ToArray();
                var req = Ipp.Parse(bytes);
                string uri = req.Attributes.GetValueOrDefault("printer-uri") ?? $"ipp://{client.Client.LocalEndPoint}/ipp/print";
                var owner = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                var result = await Process(req, bytes, owner, ct);
                byte[] response = Ipp.Response(req, printer, uri, result.Status, result.Id, result.State);
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/ipp\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, ct); await stream.WriteAsync(response, ct);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or System.Drawing.Printing.InvalidPrinterException or System.Runtime.InteropServices.ExternalException or ArgumentException or InvalidOperationException)
            { if (!stop.IsCancellationRequested) log("Falha IPP: " + e.Message); }
            finally { clients.Release(); }
        }
    }
    private async Task<(ushort Status, int Id, int State)> Process(IppRequest req, byte[] bytes, IPAddress owner, CancellationToken ct)
    {
        foreach (var entry in jobs)
            if (entry.Value.Updated < DateTime.UtcNow.AddMinutes(-10)) jobs.TryRemove(entry.Key, out _);
        if (req.Operation == 11 || req.Operation == 4) return (0, 0, 0);
        if (req.Operation is not (2 or 5 or 6 or 8 or 9)) return (0x0501, 0, 0);
        int id = 0;
        Job? current = null;
        if (req.Operation is 6 or 8 or 9)
        {
            string? text = req.Attributes.GetValueOrDefault("job-id");
            if (text is null && req.Attributes.TryGetValue("job-uri", out var jobUri))
                text = jobUri.TrimEnd('/').Split('/')[^1];
            if (!int.TryParse(text, out id) || !jobs.TryGetValue(id, out current) || !current.Owner.Equals(owner))
                return (0x0406, 0, 0);
            if (req.Operation == 9) return (0, id, current.State);
            if (current.State != 4) return (0x0404, 0, 0);
            var next = current with { State = req.Operation == 8 ? 7 : 5, Updated = DateTime.UtcNow };
            if (!jobs.TryUpdate(id, next, current)) return (0x0404, 0, 0);
            if (req.Operation == 8) return (0, id, 7);
        }
        else
        {
            if (jobs.Count >= 128)
                foreach (var entry in jobs)
                    if (entry.Value.State is 7 or 8 or 9 && entry.Value.Updated < DateTime.UtcNow.AddSeconds(-30))
                        jobs.TryRemove(entry.Key, out _);
            if (jobs.Count >= 128) return (0x0507, 0, 0);
            if (req.Operation == 2 && req.Attributes.GetValueOrDefault("document-format", "image/pwg-raster") != "image/pwg-raster")
                return (0x040a, 0, 0);
            id = Interlocked.Increment(ref job);
            jobs[id] = new(owner, req.Operation == 5 ? 4 : 5, DateTime.UtcNow);
            if (req.Operation == 5) return (0, id, 4);
        }
        if (req.Attributes.GetValueOrDefault("document-format", "image/pwg-raster") != "image/pwg-raster" ||
            (req.Operation == 6 && req.Attributes.GetValueOrDefault("last-document") != "true"))
        {
            jobs[id] = new(owner, 8, DateTime.UtcNow);
            return (0x040a, 0, 0);
        }
        await printing.WaitAsync(ct);
        try
        {
            await Task.Run(() => Print(bytes, req.DocumentOffset), ct);
            jobs[id] = new(owner, 9, DateTime.UtcNow);
            log("IPP: trabalho encaminhado ao driver de " + printer);
            return (0, id, 9);
        }
        catch (Exception e) when (e is IOException or InvalidPrinterException or ExternalException or ArgumentException or InvalidOperationException)
        {
            jobs[id] = new(owner, 8, DateTime.UtcNow);
            log("Falha ao imprimir IPP: " + e.Message);
            return (0x0500, 0, 0);
        }
        finally { printing.Release(); }
    }
    private static async Task<string> Line(Stream s, CancellationToken ct)
    {
        using var b = new MemoryStream(); byte[] one = new byte[1];
        while (b.Length < 8192)
        {
            await s.ReadExactlyAsync(one, ct);
            if (one[0] == 10) return Encoding.ASCII.GetString(b.ToArray()).TrimEnd('\r');
            b.WriteByte(one[0]);
        }
        throw new InvalidDataException("Linha HTTP muito longa.");
    }
    private static async Task Copy(Stream s, MemoryStream dest, int n, CancellationToken ct)
    {
        if (n < 0 || dest.Length + n > SecureTransfer.MaxJobBytes) throw new InvalidDataException("IPP excede 100 MB.");
        byte[] b = new byte[65536];
        while (n > 0)
        {
            int read = await s.ReadAsync(b.AsMemory(0, Math.Min(n, b.Length)), ct);
            if (read == 0) throw new EndOfStreamException();
            dest.Write(b, 0, read); n -= read;
        }
    }
    private void Print(byte[] bytes, int offset)
    {
        using var input = new MemoryStream(bytes, offset, bytes.Length - offset, false);
        var raster = new PwgRaster(input);
        RasterPage? page = raster.ReadPage() ?? throw new InvalidDataException("Documento sem páginas.");
        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printer;
        if (!doc.PrinterSettings.IsValid) throw new InvalidDataException("Impressora host indisponível.");
        foreach (PaperSize paper in doc.PrinterSettings.PaperSizes)
            if (paper.Kind == PaperKind.A4) { doc.DefaultPageSettings.PaperSize = paper; break; }
        doc.DocumentName = "Vego IPP";
        doc.PrintController = new StandardPrintController();
        doc.PrintPage += (_, e) =>
        {
            if (page is null || e.Graphics is null) throw new InvalidDataException("Página inválida.");
            using var bitmap = new Bitmap(page.Width, page.Height, PixelFormat.Format24bppRgb);
            var rect = new Rectangle(0, 0, page.Width, page.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                byte[] row = new byte[page.Width * 3];
                for (int y = 0; y < page.Height; y++)
                {
                    for (int x = 0; x < page.Width; x++) row[x*3] = row[x*3+1] = row[x*3+2] = page.Gray[y*page.Width+x];
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { bitmap.UnlockBits(data); }
            float w = page.Width * 100f / page.DpiX, h = page.Height * 100f / page.DpiY;
            e.Graphics.DrawImage(bitmap, -e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY, w, h);
            page = raster.ReadPage(); e.HasMorePages = page is not null;
        };
        doc.Print();
    }
    public void Dispose() { stop.Cancel(); listener.Stop(); }
}
