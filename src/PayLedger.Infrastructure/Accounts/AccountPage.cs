namespace PayLedger.Infrastructure.Accounts;

public sealed record AccountPage(IReadOnlyList<AccountDto> Items, AccountCursor? Next);

public sealed record AccountCursor(DateTimeOffset CreatedAt, Guid Id);