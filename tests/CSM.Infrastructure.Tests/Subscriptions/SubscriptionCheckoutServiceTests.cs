using CSM.Application.Subscriptions;
using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Services;
using CSM.Infrastructure.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionCheckoutServiceTests
{
    private const string ProviderCode = "test-gateway";
    private const string ReturnUrl = "https://example.test/subscription/return";
    private const string CancelUrl = "https://example.test/subscription/cancel";

    private sealed class FakeGateway(string code = ProviderCode)
        : ISubscriptionPaymentGateway
    {
        public string ProviderCode { get; } = code;
        public string DisplayName => "Test Gateway";
        public bool IsConfigured { get; set; } = true;
        public int CallCount { get; private set; }
        public SubscriptionGatewayCheckoutRequest? LastRequest { get; private set; }
        public Exception? CreateException { get; set; }

        public SubscriptionGatewayCheckoutSession Session { get; set; } =
            new("test-gateway", "checkout-123",
                new Uri("https://gateway.example.test/checkout/123"),
                DateTime.UtcNow.AddMinutes(30));

        public Task<SubscriptionGatewayCheckoutSession> CreateCheckoutSessionAsync(
            SubscriptionGatewayCheckoutRequest request,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;

            if (CreateException is not null)
                throw CreateException;

            return Task.FromResult(Session);
        }

        public Task<SubscriptionGatewayVerificationResult> VerifyPaymentAsync(
            SubscriptionGatewayVerificationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionGatewayWebhookResult> ValidateWebhookAsync(
            SubscriptionGatewayWebhookRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeRegistry(params ISubscriptionPaymentGateway[] providers)
        : ISubscriptionPaymentGatewayRegistry
    {
        public ISubscriptionPaymentGateway GetProvider(string providerCode) =>
            providers.FirstOrDefault(x =>
                string.Equals(x.ProviderCode, providerCode,
                    StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException("Provider not found.");

        public IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
            GetAvailableProviders() =>
            providers.Where(x => x.IsConfigured)
                .Select(x => new SubscriptionPaymentGatewayDescriptor(
                    x.ProviderCode, x.DisplayName, true))
                .ToList();
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        SubscriptionCheckoutService Service,
        FakeGateway Gateway,
        Guid CompanyId,
        Guid UserId,
        Guid PlanId,
        Guid SubscriptionId);

    private static async Task<Fixture> CreateFixtureAsync(
        bool addPrice = true,
        bool addSubscription = true,
        bool activeCompany = true,
        bool activeUser = true,
        bool activePlan = true,
        bool activePrice = true,
        decimal amount = 25m,
        string currency = "USD",
        SubscriptionPaymentMethod method = SubscriptionPaymentMethod.OnlineUsd,
        DateTime? effectiveFrom = null,
        DateTime? effectiveTo = null,
        FakeGateway? gateway = null,
        string? returnUrl = ReturnUrl,
        string? cancelUrl = CancelUrl,
        int priceCount = 1)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w =>
                w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = DateTime.UtcNow;
        var company = new Company
        {
            Id = Guid.NewGuid(),
            Code = "CHKTEST",
            Name = "Checkout Test Company",
            IsActive = activeCompany
        };

        var plan = new SubscriptionPlan
        {
            Id = Guid.NewGuid(),
            Code = "STARTER",
            Name = "Starter",
            IsActive = activePlan
        };

        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Email = "checkout@test.local",
            NormalizedEmail = "CHECKOUT@TEST.LOCAL",
            PasswordHash = "test-hash",
            FirstName = "Checkout",
            LastName = "Tester",
            IsActive = activeUser
        };

        var subscription = new CompanySubscription
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Company = company,
            SubscriptionPlanId = plan.Id,
            SubscriptionPlan = plan,
            Status = SubscriptionStatus.Trialing,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            CurrencyCode = "ETB",
            PriceAmount = 3500m,
            StartedAtUtc = now.AddDays(-5),
            CurrentPeriodStartUtc = now.AddDays(-5),
            CurrentPeriodEndUtc = now.AddDays(25),
            TrialStartedAtUtc = now.AddDays(-5),
            TrialEndsAtUtc = now.AddDays(25),
            CreatedAtUtc = now.AddDays(-5),
            UpdatedAtUtc = now
        };

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        db.Users.Add(user);

        if (addSubscription)
            db.CompanySubscriptions.Add(subscription);

        if (addPrice)
        {
            for (var i = 0; i < priceCount; i++)
            {
                db.SubscriptionPlanPrices.Add(new SubscriptionPlanPrice
                {
                    Id = Guid.NewGuid(),
                    SubscriptionPlanId = plan.Id,
                    SubscriptionPlan = plan,
                    BillingCycle = SubscriptionBillingCycle.Monthly,
                    PaymentMethod = method,
                    Amount = amount,
                    CurrencyCode = currency,
                    IsActive = activePrice,
                    EffectiveFromUtc = effectiveFrom ?? now.AddDays(-30),
                    EffectiveToUtc = effectiveTo
                });
            }
        }

        await db.SaveChangesAsync();

        gateway ??= new FakeGateway();

        var service = new SubscriptionCheckoutService(
            db,
            new FakeRegistry(gateway),
            new AuditService(db),
            Options.Create(new SubscriptionGatewayOptions
            {
                ReturnUrl = returnUrl,
                CancelUrl = cancelUrl
            }));

        return new Fixture(
            db, service, gateway, company.Id, user.Id, plan.Id, subscription.Id);
    }

    private static Task<SubscriptionCheckoutResult> CreateCheckoutAsync(
        Fixture f,
        string? key = null,
        Guid? planId = null,
        string providerCode = ProviderCode,
        SubscriptionBillingCycle cycle = SubscriptionBillingCycle.Monthly,
        CancellationToken cancellationToken = default) =>
        f.Service.CreateOnlineUsdCheckoutAsync(
            f.CompanyId,
            f.UserId,
            planId ?? f.PlanId,
            cycle,
            providerCode,
            key ?? Guid.NewGuid().ToString(),
            "127.0.0.1",
            cancellationToken);

    [Fact]
    public async Task GetAvailableProviders_ReturnsConfiguredProviders()
    {
        var gateway = new FakeGateway();
        var f = await CreateFixtureAsync(gateway: gateway);
        await using var db = f.Db;

        var providers = f.Service.GetAvailableProviders();

        Assert.Single(providers);
        Assert.Equal(ProviderCode, providers[0].ProviderCode);
        Assert.True(providers[0].IsAvailable);
    }

    [Fact]
    public async Task CreateCheckout_CreatesPendingUsdPaymentAndPersistsSession()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        var result = await CreateCheckoutAsync(f);
        var payment = await db.SubscriptionPayments.SingleAsync();

        Assert.Equal(payment.Id, result.PaymentId);
        Assert.Equal("Pending", result.Status);
        Assert.Equal(25m, result.Amount);
        Assert.Equal("USD", result.CurrencyCode);
        Assert.Equal("STARTER", result.PlanCode);
        Assert.Equal("Starter", result.PlanName);
        Assert.Equal("Monthly", result.BillingCycle);
        Assert.Equal(ProviderCode, result.ProviderCode);
        Assert.Equal("checkout-123", payment.ProviderCheckoutId);
        Assert.Equal(result.CheckoutUrl.AbsoluteUri, payment.CheckoutUrl);
        Assert.Equal(SubscriptionPaymentMethod.OnlineUsd, payment.PaymentMethod);
        Assert.Equal(SubscriptionPaymentStatus.Pending, payment.Status);
        Assert.Equal(1, f.Gateway.CallCount);
        var expectedReturnUrl =
            $"{ReturnUrl}?paymentId={payment.Id:D}&providerCode={Uri.EscapeDataString(ProviderCode)}";
        var expectedCancelUrl =
            $"{CancelUrl}?paymentId={payment.Id:D}&providerCode={Uri.EscapeDataString(ProviderCode)}&checkoutCancelled=true";

        Assert.Equal(
            expectedReturnUrl,
            f.Gateway.LastRequest!.ReturnUrl.AbsoluteUri);
        Assert.Equal(
            expectedCancelUrl,
            f.Gateway.LastRequest.CancelUrl.AbsoluteUri);
        Assert.Equal(1, await db.SubscriptionEvents.CountAsync());
        Assert.Equal(1, await db.AuditLogs.CountAsync());
    }

    [Fact]
    public async Task CreateCheckout_SameKeyReturnsExistingCheckoutWithoutCallingProviderAgain()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;
        var key = Guid.NewGuid().ToString();

        var first = await CreateCheckoutAsync(f, key);
        var second = await CreateCheckoutAsync(f, key);

        Assert.Equal(first.PaymentId, second.PaymentId);
        Assert.Equal(first.CheckoutUrl, second.CheckoutUrl);
        Assert.Equal(1, f.Gateway.CallCount);
        Assert.Single(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_SameKeyDifferentPlan_RejectsRetry()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;
        var key = Guid.NewGuid().ToString();

        await CreateCheckoutAsync(f, key);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f, key, Guid.NewGuid()));

        Assert.Equal(1, f.Gateway.CallCount);
    }

    [Fact]
    public async Task CreateCheckout_SameKeyDifferentProvider_RejectsRetry()
    {
        var secondGateway = new FakeGateway("other-gateway");
        var f = await CreateFixtureAsync(gateway: new FakeGateway());
        await using var db = f.Db;

        // Rebuild the service with both providers so the second provider resolves.
        var registry = new FakeRegistry(f.Gateway, secondGateway);
        var service = new SubscriptionCheckoutService(
            db, registry, new AuditService(db),
            Options.Create(new SubscriptionGatewayOptions
            {
                ReturnUrl = ReturnUrl,
                CancelUrl = CancelUrl
            }));

        var key = Guid.NewGuid().ToString();
        await service.CreateOnlineUsdCheckoutAsync(
            f.CompanyId, f.UserId, f.PlanId,
            SubscriptionBillingCycle.Monthly, ProviderCode, key);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateOnlineUsdCheckoutAsync(
                f.CompanyId, f.UserId, f.PlanId,
                SubscriptionBillingCycle.Monthly, "other-gateway", key));

        Assert.Equal(1, f.Gateway.CallCount);
        Assert.Equal(0, secondGateway.CallCount);
    }

    [Fact]
    public async Task CreateCheckout_EmptyIdentifiers_RejectsRequest()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Service.CreateOnlineUsdCheckoutAsync(
                Guid.Empty, f.UserId, f.PlanId,
                SubscriptionBillingCycle.Monthly, ProviderCode, Guid.NewGuid().ToString()));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Service.CreateOnlineUsdCheckoutAsync(
                f.CompanyId, Guid.Empty, f.PlanId,
                SubscriptionBillingCycle.Monthly, ProviderCode, Guid.NewGuid().ToString()));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Service.CreateOnlineUsdCheckoutAsync(
                f.CompanyId, f.UserId, Guid.Empty,
                SubscriptionBillingCycle.Monthly, ProviderCode, Guid.NewGuid().ToString()));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InvalidIdempotencyKey_RejectsRequest()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateCheckoutAsync(f, "not-a-guid"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateCheckoutAsync(f, Guid.Empty.ToString()));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InvalidProviderCode_RejectsRequest()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateCheckoutAsync(f, providerCode: " "));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_UnknownProvider_RejectsRequest()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            CreateCheckoutAsync(f, providerCode: "unknown"));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_UserOutsideCompany_RejectsRequest()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;
        var otherCompanyId = Guid.NewGuid();

        var user = await db.Users.SingleAsync();
        user.CompanyId = otherCompanyId;
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InactiveUser_RejectsRequest()
    {
        var f = await CreateFixtureAsync(activeUser: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InactiveCompany_RejectsRequest()
    {
        var f = await CreateFixtureAsync(activeCompany: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_NoSubscription_RejectsRequest()
    {
        var f = await CreateFixtureAsync(addSubscription: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_NoUsdPrice_RejectsRequest()
    {
        var f = await CreateFixtureAsync(addPrice: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InactivePlan_RejectsRequest()
    {
        var f = await CreateFixtureAsync(activePlan: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_InactivePrice_RejectsRequest()
    {
        var f = await CreateFixtureAsync(activePrice: false);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_ExpiredPrice_RejectsRequest()
    {
        var f = await CreateFixtureAsync(
            effectiveTo: DateTime.UtcNow.AddDays(-1));
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_WrongCurrency_RejectsRequest()
    {
        var f = await CreateFixtureAsync(currency: "ETB");
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_WrongPaymentMethod_RejectsRequest()
    {
        var f = await CreateFixtureAsync(
            method: SubscriptionPaymentMethod.ManualEtb);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_MultipleActivePrices_RejectsRequest()
    {
        var f = await CreateFixtureAsync(priceCount: 2);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_ZeroPrice_RejectsRequest()
    {
        var f = await CreateFixtureAsync(amount: 0m);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateCheckout_ProviderFailure_MarksPaymentFailed()
    {
        var gateway = new FakeGateway
        {
            CreateException = new IOException("provider outage")
        };
        var f = await CreateFixtureAsync(gateway: gateway);
        await using var db = f.Db;

        await Assert.ThrowsAsync<IOException>(() => CreateCheckoutAsync(f));

        var payment = await db.SubscriptionPayments.SingleAsync();
        Assert.Equal(SubscriptionPaymentStatus.Failed, payment.Status);
        Assert.Contains("provider outage", payment.FailureReason);
        Assert.NotNull(payment.ProcessedAtUtc);
    }

    [Fact]
    public async Task CreateCheckout_InvalidProviderSession_MarksPaymentFailed()
    {
        var gateway = new FakeGateway
        {
            Session = new SubscriptionGatewayCheckoutSession(
                ProviderCode, "bad-session",
                new Uri("http://gateway.example.test/checkout"),
                null)
        };
        var f = await CreateFixtureAsync(gateway: gateway);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        var payment = await db.SubscriptionPayments.SingleAsync();
        Assert.Equal(SubscriptionPaymentStatus.Failed, payment.Status);
        Assert.NotNull(payment.FailureReason);
    }

    [Fact]
    public async Task CreateCheckout_WrongProviderInSession_MarksPaymentFailed()
    {
        var gateway = new FakeGateway
        {
            Session = new SubscriptionGatewayCheckoutSession(
                "different-provider", "session-1",
                new Uri("https://gateway.example.test/checkout"), null)
        };
        var f = await CreateFixtureAsync(gateway: gateway);
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Equal(
            SubscriptionPaymentStatus.Failed,
            (await db.SubscriptionPayments.SingleAsync()).Status);
    }

    [Fact]
    public async Task CreateCheckout_InvalidReturnUrl_RejectsBeforeCreatingPayment()
    {
        var f = await CreateFixtureAsync(returnUrl: "http://insecure.test/return");
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, f.Gateway.CallCount);
    }

    [Fact]
    public async Task CreateCheckout_InvalidCancelUrl_RejectsBeforeCreatingPayment()
    {
        var f = await CreateFixtureAsync(cancelUrl: "http://insecure.test/cancel");
        await using var db = f.Db;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateCheckoutAsync(f));

        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, f.Gateway.CallCount);
    }

    [Fact]
    public async Task CreateCheckout_CancellationLeavesPaymentPending()
    {
        var gateway = new FakeGateway
        {
            CreateException = new OperationCanceledException()
        };
        var f = await CreateFixtureAsync(gateway: gateway);
        await using var db = f.Db;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateCheckoutAsync(f));

        var payment = await db.SubscriptionPayments.SingleAsync();
        Assert.Equal(SubscriptionPaymentStatus.Pending, payment.Status);
        Assert.Null(payment.ProcessedAtUtc);
    }
}
