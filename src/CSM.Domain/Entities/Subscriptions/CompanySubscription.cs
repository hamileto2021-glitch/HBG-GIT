using CSM.Domain.Common;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class CompanySubscription : BaseEntity
{
    public Guid CompanyId { get; set; }
    public Company Company { get; set; } = null!;

    public Guid SubscriptionPlanId { get; set; }
    public SubscriptionPlan SubscriptionPlan { get; set; } = null!;

    public SubscriptionStatus Status { get; set; }
    public SubscriptionBillingCycle BillingCycle { get; set; }
    public SubscriptionPaymentMethod? PaymentMethod { get; set; }

    public string CurrencyCode { get; set; } = string.Empty;
    public decimal PriceAmount { get; set; }

    public DateTime StartedAtUtc { get; set; }
    public DateTime CurrentPeriodStartUtc { get; set; }
    public DateTime CurrentPeriodEndUtc { get; set; }

    public DateTime? TrialStartedAtUtc { get; set; }
    public DateTime? TrialEndsAtUtc { get; set; }
    public DateTime? GracePeriodEndsAtUtc { get; set; }

    public bool AutoRenew { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public DateTime? CancelledAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<SubscriptionBillingPeriod> BillingPeriods { get; set; }
        = new List<SubscriptionBillingPeriod>();
}
