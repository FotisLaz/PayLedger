using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Ledger;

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
        });

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Name).HasMaxLength(Account.MaxNameLength);
        builder.Property(a => a.Currency).HasConversion<CurrencyConverter>().HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(a => a.CreatedAt).HasPrecision(7);

        // Shadow property so the domain model stays free of persistence concerns.
        builder.Property<byte[]>(RowVersion).IsRowVersion();
    }
}