using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionEvent : BaseEntity
{
    public Guid CompanyId { get; set; }
    public Guid? CompanySubscriptionId { get; set; }

    public SubscriptionEventType EventType { get; set; }

    public Guid? ActorUserId { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }

    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}
