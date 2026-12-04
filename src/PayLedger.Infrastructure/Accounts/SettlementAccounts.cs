using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Accounts;

public sealed class SettlementAccounts(PayLedgerDbContext db, TimeProvider timeProvider)
{
    // Created on first use and committed on its own, before the caller's work starts. If that work fails,
    // an empty settlement account is left behind, which is harmless. Two first uses race on the unique index.
    public async Task<Guid> GetOrCreateAsync(Currency currency, CancellationToken cancellationToken)
    {
        if (await FindAsync(currency, cancellationToken) is { } existing)
        {
            return existing;
        }

        var account = Account.OpenSystem(SystemPurpose.ProviderSettlement, currency, timeProvider);
        db.Accounts.Add(account);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return account.Id;
        }
        catch (DbUpdateException ex) when (SqlErrors.IsUniqueViolation(ex))
        {
            db.Entry(account).State = EntityState.Detached;
            return await FindAsync(currency, cancellationToken)
                ?? throw new InvalidOperationException($"The {currency} settlement account was created and then disappeared.");
        }
    }

    private Task<Guid?> FindAsync(Currency currency, CancellationToken cancellationToken) =>
        db.Accounts.AsNoTracking()
            .Where(a => a.SystemPurpose == SystemPurpose.ProviderSettlement && a.Currency == currency)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(cancellationToken);
}