using System.Net.Http.Headers;
using System.Net.Http.Json;
using CSM.Web.Models.HRM;

namespace CSM.Web.Services;

public sealed class TimesheetService : ITimesheetService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public TimesheetService(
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

    public async Task<IReadOnlyCollection<TimesheetResponse>>
        GetAllAsync(
            Guid? employeeId = null,
            DateOnly? fromDate = null,
            DateOnly? toDate = null)
    {
        var client = await ClientAsync();

        var query = new List<string>();

        if (employeeId.HasValue)
        {
            query.Add($"employeeId={employeeId.Value}");
        }

        if (fromDate.HasValue)
        {
            query.Add($"fromDate={fromDate.Value:yyyy-MM-dd}");
        }

        if (toDate.HasValue)
        {
            query.Add($"toDate={toDate.Value:yyyy-MM-dd}");
        }

        var url = "Timesheets";

        if (query.Count > 0)
        {
            url += "?" + string.Join("&", query);
        }

        return await client.GetFromJsonAsync<
            List<TimesheetResponse>>(url) ?? [];
    }

    public async Task<TimesheetResponse?> GetByIdAsync(
        Guid timesheetId)
    {
        var client = await ClientAsync();

        return await client.GetFromJsonAsync<TimesheetResponse>(
            $"Timesheets/{timesheetId}");
    }

    public async Task<TimesheetResponse> CreateAsync(
        CreateTimesheetRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PostAsJsonAsync(
            "Timesheets",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Timesheet creation failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<TimesheetResponse>()
            ?? throw new Exception(
                "Failed to read timesheet response.");
    }

    public async Task<TimesheetResponse> SubmitAsync(
        Guid timesheetId,
        SubmitTimesheetRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PutAsJsonAsync(
            $"Timesheets/{timesheetId}/submit",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Timesheet submission failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<TimesheetResponse>()
            ?? throw new Exception(
                "Failed to read submitted timesheet response.");
    }

    public async Task<TimesheetResponse> ReviewAsync(
        Guid timesheetId,
        ReviewTimesheetRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PutAsJsonAsync(
            $"Timesheets/{timesheetId}/review",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Timesheet review failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<TimesheetResponse>()
            ?? throw new Exception(
                "Failed to read reviewed timesheet response.");
    }

    public async Task<TimesheetResponse> CancelAsync(
        Guid timesheetId,
        CancelTimesheetRequest request)
    {
        var client = await ClientAsync();

        var response = await client.PutAsJsonAsync(
            $"Timesheets/{timesheetId}/cancel",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var error =
                await response.Content.ReadAsStringAsync();

            throw new Exception(
                $"Timesheet cancellation failed. " +
                $"HTTP {(int)response.StatusCode} " +
                $"{response.StatusCode}: {error}");
        }

        return await response.Content
            .ReadFromJsonAsync<TimesheetResponse>()
            ?? throw new Exception(
                "Failed to read cancelled timesheet response.");
    }
}