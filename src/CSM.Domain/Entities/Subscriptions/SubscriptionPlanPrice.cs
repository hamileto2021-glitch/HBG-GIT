using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionPlanPrice : AuditableEntity
{
    public Guid SubscriptionPlanId { get; set; }
    public SubscriptionPlan SubscriptionPlan { get; set; } = null!;

    public SubscriptionBillingCycle BillingCycle { get; set; }
    public SubscriptionPaymentMethod PaymentMethod { get; set; }

    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;
    public DateTime EffectiveFromUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EffectiveToUtc { get; set; }
}
