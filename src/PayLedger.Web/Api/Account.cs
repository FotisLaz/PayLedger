namespace PayLedger.Web.Api;

public sealed record Account(Guid Id, string Name, string Currency, long Balance, long OverdraftLimit, DateTimeOffset CreatedAt);