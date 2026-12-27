using System.Security.Claims;
using CSM.Api.Controllers;
using CSM.Application.Common.Storage;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionPaymentReviewControllerTests
{
    private sealed class FakeStorage : IPrivateObjectStorage
    {
        public string? RequestedKey { get; private set; }
        public byte[]? Content { get; set; }

        public Task UploadAsync(
            string objectKey,
            Stream content,
            string contentType,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<byte[]?> DownloadAsync(
            string objectKey,
            CancellationToken cancellationToken = default)
        {
            RequestedKey = objectKey;
            return Task.FromResult(Content);
        }

        public Task DeleteAsync(
            string objectKey,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        FakeStorage Storage,
        SubscriptionPaymentReviewController Controller,
        Guid CompanyId,
        Guid PaymentId);

    private static async Task<Fixture> CreateFixtureAsync(
        string? proofKey = null,
        byte[]? proofContent = null)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var company = new Company
        {
            Id = Guid.NewGuid(),
            Code = "REVIEWTEST",
            Name = "Review Test Company"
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
            CurrencyCode = "ETB",
            PriceAmount = 3500m,
            StartedAtUtc = DateTime.UtcNow,
            CurrentPeriodStartUtc = DateTime.UtcNow,
            CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(30),
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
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
            PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow),
            CurrencyCode = "ETB",
            PaymentReference = "REVIEW-TEST-001",
            SubmittedAtUtc = DateTime.UtcNow
        };

        payment.ProofDocumentUrl = proofKey ??
            $"subscription-payment-proofs/{company.Id:N}/{payment.Id:N}.pdf";

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        db.CompanySubscriptions.Add(subscription);
        db.SubscriptionPayments.Add(payment);
        await db.SaveChangesAsync();

        var storage = new FakeStorage { Content = proofContent };

        var controller = new SubscriptionPaymentReviewController(
            null!,
            storage,
            db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            new[]
                            {
                                new Claim(
                                    ClaimTypes.NameIdentifier,
                                    Guid.NewGuid().ToString()),
                                new Claim(ClaimTypes.Role, AppRoles.SuperAdmin)
                            },
                            "TestAuthentication"))
                }
            }
        };

        return new Fixture(db, storage, controller, company.Id, payment.Id);
    }

    [Fact]
    public async Task GetProof_WithValidPdf_ReturnsFileAndUsesExactPrivateKey()
    {
        var fixture = await CreateFixtureAsync(
            proofContent: "%PDF-1.7 test proof"u8.ToArray());
        await using var db = fixture.Db;

        var result = await fixture.Controller.GetProof(
            fixture.PaymentId,
            CancellationToken.None);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.Equal(
            $"subscription-payment-{fixture.PaymentId:N}.pdf",
            file.FileDownloadName);
        Assert.Equal(
            $"subscription-payment-proofs/{fixture.CompanyId:N}/{fixture.PaymentId:N}.pdf",
            fixture.Storage.RequestedKey);
        Assert.Equal("%PDF-1.7 test proof"u8.ToArray(), file.FileContents);
    }

    [Fact]
    public async Task GetProof_WhenObjectKeyDoesNotMatchPayment_ReturnsNotFoundWithoutDownload()
    {
        var fixture = await CreateFixtureAsync(
            proofKey: "subscription-payment-proofs/other-company/other-payment.pdf",
            proofContent: "%PDF-1.7 test proof"u8.ToArray());
        await using var db = fixture.Db;

        var result = await fixture.Controller.GetProof(
            fixture.PaymentId,
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(fixture.Storage.RequestedKey);
    }

    [Fact]
    public async Task GetProof_WithUnsupportedExtension_ReturnsNotFoundWithoutDownload()
    {
        var fixture = await CreateFixtureAsync(
            proofContent: "not a supported proof"u8.ToArray());
        await using var db = fixture.Db;

        var payment = await db.SubscriptionPayments
            .SingleAsync(x => x.Id == fixture.PaymentId);
        payment.ProofDocumentUrl =
            $"subscription-payment-proofs/{fixture.CompanyId:N}/{fixture.PaymentId:N}.exe";
        await db.SaveChangesAsync();

        var result = await fixture.Controller.GetProof(
            fixture.PaymentId,
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(fixture.Storage.RequestedKey);
    }

    [Fact]
    public async Task GetProof_WhenPrivateObjectIsMissing_ReturnsNotFound()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.GetProof(
            fixture.PaymentId,
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Equal(
            $"subscription-payment-proofs/{fixture.CompanyId:N}/{fixture.PaymentId:N}.pdf",
            fixture.Storage.RequestedKey);
    }

    [Fact]
    public async Task GetProof_WhenPaymentDoesNotExist_ReturnsNotFoundWithoutDownload()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.GetProof(
            Guid.NewGuid(),
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(fixture.Storage.RequestedKey);
    }

    [Fact]
    public void Controller_RequiresSuperAdminRole()
    {
        var attribute = typeof(SubscriptionPaymentReviewController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>()
            .Single();

        Assert.Equal(AppRoles.SuperAdmin, attribute.Roles);
    }
}
