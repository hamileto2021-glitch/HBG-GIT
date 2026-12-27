using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionGatewayEvent : BaseEntity
{
    public Guid CompanyId { get; set; }
    public Guid SubscriptionPaymentId { get; set; }

    public string ProviderCode { get; set; } = string.Empty;
    public string ProviderEventId { get; set; } = string.Empty;
    public string? ProviderTransactionId { get; set; }
    public string MerchantReference { get; set; } = string.Empty;

    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string ProviderStatus { get; set; } = string.Empty;

    public string PayloadSha256 { get; set; } = string.Empty;

    public SubscriptionGatewayEventStatus ProcessingStatus { get; set; }
        = SubscriptionGatewayEventStatus.Received;

    public int ProcessingAttempts { get; set; }

    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EventOccurredAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }

    public string? FailureReason { get; set; }
}
