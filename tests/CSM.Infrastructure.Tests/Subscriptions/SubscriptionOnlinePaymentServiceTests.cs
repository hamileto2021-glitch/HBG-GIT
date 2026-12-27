using CSM.Application.Subscriptions;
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

    private sealed class FakeRefundGateway : ISubscriptionPaymentRefundGateway
    {
        public string ProviderCode => "test-gateway";
        public int RefundCalls { get; private set; }
        public int StatusCalls { get; private set; }
        public Exception? RefundException { get; set; }

        public SubscriptionGatewayRefundStatusResult StatusResult { get; set; } =
            new(true, "test-gateway", SubscriptionGatewayRefundState.Pending,
                string.Empty, 10m, "USD", "pending", null);

        public Task<SubscriptionGatewayRefundResult> RefundAsync(
            SubscriptionGatewayRefundRequest request,
            CancellationToken cancellationToken = default)
        {
            RefundCalls++;

            if (RefundException is not null)
                throw RefundException;

            return Task.FromResult(new SubscriptionGatewayRefundResult(
                true, ProviderCode, "refund-001", request.Amount,
                request.CurrencyCode, "completed", true, DateTime.UtcNow));
        }

        public Task<SubscriptionGatewayRefundStatusResult> GetRefundStatusAsync(
            SubscriptionGatewayRefundStatusRequest request,
            CancellationToken cancellationToken = default)
        {
            StatusCalls++;
            return Task.FromResult(StatusResult);
        }
    }

    private sealed class FakeRefundRegistry(FakeRefundGateway gateway)
        : ISubscriptionPaymentRefundGatewayRegistry
    {
        public ISubscriptionPaymentRefundGateway GetProvider(string providerCode) =>
            string.Equals(providerCode, gateway.ProviderCode,
                StringComparison.OrdinalIgnoreCase)
                ? gateway
                : throw new KeyNotFoundException("Refund provider not found.");
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        SubscriptionOnlinePaymentService Service,
        FakeGateway Gateway,
        FakeRefundGateway RefundGateway,
        Guid CompanyId,
        Guid PaymentId,
        Guid ReviewerUserId);

    private static async Task<Fixture> CreateFixtureAsync(
        SubscriptionGatewayEventStatus? existingEventStatus = null,
        int existingAttempts = 0,
        SubscriptionPaymentStatus paymentStatus = SubscriptionPaymentStatus.Pending)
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
            Status = paymentStatus,
            Amount = 25m,
            PaymentDate = DateOnly.FromDateTime(now),
            CurrencyCode = "USD",
            ProviderCode = ProviderCode,
            ProviderTransactionId = "transaction-001",
            PaymentReference = Reference,
            SubmittedAtUtc = now
        };

        var reviewer = new User
        {
            Id = Guid.NewGuid(),
            Email = "reviewer@example.test",
            NormalizedEmail = "REVIEWER@EXAMPLE.TEST",
            PasswordHash = "test-hash",
            FirstName = "Test",
            LastName = "Reviewer",
            IsActive = true
        };

        db.Users.Add(reviewer);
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
        var refundGateway = new FakeRefundGateway();
        var service = new SubscriptionOnlinePaymentService(
            db,
            new FakeGatewayRegistry(gateway),
            new FakeRefundRegistry(refundGateway),
            new AuditService(db));

        return new Fixture(
            db, service, gateway, refundGateway,
            company.Id, payment.Id, reviewer.Id);
    }

    private static SubscriptionGatewayWebhookRequest CreateRequest() =>
        new(new Dictionary<string, string>(),
            new ReadOnlyMemory<byte>([1, 2, 3]));


    private static Task<SubscriptionOnlineRefundResult> CreateRefundAsync(
        Fixture f) =>
        f.Service.RefundAsync(
            f.PaymentId,
            f.ReviewerUserId,
            10m,
            "Test refund",
            "refund-idempotency-001");

    [Fact]
    public async Task Refund_ProviderTimeoutLeavesRefundProcessing()
    {
        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.Succeeded);
        await using var db = f.Db;

        f.RefundGateway.RefundException =
            new TimeoutException("Simulated provider timeout.");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        Assert.Contains("remains in Processing", exception.Message);

        var refund = await db.SubscriptionRefunds.SingleAsync();
        Assert.Equal("Processing", refund.Status);
        Assert.Equal("refund-idempotency-001", refund.IdempotencyKey);
        Assert.Equal(1, f.RefundGateway.RefundCalls);
    }

    [Fact]
    public async Task Refund_RetryReconcilesCompletedProviderRefundWithoutDuplicateCall()
    {
        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.Succeeded);
        await using var db = f.Db;

        f.RefundGateway.RefundException =
            new TimeoutException("Simulated provider timeout.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        f.RefundGateway.RefundException = null;
        f.RefundGateway.StatusResult = new SubscriptionGatewayRefundStatusResult(
            true,
            ProviderCode,
            SubscriptionGatewayRefundState.Completed,
            "refund-recovered-001",
            10m,
            "USD",
            "completed",
            DateTime.UtcNow);

        var result = await CreateRefundAsync(f);

        var refund = await db.SubscriptionRefunds.SingleAsync();
        var payment = await db.SubscriptionPayments.SingleAsync();

        Assert.Equal("Completed", result.Status);
        Assert.Equal("Completed", refund.Status);
        Assert.Equal("refund-recovered-001", refund.ProviderRefundReference);
        Assert.Equal(SubscriptionPaymentStatus.PartiallyRefunded, payment.Status);
        Assert.Equal(1, f.RefundGateway.RefundCalls);
        Assert.Equal(1, f.RefundGateway.StatusCalls);
    }

    [Fact]
    public async Task Refund_PendingProviderStatusKeepsRefundProcessing()
    {
        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.Succeeded);
        await using var db = f.Db;

        f.RefundGateway.RefundException =
            new TimeoutException("Simulated provider timeout.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        f.RefundGateway.RefundException = null;
        f.RefundGateway.StatusResult = new SubscriptionGatewayRefundStatusResult(
            true,
            ProviderCode,
            SubscriptionGatewayRefundState.Pending,
            string.Empty,
            10m,
            "USD",
            "pending",
            null);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        Assert.Contains("remains in Processing", exception.Message);
        Assert.Equal("Processing",
            (await db.SubscriptionRefunds.SingleAsync()).Status);
        Assert.Equal(1, f.RefundGateway.RefundCalls);
        Assert.Equal(1, f.RefundGateway.StatusCalls);
    }

    [Theory]
    [InlineData("NotFound")]
    [InlineData("Failed")]
    public async Task Refund_FinalNegativeProviderStatusAllowsSafeRetry(
        string providerStateName)
    {
        var providerState = Enum.Parse<SubscriptionGatewayRefundState>(
            providerStateName);

        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.Succeeded);
        await using var db = f.Db;

        f.RefundGateway.RefundException =
            new TimeoutException("Simulated provider timeout.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        f.RefundGateway.RefundException = null;
        f.RefundGateway.StatusResult = new SubscriptionGatewayRefundStatusResult(
            true,
            ProviderCode,
            providerState,
            string.Empty,
            10m,
            "USD",
            providerState.ToString(),
            null);

        var result = await CreateRefundAsync(f);

        var refund = await db.SubscriptionRefunds.SingleAsync();

        Assert.Equal("Completed", result.Status);
        Assert.Equal("Completed", refund.Status);
        Assert.Equal(2, f.RefundGateway.RefundCalls);
        Assert.Equal(1, f.RefundGateway.StatusCalls);
    }

    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 11)]
    public async Task Refund_UnauthenticatedOrMismatchedStatusKeepsRefundProcessing(
        bool isAuthentic,
        int reportedAmountValue)
    {
        decimal reportedAmount = reportedAmountValue;

        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.Succeeded);
        await using var db = f.Db;

        f.RefundGateway.RefundException =
            new TimeoutException("Simulated provider timeout.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        f.RefundGateway.RefundException = null;
        f.RefundGateway.StatusResult = new SubscriptionGatewayRefundStatusResult(
            isAuthentic,
            ProviderCode,
            SubscriptionGatewayRefundState.Completed,
            "refund-untrusted-001",
            reportedAmount,
            "USD",
            "completed",
            DateTime.UtcNow);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        Assert.Equal("Processing",
            (await db.SubscriptionRefunds.SingleAsync()).Status);
        Assert.Equal(1, f.RefundGateway.RefundCalls);
        Assert.Equal(1, f.RefundGateway.StatusCalls);
    }

    [Fact]
    public async Task Refund_FailedRefundRetryCannotExceedRemainingBalance()
    {
        var f = await CreateFixtureAsync(
            paymentStatus: SubscriptionPaymentStatus.PartiallyRefunded);
        await using var db = f.Db;

        db.SubscriptionRefunds.AddRange(
            new SubscriptionRefund
            {
                Id = Guid.NewGuid(),
                SubscriptionPaymentId = f.PaymentId,
                Amount = 10m,
                CurrencyCode = "USD",
                Reason = "Test refund",
                IdempotencyKey = "refund-idempotency-001",
                Status = "Failed",
                ProcessedByUserId = f.ReviewerUserId,
                ProcessedAtUtc = DateTime.UtcNow
            },
            new SubscriptionRefund
            {
                Id = Guid.NewGuid(),
                SubscriptionPaymentId = f.PaymentId,
                Amount = 20m,
                CurrencyCode = "USD",
                Reason = "Another completed refund",
                IdempotencyKey = "refund-idempotency-002",
                Status = "Completed",
                ProviderRefundReference = "refund-completed-002",
                ProcessedByUserId = f.ReviewerUserId,
                ProcessedAtUtc = DateTime.UtcNow
            });

        await db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRefundAsync(f));

        Assert.Contains("remaining refundable payment amount", exception.Message);
        Assert.Equal(0, f.RefundGateway.RefundCalls);

        var failedRefund = await db.SubscriptionRefunds
            .SingleAsync(x => x.IdempotencyKey == "refund-idempotency-001");

        Assert.Equal("Failed", failedRefund.Status);
        Assert.Equal(2, await db.SubscriptionRefunds.CountAsync());
    }

    [Fact]
    public async Task Refund_ConcurrentStatusUpdateRejectsStaleContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w =>
                w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var refundId = Guid.NewGuid();

        await using (var seedDb = new ApplicationDbContext(options))
        {
            seedDb.SubscriptionRefunds.Add(new SubscriptionRefund
            {
                Id = refundId,
                SubscriptionPaymentId = Guid.NewGuid(),
                Amount = 10m,
                CurrencyCode = "USD",
                Reason = "Concurrency test",
                Status = "Processing",
                ProcessedByUserId = Guid.NewGuid(),
                ProcessedAtUtc = DateTime.UtcNow
            });

            await seedDb.SaveChangesAsync();
        }

        await using var firstDb = new ApplicationDbContext(options);
        await using var secondDb = new ApplicationDbContext(options);

        var first = await firstDb.SubscriptionRefunds
            .SingleAsync(x => x.Id == refundId);
        var second = await secondDb.SubscriptionRefunds
            .SingleAsync(x => x.Id == refundId);

        first.Status = "Failed";
        await firstDb.SaveChangesAsync();

        second.Status = "Completed";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => secondDb.SaveChangesAsync());

        await using var verifyDb = new ApplicationDbContext(options);
        var persisted = await verifyDb.SubscriptionRefunds
            .SingleAsync(x => x.Id == refundId);

        Assert.Equal("Failed", persisted.Status);
    }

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
