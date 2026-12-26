using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record CatalogPlan(
    Guid Id, string Code, string Name, string? Description,
    bool IsActive, int SortOrder);

public sealed record CatalogFeature(
    Guid Id, string Code, string Name, string? Description,
    string Category, bool IsActive, int SortOrder);

public sealed record CatalogMapping(
    Guid Id, Guid SubscriptionPlanId, Guid SubscriptionFeatureId,
    bool IsEnabled, string? ConfigurationJson);

public sealed record CatalogPrice(
    Guid Id, Guid SubscriptionPlanId, string BillingCycle,
    string PaymentMethod, decimal Amount, string CurrencyCode,
    bool IsActive, DateTime EffectiveFromUtc, DateTime? EffectiveToUtc);

public sealed record CatalogTaxRule(
    Guid Id, string Name, string TaxCode, decimal Rate,
    bool IsEnabled, bool IsInclusive,
    DateTime EffectiveFromUtc, DateTime? EffectiveToUtc);

public sealed record SubscriptionCatalogResponse(
    List<CatalogPlan> Plans,
    List<CatalogFeature> Features,
    List<CatalogMapping> Mappings,
    List<CatalogPrice> Prices,
    List<CatalogTaxRule> TaxRules);

public sealed record CatalogUpdatePlanRequest(
    string Name, string? Description, bool IsActive, int SortOrder);

public sealed record CatalogUpdateFeatureRequest(
    string Name, string? Description, string Category,
    bool IsActive, int SortOrder);

public sealed record CatalogSetMappingRequest(
    Guid SubscriptionPlanId, Guid SubscriptionFeatureId,
    bool IsEnabled, string? ConfigurationJson);

public sealed record CatalogCreatePriceRequest(
    Guid SubscriptionPlanId, string BillingCycle,
    string PaymentMethod, decimal Amount, string CurrencyCode,
    DateTime EffectiveFromUtc);

public sealed record CatalogCreateTaxRuleRequest(
    string Name, string TaxCode, decimal Rate,
    bool IsEnabled, bool IsInclusive,
    DateTime EffectiveFromUtc, DateTime? EffectiveToUtc);

public sealed record CatalogUpdateTaxRuleRequest(
    string Name, decimal Rate, bool IsEnabled, bool IsInclusive,
    DateTime? EffectiveToUtc);

public sealed class SubscriptionCatalogService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public SubscriptionCatalogService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    private async Task<HttpClient> GetClientAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);
        return client;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var error = await response.Content.ReadAsStringAsync();
        throw new HttpRequestException(
            $"Subscription catalog request failed " +
            $"({(int)response.StatusCode}): {error}");
    }

    public async Task<SubscriptionCatalogResponse> GetCatalogAsync()
    {
        var client = await GetClientAsync();
        using var response = await client.GetAsync("subscription-catalog");
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<SubscriptionCatalogResponse>()
            ?? throw new InvalidOperationException("The catalog response was empty.");
    }

    public async Task UpdatePlanAsync(Guid id, CatalogUpdatePlanRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PutAsJsonAsync(
            $"subscription-catalog/plans/{id}", request);
        await EnsureSuccessAsync(response);
    }

    public async Task UpdateFeatureAsync(Guid id, CatalogUpdateFeatureRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PutAsJsonAsync(
            $"subscription-catalog/features/{id}", request);
        await EnsureSuccessAsync(response);
    }

    public async Task SetMappingAsync(CatalogSetMappingRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PutAsJsonAsync(
            "subscription-catalog/plan-features", request);
        await EnsureSuccessAsync(response);
    }

    public async Task CreatePriceAsync(CatalogCreatePriceRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PostAsJsonAsync(
            "subscription-catalog/prices", request);
        await EnsureSuccessAsync(response);
    }

    public async Task CreateTaxRuleAsync(CatalogCreateTaxRuleRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PostAsJsonAsync(
            "subscription-catalog/tax-rules", request);
        await EnsureSuccessAsync(response);
    }

    public async Task UpdateTaxRuleAsync(
        Guid id, CatalogUpdateTaxRuleRequest request)
    {
        var client = await GetClientAsync();
        using var response = await client.PutAsJsonAsync(
            $"subscription-catalog/tax-rules/{id}", request);
        await EnsureSuccessAsync(response);
    }
}
