using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Enums;

namespace CSM.Application.Subscriptions;

public interface ISubscriptionCheckoutService
{
    IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
        GetAvailableProviders();

    Task<SubscriptionCheckoutResult> CreateOnlineUsdCheckoutAsync(
        Guid companyId,
        Guid userId,
        Guid planId,
        SubscriptionBillingCycle billingCycle,
        string providerCode,
        string idempotencyKey,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionCheckoutResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    string ProviderCode,
    Uri CheckoutUrl,
    DateTime? CheckoutExpiresAtUtc);
