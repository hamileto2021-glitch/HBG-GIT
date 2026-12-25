using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record SubscriptionCatalogCounts(
    int Plans,
    int ActivePlans,
    int Features,
    int ActiveFeatures,
    int PlanFeatureMappings,
    int ConfiguredPrices);

public sealed record SubscriptionCatalogExpected(
    int Plans,
    int Features,
    int PlanFeatureMappings);

public sealed record SubscriptionCatalogDiagnosticsResponse(
    string Status,
    SubscriptionCatalogExpected Expected,
    SubscriptionCatalogCounts Actual,
    DateTime CheckedAtUtc);

public sealed class SubscriptionCatalogDiagnosticsService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public SubscriptionCatalogDiagnosticsService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<SubscriptionCatalogDiagnosticsResponse>
        GetDiagnosticsAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var response = await client.GetAsync(
            "subscription-catalog/diagnostics");

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();

            throw new HttpRequestException(
                $"Subscription catalog diagnostics failed " +
                $"({(int)response.StatusCode}): {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<SubscriptionCatalogDiagnosticsResponse>()
            ?? throw new InvalidOperationException(
                "The API returned an empty diagnostics response.");
    }
}
