using System.Data;
using CSM.Application.Common.Audit;
using CSM.Application.Subscriptions;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SubscriptionPaymentReviewService
    : ISubscriptionPaymentReviewService
{
    private readonly ApplicationDbContext _db;
    private readonly IAuditService _audit;

    public SubscriptionPaymentReviewService(
        ApplicationDbContext db,
        IAuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<IReadOnlyList<PendingSubscriptionPaymentDto>>
        GetPendingManualEtbAsync(
            CancellationToken cancellationToken = default)
    {
        return await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x =>
                x.PaymentMethod == SubscriptionPaymentMethod.ManualEtb &&
                x.Status == SubscriptionPaymentStatus.Pending &&
                x.CurrencyCode == "ETB")
            .OrderBy(x => x.SubmittedAtUtc)
            .Select(x => new PendingSubscriptionPaymentDto(
                x.Id,
                x.CompanySubscription.CompanyId,
                x.CompanySubscription.Company.Code,
                x.CompanySubscription.Company.Name,
                x.CompanySubscriptionId,
                x.PlanCodeSnapshot,
                x.PlanNameSnapshot,
                x.BillingCycle.ToString(),
                x.Amount,
                x.CurrencyCode,
                x.PaymentDate,
                x.PaymentReference ?? string.Empty,
                x.SubmittedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<SubscriptionPaymentApprovalResult> ApproveManualEtbAsync(
        Guid paymentId,
        Guid reviewerUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty || reviewerUserId == Guid.Empty)
            throw new ArgumentException("Payment and reviewer identifiers are required.");

        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            var payment = await _db.SubscriptionPayments
                .Include(x => x.CompanySubscription)
                .ThenInclude(x => x.Company)
                .FirstOrDefaultAsync(
                    x => x.Id == paymentId,
                    cancellationToken);

            if (payment is null)
                throw new InvalidOperationException("Payment was not found.");

            if (payment.PaymentMethod != SubscriptionPaymentMethod.ManualEtb ||
                payment.CurrencyCode != "ETB")
                throw new InvalidOperationException("Only manual ETB payments can be approved here.");

            if (payment.Status == SubscriptionPaymentStatus.Approved)
            {
                if (!payment.SubscriptionBillingPeriodId.HasValue)
                    throw new InvalidOperationException(
                        "The approved payment has no linked billing period. Manual reconciliation is required.");

                var approvedPeriod = await _db.SubscriptionBillingPeriods
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.Id == payment.SubscriptionBillingPeriodId.Value &&
                             x.CompanySubscriptionId == payment.CompanySubscriptionId,
                        cancellationToken);

                if (approvedPeriod is null)
                    throw new InvalidOperationException(
                        "The approved payment billing period could not be found. Manual reconciliation is required.");

                var approvedInvoices = await _db.SubscriptionInvoices
                    .AsNoTracking()
                    .Where(x =>
                        x.SubscriptionBillingPeriodId == approvedPeriod.Id &&
                        x.CompanySubscriptionId == payment.CompanySubscriptionId)
                    .ToListAsync(cancellationToken);

                if (approvedInvoices.Count != 1)
                    throw new InvalidOperationException(
                        "The approved payment must have exactly one linked invoice. Manual reconciliation is required.");

                return new SubscriptionPaymentApprovalResult(
                    payment.Id,
                    payment.Status.ToString(),
                    approvedInvoices[0].InvoiceNumber,
                    approvedPeriod.PeriodStartUtc,
                    approvedPeriod.PeriodEndUtc,
                    payment.Amount,
                    payment.CurrencyCode);
            }

            if (payment.Status != SubscriptionPaymentStatus.Pending)
                throw new InvalidOperationException("This payment is no longer pending.");

            if (payment.Amount <= 0)
                throw new InvalidOperationException("The payment amount is invalid.");

            var reviewer = await _db.Users
                .AsNoTracking()
                .Where(x => x.Id == reviewerUserId && x.IsActive)
                .Select(x => new { x.FirstName, x.LastName })
                .FirstOrDefaultAsync(cancellationToken);

            if (reviewer is null)
                throw new InvalidOperationException("The active reviewer account was not found.");

            var subscription = payment.CompanySubscription;

            if (subscription is null ||
                subscription.CompanyId == Guid.Empty ||
                subscription.Company is null)
                throw new InvalidOperationException("The payment subscription or company is unavailable.");

            var now = DateTime.UtcNow;

            var isRenewal = subscription.Status is SubscriptionStatus.Active
                or SubscriptionStatus.PastDue
                or SubscriptionStatus.GracePeriod;
            var start = DeterminePeriodStart(subscription, now);
            var end = payment.BillingCycle switch
            {
                SubscriptionBillingCycle.Monthly => start.AddMonths(1),
                SubscriptionBillingCycle.Annual => start.AddYears(1),
                _ => throw new InvalidOperationException("Unsupported billing cycle.")
            };

            var taxRules = await _db.SubscriptionTaxRules
                .Where(x =>
                    x.IsEnabled &&
                    x.EffectiveFromUtc <= now &&
                    (!x.EffectiveToUtc.HasValue || x.EffectiveToUtc.Value > now))
                .OrderBy(x => x.TaxCode)
                .ToListAsync(cancellationToken);

            if (taxRules.Count > 1)
                throw new InvalidOperationException(
                    "Multiple effective subscription tax rules exist. Resolve the tax configuration before approval.");

            var subtotal = payment.Amount;
            var taxAmount = 0m;
            var total = payment.Amount;
            string? taxDetails = null;

            if (taxRules.Count == 1)
            {
                var rule = taxRules[0];

                if (rule.Rate < 0)
                    throw new InvalidOperationException("The configured tax rate is invalid.");


                if (!rule.IsInclusive && rule.Rate > 0)
                    throw new InvalidOperationException(
                        "An exclusive tax rule would make the invoice total exceed the payment received.");
if (rule.IsInclusive)
                {
                    subtotal = decimal.Round(
                        payment.Amount / (1m + rule.Rate),
                        4,
                        MidpointRounding.AwayFromZero);

                    taxAmount = payment.Amount - subtotal;
                    total = payment.Amount;
                }
                else
                {
                    taxAmount = decimal.Round(
                        payment.Amount * rule.Rate,
                        4,
                        MidpointRounding.AwayFromZero);

                    total = decimal.Round(
                        subtotal + taxAmount,
                        4,
                        MidpointRounding.AwayFromZero);
                }

                taxDetails = System.Text.Json.JsonSerializer.Serialize(new
                {
                    rule.TaxCode,
                    rule.Name,
                    rule.Rate,
                    rule.IsInclusive,
                    Subtotal = subtotal,
                    TaxAmount = taxAmount,
                    Total = total
                });
            }

            var period = new SubscriptionBillingPeriod
            {
                Id = Guid.NewGuid(),
                CompanySubscriptionId = subscription.Id,
                PeriodStartUtc = start,
                PeriodEndUtc = end,
                BillingCycle = payment.BillingCycle,
                PlanCodeSnapshot = payment.PlanCodeSnapshot,
                PlanNameSnapshot = payment.PlanNameSnapshot,
                Amount = payment.Amount,
                CurrencyCode = payment.CurrencyCode,
                CreatedAtUtc = now
            };

            _db.SubscriptionBillingPeriods.Add(period);

            subscription.SubscriptionPlanId = payment.SubscriptionPlanId;
            subscription.Status = SubscriptionStatus.Active;
            subscription.BillingCycle = payment.BillingCycle;
            subscription.PaymentMethod = SubscriptionPaymentMethod.ManualEtb;
                        subscription.AutoRenew = false;
subscription.CurrencyCode = payment.CurrencyCode;
            subscription.PriceAmount = payment.Amount;
            subscription.CurrentPeriodStartUtc = start;
            subscription.CurrentPeriodEndUtc = end;
            subscription.GracePeriodEndsAtUtc = null;
            subscription.CancelAtPeriodEnd = false;
            subscription.CancelledAtUtc = null;
            subscription.UpdatedAtUtc = now;

            payment.SubscriptionBillingPeriodId = period.Id;
            payment.Status = SubscriptionPaymentStatus.Approved;
            payment.ProcessedAtUtc = now;
            payment.ReviewedAtUtc = now;
            payment.ReviewedByUserId = reviewerUserId;

            var invoiceYear = now.Year;
            var invoiceNumber = $"SUB-{invoiceYear}-{payment.Id:N}";

            var invoice = new SubscriptionInvoice
            {
                Id = Guid.NewGuid(),
                CompanySubscriptionId = subscription.Id,
                SubscriptionBillingPeriodId = period.Id,
                InvoiceNumber = invoiceNumber,
                PlanNameSnapshot = payment.PlanNameSnapshot,
                Subtotal = subtotal,
                TaxAmount = taxAmount,
                TotalAmount = total,
                CurrencyCode = payment.CurrencyCode,
                TaxDetailsJson = taxDetails,
                IssuedDate = DateOnly.FromDateTime(now),
                DueDate = DateOnly.FromDateTime(now),
                PaidDate = DateOnly.FromDateTime(now),
                PaymentStatus = SubscriptionPaymentStatus.Approved,
                CreatedAtUtc = now
            };

            _db.SubscriptionInvoices.Add(invoice);

            _db.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = subscription.CompanyId,
                CompanySubscriptionId = subscription.Id,
                EventType = SubscriptionEventType.PaymentApproved,
                ActorUserId = reviewerUserId,
                Description = $"Manual ETB payment approved. Invoice {invoiceNumber}.",
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    payment.Id,
                    payment.Amount,
                    payment.CurrencyCode,
                    payment.PlanCodeSnapshot,
                    payment.PlanNameSnapshot,
                    BillingCycle = payment.BillingCycle.ToString(),
                    PeriodStartUtc = start,
                    PeriodEndUtc = end,
                    invoiceNumber
                }),
                OccurredAtUtc = now
            });

            _db.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = subscription.CompanyId,
                CompanySubscriptionId = subscription.Id,
                EventType = isRenewal
                    ? SubscriptionEventType.RenewalSucceeded
                    : SubscriptionEventType.SubscriptionActivated,
                ActorUserId = reviewerUserId,
                Description = isRenewal
                    ? $"Subscription renewed on plan {payment.PlanNameSnapshot}."
                    : $"Subscription activated on plan {payment.PlanNameSnapshot}.",
                OccurredAtUtc = now
            });

            var reviewerName = $"{reviewer.FirstName} {reviewer.LastName}".Trim();

            _audit.AddEvent(
                reviewerUserId,
                subscription.CompanyId,
                reviewerName,
                "Subscriptions",
                "PaymentApproved",
                "SubscriptionPayment",
                payment.Id.ToString(),
                $"Approved ETB {payment.Amount} payment for {subscription.Company.Name}. Invoice {invoiceNumber}.",
                ipAddress);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new SubscriptionPaymentApprovalResult(
                payment.Id,
                payment.Status.ToString(),
                invoiceNumber,
                start,
                end,
                payment.Amount,
                payment.CurrencyCode);
        });
    }

    public async Task RejectManualEtbAsync(
        Guid paymentId,
        Guid reviewerUserId,
        string reason,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty || reviewerUserId == Guid.Empty)
            throw new ArgumentException("Payment and reviewer identifiers are required.");

        reason = reason?.Trim() ?? string.Empty;

        if (reason.Length == 0 || reason.Length > 1000)
            throw new ArgumentException("A rejection reason of 1 to 1000 characters is required.");

        var strategy = _db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            var payment = await _db.SubscriptionPayments
                .Include(x => x.CompanySubscription)
                .FirstOrDefaultAsync(
                    x => x.Id == paymentId,
                    cancellationToken);

            if (payment is null)
                throw new InvalidOperationException("Payment was not found.");

            if (payment.PaymentMethod != SubscriptionPaymentMethod.ManualEtb ||
                payment.CurrencyCode != "ETB")
                throw new InvalidOperationException("Only manual ETB payments can be rejected here.");

            if (payment.Status != SubscriptionPaymentStatus.Pending)
                throw new InvalidOperationException("This payment is no longer pending.");

            var reviewer = await _db.Users
                .AsNoTracking()
                .Where(x => x.Id == reviewerUserId && x.IsActive)
                .Select(x => new { x.FirstName, x.LastName })
                .FirstOrDefaultAsync(cancellationToken);

            if (reviewer is null)
                throw new InvalidOperationException("The active reviewer account was not found.");

            var now = DateTime.UtcNow;

            payment.Status = SubscriptionPaymentStatus.Rejected;
            payment.RejectionReason = reason;
            payment.ProcessedAtUtc = now;
            payment.ReviewedAtUtc = now;
            payment.ReviewedByUserId = reviewerUserId;

            var companyId = payment.CompanySubscription.CompanyId;
            var reviewerName = $"{reviewer.FirstName} {reviewer.LastName}".Trim();

            _db.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                CompanySubscriptionId = payment.CompanySubscriptionId,
                EventType = SubscriptionEventType.PaymentRejected,
                ActorUserId = reviewerUserId,
                Description = $"Manual ETB payment rejected: {reason}",
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    payment.Id,
                    Reason = reason
                }),
                OccurredAtUtc = now
            });

            _audit.AddEvent(
                reviewerUserId,
                companyId,
                reviewerName,
                "Subscriptions",
                "PaymentRejected",
                "SubscriptionPayment",
                payment.Id.ToString(),
                $"Rejected manual ETB payment. Reason: {reason}",
                ipAddress);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    private static DateTime DeterminePeriodStart(
        CompanySubscription subscription,
        DateTime now)
    {
        if (subscription.Status == SubscriptionStatus.Trialing)
        {
            if (!subscription.TrialEndsAtUtc.HasValue)
                throw new InvalidOperationException(
                    "The trial expiry date is not configured.");

            return subscription.TrialEndsAtUtc.Value > now
                ? subscription.TrialEndsAtUtc.Value
                : now;
        }

        if (subscription.Status is SubscriptionStatus.Active
            or SubscriptionStatus.PastDue
            or SubscriptionStatus.GracePeriod)
        {
            if (subscription.CurrentPeriodEndUtc == default)
                throw new InvalidOperationException(
                    "The current paid period end date is not configured.");

            return subscription.CurrentPeriodEndUtc > now
                ? subscription.CurrentPeriodEndUtc
                : now;
        }

        if (subscription.Status is SubscriptionStatus.Expired)
            return now;

        throw new InvalidOperationException(
            "The subscription status does not allow payment approval.");
    }
}
