using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace mirror.Services;

public sealed class TaskHasher
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public string HashPayload(object? payload)
    {
        // Keep it deterministic enough for dev; if you need strict canonical JSON,
        // normalize property ordering before hashing.
        var json = payload is null ? "null" : JsonSerializer.Serialize(payload, _json);
        var bytes = Encoding.UTF8.GetBytes(json);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public string HashJson(JsonDocument? payload)
    {
        if (payload is null) return HashPayload(null);
        return HashPayload(payload.RootElement);
    }
}

