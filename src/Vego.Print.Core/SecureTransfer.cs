using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Vego.Print.Core;

public static class SecureTransfer
{
    public const long MaxJobBytes = 100L * 1024 * 1024;
    private const int Chunk = 65536;

    private static AesGcm Cipher(string key, string nonce)
    {
        byte[] master = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        byte[] derived = HMACSHA256.HashData(master, Encoding.ASCII.GetBytes(nonce));
        CryptographicOperations.ZeroMemory(master);
        var cipher = new AesGcm(derived, 16);
        CryptographicOperations.ZeroMemory(derived);
        return cipher;
    }

    private static byte[] Counter(ulong value)
    {
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), value);
        return nonce;
    }

    public static async Task SendAsync(Stream source, Stream target, string key, string nonce, CancellationToken ct)
    {
        using var cipher = Cipher(key, nonce);
        byte[] buffer = new byte[Chunk], header = new byte[4];
        ulong count = 0;
        long total = 0;
        while (true)
        {
            int n = await source.ReadAsync(buffer, ct);
            total += n;
            if (total > MaxJobBytes) throw new InvalidDataException("Trabalho excede 100 MB.");
            byte[] encrypted = new byte[n], tag = new byte[16];
            cipher.Encrypt(Counter(count++), buffer.AsSpan(0, n), encrypted, tag);
            BinaryPrimitives.WriteInt32BigEndian(header, n);
            await target.WriteAsync(header, ct);
            await target.WriteAsync(encrypted, ct);
            await target.WriteAsync(tag, ct);
            if (n == 0) break;
        }
    }

    public static async Task<long> ReceiveAsync(Stream source, Stream target, string key, string nonce, CancellationToken ct)
    {
        using var cipher = Cipher(key, nonce);
        byte[] header = new byte[4], tag = new byte[16];
        ulong count = 0;
        long total = 0;
        while (true)
        {
            await source.ReadExactlyAsync(header, ct);
            int n = BinaryPrimitives.ReadInt32BigEndian(header);
            if (n < 0 || n > Chunk || total + n > MaxJobBytes) throw new InvalidDataException("Tamanho inválido.");
            byte[] encrypted = new byte[n], plain = new byte[n];
            await source.ReadExactlyAsync(encrypted, ct);
            await source.ReadExactlyAsync(tag, ct);
            cipher.Decrypt(Counter(count++), encrypted, tag, plain);
            if (n == 0) return total;
            await target.WriteAsync(plain, ct);
            total += n;
        }
    }
}
