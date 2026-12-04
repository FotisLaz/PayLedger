using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Deposits;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class ProcessedWebhookEventConfiguration : IEntityTypeConfiguration<ProcessedWebhookEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedWebhookEvent> builder)
    {
        builder.ToTable("ProcessedWebhookEvents");

        builder.HasKey(e => e.EventId);
        builder.Property(e => e.EventId).HasMaxLength(ProcessedWebhookEvent.MaxEventIdLength).IsUnicode(false).UseCollation("Latin1_General_BIN2");
        builder.Property(e => e.ProcessedAt).HasPrecision(7);

        builder.HasOne<Deposit>().WithMany().HasForeignKey(e => e.DepositId).OnDelete(DeleteBehavior.Restrict);
    }
}