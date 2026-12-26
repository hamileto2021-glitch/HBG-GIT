using CSM.Domain.Enums;

namespace CSM.Api.Contracts.Subscriptions;

public sealed record UpdateSubscriptionPlanRequest(
    string Name,
    string? Description,
    bool IsActive,
    int SortOrder);

public sealed record UpdateSubscriptionFeatureRequest(
    string Name,
    string? Description,
    string Category,
    bool IsActive,
    int SortOrder);

public sealed record SetSubscriptionPlanFeatureRequest(
    Guid SubscriptionPlanId,
    Guid SubscriptionFeatureId,
    bool IsEnabled,
    string? ConfigurationJson);

public sealed record CreateSubscriptionPlanPriceRequest(
    Guid SubscriptionPlanId,
    SubscriptionBillingCycle BillingCycle,
    SubscriptionPaymentMethod PaymentMethod,
    decimal Amount,
    string CurrencyCode,
    DateTime EffectiveFromUtc);


public sealed record CreateSubscriptionTaxRuleRequest(
    string Name,
    string TaxCode,
    decimal Rate,
    bool IsEnabled,
    bool IsInclusive,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);


public sealed record UpdateSubscriptionTaxRuleRequest(
    string Name,
    decimal Rate,
    bool IsEnabled,
    bool IsInclusive,
    DateTime? EffectiveToUtc);
