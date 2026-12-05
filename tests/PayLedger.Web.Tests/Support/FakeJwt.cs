using System.Buffers.Text;
using System.Text.Json;

namespace PayLedger.Web.Tests.Support;

// Shaped like the API's token. The dashboard never checks the signature, so any third part will do; a unique one
// makes it easy to search the HTML and the logs for the token.
public static class FakeJwt
{
    public static string Create(string role, Guid? subject = null)
    {
        var header = Encode(new { alg = "HS256", typ = "JWT" });
        var payload = Encode(new { sub = (subject ?? Guid.NewGuid()).ToString(), role });
        return $"{header}.{payload}.sig{Guid.NewGuid():N}";
    }

    private static string Encode(object value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
}