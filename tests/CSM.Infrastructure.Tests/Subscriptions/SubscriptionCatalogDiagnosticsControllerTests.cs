using System.Reflection;
using CSM.Api.Controllers;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Subscriptions;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionCatalogDiagnosticsControllerTests
{
    private static async Task<ApplicationDbContext> CreateDbAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static object? Property(object? value, string name) =>
        value?.GetType().GetProperty(
            name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(value);

    [Fact]
    public void Controller_RequiresSuperAdminRole()
    {
        var attribute = typeof(SubscriptionCatalogDiagnosticsController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Single();

        Assert.Equal(AppRoles.SuperAdmin, attribute.Roles);
    }

    [Fact]
    public async Task GetDiagnostics_WhenEmpty_ReturnsIncompleteCatalogCounts()
    {
        await using var db = await CreateDbAsync();
        var result = await new SubscriptionCatalogDiagnosticsController(db)
            .GetDiagnostics(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal("catalog_incomplete", Property(ok.Value, "status"));

        var expected = Property(ok.Value, "expected");
        Assert.Equal(3, Property(expected, "plans"));
        Assert.Equal(13, Property(expected, "features"));
        Assert.Equal(39, Property(expected, "planFeatureMappings"));

        var actual = Property(ok.Value, "actual");
        Assert.Equal(0, Property(actual, "plans"));
        Assert.Equal(0, Property(actual, "activePlans"));
        Assert.Equal(0, Property(actual, "features"));
        Assert.Equal(0, Property(actual, "activeFeatures"));
        Assert.Equal(0, Property(actual, "planFeatureMappings"));
        Assert.Equal(0, Property(actual, "configuredPrices"));
        Assert.IsType<DateTime>(Property(ok.Value, "checkedAtUtc"));
    }

    [Fact]
    public async Task GetDiagnostics_CountsSoftDeletedRowsButNotAsActive()
    {
        await using var db = await CreateDbAsync();

        db.SubscriptionPlans.AddRange(
            new SubscriptionPlan
            {
                Code = "A", Name = "A", IsActive = true
            },
            new SubscriptionPlan
            {
                Code = "B", Name = "B", IsActive = false
            },
            new SubscriptionPlan
            {
                Code = "C", Name = "C", IsActive = true
            });

        db.SubscriptionFeatures.AddRange(
            new SubscriptionFeature
            {
                Code = "F1", Name = "F1", Category = "A", IsActive = true
            },
            new SubscriptionFeature
            {
                Code = "F2", Name = "F2", Category = "A", IsActive = false
            });

        await db.SaveChangesAsync();

        var deletedPlan = await db.SubscriptionPlans
            .SingleAsync(x => x.Code == "C");
        deletedPlan.IsDeleted = true;

        var deletedFeature = await db.SubscriptionFeatures
            .SingleAsync(x => x.Code == "F2");
        deletedFeature.IsDeleted = true;


        Assert.True(db.Entry(deletedPlan).Property(x => x.IsDeleted).CurrentValue);
        Assert.True(db.Entry(deletedPlan).Property(x => x.IsDeleted).IsModified);
        await db.SaveChangesAsync();

        var persistedPlans = await db.SubscriptionPlans
            .IgnoreQueryFilters()
            .OrderBy(x => x.Code)
            .ToListAsync();

        Assert.Equal(3, persistedPlans.Count);
        Assert.True(persistedPlans.Single(x => x.Code == "C").IsDeleted);

        Assert.Equal(
            1,
            await db.SubscriptionPlans.CountAsync(
                x => x.IsActive && !x.IsDeleted));

        var result = await new SubscriptionCatalogDiagnosticsController(db)
            .GetDiagnostics(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal("catalog_incomplete", Property(ok.Value, "status"));

        var actual = Property(ok.Value, "actual");
        Assert.Equal(3, Property(actual, "plans"));
        Assert.Equal(1, Property(actual, "activePlans"));
        Assert.Equal(2, Property(actual, "features"));
        Assert.Equal(1, Property(actual, "activeFeatures"));
    }

    [Fact]
    public async Task GetDiagnostics_ReportsConfiguredPricesIncludingSoftDeleted()
    {
        await using var db = await CreateDbAsync();
        var plan = new SubscriptionPlan { Code = "STARTER", Name = "Starter" };
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        db.SubscriptionPlanPrices.AddRange(
            new SubscriptionPlanPrice
            {
                SubscriptionPlanId = plan.Id,
                Amount = 3500m,
                CurrencyCode = "ETB",
                IsDeleted = false
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlanId = plan.Id,
                Amount = 35000m,
                CurrencyCode = "ETB",
                IsDeleted = true
            });
        await db.SaveChangesAsync();

        var result = await new SubscriptionCatalogDiagnosticsController(db)
            .GetDiagnostics(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var actual = Property(ok.Value, "actual");
        Assert.Equal(2, Property(actual, "configuredPrices"));
    }
}
