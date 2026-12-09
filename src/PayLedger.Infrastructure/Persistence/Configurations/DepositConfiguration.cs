using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Deposits;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class DepositConfiguration : IEntityTypeConfiguration<Deposit>
{
    public const string RowVersion = "RowVersion";

    // A literal, never a parameter, so the recovery claim and the overdue count can match the filtered index.
    public const string PendingFilter = "[Status] = 'Pending'";
    public const string RecoveryIndex = "IX_Deposits_Recovery";

    public void Configure(EntityTypeBuilder<Deposit> builder)
    {
        builder.ToTable("Deposits", t => t.HasCheckConstraint("CK_Deposits_Amount_Positive", "[Amount] > 0"));

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.IdempotencyKey).HasMaxLength(IdempotencyRecord.MaxKeyLength).IsUnicode(false).UseCollation("Latin1_General_BIN2");
        builder.Property(d => d.Currency).HasConversion<CurrencyConverter>().HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.ProviderChargeId).HasMaxLength(Deposit.MaxChargeIdLength).IsUnicode(false).UseCollation("Latin1_General_BIN2");
        builder.Property(d => d.FailureReason).HasMaxLength(Deposit.MaxFailureReasonLength);
        builder.Property(d => d.CreatedAt).HasPrecision(7);
        builder.Property(d => d.CompletedAt).HasPrecision(7);
        builder.Property(d => d.NextCheckAt).HasPrecision(7);
        builder.Ignore(d => d.Money);

        // A retried request with the same Idempotency-Key finds this deposit instead of creating a second one.
        builder.HasIndex(d => new { d.RequestedBy, d.IdempotencyKey }).IsUnique();
        builder.HasIndex(d => d.ProviderChargeId).IsUnique().HasFilter("[ProviderChargeId] IS NOT NULL");

        // Only Pending deposits are in it, so the recovery claim and the overdue count seek a structure as small as the
        // backlog. It holds every column they read, or the optimizer scans the table instead (postmortem 2026-12-05).
        builder.HasIndex(d => d.NextCheckAt)
            .HasFilter(PendingFilter)
            .IncludeProperties(d => new { d.CreatedAt, d.RecoveryChecks })
            .HasDatabaseName(RecoveryIndex);

        // The provider report reads a window of deposits by creation time.
        builder.HasIndex(d => d.CreatedAt)
            .IncludeProperties(d => new { d.Amount, d.Currency, d.Status, d.ProviderChargeId });

        builder.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<LedgerTransaction>().WithMany().HasForeignKey(d => d.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);

        // A webhook and the request that created the deposit can both update it; the rowversion makes the later one retry.
        builder.Property<byte[]>(RowVersion).IsRowVersion();
    }
}