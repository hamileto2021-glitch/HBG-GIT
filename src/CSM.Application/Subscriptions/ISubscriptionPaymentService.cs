using CSM.Domain.Enums;

namespace CSM.Application.Subscriptions;

public interface ISubscriptionPaymentService
{
    Task<SubscriptionPaymentSubmissionResult> SubmitManualEtbAsync(
        Guid companyId,
        Guid userId,
        Guid planId,
        string idempotencyKey,
        SubscriptionBillingCycle billingCycle,
        DateOnly paymentDate,
        string paymentReference,
        Stream proofContent,
        string proofContentType,
        string proofFileName,
        long proofLength,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);
}

public sealed record SubscriptionPaymentSubmissionResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string PlanName,
    string BillingCycle);
