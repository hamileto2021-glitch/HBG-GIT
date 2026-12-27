namespace CSM.Application.Subscriptions.Gateways;

public interface ISubscriptionPaymentRefundGatewayRegistry
{
    ISubscriptionPaymentRefundGateway GetProvider(string providerCode);
}
