using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionOnlinePaymentServiceTests
{
    private const string ProviderCode = "test-gateway";
    private const string Reference = "CSM-ONLINE-TEST";
    private const string EventId = "event-001";
    private const string PayloadHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private sealed class FakeGateway : ISubscriptionPaymentGateway
    {
        public string ProviderCode => "test-gateway";
        public string DisplayName => "Test Gateway";
        public bool IsConfigured => true;
        public int WebhookCalls { get; private set; }

        public SubscriptionGatewayWebhookResult Webhook { get; set; } =
            new(true, SubscriptionOnlinePaymentServiceTests.ProviderCode, EventId, "transaction-001",
                Reference, 25m, "USD",
                SubscriptionGatewayPaymentState.Pending,
                "pending", DateTime.UtcNow, PayloadHash);

        public Task<SubscriptionGatewayCheckoutSession> CreateCheckoutSessionAsync(
            SubscriptionGatewayCheckoutRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionGatewayVerificationResult> VerifyPaymentAsync(
            SubscriptionGatewayVerificationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionGatewayWebhookResult> ValidateWebhookAsync(
            SubscriptionGatewayWebhookRequest request,
            CancellationToken cancellationToken = default)
        {
            WebhookCalls++;
            return Task.FromResult(Webhook);
        }
    }

    private sealed class FakeGatewayRegistry(FakeGateway gateway)
        : ISubscriptionPaymentGatewayRegistry
    {
        public ISubscriptionPaymentGateway GetProvider(string providerCode) =>
            string.Equals(providerCode, gateway.ProviderCode,
                StringComparison.OrdinalIgnoreCase)
                ? gateway
                : throw new KeyNotFoundException("Provider not found.");

        public IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
            GetAvailableProviders() => [];
    }

    private sealed class FakeRefundRegistry
        : ISubscriptionPaymentRefundGatewayRegistry
    {
        public ISubscriptionPaymentRefundGateway GetProvider(string providerCode) =>
            throw new NotSupportedException();
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        SubscriptionOnlinePaymentService Service,
        FakeGateway Gateway,
        Guid CompanyId,
        Guid PaymentId);

    private static async Task<Fixture> CreateFixtureAsync(
        SubscriptionGatewayEventStatus? existingEventStatus = null,
        int existingAttempts = 0)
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
            Code = "ONLINETEST",
            Name = "Online Payment Test",
            IsActive = true
        };

        var plan = new SubscriptionPlan
        {
            Id = Guid.NewGuid(),
            Code = "STARTER",
            Name = "Starter",
            IsActive = true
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
            CurrencyCode = "USD",
            PriceAmount = 25m,
            StartedAtUtc = now.AddDays(-5),
            CurrentPeriodStartUtc = now.AddDays(-5),
            CurrentPeriodEndUtc = now.AddDays(25),
            TrialStartedAtUtc = now.AddDays(-5),
            TrialEndsAtUtc = now.AddDays(25),
            CreatedAtUtc = now.AddDays(-5),
            UpdatedAtUtc = now
        };

        var payment = new SubscriptionPayment
        {
            Id = Guid.NewGuid(),
            CompanySubscriptionId = subscription.Id,
            CompanySubscription = subscription,
            SubscriptionPlanId = plan.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PlanCodeSnapshot = plan.Code,
            PlanNameSnapshot = plan.Name,
            PaymentMethod = SubscriptionPaymentMethod.OnlineUsd,
            Status = SubscriptionPaymentStatus.Pending,
            Amount = 25m,
            PaymentDate = DateOnly.FromDateTime(now),
            CurrencyCode = "USD",
            ProviderCode = ProviderCode,
            PaymentReference = Reference,
            SubmittedAtUtc = now
        };

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        db.CompanySubscriptions.Add(subscription);
        db.SubscriptionPayments.Add(payment);

        if (existingEventStatus.HasValue)
        {
            db.SubscriptionGatewayEvents.Add(new SubscriptionGatewayEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                SubscriptionPaymentId = payment.Id,
                ProviderCode = ProviderCode,
                ProviderEventId = EventId,
                ProviderTransactionId = "transaction-001",
                MerchantReference = Reference,
                Amount = 25m,
                CurrencyCode = "USD",
                ProviderStatus = "pending",
                PayloadSha256 = PayloadHash,
                ProcessingStatus = existingEventStatus.Value,
                ProcessingAttempts = existingAttempts,
                ReceivedAtUtc = now.AddMinutes(-1)
            });
        }

        await db.SaveChangesAsync();

        var gateway = new FakeGateway();
        var service = new SubscriptionOnlinePaymentService(
            db,
            new FakeGatewayRegistry(gateway),
            new FakeRefundRegistry(),
            new AuditService(db));

        return new Fixture(db, service, gateway, company.Id, payment.Id);
    }

    private static SubscriptionGatewayWebhookRequest CreateRequest() =>
        new(new Dictionary<string, string>(),
            new ReadOnlyMemory<byte>([1, 2, 3]));

    [Fact]
    public async Task ProcessWebhook_FailedEventCanBeRetried()
    {
        var f = await CreateFixtureAsync(
            SubscriptionGatewayEventStatus.Failed, 1);
        await using var db = f.Db;

        await f.Service.ProcessWebhookAsync(
            ProviderCode, CreateRequest());

        var gatewayEvent = await db.SubscriptionGatewayEvents.SingleAsync();

        Assert.Equal(SubscriptionGatewayEventStatus.Processed,
            gatewayEvent.ProcessingStatus);
        Assert.Equal(2, gatewayEvent.ProcessingAttempts);
        Assert.Null(gatewayEvent.FailureReason);
        Assert.NotNull(gatewayEvent.ProcessedAtUtc);
        Assert.Equal(1, f.Gateway.WebhookCalls);
    }

    [Fact]
    public async Task ProcessWebhook_ProcessedDuplicateIsIgnored()
    {
        var f = await CreateFixtureAsync(
            SubscriptionGatewayEventStatus.Processed, 1);
        await using var db = f.Db;

        await f.Service.ProcessWebhookAsync(
            ProviderCode, CreateRequest());

        var gatewayEvent = await db.SubscriptionGatewayEvents.SingleAsync();

        Assert.Equal(SubscriptionGatewayEventStatus.Processed,
            gatewayEvent.ProcessingStatus);
        Assert.Equal(1, gatewayEvent.ProcessingAttempts);
        Assert.Equal(1, f.Gateway.WebhookCalls);
    }

    [Fact]
    public async Task ProcessWebhook_ReusedEventIdWithDifferentHashIsRejected()
    {
        var f = await CreateFixtureAsync(
            SubscriptionGatewayEventStatus.Processed, 1);
        await using var db = f.Db;

        f.Gateway.Webhook = f.Gateway.Webhook with
        {
            PayloadSha256 = "b".PadLeft(64, 'b')
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Service.ProcessWebhookAsync(
                ProviderCode, CreateRequest()));

        Assert.Contains("different payload", exception.Message);
        Assert.Equal(SubscriptionGatewayEventStatus.Processed,
            (await db.SubscriptionGatewayEvents.SingleAsync()).ProcessingStatus);
        Assert.Equal(1, await db.SubscriptionGatewayEvents.CountAsync());
    }

    [Fact]
    public async Task ProcessWebhook_AmountMismatchMarksEventFailed()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        f.Gateway.Webhook = f.Gateway.Webhook with { Amount = 26m };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Service.ProcessWebhookAsync(
                ProviderCode, CreateRequest()));

        Assert.Contains("amount or currency", exception.Message);

        var gatewayEvent = await db.SubscriptionGatewayEvents.SingleAsync();
        Assert.Equal(SubscriptionGatewayEventStatus.Failed,
            gatewayEvent.ProcessingStatus);
        Assert.Equal(1, gatewayEvent.ProcessingAttempts);
        Assert.Contains("amount or currency", gatewayEvent.FailureReason);
        Assert.Equal(SubscriptionPaymentStatus.Pending,
            (await db.SubscriptionPayments.SingleAsync()).Status);
    }

    [Fact]
    public async Task ProcessWebhook_ProviderCodeMatchingIsCaseInsensitive()
    {
        var f = await CreateFixtureAsync();
        await using var db = f.Db;

        await f.Service.ProcessWebhookAsync(
            "TEST-GATEWAY", CreateRequest());

        var gatewayEvent = await db.SubscriptionGatewayEvents.SingleAsync();

        Assert.Equal(SubscriptionGatewayEventStatus.Processed,
            gatewayEvent.ProcessingStatus);
        Assert.Equal(ProviderCode, gatewayEvent.ProviderCode);
    }
}
