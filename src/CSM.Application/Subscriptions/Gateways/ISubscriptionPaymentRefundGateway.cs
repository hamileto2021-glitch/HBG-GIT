namespace CSM.Application.Subscriptions.Gateways;

public interface ISubscriptionPaymentRefundGateway
{
    string ProviderCode { get; }

    Task<SubscriptionGatewayRefundResult> RefundAsync(
        SubscriptionGatewayRefundRequest request,
        CancellationToken cancellationToken = default);

    Task<SubscriptionGatewayRefundStatusResult> GetRefundStatusAsync(
        SubscriptionGatewayRefundStatusRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionGatewayRefundStatusRequest(
    Guid PaymentId,
    string ProviderTransactionId,
    string MerchantReference,
    string IdempotencyKey,
    string? ProviderRefundReference,
    decimal Amount,
    string CurrencyCode);

public enum SubscriptionGatewayRefundState
{
    Unknown = 0,
    Pending = 1,
    NotFound = 2,
    Failed = 3,
    Completed = 4
}

public sealed record SubscriptionGatewayRefundStatusResult(
    bool IsAuthentic,
    string ProviderCode,
    SubscriptionGatewayRefundState State,
    string ProviderRefundReference,
    decimal Amount,
    string CurrencyCode,
    string ProviderStatus,
    DateTime? ProcessedAtUtc);

public sealed record SubscriptionGatewayRefundRequest(
    Guid PaymentId,
    string ProviderTransactionId,
    string MerchantReference,
    decimal Amount,
    string CurrencyCode,
    string Reason,
    string IdempotencyKey);

public sealed record SubscriptionGatewayRefundResult(
    bool IsAuthentic,
    string ProviderCode,
    string ProviderRefundReference,
    decimal Amount,
    string CurrencyCode,
    string ProviderStatus,
    bool IsCompleted,
    DateTime ProcessedAtUtc);
