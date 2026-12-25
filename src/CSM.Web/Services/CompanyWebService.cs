using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record ProvisionCustomerApiRequest(
    string Code, string Name, string? LegalName,
    string? TaxIdentificationNumber, string? RegistrationNumber,
    string? PhoneNumber, string? Email, string? Address,
    string? City, string? Country, string BaseCurrencyCode,
    string AdministratorEmail, string AdministratorFirstName,
    string AdministratorLastName, string AdministratorPhoneNumber,
    string TemporaryPassword);

public sealed record ProvisionedAdministratorApiResponse(
    Guid Id, Guid? CompanyId, Guid? EmployeeId, string Email,
    string FirstName, string LastName, string FullName,
    string PhoneNumber, string JobTitle, bool IsActive,
    bool MustChangePassword, Guid? DefaultSiteId,
    DateTime? LastLoginAtUtc, IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<Guid> SiteAccesses,
    IReadOnlyCollection<string> SiteNames, DateTime CreatedAtUtc);

public sealed record ProvisionCustomerApiResponse(
    CompanyApiResponse Company,
    ProvisionedAdministratorApiResponse Administrator);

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

public sealed record UpdateCompanyApiRequest(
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

public sealed record CompanyLookupApiResponse(
    Guid Id,
    string Name);

public sealed class CompanyWebService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public CompanyWebService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<CompanyApiResponse> CreateCompanyAsync(
        CreateCompanyApiRequest request)
    {
        var token = await _authService.GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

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

    public async Task<ProvisionCustomerApiResponse> ProvisionCustomerAsync(
        ProvisionCustomerApiRequest request)
    {
        var token = await _authService.GetTokenAsync();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.PostAsJsonAsync(
            "companies/provision", request);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"Customer provisioning failed ({(int)response.StatusCode}): {error}");
        }

        return await response.Content.ReadFromJsonAsync<ProvisionCustomerApiResponse>()
            ?? throw new InvalidOperationException(
                "The API returned an empty provisioning response.");
    }

    public async Task<CompanyApiResponse> GetCompanyByIdAsync(Guid companyId)
    {
        var token = await _authService.GetTokenAsync();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.GetAsync($"companies/{companyId}");
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"Company details failed ({(int)response.StatusCode}): {error}");
        }

        return await response.Content.ReadFromJsonAsync<CompanyApiResponse>()
            ?? throw new InvalidOperationException(
                "The API returned an empty company response.");
    }

    public async Task<CompanyApiResponse> UpdateCompanyAsync(
        Guid companyId,
        UpdateCompanyApiRequest request)
    {
        var token = await _authService.GetTokenAsync();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.PutAsJsonAsync(
            $"companies/{companyId}", request);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"Company update failed ({(int)response.StatusCode}): {error}");
        }

        return await response.Content.ReadFromJsonAsync<CompanyApiResponse>()
            ?? throw new InvalidOperationException(
                "The API returned an empty company response.");
    }

    public async Task<IReadOnlyList<CompanyApiResponse>> GetAllCompaniesAsync()
    {
        var token = await _authService.GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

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

    public Task DeactivateCompanyAsync(Guid companyId) =>
        SetCompanyActiveStatusAsync(companyId, false);

    public Task ActivateCompanyAsync(Guid companyId) =>
        SetCompanyActiveStatusAsync(companyId, true);

    private async Task SetCompanyActiveStatusAsync(
        Guid companyId,
        bool isActive)
    {
        var token = await _authService.GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        var action = isActive ? "activate" : "deactivate";

        using var response = await client.PutAsync(
            $"companies/{companyId}/{action}",
            content: null);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();

            throw new HttpRequestException(
                $"Company {action} failed ({(int)response.StatusCode}): {error}");
        }
    }

    public async Task<IReadOnlyList<CompanyLookupApiResponse>> GetCompaniesAsync()
    {
        var token = await _authService.GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Your session has expired. Please sign in again.");

        var client = _factory.CreateClient("CSM.Api");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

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
