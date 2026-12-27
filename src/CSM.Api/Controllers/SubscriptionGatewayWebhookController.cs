using System.Text;
using CSM.Application.Subscriptions;
using CSM.Application.Subscriptions.Gateways;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/subscription-gateways")]
public sealed class SubscriptionGatewayWebhookController : ControllerBase
{
    private const int MaximumPayloadBytes = 1024 * 1024;
    private readonly ISubscriptionOnlinePaymentService _payments;

    public SubscriptionGatewayWebhookController(
        ISubscriptionOnlinePaymentService payments)
    {
        _payments = payments;
    }

    [HttpPost("{providerCode}/webhook")]
    [RequestSizeLimit(MaximumPayloadBytes)]
    public async Task<IActionResult> Receive(
        string providerCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(providerCode) ||
            providerCode.Length > 60)
            return BadRequest(new { message = "Invalid provider code." });

        if (Request.ContentLength > MaximumPayloadBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        await using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        var total = 0;
        int read;

        while ((read = await Request.Body.ReadAsync(
                   chunk.AsMemory(0, chunk.Length), cancellationToken)) > 0)
        {
            total += read;

            if (total > MaximumPayloadBytes)
                return StatusCode(StatusCodes.Status413PayloadTooLarge);

            await buffer.WriteAsync(
                chunk.AsMemory(0, read), cancellationToken);
        }

        var headers = Request.Headers.ToDictionary(
            x => x.Key,
            x => string.Join(",", x.Value.ToArray()),
            StringComparer.OrdinalIgnoreCase);

        var payload = new SubscriptionGatewayWebhookRequest(
            headers,
            buffer.ToArray());

        try
        {
            await _payments.ProcessWebhookAsync(
                providerCode,
                payload,
                cancellationToken);

            return Accepted(new { received = true });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
