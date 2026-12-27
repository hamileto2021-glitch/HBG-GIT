using CSM.Application.Subscriptions.Gateways;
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

    private static ApplicationDbContext CreateUnusedDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ApplicationDbContext(options);
    }

    private static readonly Guid UserA =
        Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private static SubscriptionsController CreateController(
        ApplicationDbContext db,
        string? companyClaim,
        FakeEvaluator evaluator,
        FakePaymentService? paymentService = null,
        string? userIdClaim = null,
        FakeCheckoutService? checkoutService = null)
    {
        var claims = new List<Claim>();

        if (companyClaim is not null)
            claims.Add(new Claim("company_id", companyClaim));

        claims.Add(new Claim(
            ClaimTypes.NameIdentifier,
            userIdClaim ?? UserA.ToString()));

        var controller = new SubscriptionsController(
            db,
            evaluator,
            paymentService ?? new FakePaymentService(),
            checkoutService ?? new FakeCheckoutService())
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

    [Fact]
    public async Task SubmitManualEtbPayment_WhenCompanyClaimIsMissing_ReturnsForbid()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, null, new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SubmitManualEtbPayment_WhenCompanyClaimIsInvalid_ReturnsForbid(
        string companyClaim)
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, companyClaim, new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Theory]
    [InlineData("Weekly")]
    [InlineData("0")]
    public async Task SubmitManualEtbPayment_WhenBillingCycleIsInvalid_ReturnsBadRequest(
        string billingCycle)
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", billingCycle, "2026-12-27",
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Theory]
    [InlineData("27-12-2026")]
    [InlineData("2026/12/27")]
    [InlineData("invalid")]
    public async Task SubmitManualEtbPayment_WhenPaymentDateIsInvalid_ReturnsBadRequest(
        string paymentDate)
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", paymentDate,
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenProofFileIsMissing_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", null, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenProofFileIsEmpty_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var emptyFile = new FormFile(
            new MemoryStream(), 0, 0, "proofFile", "proof.pdf");

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", emptyFile, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenProofExceeds10Mb_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService();
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var oversizedFile = new FormFile(
            new MemoryStream(),
            0,
            10 * 1024 * 1024 + 1,
            "proofFile",
            "proof.pdf");

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", oversizedFile, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, paymentService.CallCount);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenValid_DelegatesAuthenticatedSubmission()
    {
        await using var db = await CreateDbAsync();

        var planId = Guid.NewGuid();
        var proof = CreateProofFile();
        var paymentService = new FakePaymentService
        {
            Result = new SubscriptionPaymentSubmissionResult(
                Guid.NewGuid(), "Pending", 3500m, "ETB",
                "Starter", "Monthly")
        };

        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            planId,
            "idempotency-key-123",
            "Monthly",
            "2026-12-27",
            "BANK-REF-123",
            proof,
            CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, paymentService.CallCount);
        Assert.Equal(CompanyA, paymentService.LastCompanyId);
        Assert.Equal(UserA, paymentService.LastUserId);
        Assert.Equal(planId, paymentService.LastPlanId);
        Assert.Equal("idempotency-key-123", paymentService.LastIdempotencyKey);
        Assert.Equal(SubscriptionBillingCycle.Monthly, paymentService.LastBillingCycle);
        Assert.Equal(new DateOnly(2026, 12, 27), paymentService.LastPaymentDate);
        Assert.Equal("BANK-REF-123", paymentService.LastPaymentReference);
        Assert.Equal("application/pdf", paymentService.LastContentType);
        Assert.Equal("proof.pdf", paymentService.LastFileName);
        Assert.Equal(proof.Length, paymentService.LastProofLength);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenServiceThrowsArgumentException_ReturnsBadRequest()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService
        {
            ExceptionToThrow = new ArgumentException("Invalid payment details.")
        };
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(1, paymentService.CallCount);
    }

    [Fact]
    public async Task SubmitManualEtbPayment_WhenServiceThrowsInvalidOperationException_ReturnsConflict()
    {
        await using var db = await CreateDbAsync();
        var paymentService = new FakePaymentService
        {
            ExceptionToThrow = new InvalidOperationException("Payment already exists.")
        };
        var controller = CreateController(
            db, CompanyA.ToString(), new FakeEvaluator(), paymentService);

        var result = await controller.SubmitManualEtbPayment(
            Guid.NewGuid(), "key", "Monthly", "2026-12-27",
            "REF-1", CreateProofFile(), CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(1, paymentService.CallCount);
    }

    [Fact]
    public void GetOnlineUsdProviders_WhenCompanyClaimIsMissing_ReturnsForbid()
    {
        var controller = CreateController(
            CreateUnusedDb(), null, new FakeEvaluator());

        var result = controller.GetOnlineUsdProviders();

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public void GetOnlineUsdProviders_WhenAuthenticated_ReturnsConfiguredProviders()
    {
        var controller = CreateController(
            CreateUnusedDb(), CompanyA.ToString(), new FakeEvaluator());

        var result = controller.GetOnlineUsdProviders();

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Empty(Assert.IsAssignableFrom<
            IReadOnlyList<SubscriptionPaymentGatewayDescriptor>>(ok.Value));
    }

    [Fact]
    public async Task CreateOnlineUsdCheckout_WhenCompanyClaimIsMissing_ReturnsForbid()
    {
        var controller = CreateController(
            CreateUnusedDb(), null, new FakeEvaluator());

        var result = await controller.CreateOnlineUsdCheckout(
            new CreateOnlineUsdCheckoutRequest(
                Guid.NewGuid(), "Monthly", "provider-x"),
            Guid.NewGuid().ToString(),
            CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task CreateOnlineUsdCheckout_WhenIdempotencyKeyIsInvalid_ReturnsBadRequest(
        string key)
    {
        var controller = CreateController(
            CreateUnusedDb(), CompanyA.ToString(), new FakeEvaluator());

        var result = await controller.CreateOnlineUsdCheckout(
            new CreateOnlineUsdCheckoutRequest(
                Guid.NewGuid(), "Monthly", "provider-x"),
            key,
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreateOnlineUsdCheckout_WhenValid_DelegatesAuthenticatedRequest()
    {
        var planId = Guid.NewGuid();
        var key = Guid.NewGuid().ToString();
        var checkout = new FakeCheckoutService
        {
            Result = new SubscriptionCheckoutResult(
                Guid.NewGuid(),
                "Pending",
                12.50m,
                "USD",
                "STARTER",
                "Starter",
                "Monthly",
                "provider-x",
                new Uri("https://payments.example/checkout/123"),
                DateTime.UtcNow.AddMinutes(20))
        };

        var controller = CreateController(
            CreateUnusedDb(), CompanyA.ToString(), new FakeEvaluator(),
            checkoutService: checkout);

        var result = await controller.CreateOnlineUsdCheckout(
            new CreateOnlineUsdCheckoutRequest(
                planId, "Monthly", "provider-x"),
            key,
            CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, checkout.CallCount);
        Assert.Equal(CompanyA, checkout.LastCompanyId);
        Assert.Equal(UserA, checkout.LastUserId);
        Assert.Equal(planId, checkout.LastPlanId);
        Assert.Equal(SubscriptionBillingCycle.Monthly, checkout.LastBillingCycle);
        Assert.Equal("provider-x", checkout.LastProviderCode);
        Assert.Equal(key, checkout.LastIdempotencyKey);
    }

    [Fact]
    public async Task CreateOnlineUsdCheckout_WhenServiceRejectsRequest_ReturnsConflict()
    {
        var checkout = new FakeCheckoutService
        {
            ExceptionToThrow = new InvalidOperationException(
                "No active USD online price is configured.")
        };

        var controller = CreateController(
            CreateUnusedDb(), CompanyA.ToString(), new FakeEvaluator(),
            checkoutService: checkout);

        var result = await controller.CreateOnlineUsdCheckout(
            new CreateOnlineUsdCheckoutRequest(
                Guid.NewGuid(), "Monthly", "provider-x"),
            Guid.NewGuid().ToString(),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(1, checkout.CallCount);
    }

    private static IFormFile CreateProofFile()
    {
        var content = new byte[] { 1, 2, 3, 4 };
        var file = new FormFile(
            new MemoryStream(content),
            0,
            content.Length,
            "proofFile",
            "proof.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };

        return file;
    }

    private sealed class FakeCheckoutService : ISubscriptionCheckoutService
    {
        public int CallCount { get; private set; }
        public Guid? LastCompanyId { get; private set; }
        public Guid? LastUserId { get; private set; }
        public Guid? LastPlanId { get; private set; }
        public SubscriptionBillingCycle? LastBillingCycle { get; private set; }
        public string? LastProviderCode { get; private set; }
        public string? LastIdempotencyKey { get; private set; }
        public Exception? ExceptionToThrow { get; set; }

        public SubscriptionCheckoutResult Result { get; set; } =
            new(
                Guid.NewGuid(),
                "Pending",
                12.50m,
                "USD",
                "STARTER",
                "Starter",
                "Monthly",
                "provider-x",
                new Uri("https://payments.example/checkout/default"),
                null);

        public IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
            GetAvailableProviders() =>
                Array.Empty<SubscriptionPaymentGatewayDescriptor>();

        public Task<SubscriptionCheckoutResult> CreateOnlineUsdCheckoutAsync(
            Guid companyId,
            Guid userId,
            Guid planId,
            SubscriptionBillingCycle billingCycle,
            string providerCode,
            string idempotencyKey,
            string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCompanyId = companyId;
            LastUserId = userId;
            LastPlanId = planId;
            LastBillingCycle = billingCycle;
            LastProviderCode = providerCode;
            LastIdempotencyKey = idempotencyKey;

            if (ExceptionToThrow is not null)
                throw ExceptionToThrow;

            return Task.FromResult(Result);
        }
    }

    private sealed class FakePaymentService : ISubscriptionPaymentService
    {
        public int CallCount { get; private set; }
        public Guid? LastCompanyId { get; private set; }
        public Guid? LastUserId { get; private set; }
        public Guid? LastPlanId { get; private set; }
        public string? LastIdempotencyKey { get; private set; }
        public SubscriptionBillingCycle? LastBillingCycle { get; private set; }
        public DateOnly? LastPaymentDate { get; private set; }
        public string? LastPaymentReference { get; private set; }
        public string? LastContentType { get; private set; }
        public string? LastFileName { get; private set; }
        public long LastProofLength { get; private set; }
        public SubscriptionPaymentSubmissionResult Result { get; set; } =
            new(Guid.NewGuid(), "Pending", 3500m, "ETB", "Starter", "Monthly");
        public Exception? ExceptionToThrow { get; set; }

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
            CallCount++;
            LastCompanyId = companyId;
            LastUserId = userId;
            LastPlanId = planId;
            LastIdempotencyKey = idempotencyKey;
            LastBillingCycle = billingCycle;
            LastPaymentDate = paymentDate;
            LastPaymentReference = paymentReference;
            LastContentType = proofContentType;
            LastFileName = proofFileName;
            LastProofLength = proofLength;

            if (ExceptionToThrow is not null)
                throw ExceptionToThrow;

            return Task.FromResult(Result);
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
