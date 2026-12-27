using CSM.Application.Subscriptions.Gateways;

namespace CSM.Application.Subscriptions;

public interface ISubscriptionOnlinePaymentService
{
    Task<SubscriptionOnlinePaymentResult> VerifyPaymentAsync(
        Guid companyId,
        Guid paymentId,
        string providerCode,
        CancellationToken cancellationToken = default);

    Task ProcessWebhookAsync(
        string providerCode,
        SubscriptionGatewayWebhookRequest request,
        CancellationToken cancellationToken = default);

    Task<SubscriptionOnlineRefundResult> RefundAsync(
        Guid paymentId,
        Guid reviewerUserId,
        decimal amount,
        string reason,
        string idempotencyKey,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionOnlinePaymentResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string? InvoiceNumber,
    DateTime? PeriodStartUtc,
    DateTime? PeriodEndUtc);

public sealed record SubscriptionOnlineRefundResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string ProviderRefundReference);
