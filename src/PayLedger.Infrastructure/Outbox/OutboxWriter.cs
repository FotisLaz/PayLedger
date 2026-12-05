using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Outbox;

// Adds an event to the change tracker and nothing else, so it commits with the caller's SaveChanges or not at all.
// It never reads subscriptions: who receives the event is decided later by the dispatcher.
public sealed class OutboxWriter(PayLedgerDbContext db, TimeProvider timeProvider)
{
    // Set on the span that wrote the event and on every span that delivers it, so a search for it finds both.
    public const string EventIdTag = "payledger.event_id";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public OutboxMessage Enqueue<T>(string type, T data)
    {
        var message = OutboxMessage.Create(
            type,
            (id, createdAt) => JsonSerializer.Serialize(new Envelope<T>(id, type, createdAt, data), Json),
            timeProvider,
            Activity.Current?.Id);
        db.OutboxMessages.Add(message);
        Activity.Current?.SetTag(EventIdTag, message.Id.ToString());
        return message;
    }

    private sealed record Envelope<T>(Guid Id, string Type, DateTimeOffset CreatedAt, T Data);
}