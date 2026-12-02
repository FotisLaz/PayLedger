using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Idempotency;
using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyRecords");

        builder.HasKey(r => new { r.UserId, r.Key });

        // Binary collation, so "abc" and "ABC" are different keys, as clients expect.
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.MaxKeyLength).IsUnicode(false).UseCollation("Latin1_General_BIN2");
        builder.Property(r => r.RequestHash).HasMaxLength(IdempotencyRecord.RequestHashLength).IsFixedLength();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(r => r.ClaimToken).IsConcurrencyToken();
        builder.Property(r => r.LockedUntil).HasPrecision(7);
        builder.Property(r => r.CreatedAt).HasPrecision(7);
        builder.Property(r => r.CompletedAt).HasPrecision(7);
        builder.Property(r => r.ResponseContentType).HasMaxLength(100).IsUnicode(false);
        builder.Ignore(r => r.Response);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}