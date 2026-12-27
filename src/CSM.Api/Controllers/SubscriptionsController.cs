using CSM.Application.Subscriptions;
using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Enums;
using System.Globalization;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscriptions")]
[Authorize]
public sealed class SubscriptionsController : CurrentUserControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ISubscriptionAccessEvaluator _accessEvaluator;
    private readonly ISubscriptionPaymentService _paymentService;
    private readonly ISubscriptionCheckoutService _checkoutService;

    public SubscriptionsController(
        ApplicationDbContext db,
        ISubscriptionAccessEvaluator accessEvaluator,
        ISubscriptionPaymentService paymentService,
        ISubscriptionCheckoutService checkoutService)
    {
        _db = db;
        _accessEvaluator = accessEvaluator;
        _paymentService = paymentService;
        _checkoutService = checkoutService;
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

    [HttpGet("payments/history")]
    public async Task<IActionResult> GetPaymentHistory(
        CancellationToken cancellationToken)
    {
        var companyIdValue = User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            return Forbid();
        }

        var payments = await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x => x.CompanySubscription.CompanyId == companyId)
            .OrderByDescending(x => x.SubmittedAtUtc)
            .Select(x => new
            {
                paymentId = x.Id,
                planCode = x.PlanCodeSnapshot,
                planName = x.PlanNameSnapshot,
                billingCycle = x.BillingCycle.ToString(),
                paymentMethod = x.PaymentMethod.ToString(),
                status = x.Status.ToString(),
                amount = x.Amount,
                currencyCode = x.CurrencyCode,
                paymentDate = x.PaymentDate,
                paymentReference = x.PaymentReference,
                rejectionReason = x.RejectionReason,
                submittedAtUtc = x.SubmittedAtUtc,
                reviewedAtUtc = x.ReviewedAtUtc,
                processedAtUtc = x.ProcessedAtUtc
            })
            .ToListAsync(cancellationToken);

        return Ok(payments);
    }

    [HttpGet("payments/online-usd/providers")]
    public IActionResult GetOnlineUsdProviders()
    {
        var companyIdValue = User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            return Forbid();
        }

        return Ok(_checkoutService.GetAvailableProviders());
    }

    [HttpPost("payments/online-usd/checkout")]
    public async Task<IActionResult> CreateOnlineUsdCheckout(
        [FromBody] CreateOnlineUsdCheckoutRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var companyIdValue = User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            return Forbid();
        }

        if (request is null || request.PlanId == Guid.Empty)
            return BadRequest(new { message = "Select a valid subscription plan." });

        if (!Enum.TryParse<SubscriptionBillingCycle>(
                request.BillingCycle,
                true,
                out var billingCycle) ||
            !Enum.IsDefined(billingCycle))
        {
            return BadRequest(new { message = "Select a valid billing cycle." });
        }

        if (string.IsNullOrWhiteSpace(request.ProviderCode) ||
            request.ProviderCode.Trim().Length > 60)
        {
            return BadRequest(new { message = "Select a valid payment provider." });
        }

        if (!Guid.TryParse(idempotencyKey, out var requestKey) ||
            requestKey == Guid.Empty)
        {
            return BadRequest(new { message = "A valid Idempotency-Key UUID is required." });
        }

        try
        {
            var result = await _checkoutService.CreateOnlineUsdCheckoutAsync(
                companyId,
                CurrentUserId,
                request.PlanId,
                billingCycle,
                request.ProviderCode,
                idempotencyKey!,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("payments/manual-etb")]
    [RequestSizeLimit(10 * 1024 * 1024 + 256 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 10 * 1024 * 1024 + 256 * 1024)]
    public async Task<IActionResult> SubmitManualEtbPayment(
        [FromForm] Guid planId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        [FromForm] string billingCycle,
        [FromForm] string paymentDate,
        [FromForm] string paymentReference,
        [FromForm] IFormFile? proofFile,
        CancellationToken cancellationToken)
    {
        var companyIdValue = User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            return Forbid();
        }

        if (!Enum.TryParse<SubscriptionBillingCycle>(
                billingCycle,
                true,
                out var parsedBillingCycle) ||
            !Enum.IsDefined(parsedBillingCycle))
        {
            return BadRequest(new { message = "Select a valid billing cycle." });
        }

        if (!DateOnly.TryParseExact(
                paymentDate,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsedPaymentDate))
        {
            return BadRequest(new { message = "Payment date must use yyyy-MM-dd format." });
        }

        if (proofFile is null ||
            proofFile.Length <= 0 ||
            proofFile.Length > 10 * 1024 * 1024)
        {
            return BadRequest(new { message = "Select a PDF, JPEG, or PNG proof file no larger than 10 MB." });
        }

        await using var stream = proofFile.OpenReadStream();

        try
        {
            var result = await _paymentService.SubmitManualEtbAsync(
                companyId,
                CurrentUserId,
                planId,
                idempotencyKey,
                parsedBillingCycle,
                parsedPaymentDate,
                paymentReference,
                stream,
                proofFile.ContentType,
                proofFile.FileName,
                proofFile.Length,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

}

public sealed record CreateOnlineUsdCheckoutRequest(
    Guid PlanId,
    string BillingCycle,
    string ProviderCode);
