namespace CSM.Application.Subscriptions;

public interface ISubscriptionPaymentReviewService
{
    Task<IReadOnlyList<PendingSubscriptionPaymentDto>>
        GetPendingManualEtbAsync(
            CancellationToken cancellationToken = default);

    Task<SubscriptionPaymentApprovalResult> ApproveManualEtbAsync(
        Guid paymentId,
        Guid reviewerUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task RejectManualEtbAsync(
        Guid paymentId,
        Guid reviewerUserId,
        string reason,
        string? ipAddress,
        CancellationToken cancellationToken = default);
}

public sealed record PendingSubscriptionPaymentDto(
    Guid PaymentId,
    Guid CompanyId,
    string CompanyCode,
    string CompanyName,
    Guid SubscriptionId,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    decimal Amount,
    string CurrencyCode,
    DateOnly PaymentDate,
    string PaymentReference,
    DateTime SubmittedAtUtc);

public sealed record SubscriptionPaymentApprovalResult(
    Guid PaymentId,
    string Status,
    string InvoiceNumber,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    decimal Amount,
    string CurrencyCode);
