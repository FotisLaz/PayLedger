using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using PayLedger.Core.Ledger;
using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Persistence;

public sealed class DevDataSeeder(PayLedgerDbContext db, TimeProvider timeProvider, IOptions<DatabaseOptions> options)
{
    // Treasury accounts stand in for money that enters from outside, so they are allowed to go negative.
    private const long TreasuryOverdraftLimit = 1_000_000_000_00;

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Accounts.AnyAsync(cancellationToken) || await db.Users.AnyAsync(cancellationToken))
        {
            return;
        }

        var eur = Currency.From("EUR");
        var usd = Currency.From("USD");

        // Hashing is deliberately slow, so the three demo users share one hash of the same password.
        var passwordHash = PasswordHasher.Hash(options.Value.DemoUserPassword!);
        var alice = User.Register("alice", UserRole.Customer, passwordHash, timeProvider);
        var bob = User.Register("bob", UserRole.Customer, passwordHash, timeProvider);
        var admin = User.Register("admin", UserRole.Admin, passwordHash, timeProvider);

        var treasuryEur = Account.Open("Treasury EUR", eur, timeProvider, TreasuryOverdraftLimit);
        var treasuryUsd = Account.Open("Treasury USD", usd, timeProvider, TreasuryOverdraftLimit);
        var aliceEur = Account.Open("Alice EUR", eur, timeProvider, ownerId: alice.Id);
        var bobEur = Account.Open("Bob EUR", eur, timeProvider, ownerId: bob.Id);
        var aliceUsd = Account.Open("Alice USD", usd, timeProvider, ownerId: alice.Id);
        var bobUsd = Account.Open("Bob USD", usd, timeProvider, ownerId: bob.Id);

        db.Users.AddRange(alice, bob, admin);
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