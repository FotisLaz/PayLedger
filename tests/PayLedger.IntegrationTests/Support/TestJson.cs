using System.Text.Json;
using System.Text.Json.Serialization;

namespace PayLedger.IntegrationTests.Support;

// The API writes enums as names, so tests read responses with the same converter.
public static class TestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}