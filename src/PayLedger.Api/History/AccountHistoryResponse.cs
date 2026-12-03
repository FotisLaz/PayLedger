using PayLedger.Infrastructure.History;

namespace PayLedger.Api.History;

public sealed record AccountHistoryResponse(IReadOnlyList<AccountHistoryEntryDto> Items, string? NextCursor);