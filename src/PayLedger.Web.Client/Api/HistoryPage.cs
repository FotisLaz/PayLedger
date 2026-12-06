namespace PayLedger.Web.Client.Api;

public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Items, string? NextCursor);