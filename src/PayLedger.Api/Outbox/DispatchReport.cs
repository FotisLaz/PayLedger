namespace PayLedger.Api.Outbox;

public sealed record DispatchReport(int Expanded, int Delivered, int Failed, int DeadLettered, int Cancelled, int LostClaims);