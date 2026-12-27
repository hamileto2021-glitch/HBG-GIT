using System.Reflection;
using System.Security.Claims;
using CSM.Api.Controllers;
using CSM.Application.Subscriptions;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionsControllerTests
{
    private static readonly Guid CompanyA =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly Guid CompanyB =
        Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static async Task<ApplicationDbContext> CreateDbAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static SubscriptionsController CreateController(
        ApplicationDbContext db,
        string? companyClaim,
        FakeEvaluator evaluator)
    {
        var claims = new List<Claim>();

        if (companyClaim is not null)
            claims.Add(new Claim("company_id", companyClaim));

        var controller = new SubscriptionsController(db, evaluator, new FakePaymentService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(claims, "TestAuthentication"))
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
    public async Task GetMySubscription_WhenCompanyClaimIsMissing_ReturnsForbid()
    {
        await using var db = await CreateDbAsync();
        var evaluator = new FakeEvaluator();
        var controller = CreateController(db, null, evaluator);

        var result = await controller.GetMySubscription(CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, evaluator.CallCount);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetMySubscription_WhenCompanyClaimIsInvalid_ReturnsForbid(
        string claim)
    {
        await using var db = await CreateDbAsync();
        var evaluator = new FakeEvaluator();
        var controller = CreateController(db, claim, evaluator);

        var result = await controller.GetMySubscription(CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, evaluator.CallCount);
    }

    [Fact]
    public async Task GetMySubscription_WhenNoSubscriptionExists_ReturnsEmptyResult()
    {
        await using var db = await CreateDbAsync();
        var evaluator = new FakeEvaluator();
        var controller = CreateController(db, CompanyA.ToString(), evaluator);

        var result = await controller.GetMySubscription(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.False((bool)Property(ok.Value, "hasSubscription")!);
        Assert.Null(Property(ok.Value, "subscription"));
        Assert.Null(Property(ok.Value, "access"));
        Assert.Equal(0, evaluator.CallCount);
    }

    [Fact]
    public async Task GetMySubscription_ReturnsOnlyAuthenticatedCompanySubscription()
    {
        await using var db = await CreateDbAsync();

        var companyA = new Company
        {
            Id = CompanyA,
            Code = "A",
            Name = "Company A"
        };

        var companyB = new Company
        {
            Id = CompanyB,
            Code = "B",
            Name = "Company B"
        };

        var planA = new SubscriptionPlan
        {
            Code = "STARTER",
            Name = "Starter"
        };

        var planB = new SubscriptionPlan
        {
            Code = "ENTERPRISE",
            Name = "Enterprise"
        };

        db.Companies.AddRange(companyA, companyB);
        db.SubscriptionPlans.AddRange(planA, planB);

        db.CompanySubscriptions.AddRange(
            new CompanySubscription
            {
                Id = Guid.NewGuid(),
                CompanyId = CompanyA,
                SubscriptionPlan = planA,
                Status = SubscriptionStatus.Trialing,
                BillingCycle = SubscriptionBillingCycle.Monthly,
                CurrencyCode = "ETB",
                PriceAmount = 3500m,
                StartedAtUtc = DateTime.UtcNow,
                CurrentPeriodStartUtc = DateTime.UtcNow,
                CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(30)
            },
            new CompanySubscription
            {
                Id = Guid.NewGuid(),
                CompanyId = CompanyB,
                SubscriptionPlan = planB,
                Status = SubscriptionStatus.Active,
                BillingCycle = SubscriptionBillingCycle.Annual,
                CurrencyCode = "ETB",
                PriceAmount = 240000m,
                StartedAtUtc = DateTime.UtcNow,
                CurrentPeriodStartUtc = DateTime.UtcNow,
                CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(365)
            });

        await db.SaveChangesAsync();

        var evaluator = new FakeEvaluator();
        var controller = CreateController(db, CompanyA.ToString(), evaluator);

        var result = await controller.GetMySubscription(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.True((bool)Property(ok.Value, "hasSubscription")!);

        var subscription = Property(ok.Value, "subscription");
        Assert.Equal("STARTER", Property(subscription, "planCode"));
        Assert.Equal("Starter", Property(subscription, "planName"));
        Assert.Equal(3500m, Property(subscription, "priceAmount"));

        var access = Property(ok.Value, "access");
        Assert.True((bool)Property(access, "hasFullAccess")!);

        Assert.Equal(CompanyA, evaluator.LastCompanyId);
        Assert.Equal(1, evaluator.CallCount);
    }

    [Fact]
    public async Task GetMySubscription_WhenPlanIsSoftDeleted_ReturnsHistoricalPlan()
    {
        await using var db = await CreateDbAsync();

        var company = new Company
        {
            Id = CompanyA,
            Code = "A",
            Name = "Company A"
        };

        var plan = new SubscriptionPlan
        {
            Code = "STARTER",
            Name = "Starter"
        };

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync();

        db.CompanySubscriptions.Add(new CompanySubscription
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyA,
            SubscriptionPlanId = plan.Id,
            Status = SubscriptionStatus.Trialing,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            CurrencyCode = "ETB",
            PriceAmount = 3500m,
            StartedAtUtc = DateTime.UtcNow,
            CurrentPeriodStartUtc = DateTime.UtcNow,
            CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(30)
        });

        await db.SaveChangesAsync();

        plan.IsDeleted = true;
        await db.SaveChangesAsync();

        var evaluator = new FakeEvaluator();
        var controller = CreateController(db, CompanyA.ToString(), evaluator);

        var result = await controller.GetMySubscription(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.True((bool)Property(ok.Value, "hasSubscription")!);

        var subscription = Property(ok.Value, "subscription");
        Assert.Equal("STARTER", Property(subscription, "planCode"));
        Assert.Equal("Starter", Property(subscription, "planName"));
        Assert.Equal(3500m, Property(subscription, "priceAmount"));
        Assert.Equal(1, evaluator.CallCount);
        Assert.Equal(CompanyA, evaluator.LastCompanyId);
    }


    [Fact]
    public async Task GetPaymentHistory_WhenCompanyClaimIsMissing_ReturnsForbid()
    {
        await using var db = await CreateDbAsync();
        var controller = CreateController(db, null, new FakeEvaluator());

        var result = await controller.GetPaymentHistory(CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetPaymentHistory_WhenCompanyClaimIsInvalid_ReturnsForbid(
        string claim)
    {
        await using var db = await CreateDbAsync();
        var controller = CreateController(db, claim, new FakeEvaluator());

        var result = await controller.GetPaymentHistory(CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task GetPaymentHistory_ReturnsOnlyAuthenticatedCompanyPaymentsInDescendingOrder()
    {
        await using var db = await CreateDbAsync();

        var companyA = new Company
        {
            Id = CompanyA,
            Code = "A",
            Name = "Company A"
        };

        var companyB = new Company
        {
            Id = CompanyB,
            Code = "B",
            Name = "Company B"
        };

        var planA = new SubscriptionPlan
        {
            Code = "STARTER",
            Name = "Starter"
        };

        var planB = new SubscriptionPlan
        {
            Code = "ENTERPRISE",
            Name = "Enterprise"
        };

        db.Companies.AddRange(companyA, companyB);
        db.SubscriptionPlans.AddRange(planA, planB);

        var subscriptionA = new CompanySubscription
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyA,
            SubscriptionPlan = planA,
            Status = SubscriptionStatus.Trialing,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            CurrencyCode = "ETB",
            PriceAmount = 3500m,
            StartedAtUtc = DateTime.UtcNow,
            CurrentPeriodStartUtc = DateTime.UtcNow,
            CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(30)
        };

        var subscriptionB = new CompanySubscription
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyB,
            SubscriptionPlan = planB,
            Status = SubscriptionStatus.Active,
            BillingCycle = SubscriptionBillingCycle.Annual,
            CurrencyCode = "ETB",
            PriceAmount = 240000m,
            StartedAtUtc = DateTime.UtcNow,
            CurrentPeriodStartUtc = DateTime.UtcNow,
            CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(365)
        };

        db.CompanySubscriptions.AddRange(subscriptionA, subscriptionB);
        await db.SaveChangesAsync();

        var olderPayment = new SubscriptionPayment
        {
            CompanySubscriptionId = subscriptionA.Id,
            SubscriptionPlanId = planA.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PlanCodeSnapshot = "STARTER",
            PlanNameSnapshot = "Starter",
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Status = SubscriptionPaymentStatus.Rejected,
            Amount = 3500m,
            PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow.Date),
            CurrencyCode = "ETB",
            PaymentReference = "A-OLDER",
            RejectionReason = "Unclear proof",
            SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-10)
        };

        var newerPayment = new SubscriptionPayment
        {
            CompanySubscriptionId = subscriptionA.Id,
            SubscriptionPlanId = planA.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PlanCodeSnapshot = "STARTER",
            PlanNameSnapshot = "Starter",
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Status = SubscriptionPaymentStatus.Pending,
            Amount = 3500m,
            PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow.Date),
            CurrencyCode = "ETB",
            PaymentReference = "A-NEWER",
            SubmittedAtUtc = DateTime.UtcNow
        };

        var otherCompanyPayment = new SubscriptionPayment
        {
            CompanySubscriptionId = subscriptionB.Id,
            SubscriptionPlanId = planB.Id,
            BillingCycle = SubscriptionBillingCycle.Annual,
            PlanCodeSnapshot = "ENTERPRISE",
            PlanNameSnapshot = "Enterprise",
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Status = SubscriptionPaymentStatus.Approved,
            Amount = 240000m,
            PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow.Date),
            CurrencyCode = "ETB",
            PaymentReference = "B-PRIVATE",
            SubmittedAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        db.SubscriptionPayments.AddRange(
            olderPayment,
            newerPayment,
            otherCompanyPayment);

        await db.SaveChangesAsync();

        var controller = CreateController(
            db,
            CompanyA.ToString(),
            new FakeEvaluator());

        var result = await controller.GetPaymentHistory(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var payments = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            ok.Value).Cast<object>().ToList();

        Assert.Equal(2, payments.Count);
        Assert.Equal(newerPayment.Id, Property(payments[0], "paymentId"));
        Assert.Equal(olderPayment.Id, Property(payments[1], "paymentId"));
        Assert.Equal("A-NEWER", Property(payments[0], "paymentReference"));
        Assert.Equal("A-OLDER", Property(payments[1], "paymentReference"));
        Assert.Equal("Unclear proof", Property(payments[1], "rejectionReason"));
        Assert.DoesNotContain(
            payments,
            payment => Equals(
                Property(payment, "paymentReference"),
                "B-PRIVATE"));
    }

    private sealed class FakePaymentService : ISubscriptionPaymentService
    {
        public Task<SubscriptionPaymentSubmissionResult> SubmitManualEtbAsync(
            Guid companyId,
            Guid userId,
            Guid planId,
            string idempotencyKey,
            SubscriptionBillingCycle billingCycle,
            DateOnly paymentDate,
            string paymentReference,
            Stream proofContent,
            string proofContentType,
            string proofFileName,
            long proofLength,
            string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException(
                "Payment submission is not exercised by these controller tests.");
        }
    }

    private sealed class FakeEvaluator : ISubscriptionAccessEvaluator
    {
        public int CallCount { get; private set; }
        public Guid? LastCompanyId { get; private set; }

        public Task<SubscriptionAccessDecision> EvaluateAsync(
            Guid companyId,
            DateTime? utcNow = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCompanyId = companyId;

            return Task.FromResult(new SubscriptionAccessDecision(
                SubscriptionAccessMode.FullAccess,
                Guid.NewGuid(),
                "STARTER",
                DateTime.UtcNow.AddDays(10),
                "TEST_ACCESS"));
        }
    }
}
