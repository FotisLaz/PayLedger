using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Outbox;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    // A literal, never a parameter, so the claim query can match the filtered index. OutboxStore uses the same text.
    public const string PendingFilter = "[ProcessedAt] IS NULL";
    public const string PendingIndex = "IX_OutboxMessages_Pending";

    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");

        // Guid v7 ids are not sequential in SQL Server's uniqueidentifier sort order, so the table is clustered on
        // the immutable creation order and inserts go to the last page.
        builder.HasKey(m => m.Id).IsClustered(false);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.HasIndex(m => new { m.CreatedAt, m.Id }).IsClustered().HasDatabaseName("IX_OutboxMessages_CreatedAt");

        builder.Property(m => m.Type).HasMaxLength(WebhookEventTypes.MaxLength).IsUnicode(false);
        builder.Property(m => m.CreatedAt).HasPrecision(7);
        builder.Property(m => m.NextAttemptAt).HasPrecision(7);
        builder.Property(m => m.ProcessedAt).HasPrecision(7);
        builder.Property(m => m.TraceParent).HasMaxLength(OutboxMessage.TraceParentLength).IsUnicode(false);

        // Processed messages leave this index, so the claim and the pending count seek a structure as small as the
        // backlog. SQL Server still checks the IS NULL filter on every row it reads, so ProcessedAt has to be in the
        // index. Without it each row needs a lookup, and the optimizer scans the clustered index instead.
        builder.HasIndex(m => m.NextAttemptAt)
            .HasFilter(PendingFilter)
            .IncludeProperties(m => m.ProcessedAt)
            .HasDatabaseName(PendingIndex);
    }
}