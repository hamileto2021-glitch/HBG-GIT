namespace CSM.Domain.Enums;

public enum SubscriptionPaymentStatus
{
    Pending = 1,
    Processing = 2,
    Approved = 3,
    Rejected = 4,
    Succeeded = 5,
    Failed = 6,
    Cancelled = 7,
    PartiallyRefunded = 8,
    Refunded = 9
}
