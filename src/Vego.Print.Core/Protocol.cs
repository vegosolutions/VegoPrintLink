using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vego.Print.Core;

public sealed record Message(string Kind, string HostId, string HostName, string Printer,
    string JobId, long Timestamp, string Nonce, bool Success = false, string Detail = "", string Driver = "");

public static class Protocol
{
    public const int MaxPacket = 16384;
    private sealed record Envelope(string Payload, string Mac);

    public static Message Create(string kind, string hostId, string hostName, string printer,
        string jobId = "", bool success = false, string detail = "", string driver = "") =>
        new(kind, hostId, hostName, printer, jobId, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), success, detail, driver);

    public static byte[] Encode(Message message, string key)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), payload);
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload), Convert.ToHexString(mac)));
    }

    public static bool TryDecode(byte[] packet, string key, out Message? message)
    {
        message = null;
        if (packet.Length > MaxPacket || string.IsNullOrEmpty(key)) return false;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(packet);
            if (envelope?.Payload is null || envelope.Mac is null) return false;
            byte[] payload = Convert.FromBase64String(envelope.Payload);
            byte[] supplied = Convert.FromHexString(envelope.Mac);
            byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), payload);
            if (!CryptographicOperations.FixedTimeEquals(expected, supplied)) return false;
            var parsed = JsonSerializer.Deserialize<Message>(payload);
            if (parsed is null || string.IsNullOrEmpty(parsed.Kind) || string.IsNullOrEmpty(parsed.Nonce)
                || parsed.Nonce.Length != 32 || parsed.HostId is null || parsed.HostName is null
                || parsed.Printer is null || parsed.JobId is null || parsed.Detail is null || parsed.Driver is null) return false;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (parsed.Timestamp < now - 60 || parsed.Timestamp > now + 60) return false;
            message = parsed;
            return true;
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
        {
            return false;
        }
    }
}
