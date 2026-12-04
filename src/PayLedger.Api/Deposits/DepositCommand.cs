using PayLedger.Core.Ledger;

namespace PayLedger.Api.Deposits;

public sealed record DepositCommand(Guid AccountId, Guid RequestedBy, string IdempotencyKey, Money Amount);