using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record CustomerAvailableFeature(
    string Code,
    string Name,
    string? Description,
    string Category,
    string? ConfigurationJson);

public sealed record CustomerAvailablePrice(
    string BillingCycle,
    string PaymentMethod,
    decimal Amount,
    string CurrencyCode,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record CustomerAvailablePlan(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    int SortOrder,
    IReadOnlyList<CustomerAvailableFeature> Features,
    IReadOnlyList<CustomerAvailablePrice> Prices);

public sealed record CustomerAvailablePlansResponse(
    DateTime AsOfUtc,
    IReadOnlyList<CustomerAvailablePlan> Plans);

public sealed class CustomerAvailablePlansService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public CustomerAvailablePlansService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<CustomerAvailablePlansResponse> GetAvailablePlansAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var response = await client.GetAsync("subscription-plans/available");

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "Available subscription plans request failed.",
                null,
                response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<CustomerAvailablePlansResponse>()
            ?? throw new InvalidOperationException(
                "The available plans API returned an empty response.");
    }
}
