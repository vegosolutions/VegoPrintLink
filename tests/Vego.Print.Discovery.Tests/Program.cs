using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Vego.Print.Core;
using Vego.Print.Desktop;

const string key = "chave-de-teste-123456789";
string hostId = Guid.NewGuid().ToString();
byte[]? submitted = null;
using var host = new NetworkNode(key, hostId, Console.WriteLine, _ => { },
    (_, path, _) => submitted = File.ReadAllBytes(path), Path.Combine(AppContext.BaseDirectory, "test-spool"), 0, 0, 0);
host.Share("Impressora de teste", "Driver de teste");

// Consulta TCP por endereço funciona mesmo sem broadcast entre os nós.
using var client = new TcpClient();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await client.ConnectAsync(IPAddress.Loopback, host.BoundPrintPort, timeout.Token);
var stream = client.GetStream();
string id = Guid.NewGuid().ToString();
byte[] payload = Protocol.Encode(Protocol.Create("catalog", "", "Cliente", "", id), key);
byte[] header = new byte[4];
BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
await stream.WriteAsync(header, timeout.Token);
await stream.WriteAsync(payload, timeout.Token);
await stream.ReadExactlyAsync(header, timeout.Token);
int size = BinaryPrimitives.ReadInt32BigEndian(header);
if (size is <= 0 or > Protocol.MaxPacket) throw new Exception("Tamanho inválido.");
byte[] response = new byte[size];
await stream.ReadExactlyAsync(response, timeout.Token);
if (!Protocol.TryDecode(response, key, out var msg) || msg!.Kind != "catalog-result" ||
    msg.HostId != hostId || msg.Printer != "Impressora de teste" || msg.JobId != id)
    throw new Exception("Catálogo inválido.");
Console.WriteLine("OK: descoberta autenticada por TCP sem broadcast");

byte[] document = new byte[200000];
Random.Shared.NextBytes(document);
var peer = new Peer(hostId, "Host", "Impressora de teste", IPAddress.Loopback, DateTime.UtcNow, "Driver de teste");
await host.SendRaw(peer, peer.Driver, new MemoryStream(document), timeout.Token);
if (submitted is null || !submitted.SequenceEqual(document)) throw new Exception("Trabalho alterado.");
Console.WriteLine("OK: transferência criptografada e encaminhamento ao destino simulado");

using var lpd = new LocalLpdServer(Console.WriteLine, 0);
var fake = new FakeLpdQueue();
lpd.Register(fake);
using var lprClient = new TcpClient();
await lprClient.ConnectAsync(IPAddress.Loopback, lpd.Port);
var lprStream = lprClient.GetStream();
using var lprTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
async Task Command(byte code, string text)
{
    await lprStream.WriteAsync(new[] { code }, lprTimeout.Token);
    await lprStream.WriteAsync(Encoding.ASCII.GetBytes(text + "\n"), lprTimeout.Token);
    await Ack();
}
async Task Ack()
{
    byte[] ack = new byte[1];
    await lprStream.ReadExactlyAsync(ack, lprTimeout.Token);
    if (ack[0] != 0) throw new Exception("LPR recusou o comando.");
}
await Command(2, "teste");
byte[] control = Encoding.ASCII.GetBytes("Hpc\nPuser\nldfA001pc\n");
await Command(2, control.Length + " cfA001pc");
await lprStream.WriteAsync(control, lprTimeout.Token);
await lprStream.WriteAsync(new byte[] { 0 }, lprTimeout.Token);
await Ack();
await Command(3, document.Length + " dfA001pc");
await lprStream.WriteAsync(document, lprTimeout.Token);
await lprStream.WriteAsync(new byte[] { 0 }, lprTimeout.Token);
await Ack();
await fake.Delivered.Task.WaitAsync(lprTimeout.Token);
if (fake.Data is null || !fake.Data.SequenceEqual(document)) throw new Exception("Dados LPR alterados.");
Console.WriteLine("OK: LPR entrega o trabalho sem aguardar fechamento da conexão");

// PWG Raster cinza com duas linhas repetidas.
byte[] rasterHeader = new byte[1796];
void HeaderInt(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(rasterHeader.AsSpan(offset), value);
HeaderInt(276, 300); HeaderInt(280, 300); HeaderInt(372, 2); HeaderInt(376, 2);
HeaderInt(384, 8); HeaderInt(388, 8); HeaderInt(392, 2); HeaderInt(400, 18);
using var rasterBytes = new MemoryStream();
rasterBytes.Write(Encoding.ASCII.GetBytes("RaS2")); rasterBytes.Write(rasterHeader);
rasterBytes.Write(new byte[] { 1, 1, 255 }); rasterBytes.Position = 0;
var raster = new PwgRaster(rasterBytes);
var page = raster.ReadPage();
if (page is null || page.Gray.Length != 4 || page.Gray.Any(b => b != 255) || raster.ReadPage() is not null)
    throw new Exception("Raster inválido.");
Console.WriteLine("OK: raster PWG cinza decodificado");

using var ipp = new IppHost("Impressora simulada", Console.WriteLine, 0);
ipp.Authorize(IPAddress.Loopback);
using var http = new HttpClient();
byte[] Request(ushort operation, int requestId) => new byte[]
    { 2, 0, (byte)(operation >> 8), (byte)operation, 0, 0, 0, (byte)requestId, 1, 3 };
async Task<byte[]> IppCall(ushort operation, int requestId)
{
    using var content = new ByteArrayContent(Request(operation, requestId));
    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/ipp");
    using var result = await http.PostAsync($"http://127.0.0.1:{ipp.Port}/ipp/print", content);
    result.EnsureSuccessStatusCode();
    return await result.Content.ReadAsByteArrayAsync();
}
byte[] capabilities = await IppCall(11, 1);
if (BinaryPrimitives.ReadUInt16BigEndian(capabilities.AsSpan(2)) != 0 ||
    !Encoding.UTF8.GetString(capabilities).Contains("image/pwg-raster"))
    throw new Exception("Capacidades IPP inválidas.");
byte[] create = await IppCall(5, 2);
if (BinaryPrimitives.ReadUInt16BigEndian(create.AsSpan(2)) != 0 ||
    !Encoding.UTF8.GetString(create).Contains("job-id"))
    throw new Exception("Criação de trabalho IPP falhou.");
Console.WriteLine("OK: consulta IPP e criação de trabalho em loopback");
using var proxy = new IppProxy(0, Console.WriteLine, ipp.Port);
proxy.Update(IPAddress.Loopback);
using var proxyContent = new ByteArrayContent(Request(11, 3));
using var proxyResponse = await http.PostAsync($"http://127.0.0.1:{proxy.Port}/ipp/print", proxyContent);
proxyResponse.EnsureSuccessStatusCode();
byte[] forwarded = await proxyResponse.Content.ReadAsByteArrayAsync();
if (BinaryPrimitives.ReadUInt16BigEndian(forwarded.AsSpan(2)) != 0) throw new Exception("Proxy IPP falhou.");
Console.WriteLine("OK: proxy IPP encaminha consultas ao host");

sealed class FakeLpdQueue : ILpdQueue
{
    public string QueueName => "teste";
    public byte[]? Data { get; private set; }
    public TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<string?> StageLpr(Stream input, long length, CancellationToken ct)
    {
        Data = new byte[(int)length];
        await input.ReadExactlyAsync(Data, ct);
        return "fake";
    }
    public Task DeliverLpr(string path) { Delivered.TrySetResult(); return Task.CompletedTask; }
    public void RejectLpr(string path) { }
}
