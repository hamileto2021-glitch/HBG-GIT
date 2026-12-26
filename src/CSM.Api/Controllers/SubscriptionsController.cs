using CSM.Application.Subscriptions;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscriptions")]
[Authorize]
public sealed class SubscriptionsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ISubscriptionAccessEvaluator _accessEvaluator;

    public SubscriptionsController(
        ApplicationDbContext db,
        ISubscriptionAccessEvaluator accessEvaluator)
    {
        _db = db;
        _accessEvaluator = accessEvaluator;
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMySubscription(
        CancellationToken cancellationToken)
    {
        var companyIdValue = User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            return Forbid();
        }

        var subscription = await _db.CompanySubscriptions
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (subscription is null)
        {
            return Ok(new
            {
                hasSubscription = false,
                subscription = (object?)null,
                access = (object?)null
            });
        }

        var plan = await _db.SubscriptionPlans
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.Id == subscription.SubscriptionPlanId)
            .Select(x => new { x.Code, x.Name })
            .FirstOrDefaultAsync(cancellationToken);

        if (plan is null)
        {
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                new { message = "The subscription plan could not be loaded." });
        }

        var access = await _accessEvaluator.EvaluateAsync(
            companyId,
            cancellationToken: cancellationToken);

        return Ok(new
        {
            hasSubscription = true,
            subscription = new
            {
                id = subscription.Id,
                planCode = plan.Code,
                planName = plan.Name,
                status = subscription.Status,
                billingCycle = subscription.BillingCycle,
                paymentMethod = subscription.PaymentMethod,
                currencyCode = subscription.CurrencyCode,
                priceAmount = subscription.PriceAmount,
                startedAtUtc = subscription.StartedAtUtc,
                currentPeriodStartUtc = subscription.CurrentPeriodStartUtc,
                currentPeriodEndUtc = subscription.CurrentPeriodEndUtc,
                trialStartedAtUtc = subscription.TrialStartedAtUtc,
                trialEndsAtUtc = subscription.TrialEndsAtUtc,
                gracePeriodEndsAtUtc = subscription.GracePeriodEndsAtUtc,
                autoRenew = subscription.AutoRenew,
                cancelAtPeriodEnd = subscription.CancelAtPeriodEnd,
                cancelledAtUtc = subscription.CancelledAtUtc
            },
            access = new
            {
                mode = access.Mode,
                hasFullAccess = access.HasFullAccess,
                accessUntilUtc = access.AccessUntilUtc,
                reasonCode = access.ReasonCode
            }
        });
    }
}
