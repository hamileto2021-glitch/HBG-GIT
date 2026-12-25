namespace CSM.Application.Subscriptions;

public enum SubscriptionAccessMode
{
    FullAccess = 1,
    SubscriptionRequired = 2
}

public sealed record SubscriptionAccessDecision(
    SubscriptionAccessMode Mode,
    Guid? CompanySubscriptionId,
    string? PlanCode,
    DateTime? AccessUntilUtc,
    string ReasonCode)
{
    public bool HasFullAccess =>
        Mode == SubscriptionAccessMode.FullAccess;
}
