using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionBillingPeriod : BaseEntity
{
    public Guid CompanySubscriptionId { get; set; }
    public CompanySubscription CompanySubscription { get; set; } = null!;

    public DateTime PeriodStartUtc { get; set; }
    public DateTime PeriodEndUtc { get; set; }

    public SubscriptionBillingCycle BillingCycle { get; set; }
    public string PlanCodeSnapshot { get; set; } = string.Empty;
    public string PlanNameSnapshot { get; set; } = string.Empty;

    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
