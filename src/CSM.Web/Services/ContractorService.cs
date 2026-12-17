using System.Net.Http.Headers;
using System.Net.Http.Json;
using CSM.Web.Models.HRM;

namespace CSM.Web.Services;

public sealed class ContractorService : IContractorService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public ContractorService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient("CSM.Api");

        var token = await _authService.GetTokenAsync();

        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    token);
        }

        return client;
    }

    public async Task<IReadOnlyList<ContractorResponse>>
        GetContractorsAsync(bool? isActive = null)
    {
        var client = await ClientAsync();

        var url = "Contractors";

        if (isActive.HasValue)
        {
            url += $"?isActive={isActive.Value.ToString().ToLowerInvariant()}";
        }

        var response = await client.GetAsync(url);

        var content = await response.Content.ReadAsStringAsync();

        Console.WriteLine(
            $"[Contractors] GET {url} | HTTP {(int)response.StatusCode} " +
            $"| Body: {content}");


        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Contractors API returned {(int)response.StatusCode}: {content}");
        }

        return await response.Content.ReadFromJsonAsync<
            IReadOnlyList<ContractorResponse>>() ?? [];
    }

    public async Task<ContractorResponse> GetContractorAsync(
        Guid contractorId)
    {
        var client = await ClientAsync();

        var response = await client.GetAsync(
            $"Contractors/{contractorId}");

        var content =
            await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Contractor details failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {content}");
        }

        return System.Text.Json.JsonSerializer
            .Deserialize<ContractorResponse>(
                content,
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                })
            ?? throw new Exception(
                "Failed to read contractor details.");
    }

    public async Task<ContractorResponse> CreateContractorAsync(
        CreateContractorRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PostAsJsonAsync(
            "Contractors",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Contractor creation failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<ContractorResponse>()
            ?? throw new Exception(
                "Failed to read contractor response.");
    }

    public async Task<ContractorResponse> UpdateContractorAsync(
        Guid contractorId,
        UpdateContractorRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PutAsJsonAsync(
            $"Contractors/{contractorId}",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Contractor update failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<ContractorResponse>()
            ?? throw new Exception(
                "Failed to read updated contractor response.");
    }
}