using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSM.Infrastructure.Persistence.Configurations;

public sealed class SubscriptionGatewayEventConfiguration
    : IEntityTypeConfiguration<SubscriptionGatewayEvent>
{
    public void Configure(EntityTypeBuilder<SubscriptionGatewayEvent> b)
    {
        b.ToTable("SubscriptionGatewayEvents");
        b.HasKey(x => x.Id);

        b.Property(x => x.ProviderCode).HasMaxLength(60).IsRequired();
        b.Property(x => x.ProviderEventId).HasMaxLength(200).IsRequired();
        b.Property(x => x.ProviderTransactionId).HasMaxLength(200);
        b.Property(x => x.MerchantReference).HasMaxLength(200).IsRequired();

        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.ProviderStatus).HasMaxLength(100).IsRequired();
        b.Property(x => x.PayloadSha256).HasMaxLength(64).IsRequired();
        b.Property(x => x.ProcessingStatus).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ProcessingAttempts).IsConcurrencyToken();
        b.Property(x => x.FailureReason).HasMaxLength(1000);

        b.HasIndex(x => new { x.ProviderCode, x.ProviderEventId }).IsUnique();
        b.HasIndex(x => new { x.SubscriptionPaymentId, x.ReceivedAtUtc });
        b.HasIndex(x => new { x.ProcessingStatus, x.ReceivedAtUtc });

        b.HasOne<Company>()
            .WithMany()
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne<SubscriptionPayment>()
            .WithMany()
            .HasForeignKey(x => x.SubscriptionPaymentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
