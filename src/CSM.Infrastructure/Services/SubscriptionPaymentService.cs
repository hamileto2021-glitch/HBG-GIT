using CSM.Application.Common.Audit;
using CSM.Application.Common.Storage;
using CSM.Application.Subscriptions;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SubscriptionPaymentService : ISubscriptionPaymentService
{
    private const long MaxProofLength = 10 * 1024 * 1024;

    private readonly ApplicationDbContext _dbContext;
    private readonly IPrivateObjectStorage _storage;
    private readonly IAuditService _audit;

    public SubscriptionPaymentService(
        ApplicationDbContext dbContext,
        IPrivateObjectStorage storage,
        IAuditService audit)
    {
        _dbContext = dbContext;
        _storage = storage;
        _audit = audit;
    }

    public async Task<SubscriptionPaymentSubmissionResult> SubmitManualEtbAsync(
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
        if (companyId == Guid.Empty || userId == Guid.Empty || planId == Guid.Empty)
            throw new ArgumentException("Company, user, and plan identifiers are required.");

        if (!Guid.TryParse(idempotencyKey, out var requestKey) ||
            requestKey == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid non-empty Idempotency-Key UUID is required.");
        }

        var scopedIdempotencyKey = $"{companyId:N}:{requestKey:N}";

        if (string.IsNullOrWhiteSpace(paymentReference) || paymentReference.Trim().Length > 200)
            throw new ArgumentException("Payment reference is required and must not exceed 200 characters.");

        if (paymentDate > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ArgumentException("Payment date cannot be in the future.");

        if (proofLength <= 0 || proofLength > MaxProofLength)
            throw new ArgumentException("Proof file must be between 1 byte and 10 MB.");

        if (proofContent is null || !proofContent.CanRead)
            throw new ArgumentException("A readable proof file is required.");

        var extension = Path.GetExtension(proofFileName).ToLowerInvariant();

        var expectedType = extension switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            _ => throw new ArgumentException("Only PDF, JPEG, and PNG proof files are accepted.")
        };

        if (!string.Equals(proofContentType, expectedType, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The proof file type does not match its extension.");

        await using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = await proofContent.ReadAsync(
            chunk.AsMemory(0, chunk.Length),
            cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxProofLength)
                throw new ArgumentException(
                    "The uploaded proof file exceeds the 10 MB limit.");

            await buffer.WriteAsync(
                chunk.AsMemory(0, read),
                cancellationToken);
        }

        if (buffer.Length == 0 || buffer.Length != proofLength)
            throw new ArgumentException("The uploaded proof file size is invalid.");

        var bytes = buffer.ToArray();

        var validSignature = extension switch
        {
            ".pdf" => bytes.Length >= 5 &&
                      bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8),
            ".jpg" or ".jpeg" => bytes.Length >= 3 &&
                                 bytes[0] == 0xFF &&
                                 bytes[1] == 0xD8 &&
                                 bytes[2] == 0xFF,
            ".png" => bytes.Length >= 8 &&
                      bytes.AsSpan(0, 8).SequenceEqual(
                          new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            _ => false
        };

        if (!validSignature)
            throw new ArgumentException("The proof file content is invalid.");

        var proofSha256 = Convert.ToHexString(SHA256.HashData(bytes));
        var now = DateTime.UtcNow;

        var actor = await _dbContext.Users
            .AsNoTracking()
            .Where(x =>
                x.Id == userId &&
                x.CompanyId == companyId &&
                x.IsActive)
            .Select(x => new { x.FirstName, x.LastName })
            .FirstOrDefaultAsync(cancellationToken);

        if (actor is null)
            throw new InvalidOperationException(
                "The submitting user is not active or does not belong to this company.");

        var normalizedPaymentReference = paymentReference.Trim();

        var existingPayment = await _dbContext.SubscriptionPayments
            .AsNoTracking()
            .Where(x =>
                x.IdempotencyKey == scopedIdempotencyKey &&
                x.CompanySubscription.CompanyId == companyId)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingPayment is not null)
        {
            if (existingPayment.SubscriptionPlanId != planId ||
                existingPayment.BillingCycle != billingCycle ||
                existingPayment.PaymentDate != paymentDate ||
                !string.Equals(
                    existingPayment.PaymentReference,
                    normalizedPaymentReference,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    existingPayment.ProofSha256,
                    proofSha256,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "This Idempotency-Key was already used for a different payment submission.");
            }

            return new SubscriptionPaymentSubmissionResult(
                existingPayment.Id,
                existingPayment.Status.ToString(),
                existingPayment.Amount,
                existingPayment.CurrencyCode,
                existingPayment.PlanNameSnapshot,
                existingPayment.BillingCycle.ToString());
        }

        var prices = await _dbContext.SubscriptionPlanPrices
            .AsNoTracking()
            .Where(x =>
                x.SubscriptionPlanId == planId &&
                x.BillingCycle == billingCycle &&
                x.PaymentMethod == SubscriptionPaymentMethod.ManualEtb &&
                x.CurrencyCode == "ETB" &&
                x.IsActive &&
                !x.IsDeleted &&
                x.EffectiveFromUtc <= now &&
                (!x.EffectiveToUtc.HasValue || x.EffectiveToUtc.Value > now) &&
                x.SubscriptionPlan.IsActive &&
                !x.SubscriptionPlan.IsDeleted)
            .Select(x => new
            {
                x.Amount,
                PlanName = x.SubscriptionPlan.Name,
                PlanCode = x.SubscriptionPlan.Code
            })
            .Take(2)
            .ToListAsync(cancellationToken);

        if (prices.Count != 1)
            throw new InvalidOperationException(
                prices.Count == 0
                    ? "No active ETB price is configured for this plan and billing cycle."
                    : "Multiple active ETB prices exist. Contact the administrator.");

        var price = prices[0];

        if (price.Amount <= 0)
            throw new InvalidOperationException("The configured subscription price is invalid.");

        var subscription = await _dbContext.CompanySubscriptions
            .Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (subscription is null)
            throw new InvalidOperationException("No company subscription was found.");

        var paymentId = Guid.NewGuid();
        var objectKey =
            $"subscription-payment-proofs/{companyId:N}/{paymentId:N}{extension}";

        buffer.Position = 0;

        try
        {
            await _storage.UploadAsync(
                objectKey,
                buffer,
                expectedType,
                cancellationToken);

            var payment = new SubscriptionPayment
            {
                Id = paymentId,
                CompanySubscriptionId = subscription.Id,
                SubscriptionPlanId = planId,
                IdempotencyKey = scopedIdempotencyKey,
                ProofSha256 = proofSha256,
                BillingCycle = billingCycle,
                PlanCodeSnapshot = price.PlanCode,
                PlanNameSnapshot = price.PlanName,
                PaymentMethod = SubscriptionPaymentMethod.ManualEtb,
                Status = SubscriptionPaymentStatus.Pending,
                Amount = price.Amount,
                PaymentDate = paymentDate,
                CurrencyCode = "ETB",
                PaymentReference = normalizedPaymentReference,
                ProofDocumentUrl = objectKey,
                SubmittedAtUtc = now,
            };

            _dbContext.SubscriptionPayments.Add(payment);

            _dbContext.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                CompanySubscriptionId = subscription.Id,
                EventType = SubscriptionEventType.PaymentSubmitted,
                ActorUserId = userId,
                Description = $"Submitted manual ETB payment for {price.PlanName}.",
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    PaymentId = payment.Id,
                    PlanId = planId,
                    PlanCode = price.PlanCode,
                    PlanName = price.PlanName,
                    BillingCycle = billingCycle.ToString(),
                    Amount = price.Amount,
                    CurrencyCode = "ETB",
                    PaymentReference = payment.PaymentReference
                }),
                OccurredAtUtc = now
            });

            var userName = $"{actor.FirstName} {actor.LastName}".Trim();

            _audit.AddEvent(
                userId,
                companyId,
                userName,
                "Subscriptions",
                "PaymentSubmitted",
                "SubscriptionPayment",
                payment.Id.ToString(),
                $"Submitted manual ETB payment of {price.Amount:N2} ETB for {price.PlanName}.",
                ipAddress);

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new SubscriptionPaymentSubmissionResult(
                payment.Id,
                payment.Status.ToString(),
                payment.Amount,
                payment.CurrencyCode,
                price.PlanName,
                billingCycle.ToString());
        }
        catch (DbUpdateException)
        {
            try
            {
                await _storage.DeleteAsync(objectKey, CancellationToken.None);
            }
            catch
            {
                // Preserve the original database exception.
            }

            _dbContext.ChangeTracker.Clear();

            var concurrentPayment = await _dbContext.SubscriptionPayments
                .AsNoTracking()
                .Where(x =>
                    x.IdempotencyKey == scopedIdempotencyKey &&
                    x.CompanySubscription.CompanyId == companyId)
                .FirstOrDefaultAsync(CancellationToken.None);

            if (concurrentPayment is null)
                throw;

            if (concurrentPayment.SubscriptionPlanId != planId ||
                concurrentPayment.BillingCycle != billingCycle ||
                concurrentPayment.PaymentDate != paymentDate ||
                !string.Equals(
                    concurrentPayment.PaymentReference,
                    normalizedPaymentReference,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    concurrentPayment.ProofSha256,
                    proofSha256,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "This Idempotency-Key was already used for a different payment submission.");
            }

            return new SubscriptionPaymentSubmissionResult(
                concurrentPayment.Id,
                concurrentPayment.Status.ToString(),
                concurrentPayment.Amount,
                concurrentPayment.CurrencyCode,
                concurrentPayment.PlanNameSnapshot,
                concurrentPayment.BillingCycle.ToString());
        }
        catch
        {
            try
            {
                await _storage.DeleteAsync(objectKey, CancellationToken.None);
            }
            catch
            {
                // Preserve the original database exception.
            }

            throw;
        }
    }
}
