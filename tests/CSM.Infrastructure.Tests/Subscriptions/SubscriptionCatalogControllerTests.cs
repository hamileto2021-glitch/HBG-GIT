using System.Reflection;
using CSM.Api.Contracts.Subscriptions;
using CSM.Api.Controllers;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionCatalogControllerTests
{
    private static async Task<ApplicationDbContext> CreateDbAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w =>
                w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static SubscriptionCatalogController CreateController(
        ApplicationDbContext db) => new(db);

    private static DateTime Utc(int day = 1) =>
        new(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Controller_RequiresSuperAdminRole()
    {
        var attribute = typeof(SubscriptionCatalogController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Single();

        Assert.Equal(AppRoles.SuperAdmin, attribute.Roles);
    }

    [Fact]
    public async Task GetCatalog_ReturnsAllCatalogSections()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        var feature = new SubscriptionFeature
        {
            Code = "PROJECTS", Name = "Projects", Category = "Operations"
        };
        db.SubscriptionPlans.Add(plan);
        db.SubscriptionFeatures.Add(feature);
        await db.SaveChangesAsync();

        db.SubscriptionPlanFeatures.Add(new SubscriptionPlanFeature
        {
            SubscriptionPlanId = plan.Id,
            SubscriptionFeatureId = feature.Id,
            IsEnabled = true
        });
        db.SubscriptionPlanPrices.Add(new SubscriptionPlanPrice
        {
            SubscriptionPlanId = plan.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Amount = 3500m,
            CurrencyCode = "ETB",
            EffectiveFromUtc = Utc()
        });
        db.SubscriptionTaxRules.Add(new SubscriptionTaxRule
        {
            Name = "VAT",
            TaxCode = "VAT",
            Rate = 15m,
            EffectiveFromUtc = Utc()
        });
        await db.SaveChangesAsync();

        var result = await CreateController(db).GetCatalog(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(ok.Value);
        foreach (var name in new[] { "plans", "features", "mappings", "prices", "taxRules" })
        {
            var property = ok.Value.GetType().GetProperty(name);
            Assert.NotNull(property);
            Assert.NotNull(property!.GetValue(ok.Value));
        }
    }

    [Theory]
    [InlineData("", null, true, 0)]
    [InlineData("   ", null, true, 0)]
    [InlineData("A", null, true, -1)]
    public async Task UpdatePlan_InvalidDetails_ReturnsBadRequest(
        string name, string? description, bool active, int sortOrder)
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdatePlan(
            Guid.NewGuid(),
            new UpdateSubscriptionPlanRequest(name, description, active, sortOrder),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UpdatePlan_WhenMissing_ReturnsNotFound()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdatePlan(
            Guid.NewGuid(),
            new UpdateSubscriptionPlanRequest("Starter", null, true, 1),
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task UpdatePlan_TrimsAndPersistsValues()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Old" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        var result = await CreateController(db).UpdatePlan(
            plan.Id,
            new UpdateSubscriptionPlanRequest(" Starter ", " Description ", false, 3),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Starter", plan.Name);
        Assert.Equal("Description", plan.Description);
        Assert.False(plan.IsActive);
        Assert.Equal(3, plan.SortOrder);
    }

    [Theory]
    [InlineData("", "Operations", 0)]
    [InlineData("Projects", "", 0)]
    [InlineData("Projects", "Operations", -1)]
    public async Task UpdateFeature_InvalidDetails_ReturnsBadRequest(
        string name, string category, int sortOrder)
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdateFeature(
            Guid.NewGuid(),
            new UpdateSubscriptionFeatureRequest(
                name, null, category, true, sortOrder),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UpdateFeature_WhenMissing_ReturnsNotFound()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdateFeature(
            Guid.NewGuid(),
            new UpdateSubscriptionFeatureRequest(
                "Projects", null, "Operations", true, 1),
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task UpdateFeature_TrimsAndPersistsValues()
    {
        await using var db = await CreateDbAsync();
        var feature = new SubscriptionFeature
        {
            Code = "PROJECTS", Name = "Old", Category = "Old"
        };
        db.SubscriptionFeatures.Add(feature);
        await db.SaveChangesAsync();

        var result = await CreateController(db).UpdateFeature(
            feature.Id,
            new UpdateSubscriptionFeatureRequest(
                " Projects ", " Description ", " Operations ", false, 4),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Projects", feature.Name);
        Assert.Equal("Description", feature.Description);
        Assert.Equal("Operations", feature.Category);
        Assert.False(feature.IsActive);
        Assert.Equal(4, feature.SortOrder);
    }

    [Fact]
    public async Task SetPlanFeature_WhenIdentifiersAreEmpty_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).SetPlanFeature(
            new SetSubscriptionPlanFeatureRequest(
                Guid.Empty, Guid.NewGuid(), true, null),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task SetPlanFeature_WhenConfigurationIsTooLong_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).SetPlanFeature(
            new SetSubscriptionPlanFeatureRequest(
                Guid.NewGuid(), Guid.NewGuid(), true, new string('x', 4001)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task SetPlanFeature_WhenPlanOrFeatureIsMissing_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).SetPlanFeature(
            new SetSubscriptionPlanFeatureRequest(
                Guid.NewGuid(), Guid.NewGuid(), true, null),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task SetPlanFeature_CreatesMapping()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        var feature = new SubscriptionFeature
        {
            Code = "PROJECTS", Name = "Projects", Category = "Operations"
        };
        db.AddRange(plan, feature);
        await db.SaveChangesAsync();

        var result = await CreateController(db).SetPlanFeature(
            new SetSubscriptionPlanFeatureRequest(
                plan.Id, feature.Id, false, " { \"limit\": 10 } "),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        var mapping = await db.SubscriptionPlanFeatures.SingleAsync();
        Assert.Equal(plan.Id, mapping.SubscriptionPlanId);
        Assert.Equal(feature.Id, mapping.SubscriptionFeatureId);
        Assert.False(mapping.IsEnabled);
        Assert.Equal("{ \"limit\": 10 }", mapping.ConfigurationJson);
    }

    [Fact]
    public async Task SetPlanFeature_ReactivatesSoftDeletedMapping()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        var feature = new SubscriptionFeature
        {
            Code = "PROJECTS", Name = "Projects", Category = "Operations"
        };
        db.AddRange(plan, feature);
        await db.SaveChangesAsync();

        var mapping = new SubscriptionPlanFeature
        {
            SubscriptionPlanId = plan.Id,
            SubscriptionFeatureId = feature.Id,
            IsEnabled = false,
            IsDeleted = true,
            DeletedAtUtc = Utc()
        };
        db.SubscriptionPlanFeatures.Add(mapping);
        await db.SaveChangesAsync();

        var result = await CreateController(db).SetPlanFeature(
            new SetSubscriptionPlanFeatureRequest(
                plan.Id, feature.Id, true, null),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.False(mapping.IsDeleted);
        Assert.Null(mapping.DeletedAtUtc);
        Assert.True(mapping.IsEnabled);
    }

    [Theory]
    [InlineData(0.0, "ETB", 1, 1)]
    [InlineData(-1.0, "ETB", 1, 1)]
    [InlineData(3500.0, "USD", 1, 1)]
    [InlineData(3500.0, "ETB", 2, 1)]
    [InlineData(3500.0, "USD", 1, 2)]
    public async Task CreatePrice_InvalidDetails_ReturnsBadRequest(
        double amount, string currency, int method, int cycle)
    {
        await using var db = await CreateDbAsync();
        var request = new CreateSubscriptionPlanPriceRequest(
            Guid.NewGuid(),
            (SubscriptionBillingCycle)cycle,
            (SubscriptionPaymentMethod)method,
            (decimal)amount,
            currency,
            Utc());

        var result = await CreateController(db).CreatePrice(
            request, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(await db.SubscriptionPlanPrices.ToListAsync());
    }

    [Fact]
    public async Task CreatePrice_WhenEffectiveDateIsNotUtc_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        var result = await CreateController(db).CreatePrice(
            new CreateSubscriptionPlanPriceRequest(
                plan.Id, SubscriptionBillingCycle.Monthly,
                SubscriptionPaymentMethod.ManualEtb, 3500m, "ETB",
                DateTime.SpecifyKind(Utc(), DateTimeKind.Unspecified)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreatePrice_WhenEffectiveDateIsFuture_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        var result = await CreateController(db).CreatePrice(
            new CreateSubscriptionPlanPriceRequest(
                plan.Id, SubscriptionBillingCycle.Monthly,
                SubscriptionPaymentMethod.ManualEtb, 3500m, "ETB",
                DateTime.UtcNow.AddDays(2)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreatePrice_WhenPlanDoesNotExist_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).CreatePrice(
            new CreateSubscriptionPlanPriceRequest(
                Guid.NewGuid(), SubscriptionBillingCycle.Monthly,
                SubscriptionPaymentMethod.ManualEtb, 3500m, "ETB",
                DateTime.UtcNow.AddDays(-1)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreatePrice_WhenSameEffectiveDateExists_ReturnsConflict()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        var effective = DateTime.UtcNow.AddDays(-2);
        db.SubscriptionPlanPrices.Add(new SubscriptionPlanPrice
        {
            SubscriptionPlanId = plan.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Amount = 3000m,
            CurrencyCode = "ETB",
            EffectiveFromUtc = effective
        });
        await db.SaveChangesAsync();

        var result = await CreateController(db).CreatePrice(
            new CreateSubscriptionPlanPriceRequest(
                plan.Id, SubscriptionBillingCycle.Monthly,
                SubscriptionPaymentMethod.ManualEtb, 3500m, "ETB",
                effective),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Single(await db.SubscriptionPlanPrices.ToListAsync());
    }

    [Fact]
    public async Task CreatePrice_ClosesPreviousActivePrice()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        var effective = DateTime.UtcNow.AddDays(-10);
        var previous = new SubscriptionPlanPrice
        {
            SubscriptionPlanId = plan.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Amount = 3000m,
            CurrencyCode = "ETB",
            IsActive = true,
            EffectiveFromUtc = effective
        };
        db.SubscriptionPlanPrices.Add(previous);
        await db.SaveChangesAsync();

        var nextEffective = DateTime.UtcNow.AddDays(-1);
        var result = await CreateController(db).CreatePrice(
            new CreateSubscriptionPlanPriceRequest(
                plan.Id, SubscriptionBillingCycle.Monthly,
                SubscriptionPaymentMethod.ManualEtb, 3500m, "ETB",
                nextEffective),
            CancellationToken.None);

        Assert.IsType<CreatedAtActionResult>(result);
        var updatedPrevious = await db.SubscriptionPlanPrices
            .IgnoreQueryFilters()
            .SingleAsync(x => x.Id == previous.Id);
        Assert.False(updatedPrevious.IsActive);
        Assert.Equal(nextEffective, updatedPrevious.EffectiveToUtc);
        var prices = await db.SubscriptionPlanPrices.ToListAsync();
        Assert.Equal(2, prices.Count);
        Assert.Contains(prices, x => x.IsActive && x.Amount == 3500m);
    }

    [Theory]
    [InlineData("", "VAT", 15)]
    [InlineData("VAT", "", 15)]
    [InlineData("VAT", "VAT", -0.01)]
    [InlineData("VAT", "VAT", 100.01)]
    public async Task CreateTaxRule_InvalidDetails_ReturnsBadRequest(
        string name, string code, double rate)
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).CreateTaxRule(
            new CreateSubscriptionTaxRuleRequest(
                name, code, (decimal)rate, true, false, Utc(), null),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(await db.SubscriptionTaxRules.ToListAsync());
    }

    [Fact]
    public async Task CreateTaxRule_WhenEndDateIsNotAfterStart_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).CreateTaxRule(
            new CreateSubscriptionTaxRuleRequest(
                "VAT", "VAT", 15m, true, false, Utc(2), Utc(2)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreateTaxRule_WhenCodeAlreadyExists_ReturnsConflict()
    {
        await using var db = await CreateDbAsync();
        db.SubscriptionTaxRules.Add(new SubscriptionTaxRule
        {
            Name = "VAT",
            TaxCode = "VAT",
            Rate = 15m,
            EffectiveFromUtc = Utc()
        });
        await db.SaveChangesAsync();

        var result = await CreateController(db).CreateTaxRule(
            new CreateSubscriptionTaxRuleRequest(
                "Updated VAT", " vat ", 15m, true, false, Utc(2), null),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Single(await db.SubscriptionTaxRules.ToListAsync());
    }

    [Fact]
    public async Task CreateTaxRule_NormalizesCodeAndPersists()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).CreateTaxRule(
            new CreateSubscriptionTaxRuleRequest(
                " VAT ", " vat ", 15m, true, true, Utc(), null),
            CancellationToken.None);

        Assert.IsType<CreatedAtActionResult>(result);
        var rule = await db.SubscriptionTaxRules.SingleAsync();
        Assert.Equal("VAT", rule.Name);
        Assert.Equal("VAT", rule.TaxCode);
        Assert.Equal(15m, rule.Rate);
        Assert.True(rule.IsInclusive);
    }

    [Fact]
    public async Task UpdateTaxRule_WhenMissing_ReturnsNotFound()
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdateTaxRule(
            Guid.NewGuid(),
            new UpdateSubscriptionTaxRuleRequest("VAT", 15m, true, false, null),
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData("", 15)]
    [InlineData("VAT", -1)]
    [InlineData("VAT", 101)]
    public async Task UpdateTaxRule_InvalidNameOrRate_ReturnsBadRequest(
        string name, double rate)
    {
        await using var db = await CreateDbAsync();
        var result = await CreateController(db).UpdateTaxRule(
            Guid.NewGuid(),
            new UpdateSubscriptionTaxRuleRequest(
                name, (decimal)rate, true, false, null),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UpdateTaxRule_WhenEndDatePrecedesStart_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var rule = new SubscriptionTaxRule
        {
            Name = "VAT", TaxCode = "VAT", Rate = 15m,
            EffectiveFromUtc = Utc(10)
        };
        db.SubscriptionTaxRules.Add(rule);
        await db.SaveChangesAsync();

        var result = await CreateController(db).UpdateTaxRule(
            rule.Id,
            new UpdateSubscriptionTaxRuleRequest(
                "VAT", 15m, true, false, Utc(9)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(rule.EffectiveToUtc);
    }

    [Fact]
    public async Task UpdateTaxRule_UpdatesExistingRule()
    {
        await using var db = await CreateDbAsync();
        var rule = new SubscriptionTaxRule
        {
            Name = "VAT", TaxCode = "VAT", Rate = 15m,
            EffectiveFromUtc = Utc()
        };
        db.SubscriptionTaxRules.Add(rule);
        await db.SaveChangesAsync();

        var result = await CreateController(db).UpdateTaxRule(
            rule.Id,
            new UpdateSubscriptionTaxRuleRequest(
                "Reduced VAT", 10m, false, true, Utc(10)),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Reduced VAT", rule.Name);
        Assert.Equal(10m, rule.Rate);
        Assert.False(rule.IsEnabled);
        Assert.True(rule.IsInclusive);
        Assert.Equal(Utc(10), rule.EffectiveToUtc);
    }
}
