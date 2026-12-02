namespace PayLedger.Api.Transfers;

public sealed record TransferResponse(
    Guid Id,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    long Amount,
    string Currency,
    DateTimeOffset CreatedAt);