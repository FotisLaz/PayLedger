using System.Linq.Expressions;

using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Accounts;

public sealed class AccountQueries(PayLedgerDbContext db)
{
    private static readonly Expression<Func<Account, AccountDto>> ToDto = a =>
        new AccountDto(a.Id, a.OwnerId, a.Name, a.Currency.Code, a.Balance, a.OverdraftLimit, a.CreatedAt);

    public Task<AccountDto?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Accounts.AsNoTracking()
            .Where(a => a.Id == id)
            .Select(ToDto)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<AccountPage> ListByOwnerAsync(Guid ownerId, AccountCursor? after, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var query = db.Accounts.AsNoTracking().Where(a => a.OwnerId == ownerId);

        if (after is not null)
        {
            query = query.Where(a => a.CreatedAt > after.CreatedAt || (a.CreatedAt == after.CreatedAt && a.Id.CompareTo(after.Id) > 0));
        }

        // One extra row tells us whether there is a next page without a COUNT query.
        var rows = await query
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .Take(limit + 1)
            .Select(ToDto)
            .ToListAsync(cancellationToken);

        if (rows.Count <= limit)
        {
            return new AccountPage(rows, null);
        }

        rows.RemoveAt(limit);
        var last = rows[^1];
        return new AccountPage(rows, new AccountCursor(last.CreatedAt, last.Id));
    }
}