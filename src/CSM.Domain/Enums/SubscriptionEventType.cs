namespace CSM.Domain.Enums;

public enum SubscriptionEventType
{
    TrialStarted = 1,
    TrialExtended = 2,
    PaymentSubmitted = 3,
    PaymentApproved = 4,
    PaymentRejected = 5,
    SubscriptionActivated = 6,
    RenewalSucceeded = 7,
    RenewalFailed = 8,
    PlanChanged = 9,
    CancellationScheduled = 10,
    SubscriptionCancelled = 11,
    SubscriptionSuspended = 12,
    SubscriptionReactivated = 13,
    GracePeriodExtended = 14,
    SubscriptionExpired = 15,
    RefundIssued = 16
}
