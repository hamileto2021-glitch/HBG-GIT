using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record CustomerSubscriptionDetails(
    Guid Id,
    string PlanCode,
    string PlanName,
    string Status,
    string BillingCycle,
    string? PaymentMethod,
    string CurrencyCode,
    decimal PriceAmount,
    DateTime StartedAtUtc,
    DateTime CurrentPeriodStartUtc,
    DateTime CurrentPeriodEndUtc,
    DateTime? TrialStartedAtUtc,
    DateTime? TrialEndsAtUtc,
    DateTime? GracePeriodEndsAtUtc,
    bool AutoRenew,
    bool CancelAtPeriodEnd,
    DateTime? CancelledAtUtc);

public sealed record CustomerSubscriptionAccess(
    string Mode,
    bool HasFullAccess,
    DateTime? AccessUntilUtc,
    string ReasonCode);

public sealed record CustomerSubscriptionOverview(
    bool HasSubscription,
    CustomerSubscriptionDetails? Subscription,
    CustomerSubscriptionAccess? Access);

public sealed class CustomerSubscriptionService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public CustomerSubscriptionService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<CustomerSubscriptionOverview> GetMySubscriptionAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var response = await client.GetAsync("subscriptions/me");

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "Subscription overview request failed.",
                null,
                response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<CustomerSubscriptionOverview>()
            ?? throw new InvalidOperationException(
                "The subscription API returned an empty response.");
    }
}
