using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscription-plans")]
[Authorize]
public sealed class AvailableSubscriptionPlansController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AvailableSubscriptionPlansController(ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet("available")]
    public async Task<IActionResult> GetAvailable(
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var plans = await _db.SubscriptionPlans
            .AsNoTracking()
            .Where(x => x.IsActive && !x.IsDeleted)
            .OrderBy(x => x.SortOrder)
            .Select(x => new
            {
                x.Id,
                x.Code,
                x.Name,
                x.Description,
                x.SortOrder,

                Features = _db.SubscriptionPlanFeatures
                    .AsNoTracking()
                    .Where(mapping =>
                        mapping.SubscriptionPlanId == x.Id &&
                        mapping.IsEnabled &&
                        !mapping.IsDeleted &&
                        mapping.SubscriptionFeature.IsActive &&
                        !mapping.SubscriptionFeature.IsDeleted)
                    .OrderBy(mapping => mapping.SubscriptionFeature.Category)
                    .ThenBy(mapping => mapping.SubscriptionFeature.SortOrder)
                    .Select(mapping => new
                    {
                        mapping.SubscriptionFeature.Code,
                        mapping.SubscriptionFeature.Name,
                        mapping.SubscriptionFeature.Description,
                        mapping.SubscriptionFeature.Category,
                        mapping.ConfigurationJson
                    })
                    .ToList(),

                Prices = _db.SubscriptionPlanPrices
                    .AsNoTracking()
                    .Where(price =>
                        price.SubscriptionPlanId == x.Id &&
                        price.IsActive &&
                        !price.IsDeleted &&
                        price.EffectiveFromUtc <= now &&
                        (price.EffectiveToUtc == null ||
                         price.EffectiveToUtc > now))
                    .OrderBy(price => price.BillingCycle)
                    .ThenBy(price => price.PaymentMethod)
                    .Select(price => new
                    {
                        BillingCycle = price.BillingCycle.ToString(),
                        PaymentMethod = price.PaymentMethod.ToString(),
                        price.Amount,
                        price.CurrencyCode,
                        price.EffectiveFromUtc,
                        price.EffectiveToUtc
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            asOfUtc = now,
            plans
        });
    }
}
