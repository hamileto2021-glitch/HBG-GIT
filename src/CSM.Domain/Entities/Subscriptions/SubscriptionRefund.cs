using CSM.Domain.Common;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionRefund : BaseEntity
{
    public Guid SubscriptionPaymentId { get; set; }
    public SubscriptionPayment SubscriptionPayment { get; set; } = null!;

    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;
    public string? ProviderRefundReference { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Status { get; set; }

    public Guid ProcessedByUserId { get; set; }
    public DateTime ProcessedAtUtc { get; set; } = DateTime.UtcNow;
}
