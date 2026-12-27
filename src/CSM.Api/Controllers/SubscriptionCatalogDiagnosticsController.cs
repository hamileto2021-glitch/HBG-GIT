using CSM.Domain.Constants;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscription-catalog")]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class SubscriptionCatalogDiagnosticsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public SubscriptionCatalogDiagnosticsController(
        ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet("diagnostics")]
    public async Task<IActionResult> GetDiagnostics(
        CancellationToken cancellationToken)
    {
        var plans = await _db.SubscriptionPlans
            .IgnoreQueryFilters()
            .CountAsync(cancellationToken);

        var features = await _db.SubscriptionFeatures
            .IgnoreQueryFilters()
            .CountAsync(cancellationToken);

        var mappings = await _db.SubscriptionPlanFeatures
            .IgnoreQueryFilters()
            .CountAsync(cancellationToken);

        var prices = await _db.SubscriptionPlanPrices
            .IgnoreQueryFilters()
            .CountAsync(cancellationToken);

        var activePlans = await _db.SubscriptionPlans
            .CountAsync(x => x.IsActive && !x.IsDeleted, cancellationToken);

        var activeFeatures = await _db.SubscriptionFeatures
            .CountAsync(x => x.IsActive && !x.IsDeleted, cancellationToken);

        var complete =
            plans == 3 &&
            features == 13 &&
            mappings == 39;

        return Ok(new
        {
            status = complete ? "catalog_seeded" : "catalog_incomplete",
            expected = new
            {
                plans = 3,
                features = 13,
                planFeatureMappings = 39
            },
            actual = new
            {
                plans,
                activePlans,
                features,
                activeFeatures,
                planFeatureMappings = mappings,
                configuredPrices = prices
            },
            checkedAtUtc = DateTime.UtcNow
        });
    }
}
