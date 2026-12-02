using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLedger.Api.Idempotency;

// Hashes the bound model rather than the raw body, so whitespace and property order don't make two requests differ.
public static class RequestFingerprint
{
    public static byte[] Compute<T>(string method, string route, T body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{method} {route}\n"));
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web));
        return hash.GetHashAndReset();
    }
}