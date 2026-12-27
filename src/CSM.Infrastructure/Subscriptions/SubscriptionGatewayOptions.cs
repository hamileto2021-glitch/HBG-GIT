namespace CSM.Infrastructure.Subscriptions;

public sealed class SubscriptionGatewayOptions
{
    public const string SectionName = "SubscriptionGateways";

    public string? ReturnUrl { get; set; }

    public string? CancelUrl { get; set; }
}
