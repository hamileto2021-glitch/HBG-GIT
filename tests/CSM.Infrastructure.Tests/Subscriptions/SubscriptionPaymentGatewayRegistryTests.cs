using Xunit;
using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Enums;
using CSM.Infrastructure.Subscriptions;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionPaymentGatewayRegistryTests
{
    [Fact]
    public void GetProvider_IsCaseInsensitive()
    {
        var gateway = new FakeGateway("stripe", "Stripe", true);
        var registry = new SubscriptionPaymentGatewayRegistry([gateway]);

        var result = registry.GetProvider("STRIPE");

        Assert.Same(gateway, result);
    }

    [Fact]
    public void Constructor_WhenProviderCodesDuplicate_Throws()
    {
        var providers = new ISubscriptionPaymentGateway[]
        {
            new FakeGateway("stripe", "Stripe", true),
            new FakeGateway("STRIPE", "Another Stripe", true)
        };

        Assert.Throws<InvalidOperationException>(
            () => new SubscriptionPaymentGatewayRegistry(providers));
    }

    [Fact]
    public void Constructor_WhenProviderCodeIsBlank_Throws()
    {
        var providers = new[]
        {
            new FakeGateway(" ", "Invalid Gateway", true)
        };

        Assert.Throws<InvalidOperationException>(
            () => new SubscriptionPaymentGatewayRegistry(providers));
    }

    [Fact]
    public void GetAvailableProviders_ExcludesUnconfiguredProviders()
    {
        var configured = new FakeGateway("stripe", "Stripe", true);
        var unconfigured = new FakeGateway("paypal", "PayPal", false);
        var registry = new SubscriptionPaymentGatewayRegistry(
            [configured, unconfigured]);

        var result = registry.GetAvailableProviders();

        var descriptor = Assert.Single(result);
        Assert.Equal("stripe", descriptor.ProviderCode);
        Assert.Equal("Stripe", descriptor.DisplayName);
        Assert.True(descriptor.IsAvailable);
    }

    [Fact]
    public void GetProvider_WhenProviderIsUnconfigured_Throws()
    {
        var registry = new SubscriptionPaymentGatewayRegistry(
            [new FakeGateway("stripe", "Stripe", false)]);

        Assert.Throws<InvalidOperationException>(
            () => registry.GetProvider("stripe"));
    }

    [Fact]
    public void GetAvailableProviders_OrdersByDisplayName()
    {
        var registry = new SubscriptionPaymentGatewayRegistry(
        [
            new FakeGateway("zeta", "Zeta", true),
            new FakeGateway("alpha", "Alpha", true),
            new FakeGateway("beta", "Beta", true)
        ]);

        var result = registry.GetAvailableProviders();

        Assert.Equal(
            ["Alpha", "Beta", "Zeta"],
            result.Select(x => x.DisplayName));
    }

    private sealed class FakeGateway(
        string providerCode,
        string displayName,
        bool isConfigured) : ISubscriptionPaymentGateway
    {
        public string ProviderCode { get; } = providerCode;
        public string DisplayName { get; } = displayName;
        public bool IsConfigured { get; } = isConfigured;

        public Task<SubscriptionGatewayCheckoutSession> CreateCheckoutSessionAsync(
            SubscriptionGatewayCheckoutRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionGatewayVerificationResult> VerifyPaymentAsync(
            SubscriptionGatewayVerificationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionGatewayWebhookResult> ValidateWebhookAsync(
            SubscriptionGatewayWebhookRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
