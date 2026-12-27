using CSM.Application.Common.Storage;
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

public sealed class SubscriptionPaymentServiceTests
{
    private sealed class FakeStorage : IPrivateObjectStorage
    {
        public int UploadCount { get; private set; }
        public int DeleteCount { get; private set; }
        public Exception? UploadException { get; set; }
        public Dictionary<string, byte[]> Objects { get; } = new();

        public async Task UploadAsync(
            string objectKey,
            Stream content,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            if (UploadException is not null)
                throw UploadException;

            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Objects[objectKey] = buffer.ToArray();
            UploadCount++;
        }

        public Task<byte[]?> DownloadAsync(
            string objectKey,
            CancellationToken cancellationToken = default)
        {
            Objects.TryGetValue(objectKey, out var content);
            return Task.FromResult(content);
        }

        public Task DeleteAsync(
            string objectKey,
            CancellationToken cancellationToken = default)
        {
            Objects.Remove(objectKey);
            DeleteCount++;
            return Task.CompletedTask;
        }
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        SubscriptionPaymentService Service,
        FakeStorage Storage,
        Guid CompanyId,
        Guid UserId,
        Guid PlanId,
        Guid SubscriptionId);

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
            Code = "PAYTEST",
            Name = "Payment Test Company"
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
            StartedAtUtc = now.AddDays(-5),
            CurrentPeriodStartUtc = now.AddDays(-5),
            CurrentPeriodEndUtc = now.AddDays(25),
            TrialStartedAtUtc = now.AddDays(-5),
            TrialEndsAtUtc = now.AddDays(25),
            CreatedAtUtc = now.AddDays(-5),
            UpdatedAtUtc = now
        };

        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Email = "submitter@test.local",
            NormalizedEmail = "SUBMITTER@TEST.LOCAL",
            PasswordHash = "test-hash",
            FirstName = "Test",
            LastName = "Submitter",
            IsActive = true
        };

        var price = new SubscriptionPlanPrice
        {
            Id = Guid.NewGuid(),
            SubscriptionPlanId = plan.Id,
            SubscriptionPlan = plan,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
            Amount = 3500m,
            CurrencyCode = "ETB",
            IsActive = true,
            EffectiveFromUtc = now.AddDays(-30)
        };

        db.Companies.Add(company);
        db.SubscriptionPlans.Add(plan);
        db.CompanySubscriptions.Add(subscription);
        db.Users.Add(user);
        db.SubscriptionPlanPrices.Add(price);
        await db.SaveChangesAsync();

        var storage = new FakeStorage();
        var service = new SubscriptionPaymentService(
            db,
            storage,
            new AuditService(db));

        return new Fixture(
            db,
            service,
            storage,
            company.Id,
            user.Id,
            plan.Id,
            subscription.Id);
    }

    private static MemoryStream CreatePdf()
    {
        return new MemoryStream("%PDF-1.7 test proof"u8.ToArray());
    }

    [Fact]
    public async Task SubmitManualEtbAsync_CreatesPendingPaymentAndStoresProofHash()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = CreatePdf();

        var result = await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId,
            fixture.UserId,
            fixture.PlanId,
            Guid.NewGuid().ToString(),
            SubscriptionBillingCycle.Monthly,
            DateOnly.FromDateTime(DateTime.UtcNow),
            " BANK-REF-001 ",
            proof,
            "application/pdf",
            "receipt.pdf",
            proof.Length);

        var payment = await db.SubscriptionPayments.SingleAsync();

        Assert.Equal(payment.Id, result.PaymentId);
        Assert.Equal("Pending", result.Status);
        Assert.Equal(3500m, result.Amount);
        Assert.Equal("ETB", result.CurrencyCode);
        Assert.Equal("Starter", result.PlanName);
        Assert.Equal("Monthly", result.BillingCycle);
        Assert.Equal(SubscriptionPaymentStatus.Pending, payment.Status);
        Assert.Equal("BANK-REF-001", payment.PaymentReference);
        Assert.NotNull(payment.IdempotencyKey);
        Assert.Matches("^[A-F0-9]{64}$", payment.ProofSha256);
        Assert.StartsWith(
            $"subscription-payment-proofs/{fixture.CompanyId:N}/",
            payment.ProofDocumentUrl);
        Assert.Single(fixture.Storage.Objects);
        Assert.Equal(1, fixture.Storage.UploadCount);
        Assert.Equal(1, await db.SubscriptionEvents.CountAsync());
        Assert.Equal(1, await db.AuditLogs.CountAsync());
    }

    [Fact]
    public async Task SubmitManualEtbAsync_SameKeyAndDetails_ReturnsExistingPayment()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var key = Guid.NewGuid().ToString();
        var paymentDate = DateOnly.FromDateTime(DateTime.UtcNow);

        using var firstProof = CreatePdf();
        var first = await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-002", firstProof, "application/pdf",
            "receipt.pdf", firstProof.Length);

        using var retryProof = CreatePdf();
        var retry = await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-002", retryProof, "application/pdf",
            "receipt.pdf", retryProof.Length);

        Assert.Equal(first.PaymentId, retry.PaymentId);
        Assert.Equal(first.Status, retry.Status);
        Assert.Equal(1, await db.SubscriptionPayments.CountAsync());
        Assert.Equal(1, fixture.Storage.UploadCount);
        Assert.Single(fixture.Storage.Objects);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_SameKeyDifferentReference_RejectsRetry()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var key = Guid.NewGuid().ToString();
        var paymentDate = DateOnly.FromDateTime(DateTime.UtcNow);

        using var firstProof = CreatePdf();
        await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-003", firstProof, "application/pdf",
            "receipt.pdf", firstProof.Length);

        using var retryProof = CreatePdf();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
                SubscriptionBillingCycle.Monthly, paymentDate,
                "BANK-REF-DIFFERENT", retryProof, "application/pdf",
                "receipt.pdf", retryProof.Length));

        Assert.Contains("already used", exception.Message);
        Assert.Equal(1, await db.SubscriptionPayments.CountAsync());
        Assert.Equal(1, fixture.Storage.UploadCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_DifferentKeys_CreatesSeparatePayments()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var paymentDate = DateOnly.FromDateTime(DateTime.UtcNow);

        using var firstProof = CreatePdf();
        var first = await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId,
            Guid.NewGuid().ToString(),
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-004", firstProof, "application/pdf",
            "receipt.pdf", firstProof.Length);

        using var secondProof = CreatePdf();
        var second = await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId,
            Guid.NewGuid().ToString(),
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-004", secondProof, "application/pdf",
            "receipt.pdf", secondProof.Length);

        Assert.NotEqual(first.PaymentId, second.PaymentId);
        Assert.Equal(2, await db.SubscriptionPayments.CountAsync());
        Assert.Equal(2, fixture.Storage.UploadCount);
        Assert.Equal(2, fixture.Storage.Objects.Count);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_EmptyIdempotencyKey_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = CreatePdf();

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId,
                Guid.Empty.ToString(),
                SubscriptionBillingCycle.Monthly,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "BANK-REF-005", proof, "application/pdf",
                "receipt.pdf", proof.Length));

        Assert.Contains("Idempotency-Key", exception.Message);
        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, fixture.Storage.UploadCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_UserOutsideCompany_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = CreatePdf();

        var user = await db.Users.SingleAsync(x => x.Id == fixture.UserId);
        user.CompanyId = Guid.NewGuid();
        await db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId,
                Guid.NewGuid().ToString(),
                SubscriptionBillingCycle.Monthly,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "BANK-REF-006", proof, "application/pdf",
                "receipt.pdf", proof.Length));

        Assert.Contains("does not belong to this company", exception.Message);
        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, fixture.Storage.UploadCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_SameKeyDifferentProof_RejectsRetry()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var key = Guid.NewGuid().ToString();
        var paymentDate = DateOnly.FromDateTime(DateTime.UtcNow);

        using var firstProof = CreatePdf();
        await fixture.Service.SubmitManualEtbAsync(
            fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
            SubscriptionBillingCycle.Monthly, paymentDate,
            "BANK-REF-007", firstProof, "application/pdf",
            "receipt.pdf", firstProof.Length);

        using var differentProof = new MemoryStream(
            "%PDF-1.7 different receipt"u8.ToArray());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId, key,
                SubscriptionBillingCycle.Monthly, paymentDate,
                "BANK-REF-007", differentProof, "application/pdf",
                "receipt.pdf", differentProof.Length));

        Assert.Contains("already used", exception.Message);
        Assert.Equal(1, await db.SubscriptionPayments.CountAsync());
        Assert.Equal(1, fixture.Storage.UploadCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_InactiveUser_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = CreatePdf();

        var user = await db.Users.SingleAsync(x => x.Id == fixture.UserId);
        user.IsActive = false;
        await db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId,
                Guid.NewGuid().ToString(),
                SubscriptionBillingCycle.Monthly,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "BANK-REF-008", proof, "application/pdf",
                "receipt.pdf", proof.Length));

        Assert.Contains("not active", exception.Message);
        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, fixture.Storage.UploadCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_InvalidPdfSignature_RejectsBeforeUpload()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = new MemoryStream("not a PDF file"u8.ToArray());

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId,
                Guid.NewGuid().ToString(),
                SubscriptionBillingCycle.Monthly,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "BANK-REF-009", proof, "application/pdf",
                "receipt.pdf", proof.Length));

        Assert.Contains("content is invalid", exception.Message);
        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, fixture.Storage.UploadCount);
        Assert.Equal(0, fixture.Storage.DeleteCount);
    }

    [Fact]
    public async Task SubmitManualEtbAsync_WhenStorageUploadFails_CleansUpAndCreatesNoPayment()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        using var proof = CreatePdf();
        fixture.Storage.UploadException = new IOException("Simulated storage failure.");

        var exception = await Assert.ThrowsAsync<IOException>(
            () => fixture.Service.SubmitManualEtbAsync(
                fixture.CompanyId, fixture.UserId, fixture.PlanId,
                Guid.NewGuid().ToString(),
                SubscriptionBillingCycle.Monthly,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "BANK-REF-010", proof, "application/pdf",
                "receipt.pdf", proof.Length));

        Assert.Contains("Simulated storage failure", exception.Message);
        Assert.Empty(await db.SubscriptionPayments.ToListAsync());
        Assert.Equal(0, fixture.Storage.UploadCount);
        Assert.Equal(1, fixture.Storage.DeleteCount);
        Assert.Empty(fixture.Storage.Objects);
    }
}
