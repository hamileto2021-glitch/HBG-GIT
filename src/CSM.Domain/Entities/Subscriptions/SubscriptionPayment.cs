using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionPayment : BaseEntity
{
    public Guid CompanySubscriptionId { get; set; }
    public CompanySubscription CompanySubscription { get; set; } = null!;

    public Guid? SubscriptionBillingPeriodId { get; set; }

    public Guid SubscriptionPlanId { get; set; }
    public SubscriptionBillingCycle BillingCycle { get; set; }
    public string PlanCodeSnapshot { get; set; } = string.Empty;
    public string PlanNameSnapshot { get; set; } = string.Empty;

    public SubscriptionPaymentMethod PaymentMethod { get; set; }
    public SubscriptionPaymentStatus Status { get; set; }

    public decimal Amount { get; set; }
    public DateOnly PaymentDate { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    public string? ProviderCode { get; set; }
    public string? ProviderTransactionId { get; set; }
    public string? ProviderCheckoutId { get; set; }
    public string? CheckoutUrl { get; set; }
    public DateTime? CheckoutExpiresAtUtc { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? ProofSha256 { get; set; }
    public string? PaymentReference { get; set; }
    public string? ProofDocumentUrl { get; set; }

    public string? RejectionReason { get; set; }
    public string? FailureReason { get; set; }

    public DateTime SubmittedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }

    public ICollection<SubscriptionRefund> Refunds { get; set; }
        = new List<SubscriptionRefund>();
}
