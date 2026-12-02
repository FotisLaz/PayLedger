namespace PayLedger.Core.Idempotency;

public sealed record StoredResponse(int StatusCode, string ContentType, string Body);