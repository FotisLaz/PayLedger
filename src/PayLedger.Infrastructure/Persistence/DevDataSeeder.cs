using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Core.Webhooks;
using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.Infrastructure.Persistence;

public sealed class DevDataSeeder(
    PayLedgerDbContext db,
    TimeProvider timeProvider,
    IOptions<DatabaseOptions> options,
    IOptions<WebhookOptions> webhookOptions)
{
    public const string SmokeUserName = "smoke";

    private static readonly string[] DemoUserNames = ["alice", "bob", "admin", SmokeUserName];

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

        var treasuryEur = Account.OpenSystem(SystemPurpose.Treasury, eur, timeProvider);
        var treasuryUsd = Account.OpenSystem(SystemPurpose.Treasury, usd, timeProvider);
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

    // Adds the smoke run's own user, so its accounts and transfers stay out of the other users' history, and gives every
    // demo user the configured password when that has changed.
    public async Task SyncDemoUsersAsync(CancellationToken cancellationToken)
    {
        var password = options.Value.DemoUserPassword!;
        var passwordHash = PasswordHasher.Hash(password);
        var users = await db.Users.Where(u => DemoUserNames.Contains(u.UserName)).ToListAsync(cancellationToken);

        foreach (var user in users.Where(u => !PasswordHasher.Verify(password, u.PasswordHash)))
        {
            user.ChangePasswordHash(passwordHash);
        }

        if (users.All(u => u.UserName != SmokeUserName))
        {
            db.Users.Add(User.Register(SmokeUserName, UserRole.Customer, passwordHash, timeProvider));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    // Runs whenever a demo subscriber is configured, even on a database that was seeded before. It creates the
    // subscription once and afterwards only keeps its secret up to date.
    public async Task SeedDemoSubscriberAsync(CancellationToken cancellationToken)
    {
        var demo = webhookOptions.Value.DemoSubscriber;
        if (demo.Url is null)
        {
            return;
        }

        var url = demo.Url.AbsoluteUri;
        var existing = await db.WebhookSubscriptions.Where(s => s.Url == url).ToListAsync(cancellationToken);
        if (existing.Count == 0)
        {
            db.WebhookSubscriptions.Add(WebhookSubscription.Create(demo.Url, demo.Secret!, timeProvider));
        }

        foreach (var subscription in existing.Where(s => s.IsActive))
        {
            subscription.ReplaceSecret(demo.Secret!);
        }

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