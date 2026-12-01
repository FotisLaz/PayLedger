using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.Persistence;

public sealed class DevDataSeeder(PayLedgerDbContext db, TimeProvider timeProvider)
{
    // Treasury accounts stand in for money that enters from outside, so they are allowed to go negative.
    private const long TreasuryOverdraftLimit = 1_000_000_000_00;

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Accounts.AnyAsync(cancellationToken))
        {
            return;
        }

        var eur = Currency.From("EUR");
        var usd = Currency.From("USD");

        var treasuryEur = Account.Open("Treasury EUR", eur, timeProvider, TreasuryOverdraftLimit);
        var treasuryUsd = Account.Open("Treasury USD", usd, timeProvider, TreasuryOverdraftLimit);
        var aliceEur = Account.Open("Alice EUR", eur, timeProvider);
        var bobEur = Account.Open("Bob EUR", eur, timeProvider);
        var aliceUsd = Account.Open("Alice USD", usd, timeProvider);
        var bobUsd = Account.Open("Bob USD", usd, timeProvider);

        db.Accounts.AddRange(treasuryEur, treasuryUsd, aliceEur, bobEur, aliceUsd, bobUsd);
        db.LedgerTransactions.AddRange(
            OpeningBalance(treasuryEur, aliceEur, 1_000_00),
            OpeningBalance(treasuryEur, bobEur, 250_00),
            OpeningBalance(treasuryUsd, aliceUsd, 500_00),
            OpeningBalance(treasuryUsd, bobUsd, 75_50));

        await db.SaveChangesAsync(cancellationToken);
    }

    private LedgerTransaction OpeningBalance(Account treasury, Account account, long amount) =>
        LedgerTransaction.Post(
            LedgerTransactionType.OpeningBalance,
            [
                new Posting(treasury, new Money(-amount, treasury.Currency)),
                new Posting(account, new Money(amount, account.Currency)),
            ],
            timeProvider);
}