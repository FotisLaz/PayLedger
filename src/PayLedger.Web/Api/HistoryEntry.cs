namespace PayLedger.Web.Api;

public sealed record HistoryEntry(Guid EntryId, Guid TransactionId, string Type, long Amount, string Currency, DateTimeOffset CreatedAt);