using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> builder)
    {
        builder.ToTable("LedgerEntries", t => t.HasCheckConstraint("CK_LedgerEntries_Amount_NotZero", "[Amount] <> 0"));

        // Guid v7 ids are not sequential in SQL Server's uniqueidentifier sort order, so the table is
        // clustered on the per-account history order instead of the primary key.
        builder.HasKey(e => e.Id).IsClustered(false);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.HasIndex(e => new { e.AccountId, e.CreatedAt, e.Id })
            .IsClustered()
            .HasDatabaseName("IX_LedgerEntries_AccountId_CreatedAt");

        builder.Property(e => e.Currency).HasConversion<CurrencyConverter>().HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(e => e.CreatedAt).HasPrecision(7);

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(e => e.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}