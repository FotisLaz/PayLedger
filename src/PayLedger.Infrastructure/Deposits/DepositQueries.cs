using Microsoft.EntityFrameworkCore;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Deposits;

public sealed class DepositQueries(PayLedgerDbContext db)
{
    public Task<DepositDto?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Deposits.AsNoTracking()
            .Where(d => d.Id == id)
            .Select(d => new DepositDto(
                d.Id, d.AccountId, d.Amount, d.Currency.Code, d.Status, d.FailureReason, d.LedgerTransactionId, d.CreatedAt, d.CompletedAt))
            .SingleOrDefaultAsync(cancellationToken);
}