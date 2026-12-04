using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Ledger;
using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public const string RowVersion = "RowVersion";

    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts", t =>
        {
            t.HasCheckConstraint("CK_Accounts_OverdraftLimit_NotNegative", "[OverdraftLimit] >= 0");
            t.HasCheckConstraint("CK_Accounts_Balance_WithinOverdraft", "[Balance] >= -[OverdraftLimit]");
            t.HasCheckConstraint("CK_Accounts_SystemPurpose_NoOwner", "[SystemPurpose] IS NULL OR [OwnerId] IS NULL");
        });

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Name).HasMaxLength(Account.MaxNameLength);
        builder.Property(a => a.Currency).HasConversion<CurrencyConverter>().HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(a => a.CreatedAt).HasPrecision(7);
        builder.Property(a => a.SystemPurpose).HasConversion<string>().HasMaxLength(32).IsUnicode(false);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(a => a.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.OwnerId, a.CreatedAt, a.Id }).HasDatabaseName("IX_Accounts_OwnerId_CreatedAt");
        builder.HasIndex(a => new { a.SystemPurpose, a.Currency })
            .IsUnique()
            .HasFilter("[SystemPurpose] IS NOT NULL")
            .HasDatabaseName("IX_Accounts_SystemPurpose_Currency");

        // Shadow property so the domain model stays free of persistence concerns.
        builder.Property<byte[]>(RowVersion).IsRowVersion();
    }
}