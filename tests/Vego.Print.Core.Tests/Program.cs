using Vego.Print.Core;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("Falhou: " + name);
    Console.WriteLine("OK: " + name);
}

const string key = "chave-de-teste-123456789";
var message = Protocol.Create("test", "host-1", "PC", "HP", Guid.NewGuid().ToString());
byte[] packet = Protocol.Encode(message, key);
Check(Protocol.TryDecode(packet, key, out var decoded) && decoded == message, "ida e volta");
Check(!Protocol.TryDecode(packet, "outra-chave", out _), "chave incorreta recusada");
Check(!Protocol.TryDecode(new byte[] { 1, 2, 3 }, key, out _), "pacote inválido recusado");
Check(!Protocol.TryDecode(new byte[Protocol.MaxPacket + 1], key, out _), "limite de tamanho");
var old = message with { Timestamp = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds() };
Check(!Protocol.TryDecode(Protocol.Encode(old, key), key, out _), "mensagem expirada");
var future = message with { Timestamp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() };
Check(!Protocol.TryDecode(Protocol.Encode(future, key), key, out _), "relógio fora da janela");
var tampered = System.Text.Encoding.UTF8.GetString(packet).Replace("Payload", "Invalid");
Check(!Protocol.TryDecode(System.Text.Encoding.UTF8.GetBytes(tampered), key, out _), "pacote alterado");

byte[] document = new byte[150000];
Random.Shared.NextBytes(document);
using var encrypted = new MemoryStream();
await SecureTransfer.SendAsync(new MemoryStream(document), encrypted, key, message.Nonce, default);
encrypted.Position = 0;
using var restored = new MemoryStream();
long length = await SecureTransfer.ReceiveAsync(encrypted, restored, key, message.Nonce, default);
Check(length == document.Length && restored.ToArray().SequenceEqual(document), "transferência criptografada");
byte[] corrupt = encrypted.ToArray();
corrupt[12] ^= 1;
bool rejected = false;
try { await SecureTransfer.ReceiveAsync(new MemoryStream(corrupt), Stream.Null, key, message.Nonce, default); }
catch (System.Security.Cryptography.CryptographicException) { rejected = true; }
Check(rejected, "transferência alterada recusada");
