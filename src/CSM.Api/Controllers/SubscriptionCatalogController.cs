using CSM.Domain.Constants;
using CSM.Api.Contracts.Subscriptions;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/subscription-catalog")]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class SubscriptionCatalogController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public SubscriptionCatalogController(ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetCatalog(
        CancellationToken cancellationToken)
    {
        var plans = await _db.SubscriptionPlans
            .AsNoTracking()
            .OrderBy(x => x.SortOrder)
            .Select(x => new
            {
                x.Id,
                x.Code,
                x.Name,
                x.Description,
                x.IsActive,
                x.SortOrder,
                x.CreatedAtUtc,
                x.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var features = await _db.SubscriptionFeatures
            .AsNoTracking()
            .OrderBy(x => x.Category)
            .ThenBy(x => x.SortOrder)
            .Select(x => new
            {
                x.Id,
                x.Code,
                x.Name,
                x.Description,
                x.Category,
                x.IsActive,
                x.SortOrder,
                x.CreatedAtUtc,
                x.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var mappings = await _db.SubscriptionPlanFeatures
            .AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.SubscriptionPlanId,
                x.SubscriptionFeatureId,
                x.IsEnabled,
                x.ConfigurationJson,
                x.CreatedAtUtc,
                x.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var prices = await _db.SubscriptionPlanPrices
            .AsNoTracking()
            .OrderBy(x => x.EffectiveFromUtc)
            .Select(x => new
            {
                x.Id,
                x.SubscriptionPlanId,
                BillingCycle = x.BillingCycle.ToString(),
                PaymentMethod = x.PaymentMethod.ToString(),
                x.Amount,
                x.CurrencyCode,
                x.IsActive,
                x.EffectiveFromUtc,
                x.EffectiveToUtc,
                x.CreatedAtUtc,
                x.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var taxRules = await _db.SubscriptionTaxRules
            .AsNoTracking()
            .OrderBy(x => x.TaxCode)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.TaxCode,
                x.Rate,
                x.IsEnabled,
                x.IsInclusive,
                x.EffectiveFromUtc,
                x.EffectiveToUtc,
                x.CreatedAtUtc,
                x.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            plans,
            features,
            mappings,
            prices,
            taxRules
        });
    }

    [HttpPut("plans/{id:guid}")]
    public async Task<IActionResult> UpdatePlan(
        Guid id, [FromBody] UpdateSubscriptionPlanRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 120 ||
            (request.Description?.Length ?? 0) > 1000 ||
            request.SortOrder < 0)
            return BadRequest("Invalid plan details.");

        var plan = await _db.SubscriptionPlans
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return NotFound();

        plan.Name = request.Name.Trim();
        plan.Description = string.IsNullOrWhiteSpace(request.Description)
            ? null : request.Description.Trim();
        plan.IsActive = request.IsActive;
        plan.SortOrder = request.SortOrder;

        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPut("features/{id:guid}")]
    public async Task<IActionResult> UpdateFeature(
        Guid id, [FromBody] UpdateSubscriptionFeatureRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(request.Category) ||
            request.Category.Trim().Length > 80 ||
            (request.Description?.Length ?? 0) > 1000 ||
            request.SortOrder < 0)
            return BadRequest("Invalid feature details.");

        var feature = await _db.SubscriptionFeatures
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (feature is null) return NotFound();

        feature.Name = request.Name.Trim();
        feature.Description = string.IsNullOrWhiteSpace(request.Description)
            ? null : request.Description.Trim();
        feature.Category = request.Category.Trim();
        feature.IsActive = request.IsActive;
        feature.SortOrder = request.SortOrder;

        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPut("plan-features")]
    public async Task<IActionResult> SetPlanFeature(
        [FromBody] SetSubscriptionPlanFeatureRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SubscriptionPlanId == Guid.Empty ||
            request.SubscriptionFeatureId == Guid.Empty ||
            (request.ConfigurationJson?.Length ?? 0) > 4000)
            return BadRequest("Invalid plan feature details.");

        var planExists = await _db.SubscriptionPlans
            .AnyAsync(x => x.Id == request.SubscriptionPlanId, cancellationToken);
        var featureExists = await _db.SubscriptionFeatures
            .AnyAsync(x => x.Id == request.SubscriptionFeatureId, cancellationToken);
        if (!planExists || !featureExists)
            return BadRequest("The selected plan or feature does not exist.");

        var mapping = await _db.SubscriptionPlanFeatures
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                x => x.SubscriptionPlanId == request.SubscriptionPlanId &&
                     x.SubscriptionFeatureId == request.SubscriptionFeatureId,
                cancellationToken);

        if (mapping is null)
        {
            mapping = new SubscriptionPlanFeature
            {
                SubscriptionPlanId = request.SubscriptionPlanId,
                SubscriptionFeatureId = request.SubscriptionFeatureId
            };
            _db.SubscriptionPlanFeatures.Add(mapping);
        }

        mapping.IsDeleted = false;
        mapping.DeletedAtUtc = null;
        mapping.IsEnabled = request.IsEnabled;
        mapping.ConfigurationJson = string.IsNullOrWhiteSpace(request.ConfigurationJson)
            ? null : request.ConfigurationJson.Trim();

        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("prices")]
    public async Task<IActionResult> CreatePrice(
        [FromBody] CreateSubscriptionPlanPriceRequest request,
        CancellationToken cancellationToken)
    {
        var currencyCode = request.CurrencyCode?.Trim().ToUpperInvariant();

        if (request.SubscriptionPlanId == Guid.Empty ||
            !Enum.IsDefined(request.BillingCycle) ||
            !Enum.IsDefined(request.PaymentMethod) ||
            request.Amount <= 0m ||
            currencyCode is not ("ETB" or "USD") ||
            request.EffectiveFromUtc == default ||
            request.EffectiveFromUtc.Kind != DateTimeKind.Utc ||
            request.EffectiveFromUtc > DateTime.UtcNow)
            return BadRequest("Invalid price details. Effective date must be UTC and not in the future.");

        var expectedCurrency = request.PaymentMethod switch
        {
            SubscriptionPaymentMethod.ManualEtb => "ETB",
            SubscriptionPaymentMethod.OnlineUsd => "USD",
            _ => string.Empty
        };
        if (currencyCode != expectedCurrency)
            return BadRequest("Manual ETB payments must use ETB; online USD payments must use USD.");

        var planExists = await _db.SubscriptionPlans
            .AnyAsync(x => x.Id == request.SubscriptionPlanId, cancellationToken);
        if (!planExists)
            return BadRequest("The selected subscription plan does not exist.");

        var executionStrategy = _db.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync<IActionResult>(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);

            var samePrices = await _db.SubscriptionPlanPrices
                .IgnoreQueryFilters()
                .Where(x =>
                    x.SubscriptionPlanId == request.SubscriptionPlanId &&
                    x.BillingCycle == request.BillingCycle &&
                    x.PaymentMethod == request.PaymentMethod)
                .ToListAsync(cancellationToken);

            if (samePrices.Any(x => x.EffectiveFromUtc >= request.EffectiveFromUtc))
                return Conflict("A price already exists at or after this effective date. Choose a later date.");

            foreach (var previous in samePrices.Where(x =>
                         !x.IsDeleted && x.IsActive &&
                         (!x.EffectiveToUtc.HasValue ||
                          x.EffectiveToUtc.Value > request.EffectiveFromUtc)))
            {
                previous.EffectiveToUtc = request.EffectiveFromUtc;
                previous.IsActive = false;
            }

            var price = new SubscriptionPlanPrice
            {
                SubscriptionPlanId = request.SubscriptionPlanId,
                BillingCycle = request.BillingCycle,
                PaymentMethod = request.PaymentMethod,
                Amount = request.Amount,
                CurrencyCode = currencyCode!,
                IsActive = true,
                EffectiveFromUtc = request.EffectiveFromUtc
            };

            _db.SubscriptionPlanPrices.Add(price);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return CreatedAtAction(nameof(GetCatalog), new { }, new { price.Id });
        });
    }


    [HttpPost("tax-rules")]
    public async Task<IActionResult> CreateTaxRule(
        [FromBody] CreateSubscriptionTaxRuleRequest request,
        CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        var taxCode = request.TaxCode?.Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
            string.IsNullOrWhiteSpace(taxCode) || taxCode.Length > 40 ||
            request.Rate < 0m || request.Rate > 100m ||
            request.EffectiveFromUtc == default ||
            request.EffectiveFromUtc.Kind != DateTimeKind.Utc ||
            (request.EffectiveToUtc.HasValue &&
             (request.EffectiveToUtc.Value.Kind != DateTimeKind.Utc ||
              request.EffectiveToUtc.Value <= request.EffectiveFromUtc)))
            return BadRequest("Invalid tax rule. Rate must be between 0 and 100 percent; dates must be valid UTC dates.");

        var codeExists = await _db.SubscriptionTaxRules
            .IgnoreQueryFilters()
            .AnyAsync(x => x.TaxCode == taxCode, cancellationToken);

        if (codeExists)
            return Conflict("A tax rule with this tax code already exists.");

        var rule = new SubscriptionTaxRule
        {
            Name = name,
            TaxCode = taxCode,
            Rate = request.Rate,
            IsEnabled = request.IsEnabled,
            IsInclusive = request.IsInclusive,
            EffectiveFromUtc = request.EffectiveFromUtc,
            EffectiveToUtc = request.EffectiveToUtc
        };

        _db.SubscriptionTaxRules.Add(rule);
        await _db.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetCatalog), new { }, new { rule.Id });
    }

    [HttpPut("tax-rules/{id:guid}")]
    public async Task<IActionResult> UpdateTaxRule(
        Guid id,
        [FromBody] UpdateSubscriptionTaxRuleRequest request,
        CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();

        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
            request.Rate < 0m || request.Rate > 100m ||
            (request.EffectiveToUtc.HasValue &&
             request.EffectiveToUtc.Value.Kind != DateTimeKind.Utc))
            return BadRequest("Invalid tax rule. Rate must be between 0 and 100 percent; dates must be valid UTC dates.");

        var rule = await _db.SubscriptionTaxRules
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (rule is null)
            return NotFound();

        rule.Name = name;
        rule.Rate = request.Rate;
        rule.IsEnabled = request.IsEnabled;
        rule.IsInclusive = request.IsInclusive;

        if (request.EffectiveToUtc.HasValue &&
            request.EffectiveToUtc.Value <= rule.EffectiveFromUtc)
            return BadRequest("Tax end date must be later than the original effective start date.");

        rule.EffectiveToUtc = request.EffectiveToUtc;

        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

}
