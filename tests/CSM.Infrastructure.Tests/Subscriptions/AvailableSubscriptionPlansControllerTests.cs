using System.Reflection;
using System.Security.Claims;
using CSM.Api.Controllers;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class AvailableSubscriptionPlansControllerTests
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

    private static AvailableSubscriptionPlansController CreateController(
        ApplicationDbContext db)
    {
        var controller = new AvailableSubscriptionPlansController(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            new[] { new Claim(ClaimTypes.NameIdentifier, "test-user") },
                            "TestAuthentication"))
                }
            }
        };

        return controller;
    }

    private static object? Property(object? value, string name) =>
        value?.GetType().GetProperty(
            name,
            BindingFlags.Instance | BindingFlags.Public)?.GetValue(value);

    [Fact]
    public async Task GetAvailable_ReturnsOnlyActivePlansAndEnabledActiveFeatures()
    {
        await using var db = await CreateDbAsync();

        var activePlan = new SubscriptionPlan
        {
            Code = "STARTER",
            Name = "Starter",
            IsActive = true,
            SortOrder = 1
        };

        var inactivePlan = new SubscriptionPlan
        {
            Code = "INACTIVE",
            Name = "Inactive",
            IsActive = false,
            SortOrder = 2
        };

        var deletedPlan = new SubscriptionPlan
        {
            Code = "DELETED",
            Name = "Deleted",
            IsActive = true,
            IsDeleted = true,
            SortOrder = 3
        };

        var includedFeature = new SubscriptionFeature
        {
            Code = "PROJECTS",
            Name = "Project Management",
            Category = "Projects",
            IsActive = true
        };

        var disabledFeature = new SubscriptionFeature
        {
            Code = "PAYROLL",
            Name = "Payroll",
            Category = "Finance",
            IsActive = true
        };

        var inactiveFeature = new SubscriptionFeature
        {
            Code = "REPORTS",
            Name = "Reports",
            Category = "Reports",
            IsActive = false
        };

        db.SubscriptionPlans.AddRange(activePlan, inactivePlan, deletedPlan);
        db.SubscriptionFeatures.AddRange(
            includedFeature, disabledFeature, inactiveFeature);

        db.SubscriptionPlanFeatures.AddRange(
            new SubscriptionPlanFeature
            {
                SubscriptionPlan = activePlan,
                SubscriptionFeature = includedFeature,
                IsEnabled = true
            },
            new SubscriptionPlanFeature
            {
                SubscriptionPlan = activePlan,
                SubscriptionFeature = disabledFeature,
                IsEnabled = false
            },
            new SubscriptionPlanFeature
            {
                SubscriptionPlan = activePlan,
                SubscriptionFeature = inactiveFeature,
                IsEnabled = true
            },
            new SubscriptionPlanFeature
            {
                SubscriptionPlan = activePlan,
                SubscriptionFeature = new SubscriptionFeature
                {
                    Code = "DELETED_FEATURE",
                    Name = "Deleted Feature",
                    Category = "Other",
                    IsActive = true,
                    IsDeleted = true
                },
                IsEnabled = true
            },
            new SubscriptionPlanFeature
            {
                SubscriptionPlan = activePlan,
                SubscriptionFeature = new SubscriptionFeature
                {
                    Code = "DELETED_MAPPING",
                    Name = "Deleted Mapping Feature",
                    Category = "Other",
                    IsActive = true
                },
                IsEnabled = true,
                IsDeleted = true
            });

        await db.SaveChangesAsync();

        deletedPlan.IsDeleted = true;
        db.SubscriptionFeatures.Local
            .Single(x => x.Code == "DELETED_FEATURE").IsDeleted = true;
        db.SubscriptionPlanFeatures.Local
            .Single(x => x.SubscriptionFeature.Code == "DELETED_MAPPING")
            .IsDeleted = true;

        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.GetAvailable(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var plans = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            Property(ok.Value, "plans"));

        var planItems = plans.Cast<object>().ToList();
        var plan = Assert.Single(planItems);

        Assert.Equal("STARTER", Property(plan, "Code"));

        var features = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            Property(plan, "Features"));

        var featureItems = features.Cast<object>().ToList();
        var feature = Assert.Single(featureItems);

        Assert.Equal("PROJECTS", Property(feature, "Code"));
    }

    [Fact]
    public async Task GetAvailable_ReturnsOnlyCurrentlyEffectiveActivePrices()
    {
        await using var db = await CreateDbAsync();

        var now = DateTime.UtcNow;

        var plan = new SubscriptionPlan
        {
            Code = "STARTER",
            Name = "Starter",
            IsActive = true
        };

        db.SubscriptionPlans.Add(plan);

        db.SubscriptionPlanPrices.AddRange(
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 3500m,
                CurrencyCode = "ETB",
                IsActive = true,
                EffectiveFromUtc = now.AddDays(-10)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Annual,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 35000m,
                CurrencyCode = "ETB",
                IsActive = true,
                EffectiveFromUtc = now.AddDays(-10),
                EffectiveToUtc = now.AddDays(10)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.OnlineUsd,
                Amount = 29m,
                CurrencyCode = "USD",
                IsActive = true,
                EffectiveFromUtc = now.AddDays(-1)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 999m,
                CurrencyCode = "ETB",
                IsActive = false,
                EffectiveFromUtc = now.AddDays(-10)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 888m,
                CurrencyCode = "ETB",
                IsActive = true,
                EffectiveFromUtc = now.AddDays(-20),
                EffectiveToUtc = now.AddDays(-1)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 777m,
                CurrencyCode = "ETB",
                IsActive = true,
                EffectiveFromUtc = now.AddDays(5)
            },
            new SubscriptionPlanPrice
            {
                SubscriptionPlan = plan,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Amount = 666m,
                CurrencyCode = "ETB",
                IsActive = true,
                IsDeleted = true,
                EffectiveFromUtc = now.AddDays(-10)
            });

        await db.SaveChangesAsync();

        db.SubscriptionPlanPrices.Local
            .Single(x => x.Amount == 666m).IsDeleted = true;

        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.GetAvailable(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var plans = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            Property(ok.Value, "plans"));

        var planResult = Assert.Single(plans.Cast<object>());
        var prices = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            Property(planResult, "Prices"));

        var priceItems = prices.Cast<object>().ToList();

        Assert.Equal(3, priceItems.Count);

        Assert.Contains(priceItems, price =>
            Equals(Property(price, "Amount"), 3500m) &&
            Equals(Property(price, "CurrencyCode"), "ETB") &&
            Equals(Property(price, "BillingCycle"), "Monthly") &&
            Equals(Property(price, "PaymentMethod"), "ManualEtb"));

        Assert.Contains(priceItems, price =>
            Equals(Property(price, "Amount"), 35000m) &&
            Equals(Property(price, "CurrencyCode"), "ETB") &&
            Equals(Property(price, "BillingCycle"), "Annual"));

        Assert.Contains(priceItems, price =>
            Equals(Property(price, "Amount"), 29m) &&
            Equals(Property(price, "CurrencyCode"), "USD") &&
            Equals(Property(price, "PaymentMethod"), "OnlineUsd"));
    }
}
