using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CSM.Web.Services;

public sealed record CreateCompanyApiRequest(
    string Code,
    string Name,
    string? LegalName,
    string? TaxIdentificationNumber,
    string? RegistrationNumber,
    string? PhoneNumber,
    string? Email,
    string? Address,
    string? City,
    string? Country,
    string BaseCurrencyCode);

public sealed record CompanyApiResponse(
    Guid Id,
    string Code,
    string Name,
    string? LegalName,
    string? TaxIdentificationNumber,
    string? RegistrationNumber,
    string? PhoneNumber,
    string? Email,
    string? Address,
    string? City,
    string? Country,
    string BaseCurrencyCode,
    bool IsActive,
    DateTime CreatedAtUtc);

public sealed record CompanyLookupApiResponse(
    Guid Id,
    string Name);

public sealed class CompanyWebService
{
    private readonly IHttpClientFactory _factory;
    private readonly ProtectedSessionStorage _storage;

    public CompanyWebService(
        IHttpClientFactory factory,
        ProtectedSessionStorage storage)
    {
        _factory = factory;
        _storage = storage;
    }

    public async Task<CompanyApiResponse> CreateCompanyAsync(
        CreateCompanyApiRequest request)
    {
        var token = await _storage.GetAsync<string>("jwt");

        if (!token.Success || string.IsNullOrWhiteSpace(token.Value))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Value);

        var response = await client.PostAsJsonAsync("companies", request);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();

            throw new HttpRequestException(
                $"Company creation failed ({(int)response.StatusCode}): {error}");
        }

        var company =
            await response.Content.ReadFromJsonAsync<CompanyApiResponse>();

        return company ?? throw new InvalidOperationException(
            "The API created the company but returned an empty response.");
    }

    public async Task<IReadOnlyList<CompanyApiResponse>> GetAllCompaniesAsync()
    {
        var token = await _storage.GetAsync<string>("jwt");

        if (!token.Success || string.IsNullOrWhiteSpace(token.Value))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Value);

        var response = await client.GetAsync("companies");

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"Company list failed ({(int)response.StatusCode}): {error}");
        }

        return await response.Content.ReadFromJsonAsync<List<CompanyApiResponse>>()
            ?? [];
    }

    public async Task<IReadOnlyList<CompanyLookupApiResponse>> GetCompaniesAsync()
    {
        var token = await _storage.GetAsync<string>("jwt");

        if (!token.Success || string.IsNullOrWhiteSpace(token.Value))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Value);

        using var response = await client.GetAsync("companies/lookup");

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();

            throw new HttpRequestException(
                $"Company lookup failed. URL: {response.RequestMessage?.RequestUri}. " +
                $"Status: {(int)response.StatusCode} ({response.StatusCode}). " +
                $"Response: {error}");
        }

        return await response.Content.ReadFromJsonAsync<List<CompanyLookupApiResponse>>()
            ?? [];
    }
}
