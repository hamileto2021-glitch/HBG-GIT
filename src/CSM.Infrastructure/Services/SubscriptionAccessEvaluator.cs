using CSM.Application.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SubscriptionAccessEvaluator : ISubscriptionAccessEvaluator
{
    private static readonly TimeSpan PaidGracePeriod = TimeSpan.FromDays(7);
    private static readonly TimeSpan PendingPaymentExtension = TimeSpan.FromDays(3);

    private readonly ApplicationDbContext _dbContext;

    public SubscriptionAccessEvaluator(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<SubscriptionAccessDecision> EvaluateAsync(
        Guid companyId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty)
            return Restricted(null, null, "INVALID_COMPANY");

        var now = utcNow ?? DateTime.UtcNow;

        var subscription = await _dbContext.CompanySubscriptions
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (subscription is null)
            return Restricted(null, null, "SUBSCRIPTION_NOT_FOUND");

        var planCode = await _dbContext.SubscriptionPlans
            .AsNoTracking()
            .Where(x => x.Id == subscription.SubscriptionPlanId)
            .Select(x => x.Code)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(planCode))
            return Restricted(subscription.Id, null, "SUBSCRIPTION_PLAN_NOT_AVAILABLE");

        if (subscription.Status is SubscriptionStatus.Suspended
            or SubscriptionStatus.Cancelled)
        {
            return Restricted(
                subscription.Id,
                planCode,
                subscription.Status == SubscriptionStatus.Suspended
                    ? "SUBSCRIPTION_SUSPENDED"
                    : "SUBSCRIPTION_CANCELLED");
        }

        DateTime originalExpiry;
        DateTime normalAccessDeadline;
        var isTrial = subscription.Status == SubscriptionStatus.Trialing;
        var isSupportedPaidStatus =
            subscription.Status is SubscriptionStatus.Active
                or SubscriptionStatus.PastDue
                or SubscriptionStatus.GracePeriod
                or SubscriptionStatus.Expired;

        if (!isTrial && !isSupportedPaidStatus)
            return Restricted(subscription.Id, planCode, "UNSUPPORTED_SUBSCRIPTION_STATUS");

        if (isTrial)
        {
            if (!subscription.TrialEndsAtUtc.HasValue)
                return Restricted(subscription.Id, planCode, "TRIAL_EXPIRY_NOT_CONFIGURED");

            originalExpiry = subscription.TrialEndsAtUtc.Value;
            normalAccessDeadline = originalExpiry;

            if (now < normalAccessDeadline)
                return Full(subscription.Id, planCode, normalAccessDeadline, "TRIAL_ACTIVE");
        }
        else
        {
            if (subscription.CurrentPeriodEndUtc == default)
                return Restricted(subscription.Id, planCode, "PAID_PERIOD_END_NOT_CONFIGURED");

            originalExpiry = subscription.CurrentPeriodEndUtc;
            normalAccessDeadline = subscription.GracePeriodEndsAtUtc
                ?? subscription.CurrentPeriodEndUtc.Add(PaidGracePeriod);

            if (normalAccessDeadline < subscription.CurrentPeriodEndUtc)
                return Restricted(subscription.Id, planCode, "INVALID_GRACE_PERIOD_END");

            if (subscription.Status != SubscriptionStatus.Expired)
            {
                if (now < subscription.CurrentPeriodEndUtc)
                    return Full(subscription.Id, planCode, normalAccessDeadline, "PAID_PERIOD_ACTIVE");

                if (now < normalAccessDeadline)
                    return Full(subscription.Id, planCode, normalAccessDeadline, "PAID_GRACE_PERIOD");
            }
        }

        var hasQualifyingPendingEtbPayment =
            await _dbContext.SubscriptionPayments
                .AsNoTracking()
                .AnyAsync(
                    x =>
                        x.CompanySubscriptionId == subscription.Id &&
                        x.PaymentMethod == SubscriptionPaymentMethod.ManualEtb &&
                        x.Status == SubscriptionPaymentStatus.Pending &&
                        x.CurrencyCode == "ETB" &&
                        x.Amount > 0m &&
                        x.SubmittedAtUtc <= normalAccessDeadline,
                    cancellationToken);

        if (hasQualifyingPendingEtbPayment)
        {
            var pendingPaymentDeadline = normalAccessDeadline.Add(PendingPaymentExtension);

            if (now >= normalAccessDeadline && now < pendingPaymentDeadline)
            {
                return Full(
                    subscription.Id,
                    planCode,
                    pendingPaymentDeadline,
                    "PENDING_MANUAL_ETB_PAYMENT");
            }
        }

        return Restricted(
            subscription.Id,
            planCode,
            isTrial ? "TRIAL_EXPIRED" : "SUBSCRIPTION_ACCESS_PERIOD_EXPIRED");
    }

    private static SubscriptionAccessDecision Full(
        Guid subscriptionId,
        string planCode,
        DateTime accessUntilUtc,
        string reasonCode) =>
        new(SubscriptionAccessMode.FullAccess, subscriptionId, planCode, accessUntilUtc, reasonCode);

    private static SubscriptionAccessDecision Restricted(
        Guid? subscriptionId,
        string? planCode,
        string reasonCode) =>
        new(SubscriptionAccessMode.SubscriptionRequired, subscriptionId, planCode, null, reasonCode);
}
