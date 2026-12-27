namespace CSM.Application.Subscriptions.Gateways;

public interface ISubscriptionPaymentGatewayRegistry
{
    ISubscriptionPaymentGateway GetProvider(string providerCode);

    IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
        GetAvailableProviders();
}

public sealed record SubscriptionPaymentGatewayDescriptor(
    string ProviderCode,
    string DisplayName,
    bool IsAvailable);
