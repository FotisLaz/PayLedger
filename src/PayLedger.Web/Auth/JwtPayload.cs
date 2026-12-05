using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace PayLedger.Web.Auth;

// Reads the claims the dashboard needs from the API's token. The signature isn't checked: the token came straight
// from the API, and the API checks it on every call, so a forged role could only change what the UI shows.
public sealed record JwtPayload(string Subject, string Role)
{
    public static bool TryRead(string token, [NotNullWhen(true)] out JwtPayload? payload)
    {
        payload = null;
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && String(root, SessionClaims.Subject) is { } subject
                && String(root, SessionClaims.Role) is { } role)
            {
                payload = new JwtPayload(subject, role);
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
        }

        return payload is not null;
    }

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}