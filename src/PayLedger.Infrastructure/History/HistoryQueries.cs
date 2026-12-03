using Microsoft.EntityFrameworkCore;

using PayLedger.Infrastructure.Paging;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.History;

public sealed class HistoryQueries(PayLedgerDbContext db)
{
    // Newest first. The clustered index on (AccountId, CreatedAt, Id) serves this as a backward range seek.
    public async Task<KeysetPage<AccountHistoryEntryDto>> ListAsync(
        Guid accountId, HistoryFilter filter, KeysetCursor? after, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var entries = db.LedgerEntries.AsNoTracking().Where(e => e.AccountId == accountId);

        if (filter.From is { } from)
        {
            entries = entries.Where(e => e.CreatedAt >= from);
        }

        if (filter.To is { } to)
        {
            entries = entries.Where(e => e.CreatedAt < to);
        }

        if (after is not null)
        {
            entries = entries.Where(e => e.CreatedAt < after.CreatedAt || (e.CreatedAt == after.CreatedAt && e.Id.CompareTo(after.Id) < 0));
        }

        var rows = entries.Join(db.LedgerTransactions.AsNoTracking(), e => e.TransactionId, t => t.Id, (e, t) => new { Entry = e, t.Type });

        if (filter.Type is { } type)
        {
            rows = rows.Where(r => r.Type == type);
        }

        var page = await rows
            .OrderByDescending(r => r.Entry.CreatedAt)
            .ThenByDescending(r => r.Entry.Id)
            .Take(limit + 1)
            .Select(r => new AccountHistoryEntryDto(
                r.Entry.Id, r.Entry.TransactionId, r.Type, r.Entry.Amount, r.Entry.Currency.Code, r.Entry.CreatedAt))
            .ToListAsync(cancellationToken);

        return KeysetPage<AccountHistoryEntryDto>.FromRows(page, limit, r => new KeysetCursor(r.CreatedAt, r.EntryId));
    }
}