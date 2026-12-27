using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSM.Infrastructure.Persistence.Configurations;

public sealed class SubscriptionPlanConfiguration : IEntityTypeConfiguration<SubscriptionPlan>
{
    public void Configure(EntityTypeBuilder<SubscriptionPlan> b)
    {
        b.ToTable("SubscriptionPlans");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class SubscriptionFeatureConfiguration : IEntityTypeConfiguration<SubscriptionFeature>
{
    public void Configure(EntityTypeBuilder<SubscriptionFeature> b)
    {
        b.ToTable("SubscriptionFeatures");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(80).IsRequired();
        b.Property(x => x.Name).HasMaxLength(160).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Category).HasMaxLength(80).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class SubscriptionPlanFeatureConfiguration : IEntityTypeConfiguration<SubscriptionPlanFeature>
{
    public void Configure(EntityTypeBuilder<SubscriptionPlanFeature> b)
    {
        b.ToTable("SubscriptionPlanFeatures");
        b.HasKey(x => x.Id);
        b.Property(x => x.ConfigurationJson).HasMaxLength(4000);
        b.HasIndex(x => new { x.SubscriptionPlanId, x.SubscriptionFeatureId }).IsUnique();
        b.HasOne(x => x.SubscriptionPlan).WithMany()
            .HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.SubscriptionFeature).WithMany()
            .HasForeignKey(x => x.SubscriptionFeatureId).OnDelete(DeleteBehavior.Restrict);
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class SubscriptionPlanPriceConfiguration : IEntityTypeConfiguration<SubscriptionPlanPrice>
{
    public void Configure(EntityTypeBuilder<SubscriptionPlanPrice> b)
    {
        b.ToTable("SubscriptionPlanPrices");
        b.HasKey(x => x.Id);
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.BillingCycle).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(30);
        b.HasIndex(x => new
        {
            x.SubscriptionPlanId, x.BillingCycle, x.PaymentMethod, x.EffectiveFromUtc
        }).IsUnique();
        b.HasOne(x => x.SubscriptionPlan).WithMany()
            .HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class CompanySubscriptionConfiguration : IEntityTypeConfiguration<CompanySubscription>
{
    public void Configure(EntityTypeBuilder<CompanySubscription> b)
    {
        b.ToTable("CompanySubscriptions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.BillingCycle).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.PriceAmount).HasPrecision(19, 4);
        b.HasIndex(x => new { x.CompanyId, x.Status });
        b.HasIndex(x => x.CompanyId)
            .IsUnique()
            .HasFilter("\"Status\" IN ('Trialing', 'Active', 'PastDue', 'GracePeriod')");
        b.HasOne(x => x.Company).WithMany()
            .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.SubscriptionPlan).WithMany()
            .HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubscriptionBillingPeriodConfiguration : IEntityTypeConfiguration<SubscriptionBillingPeriod>
{
    public void Configure(EntityTypeBuilder<SubscriptionBillingPeriod> b)
    {
        b.ToTable("SubscriptionBillingPeriods");
        b.HasKey(x => x.Id);
        b.Property(x => x.BillingCycle).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PlanCodeSnapshot).HasMaxLength(40).IsRequired();
        b.Property(x => x.PlanNameSnapshot).HasMaxLength(120).IsRequired();
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.HasIndex(x => new { x.CompanySubscriptionId, x.PeriodStartUtc }).IsUnique();
        b.HasOne(x => x.CompanySubscription).WithMany(x => x.BillingPeriods)
            .HasForeignKey(x => x.CompanySubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubscriptionPaymentConfiguration : IEntityTypeConfiguration<SubscriptionPayment>
{
    public void Configure(EntityTypeBuilder<SubscriptionPayment> b)
    {
        b.ToTable("SubscriptionPayments");
        b.HasKey(x => x.Id);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.PaymentDate).HasColumnType("date");
        b.Property(x => x.BillingCycle).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PlanCodeSnapshot).HasMaxLength(40).IsRequired();
        b.Property(x => x.PlanNameSnapshot).HasMaxLength(120).IsRequired();
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.ProviderCode).HasMaxLength(60);
        b.Property(x => x.ProviderTransactionId).HasMaxLength(200);
        b.Property(x => x.ProviderCheckoutId).HasMaxLength(200);
        b.Property(x => x.CheckoutUrl).HasMaxLength(2000);
        b.Property(x => x.IdempotencyKey).HasMaxLength(200);
        b.Property(x => x.ProofSha256).HasMaxLength(64);
        b.Property(x => x.PaymentReference).HasMaxLength(200);
        b.Property(x => x.ProofDocumentUrl).HasMaxLength(1000);
        b.Property(x => x.RejectionReason).HasMaxLength(1000);
        b.Property(x => x.FailureReason).HasMaxLength(1000);
        b.HasIndex(x => new { x.CompanySubscriptionId, x.Status });
        b.HasIndex(x => new { x.ProviderCode, x.ProviderTransactionId })
            .IsUnique()
            .HasFilter("\"ProviderCode\" IS NOT NULL AND \"ProviderTransactionId\" IS NOT NULL");
        b.HasIndex(x => x.IdempotencyKey).IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL");
        b.HasOne(x => x.CompanySubscription).WithMany()
            .HasForeignKey(x => x.CompanySubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SubscriptionPlan>().WithMany()
            .HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SubscriptionBillingPeriod>().WithMany()
            .HasForeignKey(x => x.SubscriptionBillingPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubscriptionInvoiceConfiguration : IEntityTypeConfiguration<SubscriptionInvoice>
{
    public void Configure(EntityTypeBuilder<SubscriptionInvoice> b)
    {
        b.ToTable("SubscriptionInvoices");
        b.HasKey(x => x.Id);
        b.Property(x => x.InvoiceNumber).HasMaxLength(60).IsRequired();
        b.Property(x => x.PlanNameSnapshot).HasMaxLength(120).IsRequired();
        b.Property(x => x.Subtotal).HasPrecision(19, 4);
        b.Property(x => x.TaxAmount).HasPrecision(19, 4);
        b.Property(x => x.TotalAmount).HasPrecision(19, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.TaxDetailsJson).HasMaxLength(8000);
        b.Property(x => x.PaymentStatus).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.PdfDocumentUrl).HasMaxLength(1000);
        b.HasIndex(x => x.InvoiceNumber).IsUnique();
        b.HasIndex(x => new { x.CompanySubscriptionId, x.PaymentStatus });
        b.HasOne(x => x.CompanySubscription).WithMany()
            .HasForeignKey(x => x.CompanySubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SubscriptionBillingPeriod>().WithMany()
            .HasForeignKey(x => x.SubscriptionBillingPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubscriptionRefundConfiguration : IEntityTypeConfiguration<SubscriptionRefund>
{
    public void Configure(EntityTypeBuilder<SubscriptionRefund> b)
    {
        b.ToTable("SubscriptionRefunds");
        b.HasKey(x => x.Id);
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        b.Property(x => x.ProviderRefundReference).HasMaxLength(200);
        b.Property(x => x.IdempotencyKey).HasMaxLength(200);
        b.Property(x => x.Status).HasMaxLength(40).IsConcurrencyToken();
        b.HasIndex(x => x.SubscriptionPaymentId);
        b.HasIndex(x => new { x.SubscriptionPaymentId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL");
        b.HasOne(x => x.SubscriptionPayment).WithMany(x => x.Refunds)
            .HasForeignKey(x => x.SubscriptionPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubscriptionTaxRuleConfiguration : IEntityTypeConfiguration<SubscriptionTaxRule>
{
    public void Configure(EntityTypeBuilder<SubscriptionTaxRule> b)
    {
        b.ToTable("SubscriptionTaxRules");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.TaxCode).HasMaxLength(40).IsRequired();
        b.Property(x => x.Rate).HasPrecision(9, 6);
        b.HasIndex(x => x.TaxCode).IsUnique();
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class SubscriptionEventConfiguration : IEntityTypeConfiguration<SubscriptionEvent>
{
    public void Configure(EntityTypeBuilder<SubscriptionEvent> b)
    {
        b.ToTable("SubscriptionEvents");
        b.HasKey(x => x.Id);
        b.Property(x => x.EventType).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.Description).HasMaxLength(1000).IsRequired();
        b.Property(x => x.DetailsJson).HasMaxLength(8000);
        b.HasIndex(x => new { x.CompanyId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.CompanySubscriptionId, x.OccurredAtUtc });
        b.HasOne<Company>().WithMany()
            .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanySubscription>().WithMany()
            .HasForeignKey(x => x.CompanySubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}
