using CSM.Application.Subscriptions.Gateways;

namespace CSM.Infrastructure.Subscriptions;

public sealed class SubscriptionPaymentGatewayRegistry
    : ISubscriptionPaymentGatewayRegistry
{
    private readonly IReadOnlyDictionary<string, ISubscriptionPaymentGateway>
        _providers;

    public SubscriptionPaymentGatewayRegistry(
        IEnumerable<ISubscriptionPaymentGateway> providers)
    {
        var providerMap = new Dictionary<string, ISubscriptionPaymentGateway>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);

            var code = provider.ProviderCode?.Trim();

            if (string.IsNullOrWhiteSpace(code))
                throw new InvalidOperationException(
                    "A payment gateway must declare a provider code.");

            if (string.IsNullOrWhiteSpace(provider.DisplayName))
                throw new InvalidOperationException(
                    $"Payment gateway '{code}' must declare a display name.");

            if (!providerMap.TryAdd(code, provider))
                throw new InvalidOperationException(
                    $"Payment gateway provider code '{code}' is registered more than once.");
        }

        _providers = providerMap;
    }

    public ISubscriptionPaymentGateway GetProvider(string providerCode)
    {
        if (string.IsNullOrWhiteSpace(providerCode))
            throw new ArgumentException(
                "A provider code is required.",
                nameof(providerCode));

        if (!_providers.TryGetValue(providerCode.Trim(), out var provider))
            throw new KeyNotFoundException(
                $"Payment gateway provider '{providerCode}' is not registered.");

        if (!provider.IsConfigured)
            throw new InvalidOperationException(
                $"Payment gateway provider '{providerCode}' is not configured.");

        return provider;
    }

    public IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
        GetAvailableProviders()
    {
        return _providers.Values
            .Where(provider => provider.IsConfigured)
            .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(provider => new SubscriptionPaymentGatewayDescriptor(
                provider.ProviderCode,
                provider.DisplayName,
                true))
            .ToArray();
    }
}
