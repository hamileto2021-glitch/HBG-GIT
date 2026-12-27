using System.Security.Claims;
using CSM.Api.Controllers;
using CSM.Application.Common.Storage;
using CSM.Application.Subscriptions;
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

    private sealed class FakeReviewService : ISubscriptionPaymentReviewService
    {
        public IReadOnlyList<PendingSubscriptionPaymentDto> PendingPayments { get; set; } =
            Array.Empty<PendingSubscriptionPaymentDto>();

        public Guid? ApprovedPaymentId { get; private set; }
        public Guid? RejectedPaymentId { get; private set; }
        public Guid? ReviewerUserId { get; private set; }
        public string? IpAddress { get; private set; }
        public string? RejectionReason { get; private set; }
        public Exception? ApproveException { get; set; }
        public Exception? RejectException { get; set; }
        public SubscriptionPaymentApprovalResult ApprovalResult { get; set; } =
            new(Guid.Empty, "Approved", "INV-TEST", DateTime.UtcNow,
                DateTime.UtcNow.AddMonths(1), 3500m, "ETB");

        public Task<IReadOnlyList<PendingSubscriptionPaymentDto>>
            GetPendingManualEtbAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(PendingPayments);

        public Task<SubscriptionPaymentApprovalResult> ApproveManualEtbAsync(
            Guid paymentId,
            Guid reviewerUserId,
            string? ipAddress,
            CancellationToken cancellationToken = default)
        {
            ApprovedPaymentId = paymentId;
            ReviewerUserId = reviewerUserId;
            IpAddress = ipAddress;

            if (ApproveException is not null)
                throw ApproveException;

            return Task.FromResult(ApprovalResult);
        }

        public Task RejectManualEtbAsync(
            Guid paymentId,
            Guid reviewerUserId,
            string reason,
            string? ipAddress,
            CancellationToken cancellationToken = default)
        {
            RejectedPaymentId = paymentId;
            ReviewerUserId = reviewerUserId;
            RejectionReason = reason;
            IpAddress = ipAddress;

            if (RejectException is not null)
                throw RejectException;

            return Task.CompletedTask;
        }
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        FakeStorage Storage,
        FakeReviewService ReviewService,
        SubscriptionPaymentReviewController Controller,
        Guid CompanyId,
        Guid PaymentId,
        Guid ReviewerId);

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
        var reviewService = new FakeReviewService();
        var reviewerId = Guid.NewGuid();

        var controller = new SubscriptionPaymentReviewController(
            reviewService,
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
                                    reviewerId.ToString()),
                                new Claim(ClaimTypes.Role, AppRoles.SuperAdmin)
                            },
                            "TestAuthentication"))
                }
            }
        };

        controller.HttpContext.Connection.RemoteIpAddress =
            System.Net.IPAddress.Parse("203.0.113.10");

        return new Fixture(
            db, storage, reviewService, controller,
            company.Id, payment.Id, reviewerId);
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
    public async Task GetPending_DelegatesToReviewService()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var pending = new[]
        {
            new PendingSubscriptionPaymentDto(
                fixture.PaymentId, fixture.CompanyId,
                "REVIEWTEST", "Review Test Company",
                Guid.NewGuid(), "STARTER", "Starter", "Monthly",
                3500m, "ETB", DateOnly.FromDateTime(DateTime.UtcNow),
                "REVIEW-TEST-001", DateTime.UtcNow)
        };
        fixture.ReviewService.PendingPayments = pending;

        var result = await fixture.Controller.GetPending(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(pending, ok.Value);
    }

    [Fact]
    public async Task Approve_DelegatesReviewerPaymentAndIp_AndReturnsResult()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var expected = fixture.ReviewService.ApprovalResult with
        {
            PaymentId = fixture.PaymentId
        };

        fixture.ReviewService.ApprovalResult = expected;

        var result = await fixture.Controller.Approve(
            fixture.PaymentId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
        Assert.Equal(fixture.PaymentId, fixture.ReviewService.ApprovedPaymentId);
        Assert.Equal(fixture.ReviewerId, fixture.ReviewService.ReviewerUserId);
        Assert.Equal("203.0.113.10", fixture.ReviewService.IpAddress);
    }

    [Fact]
    public async Task Approve_WhenServiceThrowsArgumentException_ReturnsBadRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        fixture.ReviewService.ApproveException =
            new ArgumentException("Invalid payment.");

        var result = await fixture.Controller.Approve(
            fixture.PaymentId, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Approve_WhenServiceThrowsInvalidOperationException_ReturnsConflict()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        fixture.ReviewService.ApproveException =
            new InvalidOperationException("Payment is no longer pending.");

        var result = await fixture.Controller.Approve(
            fixture.PaymentId, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
    }

    [Fact]
    public async Task Reject_TrimsReasonAndDelegatesReviewerAndIp()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.Reject(
            fixture.PaymentId,
            new RejectSubscriptionPaymentRequest("  Proof is unclear.  "),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(fixture.PaymentId, fixture.ReviewService.RejectedPaymentId);
        Assert.Equal(fixture.ReviewerId, fixture.ReviewService.ReviewerUserId);
        Assert.Equal("Proof is unclear.", fixture.ReviewService.RejectionReason);
        Assert.Equal("203.0.113.10", fixture.ReviewService.IpAddress);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Reject_WhenReasonIsEmpty_ReturnsBadRequest(string reason)
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.Reject(
            fixture.PaymentId,
            new RejectSubscriptionPaymentRequest(reason),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(fixture.ReviewService.RejectedPaymentId);
    }

    [Fact]
    public async Task Reject_WhenReasonExceeds1000Characters_ReturnsBadRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.Reject(
            fixture.PaymentId,
            new RejectSubscriptionPaymentRequest(new string('x', 1001)),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(fixture.ReviewService.RejectedPaymentId);
    }

    [Fact]
    public async Task Reject_WhenRequestIsNull_ReturnsBadRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Controller.Reject(
            fixture.PaymentId, null!, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(fixture.ReviewService.RejectedPaymentId);
    }

    [Fact]
    public async Task Reject_WhenServiceThrowsArgumentException_ReturnsBadRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        fixture.ReviewService.RejectException =
            new ArgumentException("Invalid payment.");

        var result = await fixture.Controller.Reject(
            fixture.PaymentId,
            new RejectSubscriptionPaymentRequest("Invalid proof."),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Reject_WhenServiceThrowsInvalidOperationException_ReturnsConflict()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        fixture.ReviewService.RejectException =
            new InvalidOperationException("Payment is no longer pending.");

        var result = await fixture.Controller.Reject(
            fixture.PaymentId,
            new RejectSubscriptionPaymentRequest("Invalid proof."),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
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
