using PayLedger.Infrastructure.Accounts;

namespace PayLedger.Api.Accounts;

public sealed record AccountListResponse(IReadOnlyList<AccountDto> Items, string? NextCursor);