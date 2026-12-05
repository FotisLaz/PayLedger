namespace PayLedger.Web.Api;

public sealed record Transfer(
    Guid Id,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    long Amount,
    string Currency,
    DateTimeOffset CreatedAt);