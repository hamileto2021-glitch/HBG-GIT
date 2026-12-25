using CSM.Domain.Common;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionTaxRule : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public string TaxCode { get; set; } = string.Empty;

    public decimal Rate { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsInclusive { get; set; }

    public DateTime EffectiveFromUtc { get; set; }
    public DateTime? EffectiveToUtc { get; set; }
}
