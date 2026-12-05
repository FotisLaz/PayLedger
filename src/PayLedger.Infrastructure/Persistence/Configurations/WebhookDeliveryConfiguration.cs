using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Outbox;
using PayLedger.Core.Webhooks;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    // A literal, never a parameter, so the claim query can match the filtered index. OutboxStore uses the same text.
    public const string PendingFilter = "[Status] = 'Pending'";
    public const string PendingIndex = "IX_WebhookDeliveries_Pending";

    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("WebhookDeliveries", t => t.HasCheckConstraint("CK_WebhookDeliveries_Attempts_NotNegative", "[Attempts] >= 0"));

        // Clustered on the immutable creation order, like OutboxMessages. NextAttemptAt changes on every claim and
        // failure, so clustering on it would move the whole row each time.
        builder.HasKey(d => d.Id).IsClustered(false);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.HasIndex(d => new { d.CreatedAt, d.Id }).IsClustered().HasDatabaseName("IX_WebhookDeliveries_CreatedAt");

        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(d => d.LockToken).IsConcurrencyToken();
        builder.Property(d => d.LastError).HasMaxLength(WebhookDelivery.MaxErrorLength);
        builder.Property(d => d.NextAttemptAt).HasPrecision(7);
        builder.Property(d => d.CreatedAt).HasPrecision(7);
        builder.Property(d => d.CompletedAt).HasPrecision(7);

        // One delivery per event and subscription, even if two expansions of the same message ever overlapped.
        builder.HasIndex(d => new { d.OutboxMessageId, d.SubscriptionId }).IsUnique();

        // The claim reads Attempts to add one to it. Without it in the index each claimed row needs a lookup, and
        // the optimizer scans the clustered index instead. Every column the claim reads has to be here.
        builder.HasIndex(d => d.NextAttemptAt)
            .HasFilter(PendingFilter)
            .IncludeProperties(d => d.Attempts)
            .HasDatabaseName(PendingIndex);

        builder.HasOne<OutboxMessage>().WithMany().HasForeignKey(d => d.OutboxMessageId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WebhookSubscription>().WithMany().HasForeignKey(d => d.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}