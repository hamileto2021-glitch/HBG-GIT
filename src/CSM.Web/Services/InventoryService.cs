using System.Net.Http.Json;
using CSM.Web.Models.Procurement;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CSM.Web.Services;

public sealed class InventoryService : IInventoryService
{
    private readonly IHttpClientFactory _factory;
    private readonly IAuthService _authService;
    private readonly UiNotificationService _notifications;

    public InventoryService(
        IHttpClientFactory factory,
        IAuthService authService,
        UiNotificationService notifications)
    {
        _factory = factory;
        _authService = authService;
        _notifications = notifications;
    }

    private async Task<CSM.Web.Models.PagedResponse<T>> GetPagedAsync<T>(
        string url)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<CSM.Web.Models.PagedResponse<T>>()
            ?? new CSM.Web.Models.PagedResponse<T>(
                Array.Empty<T>(), 1, 20, 0, 0, false, false);
    }

    public Task<CSM.Web.Models.PagedResponse<StockBalanceResponse>> GetPagedStockBalancesAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockBalanceResponse>(
            $"StockBalances/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public Task<CSM.Web.Models.PagedResponse<StockMovementResponse>> GetPagedStockMovementsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockMovementResponse>(
            $"StockMovements/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public Task<CSM.Web.Models.PagedResponse<StockTransferResponse>> GetPagedStockTransfersAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockTransferResponse>(
            $"StockTransfers/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public Task<CSM.Web.Models.PagedResponse<StockAdjustmentResponse>> GetPagedStockAdjustmentsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockAdjustmentResponse>(
            $"StockAdjustments/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public Task<CSM.Web.Models.PagedResponse<StockIssueResponse>> GetPagedStockIssuesAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockIssueResponse>(
            $"StockIssues/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public Task<CSM.Web.Models.PagedResponse<StockReturnResponse>> GetPagedStockReturnsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false) =>
        GetPagedAsync<StockReturnResponse>(
            $"StockReturns/paged?constructionSiteId={constructionSiteId}&pageNumber={pageNumber}&pageSize={pageSize}&companyOnly={companyOnly}");

    public async Task<List<CSM.Web.Models.Procurement.StockBalanceResponse>>
        GetStockBalancesAsync(
            Guid? constructionSiteId = null,
            Guid? materialId = null)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);
        var url = "StockBalances";

        var query = new List<string>();

        if (constructionSiteId.HasValue)
            query.Add($"constructionSiteId={constructionSiteId}");

        if (materialId.HasValue)
            query.Add($"materialId={materialId}");

        if (query.Count > 0)
            url += "?" + string.Join("&", query);

        var response = await http.GetAsync(url);

        var json = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"STATUS: {response.StatusCode}");
        Console.WriteLine(json);

        response.EnsureSuccessStatusCode();

        return System.Text.Json.JsonSerializer.Deserialize<
            List<CSM.Web.Models.Procurement.StockBalanceResponse>>(
                json,
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? [];
    }

    public async Task<StockBalanceResponse?> GetStockBalanceAsync(
        Guid constructionSiteId,
        Guid materialId)
    {
        var balances = await GetStockBalancesAsync(
            constructionSiteId,
            materialId);

        return balances.FirstOrDefault();
    }

    public async Task<List<StockMovementResponse>> GetStockMovementsAsync(
        Guid? constructionSiteId = null,
        Guid? materialId = null)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        var url = "StockMovements";

        var query = new List<string>();

        if (constructionSiteId.HasValue)
            query.Add($"constructionSiteId={constructionSiteId}");

        if (materialId.HasValue)
            query.Add($"materialId={materialId}");

        if (query.Count > 0)
            url += "?" + string.Join("&", query);

        var response = await http.GetAsync(url);

        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();

        return JsonSerializer.Deserialize<List<StockMovementResponse>>(
            json,
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString
            }) ?? [];
    }

    public async Task<StockMovementResponse?> GetStockMovementAsync(Guid id)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<StockMovementResponse>(
            $"StockMovements/{id}",
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString
            });
    }

    public async Task<List<StockBalanceResponse>> GetStockBySiteAsync(Guid siteId)
    {
        return await GetStockBalancesAsync(constructionSiteId: siteId);
    }

    public async Task<bool> CreateStockTransferAsync(StockTransferCreateRequest request)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        var response = await http.PostAsJsonAsync("StockTransfers", request);

        var body = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"STATUS: {response.StatusCode}");
        Console.WriteLine(body);

        return response.IsSuccessStatusCode;
    }

    public async Task<List<StockTransferResponse>> GetStockTransfersAsync()
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<List<StockTransferResponse>>(
            "StockTransfers") ?? [];
    }

    public async Task<bool> CreateStockAdjustmentAsync(
        StockAdjustmentCreateRequest request)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        var response = await http.PostAsJsonAsync(
            "StockAdjustments",
            request);

        var body = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"STATUS: {response.StatusCode}");
        Console.WriteLine(body);

        return response.IsSuccessStatusCode;
    }

    public async Task<List<StockAdjustmentResponse>> GetStockAdjustmentsAsync()
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<List<StockAdjustmentResponse>>(
            "StockAdjustments") ?? [];
    }

    public async Task<List<StockIssueResponse>> GetStockIssuesAsync()
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<List<StockIssueResponse>>(
            "StockIssues") ?? [];
    }

    public async Task<bool> CreateStockIssueAsync(
        CreateStockIssueRequest request)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        var response = await http.PostAsJsonAsync(
            "StockIssues",
            request);

        var body = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"STATUS: {response.StatusCode}");
        Console.WriteLine(body);

        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CreateDailyMaterialUsageAsync(
        CreateDailyMaterialUsageRequest request)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        Console.WriteLine($"DMU REQUEST: {System.Text.Json.JsonSerializer.Serialize(request)}");

        var response = await http.PostAsJsonAsync(
            "DailyMaterialUsages",
            request);

        var body = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"STATUS: {response.StatusCode}");
        Console.WriteLine(body);

        return response.IsSuccessStatusCode;
    }
    public async Task<List<DailyMaterialUsageResponse>> GetDailyMaterialUsageAsync()
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<List<DailyMaterialUsageResponse>>(
            "DailyMaterialUsages") ?? [];
    }

    public async Task<List<StockReturnResponse>> GetStockReturnsAsync()
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        return await http.GetFromJsonAsync<List<StockReturnResponse>>(
            "StockReturns") ?? [];
    }

    public async Task<bool> CreateStockReturnAsync(
        CreateStockReturnRequest request)
    {
        var http = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(http);

        var response = await http.PostAsJsonAsync(
            "StockReturns",
            request);

        var body = await response.Content.ReadAsStringAsync();

        Console.WriteLine(
            $"Stock Return API STATUS: {(int)response.StatusCode} {response.StatusCode}");

        Console.WriteLine(
            $"Stock Return API RESPONSE: {body}");

        if (!response.IsSuccessStatusCode)
        {
            var message = $"Stock return failed: {(int)response.StatusCode} {response.StatusCode}.";

            try
            {
                using var document = JsonDocument.Parse(body);

                if (document.RootElement.TryGetProperty("message", out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    message = value.GetString()!;
                }
            }
            catch (JsonException)
            {
                if (!string.IsNullOrWhiteSpace(body) && body.Length <= 1000)
                    message = body;
            }

            _notifications.Show(message, UiNotificationType.Error);
        }

        return response.IsSuccessStatusCode;
    }
}