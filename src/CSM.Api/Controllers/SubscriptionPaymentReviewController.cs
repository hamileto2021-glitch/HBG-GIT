using CSM.Application.Common.Storage;
using CSM.Application.Subscriptions;
using CSM.Domain.Constants;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscription-payment-review")]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class SubscriptionPaymentReviewController
    : CurrentUserControllerBase
{
    private readonly ISubscriptionPaymentReviewService _reviewService;
    private readonly IPrivateObjectStorage _storage;
    private readonly ApplicationDbContext _db;

    public SubscriptionPaymentReviewController(
        ISubscriptionPaymentReviewService reviewService,
        IPrivateObjectStorage storage,
        ApplicationDbContext db)
    {
        _reviewService = reviewService;
        _storage = storage;
        _db = db;
    }

    [HttpGet("pending")]
    public async Task<IActionResult> GetPending(
        CancellationToken cancellationToken)
    {
        var payments = await _reviewService.GetPendingManualEtbAsync(
            cancellationToken);

        return Ok(payments);
    }

    [HttpPost("{paymentId:guid}/approve")]
    public async Task<IActionResult> Approve(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _reviewService.ApproveManualEtbAsync(
                paymentId,
                CurrentUserId,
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

    [HttpPost("{paymentId:guid}/reject")]
    public async Task<IActionResult> Reject(
        Guid paymentId,
        [FromBody] RejectSubscriptionPaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null ||
            string.IsNullOrWhiteSpace(request.Reason) ||
            request.Reason.Trim().Length > 1000)
        {
            return BadRequest(new
            {
                message = "A rejection reason between 1 and 1000 characters is required."
            });
        }

        try
        {
            await _reviewService.RejectManualEtbAsync(
                paymentId,
                CurrentUserId,
                request.Reason.Trim(),
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken);

            return NoContent();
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

    [HttpGet("{paymentId:guid}/proof")]
    public async Task<IActionResult> GetProof(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x => x.Id == paymentId)
            .Select(x => new
            {
                x.Id,
                x.ProofDocumentUrl,
                CompanyId = x.CompanySubscription.CompanyId
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (payment is null)
            return NotFound();

        var objectKey = payment.ProofDocumentUrl;
        if (string.IsNullOrWhiteSpace(objectKey))
            return NotFound();

        var expectedPrefix =
            $"subscription-payment-proofs/{payment.CompanyId:N}/";

        var proofExtension = Path.GetExtension(objectKey ?? string.Empty)
            .ToLowerInvariant();

        if (proofExtension is not (".pdf" or ".jpg" or ".jpeg" or ".png"))
            return NotFound();

        var expectedObjectKey =
            $"{expectedPrefix}{payment.Id:N}{proofExtension}";

        if (!string.Equals(
            objectKey,
            expectedObjectKey,
            StringComparison.Ordinal))
        {
            return NotFound();
        }

        var content = await _storage.DownloadAsync(
            objectKey!,
            cancellationToken);

        if (content is null || content.Length == 0)
            return NotFound();

        var extension = Path.GetExtension(objectKey!).ToLowerInvariant();

        var contentType = extension switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            _ => "application/octet-stream"
        };

        return File(
            content,
            contentType,
            $"subscription-payment-{payment.Id:N}{extension}");
    }
}

public sealed record RejectSubscriptionPaymentRequest(string Reason);
