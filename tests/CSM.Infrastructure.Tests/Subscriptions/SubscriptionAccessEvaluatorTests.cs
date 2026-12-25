using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionAccessEvaluatorTests
{
    private static readonly DateTime Now =
        new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<(ApplicationDbContext Db, Guid CompanyId, CompanySubscription Subscription)>
        CreateAsync(
            SubscriptionStatus status,
            DateTime? trialEnd = null,
            DateTime? periodEnd = null,
            DateTime? graceEnd = null,
            bool includePlan = true)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var company = new Company
        {
            Code = "TEST",
            Name = "Test Company"
        };

        var plan = new SubscriptionPlan
        {
            Code = "PROFESSIONAL",
            Name = "Professional",
            IsActive = true
        };

        var subscription = new CompanySubscription
        {
            Company = company,
            SubscriptionPlan = plan,
            Status = status,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            CurrencyCode = "ETB",
            PriceAmount = 1000m,
            StartedAtUtc = Now.AddDays(-30),
            CurrentPeriodStartUtc = Now.AddDays(-30),
            CurrentPeriodEndUtc = periodEnd ?? Now.AddDays(10),
            TrialEndsAtUtc = trialEnd,
            GracePeriodEndsAtUtc = graceEnd,
            CreatedAtUtc = Now.AddDays(-30),
            UpdatedAtUtc = Now
        };

        db.Add(company);

        db.Add(plan);
        db.Add(subscription);
        await db.SaveChangesAsync();

        if (!includePlan)
        {
            plan.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        return (db, company.Id, subscription);
    }

    private static async Task AddPendingEtbPaymentAsync(
        ApplicationDbContext db,
        CompanySubscription subscription,
        DateTime submittedAt,
        decimal amount = 1000m,
        string currency = "ETB",
        SubscriptionPaymentMethod method = SubscriptionPaymentMethod.ManualEtb,
        SubscriptionPaymentStatus status = SubscriptionPaymentStatus.Pending)
    {
        db.SubscriptionPayments.Add(new SubscriptionPayment
        {
            CompanySubscriptionId = subscription.Id,
            PaymentMethod = method,
            Status = status,
            Amount = amount,
            CurrencyCode = currency,
            SubmittedAtUtc = submittedAt
        });

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenSubscriptionIsMissing_RestrictsAccess()
    {
        var (db, companyId, _) =
            await CreateAsync(SubscriptionStatus.Trialing);

        db.CompanySubscriptions.RemoveRange(db.CompanySubscriptions);
        await db.SaveChangesAsync();

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(Guid.NewGuid(), Now);

        Assert.False(result.HasFullAccess);
        Assert.Equal("SUBSCRIPTION_NOT_FOUND", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenTrialIsActive_AllowsFullAccess()
    {
        var (db, companyId, subscription) =
            await CreateAsync(
                SubscriptionStatus.Trialing,
                trialEnd: Now.AddDays(1));

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.True(result.HasFullAccess);
        Assert.Equal("TRIAL_ACTIVE", result.ReasonCode);
        Assert.Equal(subscription.Id, result.CompanySubscriptionId);
        Assert.Equal(Now.AddDays(1), result.AccessUntilUtc);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_AtExactTrialExpiry_RestrictsAccess()
    {
        var (db, companyId, _) =
            await CreateAsync(
                SubscriptionStatus.Trialing,
                trialEnd: Now);

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.False(result.HasFullAccess);
        Assert.Equal("TRIAL_EXPIRED", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_DuringPaidGracePeriod_AllowsFullAccess()
    {
        var (db, companyId, _) =
            await CreateAsync(
                SubscriptionStatus.Active,
                periodEnd: Now.AddDays(-2),
                graceEnd: Now.AddDays(5));

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.True(result.HasFullAccess);
        Assert.Equal("PAID_GRACE_PERIOD", result.ReasonCode);
        Assert.Equal(Now.AddDays(5), result.AccessUntilUtc);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WithPendingEtbPayment_AllowsThreeDayExtension()
    {
        var normalDeadline = Now;
        var (db, companyId, subscription) =
            await CreateAsync(
                SubscriptionStatus.Trialing,
                trialEnd: normalDeadline);

        await AddPendingEtbPaymentAsync(
            db, subscription, normalDeadline.AddHours(-1));

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.True(result.HasFullAccess);
        Assert.Equal("PENDING_MANUAL_ETB_PAYMENT", result.ReasonCode);
        Assert.Equal(normalDeadline.AddDays(3), result.AccessUntilUtc);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenPendingPaymentIsNotManualEtb_DoesNotExtendAccess()
    {
        var (db, companyId, subscription) =
            await CreateAsync(
                SubscriptionStatus.Trialing,
                trialEnd: Now);

        await AddPendingEtbPaymentAsync(
            db,
            subscription,
            Now.AddHours(-1),
            method: SubscriptionPaymentMethod.OnlineUsd,
            currency: "USD");

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.False(result.HasFullAccess);
        Assert.Equal("TRIAL_EXPIRED", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Theory]
    [InlineData(SubscriptionStatus.Suspended, "SUBSCRIPTION_SUSPENDED")]
    [InlineData(SubscriptionStatus.Cancelled, "SUBSCRIPTION_CANCELLED")]
    public async Task EvaluateAsync_WhenSubscriptionIsSuspendedOrCancelled_RestrictsAccess(
        SubscriptionStatus status,
        string expectedReason)
    {
        var (db, companyId, subscription) =
            await CreateAsync(
                status,
                trialEnd: Now.AddDays(10));

        await AddPendingEtbPaymentAsync(
            db, subscription, Now.AddHours(-1));

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.False(result.HasFullAccess);
        Assert.Equal(expectedReason, result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenPendingPaymentWasSubmittedAfterDeadline_DoesNotExtend()
    {
        var (db, companyId, subscription) =
            await CreateAsync(
                SubscriptionStatus.Trialing,
                trialEnd: Now.AddHours(-1));

        await AddPendingEtbPaymentAsync(
            db, subscription, Now);

        var result = await new SubscriptionAccessEvaluator(db)
            .EvaluateAsync(companyId, Now);

        Assert.False(result.HasFullAccess);
        Assert.Equal("TRIAL_EXPIRED", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenTrialExpiryIsMissing_RestrictsAccess()
    {
        var (db, companyId, _) = await CreateAsync(SubscriptionStatus.Trialing);
        var result = await new SubscriptionAccessEvaluator(db).EvaluateAsync(companyId, Now);
        Assert.False(result.HasFullAccess);
        Assert.Equal("TRIAL_EXPIRY_NOT_CONFIGURED", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenPlanIsUnavailable_RestrictsAccess()
    {
        var (db, companyId, _) = await CreateAsync(
            SubscriptionStatus.Trialing, trialEnd: Now.AddDays(1), includePlan: false);
        var result = await new SubscriptionAccessEvaluator(db).EvaluateAsync(companyId, Now);
        Assert.False(result.HasFullAccess);
        Assert.Equal("SUBSCRIPTION_PLAN_NOT_AVAILABLE", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenGracePeriodEndsBeforePaidPeriod_RestrictsAccess()
    {
        var (db, companyId, _) = await CreateAsync(
            SubscriptionStatus.Active,
            periodEnd: Now.AddDays(5),
            graceEnd: Now.AddDays(4));
        var result = await new SubscriptionAccessEvaluator(db).EvaluateAsync(companyId, Now);
        Assert.False(result.HasFullAccess);
        Assert.Equal("INVALID_GRACE_PERIOD_END", result.ReasonCode);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenExpiredSubscriptionHasPendingEtbPayment_AllowsOnlyExtension()
    {
        var (db, companyId, subscription) = await CreateAsync(
            SubscriptionStatus.Expired,
            periodEnd: Now.AddDays(-8),
            graceEnd: Now.AddDays(-1));
        await AddPendingEtbPaymentAsync(db, subscription, Now.AddDays(-2));
        var result = await new SubscriptionAccessEvaluator(db).EvaluateAsync(companyId, Now);
        Assert.True(result.HasFullAccess);
        Assert.Equal("PENDING_MANUAL_ETB_PAYMENT", result.ReasonCode);
        Assert.Equal(Now.AddDays(2), result.AccessUntilUtc);
        await db.DisposeAsync();
    }

    [Fact]
    public async Task EvaluateAsync_WhenPendingPaymentAmountIsZero_DoesNotExtendAccess()
    {
        var (db, companyId, subscription) = await CreateAsync(
            SubscriptionStatus.Trialing, trialEnd: Now);
        await AddPendingEtbPaymentAsync(
            db, subscription, Now.AddHours(-1), amount: 0m);
        var result = await new SubscriptionAccessEvaluator(db).EvaluateAsync(companyId, Now);
        Assert.False(result.HasFullAccess);
        Assert.Equal("TRIAL_EXPIRED", result.ReasonCode);
        await db.DisposeAsync();
    }

}
