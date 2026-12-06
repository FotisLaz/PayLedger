using System.Text.Json;
using System.Text.Json.Serialization;

using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Client.History;

// Source-generated, so WebAssembly's trimmed build reads the BFF's JSON without reflection.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Account))]
[JsonSerializable(typeof(HistoryPage))]
internal sealed partial class BffJsonContext : JsonSerializerContext;