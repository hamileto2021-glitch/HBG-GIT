using CSM.Application.Subscriptions.Gateways;

namespace CSM.Infrastructure.Subscriptions;

public sealed class SubscriptionPaymentRefundGatewayRegistry
    : ISubscriptionPaymentRefundGatewayRegistry
{
    private readonly IReadOnlyDictionary<string, ISubscriptionPaymentRefundGateway> _providers;

    public SubscriptionPaymentRefundGatewayRegistry(
        IEnumerable<ISubscriptionPaymentRefundGateway> providers)
    {
        var dictionary = new Dictionary<string, ISubscriptionPaymentRefundGateway>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.ProviderCode))
                throw new InvalidOperationException("A refund gateway provider code is required.");

            if (!dictionary.TryAdd(provider.ProviderCode.Trim(), provider))
                throw new InvalidOperationException(
                    $"Duplicate refund gateway provider code: {provider.ProviderCode}.");
        }

        _providers = dictionary;
    }

    public ISubscriptionPaymentRefundGateway GetProvider(string providerCode)
    {
        if (string.IsNullOrWhiteSpace(providerCode) ||
            !_providers.TryGetValue(providerCode.Trim(), out var provider))
            throw new InvalidOperationException("The refund provider is not registered.");

        return provider;
    }
}
