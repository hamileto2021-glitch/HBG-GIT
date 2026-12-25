namespace CSM.Application.Subscriptions;

public interface ISubscriptionAccessEvaluator
{
    Task<SubscriptionAccessDecision> EvaluateAsync(
        Guid companyId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);
}
