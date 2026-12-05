namespace PayLedger.Web.Api;

public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Items, string? NextCursor);