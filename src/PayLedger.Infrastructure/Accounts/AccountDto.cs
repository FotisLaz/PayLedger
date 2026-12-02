namespace PayLedger.Infrastructure.Accounts;

public sealed record AccountDto(
    Guid Id,
    Guid? OwnerId,
    string Name,
    string Currency,
    long Balance,
    long OverdraftLimit,
    DateTimeOffset CreatedAt);