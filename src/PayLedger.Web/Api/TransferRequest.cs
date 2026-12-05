namespace PayLedger.Web.Api;

// A record, so two submissions with the same values compare equal. TransferKeyStore relies on that.
public sealed record TransferRequest(Guid SourceAccountId, Guid DestinationAccountId, long Amount, string Currency);