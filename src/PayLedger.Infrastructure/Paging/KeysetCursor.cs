namespace PayLedger.Infrastructure.Paging;

public sealed record KeysetCursor(DateTimeOffset CreatedAt, Guid Id);