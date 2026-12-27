using CSM.Domain.Enums;

namespace CSM.Application.Subscriptions.Gateways;

public interface ISubscriptionPaymentGateway
{
    string ProviderCode { get; }
    string DisplayName { get; }
    bool IsConfigured { get; }

    Task<SubscriptionGatewayCheckoutSession> CreateCheckoutSessionAsync(
        SubscriptionGatewayCheckoutRequest request,
        CancellationToken cancellationToken = default);

    Task<SubscriptionGatewayVerificationResult> VerifyPaymentAsync(
        SubscriptionGatewayVerificationRequest request,
        CancellationToken cancellationToken = default);

    Task<SubscriptionGatewayWebhookResult> ValidateWebhookAsync(
        SubscriptionGatewayWebhookRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionGatewayCheckoutRequest(
    Guid PaymentId,
    Guid CompanyId,
    string MerchantReference,
    decimal Amount,
    string CurrencyCode,
    string PlanCode,
    string PlanName,
    SubscriptionBillingCycle BillingCycle,
    string? CustomerEmail,
    string? CustomerName,
    Uri ReturnUrl,
    Uri CancelUrl,
    string IdempotencyKey);

public sealed record SubscriptionGatewayCheckoutSession(
    string ProviderCode,
    string ProviderCheckoutId,
    Uri CheckoutUrl,
    DateTime? ExpiresAtUtc);

public sealed record SubscriptionGatewayVerificationRequest(
    Guid PaymentId,
    string MerchantReference,
    string? ProviderTransactionId);

public enum SubscriptionGatewayPaymentState
{
    Unknown = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    Refunded = 5
}

public sealed record SubscriptionGatewayVerificationResult(
    bool IsAuthentic,
    string ProviderCode,
    string? ProviderTransactionId,
    string MerchantReference,
    decimal Amount,
    string CurrencyCode,
    SubscriptionGatewayPaymentState State,
    string ProviderStatus,
    DateTime VerifiedAtUtc,
    string? FailureReason);

public sealed record SubscriptionGatewayWebhookRequest(
    IReadOnlyDictionary<string, string> Headers,
    ReadOnlyMemory<byte> Payload);

public sealed record SubscriptionGatewayWebhookResult(
    bool IsAuthentic,
    string ProviderCode,
    string ProviderEventId,
    string? ProviderTransactionId,
    string MerchantReference,
    decimal Amount,
    string CurrencyCode,
    SubscriptionGatewayPaymentState State,
    string ProviderStatus,
    DateTime? EventOccurredAtUtc,
    string PayloadSha256);
