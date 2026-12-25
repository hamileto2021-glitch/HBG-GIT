using CSM.Domain.Common;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionPlanFeature : AuditableEntity
{
    public Guid SubscriptionPlanId { get; set; }
    public SubscriptionPlan SubscriptionPlan { get; set; } = null!;

    public Guid SubscriptionFeatureId { get; set; }
    public SubscriptionFeature SubscriptionFeature { get; set; } = null!;

    public bool IsEnabled { get; set; } = true;
    public string? ConfigurationJson { get; set; }
}
