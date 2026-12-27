using CSM.Application.Common.Audit;
using System.Data;
using CSM.Application.Subscriptions;
using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SubscriptionOnlinePaymentService
    : ISubscriptionOnlinePaymentService
{
    private readonly ApplicationDbContext _db;
    private readonly ISubscriptionPaymentGatewayRegistry _gateways;
    private readonly ISubscriptionPaymentRefundGatewayRegistry _refundGateways;
    private readonly IAuditService _audit;

    public SubscriptionOnlinePaymentService(
        ApplicationDbContext db,
        ISubscriptionPaymentGatewayRegistry gateways,
        ISubscriptionPaymentRefundGatewayRegistry refundGateways,
        IAuditService audit)
    {
        _db = db;
        _gateways = gateways;
        _refundGateways = refundGateways;
        _audit = audit;
    }

    public async Task<SubscriptionOnlinePaymentResult> VerifyPaymentAsync(
        Guid companyId,
        Guid paymentId,
        string providerCode,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty || paymentId == Guid.Empty)
            throw new ArgumentException("Company and payment identifiers are required.");

        if (string.IsNullOrWhiteSpace(providerCode))
            throw new ArgumentException("A provider code is required.");

        var paymentSnapshot = await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x =>
                x.Id == paymentId &&
                x.CompanySubscription.CompanyId == companyId &&
                x.PaymentMethod == SubscriptionPaymentMethod.OnlineUsd &&
                x.CurrencyCode == "USD")
            .Select(x => new
            {
                x.Id,
                x.Amount,
                x.CurrencyCode,
                x.ProviderCode,
                x.ProviderTransactionId,
                x.PaymentReference,
                x.Status
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (paymentSnapshot is null)
            throw new InvalidOperationException("USD payment was not found.");

        if (!string.Equals(
                paymentSnapshot.ProviderCode,
                providerCode.Trim(),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The payment provider does not match.");

        if (paymentSnapshot.Status == SubscriptionPaymentStatus.Succeeded)
            return await GetSettledResultAsync(paymentId, companyId, cancellationToken);

        if (paymentSnapshot.Status is not (
                SubscriptionPaymentStatus.Pending or
                SubscriptionPaymentStatus.Processing))
            throw new InvalidOperationException("This payment cannot be verified in its current state.");

        var gateway = _gateways.GetProvider(providerCode);

        var verification = await gateway.VerifyPaymentAsync(
            new SubscriptionGatewayVerificationRequest(
                paymentId,
                paymentSnapshot.PaymentReference ?? string.Empty,
                paymentSnapshot.ProviderTransactionId),
            cancellationToken);

        if (!verification.IsAuthentic)
            throw new InvalidOperationException("The provider could not authenticate this payment.");

        if (!string.Equals(
                verification.ProviderCode,
                paymentSnapshot.ProviderCode,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The verified provider does not match the payment.");

        if (!string.Equals(
                verification.MerchantReference,
                paymentSnapshot.PaymentReference,
                StringComparison.Ordinal))
            throw new InvalidOperationException("The provider merchant reference does not match.");

        if (verification.Amount != paymentSnapshot.Amount ||
            !string.Equals(verification.CurrencyCode, "USD", StringComparison.Ordinal))
            throw new InvalidOperationException("The verified amount or currency does not match the payment.");

        if (verification.State != SubscriptionGatewayPaymentState.Succeeded)
        {
            if (verification.State is SubscriptionGatewayPaymentState.Failed
                or SubscriptionGatewayPaymentState.Cancelled)
            {
                await MarkUnsuccessfulAsync(
                    paymentId,
                    companyId,
                    verification.State,
                    verification.FailureReason,
                    cancellationToken);
            }

            throw new InvalidOperationException(
                $"The provider has not confirmed successful payment. Provider status: {verification.ProviderStatus}");
        }

        if (string.IsNullOrWhiteSpace(verification.ProviderTransactionId))
            throw new InvalidOperationException("The provider transaction identifier is missing.");

        return await SettleVerifiedPaymentAsync(
            paymentId,
            companyId,
            verification,
            cancellationToken);
    }

    public async Task ProcessWebhookAsync(
        string providerCode,
        SubscriptionGatewayWebhookRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(providerCode))
            throw new ArgumentException("A provider code is required.");

        var gateway = _gateways.GetProvider(providerCode);
        var canonicalProviderCode = gateway.ProviderCode.Trim();
        var webhook = await gateway.ValidateWebhookAsync(request, cancellationToken);

        if (!webhook.IsAuthentic)
            throw new InvalidOperationException("The webhook signature is invalid.");

        if (!string.Equals(
                webhook.ProviderCode,
                canonicalProviderCode,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The webhook provider code does not match.");

        if (string.IsNullOrWhiteSpace(webhook.ProviderEventId) ||
            string.IsNullOrWhiteSpace(webhook.MerchantReference) ||
            string.IsNullOrWhiteSpace(webhook.PayloadSha256))
            throw new InvalidOperationException("The webhook event identifier, reference, or payload hash is missing.");

        var payment = await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x =>
                x.PaymentReference == webhook.MerchantReference &&
                x.ProviderCode == canonicalProviderCode &&
                x.PaymentMethod == SubscriptionPaymentMethod.OnlineUsd &&
                x.CurrencyCode == "USD")
            .Select(x => new
            {
                x.Id,
                CompanyId = x.CompanySubscription.CompanyId,
                x.Amount
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (payment is null)
            throw new InvalidOperationException("The webhook does not match a known USD payment.");

        var gatewayEvent = await _db.SubscriptionGatewayEvents
            .SingleOrDefaultAsync(x =>
                x.ProviderCode == canonicalProviderCode &&
                x.ProviderEventId == webhook.ProviderEventId,
                cancellationToken);

        if (gatewayEvent is not null)
        {
            if (!string.Equals(
                    gatewayEvent.PayloadSha256,
                    webhook.PayloadSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The webhook event identifier was reused with a different payload.");
            }

            if (gatewayEvent.ProcessingStatus is
                SubscriptionGatewayEventStatus.Processed or
                SubscriptionGatewayEventStatus.Ignored or
                SubscriptionGatewayEventStatus.Received or
                SubscriptionGatewayEventStatus.Processing)
            {
                return;
            }

            if (gatewayEvent.ProcessingStatus !=
                SubscriptionGatewayEventStatus.Failed)
            {
                throw new InvalidOperationException(
                    "The webhook event has an unsupported processing state.");
            }

            gatewayEvent.ProcessingStatus =
                SubscriptionGatewayEventStatus.Received;
            gatewayEvent.FailureReason = null;
            gatewayEvent.ProcessedAtUtc = null;
        }
        else
        {
            gatewayEvent = new SubscriptionGatewayEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = payment.CompanyId,
                SubscriptionPaymentId = payment.Id,
                ProviderCode = canonicalProviderCode,
                ProviderEventId = webhook.ProviderEventId,
                ProviderTransactionId = webhook.ProviderTransactionId,
                MerchantReference = webhook.MerchantReference,
                Amount = webhook.Amount,
                CurrencyCode = webhook.CurrencyCode,
                ProviderStatus = webhook.ProviderStatus,
                PayloadSha256 = webhook.PayloadSha256,
                ProcessingStatus = SubscriptionGatewayEventStatus.Received,
                ReceivedAtUtc = DateTime.UtcNow,
                EventOccurredAtUtc = webhook.EventOccurredAtUtc
            };

            _db.SubscriptionGatewayEvents.Add(gatewayEvent);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                _db.Entry(gatewayEvent).State = EntityState.Detached;

                var duplicate = await _db.SubscriptionGatewayEvents
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.ProviderCode == canonicalProviderCode &&
                        x.ProviderEventId == webhook.ProviderEventId,
                        cancellationToken);

                if (duplicate)
                    return;

                throw;
            }
        }

        try
        {
            gatewayEvent.ProcessingStatus = SubscriptionGatewayEventStatus.Processing;
            gatewayEvent.ProcessingAttempts++;

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return;
        }

        try
        {
            if (webhook.Amount != payment.Amount ||
                webhook.CurrencyCode != "USD")
                throw new InvalidOperationException(
                    "The webhook amount or currency does not match the stored payment.");

            if (webhook.State == SubscriptionGatewayPaymentState.Succeeded)
            {
                await VerifyPaymentAsync(
                    payment.CompanyId,
                    payment.Id,
                    canonicalProviderCode,
                    cancellationToken);
            }

            gatewayEvent.ProcessingStatus =
                webhook.State == SubscriptionGatewayPaymentState.Succeeded ||
                webhook.State == SubscriptionGatewayPaymentState.Pending
                    ? SubscriptionGatewayEventStatus.Processed
                    : SubscriptionGatewayEventStatus.Ignored;

            gatewayEvent.ProcessedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            gatewayEvent.ProcessingStatus = SubscriptionGatewayEventStatus.Failed;
            gatewayEvent.FailureReason = ex.Message.Length > 1000
                ? ex.Message[..1000]
                : ex.Message;
            gatewayEvent.ProcessedAtUtc = DateTime.UtcNow;

            await _db.SaveChangesAsync(cancellationToken);
            throw;
        }
    }

    public async Task<SubscriptionOnlineRefundResult> RefundAsync(
        Guid paymentId,
        Guid reviewerUserId,
        decimal amount,
        string reason,
        string idempotencyKey,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty || reviewerUserId == Guid.Empty)
            throw new ArgumentException("Payment and reviewer identifiers are required.");

        reason = reason?.Trim() ?? string.Empty;
        idempotencyKey = idempotencyKey?.Trim() ?? string.Empty;

        if (amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount));

        if (reason.Length == 0 || reason.Length > 1000)
            throw new ArgumentException("A refund reason of 1 to 1000 characters is required.");

        if (idempotencyKey.Length == 0 || idempotencyKey.Length > 200)
            throw new ArgumentException("A valid refund idempotency key is required.");

        var reviewer = await _db.Users
            .AsNoTracking()
            .Where(x => x.Id == reviewerUserId && x.IsActive)
            .Select(x => new { x.FirstName, x.LastName })
            .SingleOrDefaultAsync(cancellationToken);

        if (reviewer is null)
            throw new InvalidOperationException("The active reviewer account was not found.");

        var existing = await _db.SubscriptionRefunds
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.SubscriptionPaymentId == paymentId &&
                     x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existing?.Status == "Completed")
            return new SubscriptionOnlineRefundResult(
                paymentId, existing.Status, existing.Amount,
                existing.CurrencyCode, existing.ProviderRefundReference ?? string.Empty);

        if (existing?.Status == "Processing")
            throw new InvalidOperationException("This refund request is already being processed.");

        var strategy = _db.Database.CreateExecutionStrategy();
        Guid refundId = Guid.Empty;
        string providerCode = string.Empty;
        string providerTransactionId = string.Empty;
        string merchantReference = string.Empty;
        Guid companyId = Guid.Empty;
        string companyName = string.Empty;

        await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var tx = await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            var payment = await _db.SubscriptionPayments
                .Include(x => x.CompanySubscription)
                .ThenInclude(x => x.Company)
                .SingleOrDefaultAsync(x => x.Id == paymentId, cancellationToken);

            if (payment is null ||
                payment.PaymentMethod != SubscriptionPaymentMethod.OnlineUsd ||
                payment.CurrencyCode != "USD" ||
                payment.Status is not (
                    SubscriptionPaymentStatus.Succeeded or
                    SubscriptionPaymentStatus.PartiallyRefunded))
                throw new InvalidOperationException("Only successfully settled USD payments can be refunded.");

            if (string.IsNullOrWhiteSpace(payment.ProviderCode) ||
                string.IsNullOrWhiteSpace(payment.ProviderTransactionId) ||
                string.IsNullOrWhiteSpace(payment.PaymentReference))
                throw new InvalidOperationException("The payment is missing provider transaction details.");

            var refund = await _db.SubscriptionRefunds
                .SingleOrDefaultAsync(
                    x => x.SubscriptionPaymentId == paymentId &&
                         x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (refund is not null)
            {
                if (refund.Amount != amount || refund.CurrencyCode != "USD" ||
                    refund.Reason != reason)
                    throw new InvalidOperationException(
                        "The idempotency key was already used with different refund details.");

                if (refund.Status == "Completed")
                    return;

                if (refund.Status == "Processing")
                    throw new InvalidOperationException("This refund request is already being processed.");

                refund.Status = "Processing";
                refund.ProcessedByUserId = reviewerUserId;
                refund.ProcessedAtUtc = DateTime.UtcNow;
                refundId = refund.Id;
            }
            else
            {
                var reserved = await _db.SubscriptionRefunds
                    .Where(x =>
                        x.SubscriptionPaymentId == paymentId &&
                        (x.Status == "Completed" || x.Status == "Processing"))
                    .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

                if (amount > payment.Amount - reserved)
                    throw new InvalidOperationException(
                        "The refund exceeds the remaining refundable payment amount.");

                refundId = Guid.NewGuid();
                _db.SubscriptionRefunds.Add(new SubscriptionRefund
                {
                    Id = refundId,
                    SubscriptionPaymentId = paymentId,
                    Amount = amount,
                    CurrencyCode = "USD",
                    Reason = reason,
                    IdempotencyKey = idempotencyKey,
                    Status = "Processing",
                    ProcessedByUserId = reviewerUserId,
                    ProcessedAtUtc = DateTime.UtcNow
                });
            }

            providerCode = payment.ProviderCode;
            providerTransactionId = payment.ProviderTransactionId;
            merchantReference = payment.PaymentReference;
            companyId = payment.CompanySubscription.CompanyId;
            companyName = payment.CompanySubscription.Company.Name;

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        });

        if (refundId == Guid.Empty)
            throw new InvalidOperationException("The refund reservation could not be created.");

        var reservedRefund = await _db.SubscriptionRefunds
            .AsNoTracking()
            .SingleAsync(x => x.Id == refundId, cancellationToken);

        if (reservedRefund.Status == "Completed")
            return new SubscriptionOnlineRefundResult(
                paymentId, "Completed", reservedRefund.Amount,
                "USD", reservedRefund.ProviderRefundReference ?? string.Empty);

        SubscriptionGatewayRefundResult providerResult;

        try
        {
            var gateway = _refundGateways.GetProvider(providerCode);
            providerResult = await gateway.RefundAsync(
                new SubscriptionGatewayRefundRequest(
                    paymentId,
                    providerTransactionId,
                    merchantReference,
                    amount,
                    "USD",
                    reason,
                    idempotencyKey),
                cancellationToken);
        }
        catch
        {
            var failed = await _db.SubscriptionRefunds
                .SingleAsync(x => x.Id == refundId, cancellationToken);
            failed.Status = "Failed";
            failed.ProcessedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            throw;
        }

        if (!providerResult.IsAuthentic ||
            !string.Equals(providerResult.ProviderCode, providerCode, StringComparison.OrdinalIgnoreCase) ||
            providerResult.Amount != amount ||
            providerResult.CurrencyCode != "USD" ||
            string.IsNullOrWhiteSpace(providerResult.ProviderRefundReference) ||
            !providerResult.IsCompleted)
        {
            var failed = await _db.SubscriptionRefunds
                .SingleAsync(x => x.Id == refundId, cancellationToken);
            failed.Status = "Failed";
            failed.ProcessedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);

            throw new InvalidOperationException(
                "The provider did not return an authentic completed refund matching the requested amount and currency.");
        }

        await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var tx = await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            var refund = await _db.SubscriptionRefunds
                .SingleAsync(x => x.Id == refundId, cancellationToken);

            if (refund.Status == "Completed")
                return;

            var payment = await _db.SubscriptionPayments
                .Include(x => x.CompanySubscription)
                .SingleAsync(x => x.Id == paymentId, cancellationToken);

            refund.Status = "Completed";
            refund.ProviderRefundReference = providerResult.ProviderRefundReference;
            refund.ProcessedAtUtc = providerResult.ProcessedAtUtc;

            await _db.SaveChangesAsync(cancellationToken);

            var completedTotal = await _db.SubscriptionRefunds
                .Where(x =>
                    x.SubscriptionPaymentId == paymentId &&
                    x.Status == "Completed")
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            if (completedTotal > payment.Amount)
                throw new InvalidOperationException("Completed refunds exceed the original payment.");

            payment.Status = completedTotal == payment.Amount
                ? SubscriptionPaymentStatus.Refunded
                : SubscriptionPaymentStatus.PartiallyRefunded;

            _db.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                CompanySubscriptionId = payment.CompanySubscriptionId,
                EventType = SubscriptionEventType.RefundIssued,
                ActorUserId = reviewerUserId,
                Description = $"USD subscription payment refund completed. Amount: {amount}.",
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    PaymentId = paymentId,
                    RefundId = refundId,
                    Amount = amount,
                    CurrencyCode = "USD",
                    providerResult.ProviderRefundReference
                }),
                OccurredAtUtc = DateTime.UtcNow
            });

            var reviewerName = $"{reviewer.FirstName} {reviewer.LastName}".Trim();
            _audit.AddEvent(
                reviewerUserId,
                companyId,
                reviewerName,
                "Subscriptions",
                "RefundIssued",
                "SubscriptionRefund",
                refundId.ToString(),
                $"Issued USD {amount} refund for {companyName}.",
                ipAddress);

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        });

        return new SubscriptionOnlineRefundResult(
            paymentId,
            providerResult.IsCompleted ? "Completed" : providerResult.ProviderStatus,
            amount,
            "USD",
            providerResult.ProviderRefundReference);
    }

    private async Task<SubscriptionOnlinePaymentResult> SettleVerifiedPaymentAsync(
        Guid paymentId,
        Guid companyId,
        SubscriptionGatewayVerificationResult verification,
        CancellationToken cancellationToken)
    {
        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            var payment = await _db.SubscriptionPayments
                .Include(x => x.CompanySubscription)
                .ThenInclude(x => x.Company)
                .FirstOrDefaultAsync(
                    x => x.Id == paymentId &&
                         x.CompanySubscription.CompanyId == companyId,
                    cancellationToken);

            if (payment is null)
                throw new InvalidOperationException("Payment was not found.");

            if (payment.PaymentMethod != SubscriptionPaymentMethod.OnlineUsd ||
                payment.CurrencyCode != "USD" ||
                payment.ProviderCode != verification.ProviderCode ||
                payment.PaymentReference != verification.MerchantReference ||
                payment.Amount != verification.Amount ||
                verification.CurrencyCode != "USD" ||
                verification.State != SubscriptionGatewayPaymentState.Succeeded)
                throw new InvalidOperationException("The verified payment no longer matches the stored payment.");

            if (payment.Status == SubscriptionPaymentStatus.Succeeded)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await GetSettledResultAsync(paymentId, companyId, cancellationToken);
            }

            if (payment.Status is not (
                    SubscriptionPaymentStatus.Pending or
                    SubscriptionPaymentStatus.Processing))
                throw new InvalidOperationException("The payment is no longer eligible for settlement.");

            if (payment.Amount <= 0 ||
                string.IsNullOrWhiteSpace(verification.ProviderTransactionId))
                throw new InvalidOperationException("The verified payment details are incomplete.");

            var duplicateTransaction = await _db.SubscriptionPayments
                .AnyAsync(x =>
                    x.Id != payment.Id &&
                    x.ProviderCode == verification.ProviderCode &&
                    x.ProviderTransactionId == verification.ProviderTransactionId,
                    cancellationToken);

            if (duplicateTransaction)
                throw new InvalidOperationException("This provider transaction is already linked to another payment.");

            var subscription = payment.CompanySubscription;

            if (subscription is null || subscription.Company is null ||
                !subscription.Company.IsActive)
                throw new InvalidOperationException("The subscription company is unavailable or inactive.");

            var now = DateTime.UtcNow;

            var isRenewal = subscription.Status is
                SubscriptionStatus.Active or
                SubscriptionStatus.PastDue or
                SubscriptionStatus.GracePeriod;

            var start = DeterminePeriodStart(subscription, now);

            var end = payment.BillingCycle switch
            {
                SubscriptionBillingCycle.Monthly => start.AddMonths(1),
                SubscriptionBillingCycle.Annual => start.AddYears(1),
                _ => throw new InvalidOperationException("Unsupported billing cycle.")
            };

            var taxRules = await _db.SubscriptionTaxRules
                .Where(x =>
                    x.IsEnabled &&
                    x.EffectiveFromUtc <= now &&
                    (!x.EffectiveToUtc.HasValue || x.EffectiveToUtc.Value > now))
                .ToListAsync(cancellationToken);

            if (taxRules.Count != 0)
                throw new InvalidOperationException(
                    "USD settlement is blocked because tax rules do not specify a currency. Configure currency-specific tax rules before processing taxable USD invoices.");

            var period = new SubscriptionBillingPeriod
            {
                Id = Guid.NewGuid(),
                CompanySubscriptionId = subscription.Id,
                PeriodStartUtc = start,
                PeriodEndUtc = end,
                BillingCycle = payment.BillingCycle,
                PlanCodeSnapshot = payment.PlanCodeSnapshot,
                PlanNameSnapshot = payment.PlanNameSnapshot,
                Amount = payment.Amount,
                CurrencyCode = "USD",
                CreatedAtUtc = now
            };

            _db.SubscriptionBillingPeriods.Add(period);

            subscription.SubscriptionPlanId = payment.SubscriptionPlanId;
            subscription.Status = SubscriptionStatus.Active;
            subscription.BillingCycle = payment.BillingCycle;
            subscription.PaymentMethod = SubscriptionPaymentMethod.OnlineUsd;
            subscription.AutoRenew = false;
            subscription.CurrencyCode = "USD";
            subscription.PriceAmount = payment.Amount;
            subscription.CurrentPeriodStartUtc = start;
            subscription.CurrentPeriodEndUtc = end;
            subscription.GracePeriodEndsAtUtc = null;
            subscription.CancelAtPeriodEnd = false;
            subscription.CancelledAtUtc = null;
            subscription.UpdatedAtUtc = now;

            payment.SubscriptionBillingPeriodId = period.Id;
            payment.ProviderTransactionId = verification.ProviderTransactionId;
            payment.Status = SubscriptionPaymentStatus.Succeeded;
            payment.ProcessedAtUtc = now;
            payment.FailureReason = null;

            var invoiceNumber = $"SUB-{now.Year}-{payment.Id:N}";

            _db.SubscriptionInvoices.Add(new SubscriptionInvoice
            {
                Id = Guid.NewGuid(),
                CompanySubscriptionId = subscription.Id,
                SubscriptionBillingPeriodId = period.Id,
                InvoiceNumber = invoiceNumber,
                PlanNameSnapshot = payment.PlanNameSnapshot,
                Subtotal = payment.Amount,
                TaxAmount = 0m,
                TotalAmount = payment.Amount,
                CurrencyCode = "USD",
                IssuedDate = DateOnly.FromDateTime(now),
                DueDate = DateOnly.FromDateTime(now),
                PaidDate = DateOnly.FromDateTime(now),
                PaymentStatus = SubscriptionPaymentStatus.Succeeded,
                CreatedAtUtc = now
            });

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new SubscriptionOnlinePaymentResult(
                payment.Id,
                payment.Status.ToString(),
                payment.Amount,
                "USD",
                invoiceNumber,
                start,
                end);
        });
    }

    private async Task MarkUnsuccessfulAsync(
        Guid paymentId,
        Guid companyId,
        SubscriptionGatewayPaymentState state,
        string? failureReason,
        CancellationToken cancellationToken)
    {
        var payment = await _db.SubscriptionPayments
            .Include(x => x.CompanySubscription)
            .FirstOrDefaultAsync(
                x => x.Id == paymentId &&
                     x.CompanySubscription.CompanyId == companyId,
                cancellationToken);

        if (payment is null ||
            payment.Status is not (
                SubscriptionPaymentStatus.Pending or
                SubscriptionPaymentStatus.Processing))
            return;

        payment.Status = state == SubscriptionGatewayPaymentState.Cancelled
            ? SubscriptionPaymentStatus.Cancelled
            : SubscriptionPaymentStatus.Failed;

        payment.FailureReason = string.IsNullOrWhiteSpace(failureReason)
            ? "The payment provider reported an unsuccessful payment."
            : failureReason.Trim();

        payment.ProcessedAtUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<SubscriptionOnlinePaymentResult> GetSettledResultAsync(
        Guid paymentId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var payment = await _db.SubscriptionPayments
            .AsNoTracking()
            .Where(x =>
                x.Id == paymentId &&
                x.CompanySubscription.CompanyId == companyId &&
                x.Status == SubscriptionPaymentStatus.Succeeded &&
                x.SubscriptionBillingPeriodId.HasValue)
            .Select(x => new
            {
                x.Id,
                x.Amount,
                x.CurrencyCode,
                x.CompanySubscriptionId,
                PeriodId = x.SubscriptionBillingPeriodId!.Value
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (payment is null)
            throw new InvalidOperationException(
                "The payment is marked successful but has no linked billing period. Manual reconciliation is required.");

        var period = await _db.SubscriptionBillingPeriods
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == payment.PeriodId &&
                     x.CompanySubscriptionId == payment.CompanySubscriptionId,
                cancellationToken);

        var invoices = await _db.SubscriptionInvoices
            .AsNoTracking()
            .Where(x =>
                x.SubscriptionBillingPeriodId == payment.PeriodId &&
                x.CompanySubscriptionId == payment.CompanySubscriptionId)
            .ToListAsync(cancellationToken);

        if (period is null || invoices.Count != 1)
            throw new InvalidOperationException(
                "The settled payment must have exactly one linked billing period and invoice. Manual reconciliation is required.");

        return new SubscriptionOnlinePaymentResult(
            payment.Id,
            SubscriptionPaymentStatus.Succeeded.ToString(),
            payment.Amount,
            payment.CurrencyCode,
            invoices[0].InvoiceNumber,
            period.PeriodStartUtc,
            period.PeriodEndUtc);
    }

    private static DateTime DeterminePeriodStart(
        CompanySubscription subscription,
        DateTime now)
    {
        if (subscription.Status == SubscriptionStatus.Trialing)
        {
            if (!subscription.TrialEndsAtUtc.HasValue)
                throw new InvalidOperationException("The trial expiry date is not configured.");

            return subscription.TrialEndsAtUtc.Value > now
                ? subscription.TrialEndsAtUtc.Value
                : now;
        }

        if (subscription.Status is
            SubscriptionStatus.Active or
            SubscriptionStatus.PastDue or
            SubscriptionStatus.GracePeriod)
        {
            if (subscription.CurrentPeriodEndUtc == default)
                throw new InvalidOperationException("The current paid period end date is not configured.");

            return subscription.CurrentPeriodEndUtc > now
                ? subscription.CurrentPeriodEndUtc
                : now;
        }

        if (subscription.Status == SubscriptionStatus.Expired)
            return now;

        throw new InvalidOperationException(
            "The subscription status does not allow payment settlement.");
    }
}
