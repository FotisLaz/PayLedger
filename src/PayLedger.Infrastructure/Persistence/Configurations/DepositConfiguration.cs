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
        builder.Ignore(d => d.Money);

        // A retried request with the same Idempotency-Key finds this deposit instead of creating a second one.
        builder.HasIndex(d => new { d.RequestedBy, d.IdempotencyKey }).IsUnique();
        builder.HasIndex(d => d.ProviderChargeId).IsUnique().HasFilter("[ProviderChargeId] IS NOT NULL");

        builder.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<LedgerTransaction>().WithMany().HasForeignKey(d => d.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);

        // A webhook and the request that created the deposit can both update it; the rowversion makes the later one retry.
        builder.Property<byte[]>(RowVersion).IsRowVersion();
    }
}