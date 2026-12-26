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

public sealed class SubscriptionPaymentReviewServiceTests
{
    private sealed record Fixture(
        ApplicationDbContext Db,
        SubscriptionPaymentReviewService Service,
        Guid CompanyId,
        Guid PlanId,
        Guid SubscriptionId,
        Guid PaymentId,
        Guid ReviewerId,
        DateTime TrialEndUtc);

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings =>
                warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = DateTime.UtcNow;
        var company = new Company
        {
            Id = Guid.NewGuid(),
            Code = "TEST",
            Name = "Test Company"
        };

        var plan = new SubscriptionPlan
        {
            Id = Guid.NewGuid(),
            Code = "STARTER",
            Name = "Starter",
            IsActive = true
        };

        var trialEnd = now.AddDays(10);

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
            StartedAtUtc = now.AddDays(-20),
            CurrentPeriodStartUtc = now.AddDays(-20),
            CurrentPeriodEndUtc = trialEnd,
            TrialStartedAtUtc = now.AddDays(-20),
            TrialEndsAtUtc = trialEnd,
            CreatedAtUtc = now.AddDays(-20),
            UpdatedAtUtc = now
        };

        var reviewer = new User
        {
            Id = Guid.NewGuid(),
            Email = "reviewer@test.local",
            NormalizedEmail = "REVIEWER@TEST.LOCAL",
            PasswordHash = "test-hash",
            FirstName = "Test",
            LastName = "Reviewer",
            IsActive = true
        };

        var price = new SubscriptionPlanPrice
        {
            Id = Guid.NewGuid(),
            SubscriptionPlanId = plan.Id,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Amount = 3500m,
            CurrencyCode = "ETB",
            IsActive = true,
            EffectiveFromUtc = now.AddDays(-30)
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
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Status = SubscriptionPaymentStatus.Pending,
            Amount = 3500m,
            PaymentDate = DateOnly.FromDateTime(now),
            CurrencyCode = "ETB",
            PaymentReference = "TEST-REFERENCE-001",
            ProofDocumentUrl =
                $"subscription-payment-proofs/{company.Id:N}/test.pdf",
            SubmittedAtUtc = now
        };

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        db.CompanySubscriptions.Add(subscription);
        db.Users.Add(reviewer);
        db.SubscriptionPlanPrices.Add(price);
        db.SubscriptionPayments.Add(payment);

        await db.SaveChangesAsync();

        var audit = new AuditService(db);
        var service = new SubscriptionPaymentReviewService(db, audit);

        return new Fixture(
            db,
            service,
            company.Id,
            plan.Id,
            subscription.Id,
            payment.Id,
            reviewer.Id,
            trialEnd);
    }

    [Fact]
    public async Task ApproveManualEtbAsync_PreservesRemainingTrialAndCreatesRecords()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Service.ApproveManualEtbAsync(
            fixture.PaymentId,
            fixture.ReviewerId,
            "127.0.0.1");

        Assert.Equal("Approved", result.Status);
        Assert.Equal(3500m, result.Amount);
        Assert.Equal("ETB", result.CurrencyCode);
        Assert.Equal(fixture.TrialEndUtc, result.PeriodStartUtc);
        Assert.Equal(
            fixture.TrialEndUtc.AddMonths(1),
            result.PeriodEndUtc);

        var payment = await db.SubscriptionPayments
            .AsNoTracking()
            .SingleAsync(x => x.Id == fixture.PaymentId);

        Assert.Equal(SubscriptionPaymentStatus.Approved, payment.Status);
        Assert.NotNull(payment.SubscriptionBillingPeriodId);
        Assert.Equal(fixture.ReviewerId, payment.ReviewedByUserId);
        Assert.NotNull(payment.ReviewedAtUtc);

        var subscription = await db.CompanySubscriptions
            .AsNoTracking()
            .SingleAsync(x => x.Id == fixture.SubscriptionId);

        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(SubscriptionPaymentMethod.ManualEtb, subscription.PaymentMethod);
        Assert.Equal(3500m, subscription.PriceAmount);
        Assert.Equal(fixture.TrialEndUtc, subscription.CurrentPeriodStartUtc);
        Assert.Equal(fixture.TrialEndUtc.AddMonths(1), subscription.CurrentPeriodEndUtc);

        Assert.Equal(1, await db.SubscriptionBillingPeriods.CountAsync());
        Assert.Equal(1, await db.SubscriptionInvoices.CountAsync());

        Assert.Contains(
            await db.SubscriptionEvents.ToListAsync(),
            x => x.EventType == SubscriptionEventType.PaymentApproved);

        Assert.Contains(
            await db.SubscriptionEvents.ToListAsync(),
            x => x.EventType == SubscriptionEventType.SubscriptionActivated);

        var audit = await db.AuditLogs.SingleAsync();
        Assert.Equal("PaymentApproved", audit.Action);
        Assert.Equal(fixture.CompanyId, audit.CompanyId);
        Assert.Equal(fixture.ReviewerId, audit.UserId);
    }

    [Fact]
    public async Task RejectManualEtbAsync_DoesNotChangeSubscriptionAccess()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        await fixture.Service.RejectManualEtbAsync(
            fixture.PaymentId,
            fixture.ReviewerId,
            "Payment reference could not be verified.",
            "127.0.0.1");

        var payment = await db.SubscriptionPayments
            .AsNoTracking()
            .SingleAsync(x => x.Id == fixture.PaymentId);

        Assert.Equal(SubscriptionPaymentStatus.Rejected, payment.Status);
        Assert.Equal(
            "Payment reference could not be verified.",
            payment.RejectionReason);
        Assert.Equal(fixture.ReviewerId, payment.ReviewedByUserId);

        var subscription = await db.CompanySubscriptions
            .AsNoTracking()
            .SingleAsync(x => x.Id == fixture.SubscriptionId);

        Assert.Equal(SubscriptionStatus.Trialing, subscription.Status);
        Assert.Equal(fixture.TrialEndUtc, subscription.TrialEndsAtUtc);

        Assert.Empty(await db.SubscriptionBillingPeriods.ToListAsync());
        Assert.Empty(await db.SubscriptionInvoices.ToListAsync());

        Assert.Contains(
            await db.SubscriptionEvents.ToListAsync(),
            x => x.EventType == SubscriptionEventType.PaymentRejected);

        var audit = await db.AuditLogs.SingleAsync();
        Assert.Equal("PaymentRejected", audit.Action);
        Assert.Equal(fixture.CompanyId, audit.CompanyId);
    }

    [Fact]
    public async Task ApproveManualEtbAsync_WhenRepeated_ReturnsExistingApproval()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var first = await fixture.Service.ApproveManualEtbAsync(
            fixture.PaymentId,
            fixture.ReviewerId,
            null);

        var second = await fixture.Service.ApproveManualEtbAsync(
            fixture.PaymentId,
            fixture.ReviewerId,
            null);

        Assert.Equal(first.PaymentId, second.PaymentId);
        Assert.Equal(first.InvoiceNumber, second.InvoiceNumber);
        Assert.Equal(first.PeriodStartUtc, second.PeriodStartUtc);
        Assert.Equal(first.PeriodEndUtc, second.PeriodEndUtc);

        Assert.Equal(1, await db.SubscriptionBillingPeriods.CountAsync());
        Assert.Equal(1, await db.SubscriptionInvoices.CountAsync());
        Assert.Equal(2, await db.SubscriptionEvents.CountAsync());
        Assert.Single(await db.AuditLogs.ToListAsync());
    }
}
