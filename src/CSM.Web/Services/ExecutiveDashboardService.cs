using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using CSM.Web.Models.Dashboard;

namespace CSM.Web.Services;

public class ExecutiveDashboardService : IExecutiveDashboardService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;
    private readonly ILogger<ExecutiveDashboardService> _logger;

    public ExecutiveDashboardService(
        IHttpClientFactory factory,
        AuthService authService,
        ILogger<ExecutiveDashboardService> logger)
    {
        _factory = factory;
        _authService = authService;
        _logger = logger;
    }

    public async Task<ExecutiveDashboard?> GetDashboardAsync()
    {
        var token = await _authService.GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            return null;

        var client = _factory.CreateClient("CSM.Api");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.GetAsync("dashboard/executive");

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();

            _logger.LogError(
                "Executive dashboard API returned HTTP {StatusCode}. Response: {ResponseBody}",
                (int)response.StatusCode,
                errorBody);

            response.EnsureSuccessStatusCode();
        }

        return await response.Content.ReadFromJsonAsync<ExecutiveDashboard>();
    }
}
