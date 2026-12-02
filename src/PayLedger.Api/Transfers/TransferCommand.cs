using PayLedger.Core.Ledger;

namespace PayLedger.Api.Transfers;

public sealed record TransferCommand(Guid SourceAccountId, Guid DestinationAccountId, Money Amount);