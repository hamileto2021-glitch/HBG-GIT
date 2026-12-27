namespace CSM.Application.Subscriptions.Gateways;

public interface ISubscriptionPaymentRefundGateway
{
    string ProviderCode { get; }

    Task<SubscriptionGatewayRefundResult> RefundAsync(
        SubscriptionGatewayRefundRequest request,
        CancellationToken cancellationToken = default);
}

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
