using System.Text.Json;
using CSM.Application.Common.Audit;
using CSM.Application.Subscriptions;
using CSM.Application.Subscriptions.Gateways;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CSM.Infrastructure.Services;

public sealed class SubscriptionCheckoutService : ISubscriptionCheckoutService
{
    private readonly ApplicationDbContext _db;
    private readonly ISubscriptionPaymentGatewayRegistry _gateways;
    private readonly IAuditService _audit;
    private readonly SubscriptionGatewayOptions _options;

    public SubscriptionCheckoutService(
        ApplicationDbContext db,
        ISubscriptionPaymentGatewayRegistry gateways,
        IAuditService audit,
        IOptions<SubscriptionGatewayOptions> options)
    {
        _db = db;
        _gateways = gateways;
        _audit = audit;
        _options = options.Value;
    }

    public IReadOnlyList<SubscriptionPaymentGatewayDescriptor>
        GetAvailableProviders() => _gateways.GetAvailableProviders();

    public async Task<SubscriptionCheckoutResult> CreateOnlineUsdCheckoutAsync(
        Guid companyId,
        Guid userId,
        Guid planId,
        SubscriptionBillingCycle billingCycle,
        string providerCode,
        string idempotencyKey,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty || userId == Guid.Empty || planId == Guid.Empty)
            throw new ArgumentException(
                "Company, user, and plan identifiers are required.");

        if (!Enum.IsDefined(billingCycle))
            throw new ArgumentException("A valid billing cycle is required.");

        if (!Guid.TryParse(idempotencyKey, out var requestKey) ||
            requestKey == Guid.Empty)
            throw new ArgumentException(
                "A valid non-empty Idempotency-Key UUID is required.");

        if (string.IsNullOrWhiteSpace(providerCode) || providerCode.Trim().Length > 60)
            throw new ArgumentException("A valid payment provider is required.");

        var provider = _gateways.GetProvider(providerCode.Trim());
        var returnUrl = RequireHttpsUrl(_options.ReturnUrl, "return");
        var cancelUrl = RequireHttpsUrl(_options.CancelUrl, "cancellation");

        var now = DateTime.UtcNow;
        var scopedKey = $"{companyId:N}:{requestKey:N}";

        var actor = await _db.Users
            .AsNoTracking()
            .Where(x =>
                x.Id == userId &&
                x.CompanyId == companyId &&
                x.IsActive)
            .Select(x => new
            {
                x.Email,
                x.FirstName,
                x.LastName
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (actor is null)
            throw new InvalidOperationException(
                "The user is not active or does not belong to this company.");

        var companyIsActive = await _db.Companies
            .AsNoTracking()
            .AnyAsync(
                x => x.Id == companyId && x.IsActive,
                cancellationToken);

        if (!companyIsActive)
            throw new InvalidOperationException(
                "The company is inactive or could not be found.");

        var existingPayment = await _db.SubscriptionPayments
            .Include(x => x.CompanySubscription)
            .FirstOrDefaultAsync(
                x => x.IdempotencyKey == scopedKey &&
                     x.CompanySubscription.CompanyId == companyId,
                cancellationToken);

        if (existingPayment is not null)
        {
            if (existingPayment.SubscriptionPlanId != planId ||
                existingPayment.BillingCycle != billingCycle ||
                existingPayment.PaymentMethod != SubscriptionPaymentMethod.OnlineUsd ||
                !string.Equals(
                    existingPayment.ProviderCode,
                    provider.ProviderCode,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "This Idempotency-Key was already used for a different checkout.");
            }

            if (existingPayment.Status != SubscriptionPaymentStatus.Pending)
                throw new InvalidOperationException(
                    "This checkout is no longer pending. Use a new Idempotency-Key.");

            if (!string.IsNullOrWhiteSpace(existingPayment.CheckoutUrl))
            {
                if (!Uri.TryCreate(
                        existingPayment.CheckoutUrl,
                        UriKind.Absolute,
                        out var savedUrl) ||
                    savedUrl.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException(
                        "The saved checkout URL is invalid.");

                return ToResult(existingPayment, savedUrl);
            }
        }

        var prices = await _db.SubscriptionPlanPrices
            .AsNoTracking()
            .Where(x =>
                x.SubscriptionPlanId == planId &&
                x.BillingCycle == billingCycle &&
                x.PaymentMethod == SubscriptionPaymentMethod.OnlineUsd &&
                x.CurrencyCode == "USD" &&
                x.IsActive &&
                !x.IsDeleted &&
                x.EffectiveFromUtc <= now &&
                (!x.EffectiveToUtc.HasValue || x.EffectiveToUtc.Value > now) &&
                x.SubscriptionPlan.IsActive &&
                !x.SubscriptionPlan.IsDeleted)
            .Select(x => new
            {
                x.Amount,
                PlanCode = x.SubscriptionPlan.Code,
                PlanName = x.SubscriptionPlan.Name
            })
            .Take(2)
            .ToListAsync(cancellationToken);

        if (prices.Count != 1)
            throw new InvalidOperationException(
                prices.Count == 0
                    ? "No active USD online price is configured for this plan and billing cycle."
                    : "Multiple active USD online prices exist. Contact the administrator.");

        var price = prices[0];

        if (price.Amount <= 0)
            throw new InvalidOperationException(
                "The configured subscription price is invalid.");

        var subscription = existingPayment?.CompanySubscription ??
            await _db.CompanySubscriptions
                .Where(x => x.CompanyId == companyId)
                .OrderByDescending(x => x.StartedAtUtc)
                .ThenByDescending(x => x.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                "No company subscription was found.");

        if (existingPayment is not null)
        {
            if (existingPayment.Amount != price.Amount ||
                existingPayment.CurrencyCode != "USD" ||
                existingPayment.PlanCodeSnapshot != price.PlanCode ||
                existingPayment.PlanNameSnapshot != price.PlanName)
                throw new InvalidOperationException(
                    "The configured price changed after this checkout was created. Use a new Idempotency-Key.");
        }
        else
        {
            var paymentId = Guid.NewGuid();
            var merchantReference = $"CSM-{paymentId:N}";

            existingPayment = new SubscriptionPayment
            {
                Id = paymentId,
                CompanySubscriptionId = subscription.Id,
                SubscriptionPlanId = planId,
                BillingCycle = billingCycle,
                PlanCodeSnapshot = price.PlanCode,
                PlanNameSnapshot = price.PlanName,
                PaymentMethod = SubscriptionPaymentMethod.OnlineUsd,
                Status = SubscriptionPaymentStatus.Pending,
                Amount = price.Amount,
                PaymentDate = DateOnly.FromDateTime(now),
                CurrencyCode = "USD",
                ProviderCode = provider.ProviderCode,
                IdempotencyKey = scopedKey,
                PaymentReference = merchantReference,
                SubmittedAtUtc = now
            };

            _db.SubscriptionPayments.Add(existingPayment);

            _db.SubscriptionEvents.Add(new SubscriptionEvent
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                CompanySubscriptionId = subscription.Id,
                EventType = SubscriptionEventType.PaymentSubmitted,
                ActorUserId = userId,
                Description = $"Initiated online USD checkout for {price.PlanName}.",
                DetailsJson = JsonSerializer.Serialize(new
                {
                    PaymentId = paymentId,
                    PlanId = planId,
                    PlanCode = price.PlanCode,
                    PlanName = price.PlanName,
                    BillingCycle = billingCycle.ToString(),
                    Amount = price.Amount,
                    CurrencyCode = "USD",
                    ProviderCode = provider.ProviderCode,
                    MerchantReference = merchantReference
                }),
                OccurredAtUtc = now
            });

            _audit.AddEvent(
                userId,
                companyId,
                $"{actor.FirstName} {actor.LastName}".Trim(),
                "Subscriptions",
                "OnlineCheckoutCreated",
                "SubscriptionPayment",
                paymentId.ToString(),
                $"Initiated online USD checkout of {price.Amount:N2} USD for {price.PlanName} via {provider.DisplayName}.",
                ipAddress);

            await _db.SaveChangesAsync(cancellationToken);
        }

        var merchantRef = existingPayment.PaymentReference
            ?? throw new InvalidOperationException(
                "The checkout merchant reference is missing.");

        try
        {
            var session = await provider.CreateCheckoutSessionAsync(
                new SubscriptionGatewayCheckoutRequest(
                    existingPayment.Id,
                    companyId,
                    merchantRef,
                    existingPayment.Amount,
                    existingPayment.CurrencyCode,
                    existingPayment.PlanCodeSnapshot,
                    existingPayment.PlanNameSnapshot,
                    existingPayment.BillingCycle,
                    actor.Email,
                    $"{actor.FirstName} {actor.LastName}".Trim(),
                    AddCheckoutReturnParameters(
                        returnUrl, existingPayment.Id, provider.ProviderCode),
                    AddCheckoutReturnParameters(
                        cancelUrl, existingPayment.Id, provider.ProviderCode, cancelled: true),
                    scopedKey),
                cancellationToken);

            if (!string.Equals(
                    session.ProviderCode,
                    provider.ProviderCode,
                    StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(session.ProviderCheckoutId) ||
                session.ProviderCheckoutId.Length > 200 ||
                session.CheckoutUrl is null ||
                !session.CheckoutUrl.IsAbsoluteUri ||
                session.CheckoutUrl.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(session.CheckoutUrl.UserInfo))
                throw new InvalidOperationException(
                    "The payment provider returned an invalid checkout session.");

            existingPayment.ProviderCode = provider.ProviderCode;
            existingPayment.ProviderCheckoutId = session.ProviderCheckoutId;
            existingPayment.CheckoutUrl = session.CheckoutUrl.AbsoluteUri;
            existingPayment.CheckoutExpiresAtUtc = session.ExpiresAtUtc;

            await _db.SaveChangesAsync(cancellationToken);

            return ToResult(existingPayment, session.CheckoutUrl);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            existingPayment.Status = SubscriptionPaymentStatus.Failed;
            existingPayment.FailureReason =
                ex.Message.Length <= 1000
                    ? ex.Message
                    : ex.Message[..1000];
            existingPayment.ProcessedAtUtc = DateTime.UtcNow;

            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }


    private static Uri AddCheckoutReturnParameters(
        Uri baseUri,
        Guid paymentId,
        string providerCode,
        bool cancelled = false)
    {
        var existingQuery = baseUri.Query.TrimStart('?');
        var parameters =
            $"paymentId={Uri.EscapeDataString(paymentId.ToString("D"))}" +
            $"&providerCode={Uri.EscapeDataString(providerCode)}";

        if (cancelled)
            parameters += "&checkoutCancelled=true";

        return new UriBuilder(baseUri)
        {
            Query = string.IsNullOrWhiteSpace(existingQuery)
                ? parameters
                : existingQuery + "&" + parameters
        }.Uri;
    }

    private static Uri RequireHttpsUrl(string? value, string purpose)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException(
                $"A valid HTTPS subscription {purpose} URL must be configured on the server.");

        return uri;
    }

    private static SubscriptionCheckoutResult ToResult(
        SubscriptionPayment payment,
        Uri checkoutUrl)
    {
        return new SubscriptionCheckoutResult(
            payment.Id,
            payment.Status.ToString(),
            payment.Amount,
            payment.CurrencyCode,
            payment.PlanCodeSnapshot,
            payment.PlanNameSnapshot,
            payment.BillingCycle.ToString(),
            payment.ProviderCode!,
            checkoutUrl,
            payment.CheckoutExpiresAtUtc);
    }
}
