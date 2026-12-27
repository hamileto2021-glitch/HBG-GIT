using System.Security.Claims;
using CSM.Application.Subscriptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/subscriptions/payments/online-usd")]
public sealed class SubscriptionOnlinePaymentsController : ControllerBase
{
    private readonly ISubscriptionOnlinePaymentService _payments;

    public SubscriptionOnlinePaymentsController(
        ISubscriptionOnlinePaymentService payments)
    {
        _payments = payments;
    }

    [HttpPost("{paymentId:guid}/verify")]
    public async Task<IActionResult> Verify(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        if (!TryGetGuidClaim(ClaimTypes.NameIdentifier, out var userId) ||
            userId == Guid.Empty)
            return Unauthorized();

        if (!TryGetCompanyId(out var companyId))
            return Forbid();

        var providerCode = Request.Headers["X-Payment-Provider"].ToString();

        if (string.IsNullOrWhiteSpace(providerCode) || providerCode.Length > 60)
            return BadRequest(new { message = "A valid X-Payment-Provider header is required." });

        try
        {
            var result = await _payments.VerifyPaymentAsync(
                companyId,
                paymentId,
                providerCode,
                cancellationToken);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{paymentId:guid}/refund")]
    [Authorize(Roles = "SuperAdmin")]
    public async Task<IActionResult> Refund(
        Guid paymentId,
        [FromBody] RefundRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetGuidClaim(ClaimTypes.NameIdentifier, out var reviewerUserId) ||
            reviewerUserId == Guid.Empty)
            return Unauthorized();

        var idempotencyKey = Request.Headers["Idempotency-Key"].ToString();

        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return BadRequest(new { message = "The Idempotency-Key header is required." });

        try
        {
            var result = await _payments.RefundAsync(
                paymentId,
                reviewerUserId,
                request.Amount,
                request.Reason ?? string.Empty,
                idempotencyKey,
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
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    private bool TryGetCompanyId(out Guid companyId)
    {
        companyId = Guid.Empty;

        var claim = User.FindFirst("company_id")
            ?? User.FindFirst("CompanyId")
            ?? User.FindFirst("companyId");

        return claim is not null &&
               Guid.TryParse(claim.Value, out companyId) &&
               companyId != Guid.Empty;
    }

    private bool TryGetGuidClaim(string claimType, out Guid value)
    {
        value = Guid.Empty;
        var claim = User.FindFirst(claimType);

        return claim is not null &&
               Guid.TryParse(claim.Value, out value);
    }

    public sealed record RefundRequest(decimal Amount, string? Reason);
}
