using System.Net.Http.Json;
using CSM.Web.Models.Projects.WorkTaskResourceAssignments;

namespace CSM.Web.Services;

public sealed class WorkTaskResourceAssignmentService
    : IWorkTaskResourceAssignmentService
{
    private readonly IHttpClientFactory _factory;
    private readonly IAuthService _auth;

    public WorkTaskResourceAssignmentService(
        IHttpClientFactory factory,
        IAuthService auth)
    {
        _factory = factory;
        _auth = auth;
    }

    private async Task<HttpClient> GetClientAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _auth.ApplyAuthenticationAsync(client);
        return client;
    }

    public async Task<List<WorkTaskResourceAssignmentResponse>> GetByTaskAsync(
        Guid workTaskId)
    {
        var client = await GetClientAsync();

        return await client.GetFromJsonAsync<List<WorkTaskResourceAssignmentResponse>>(
            $"work-task-resource-assignments/task/{workTaskId}") ?? [];
    }

    public async Task<Guid> CreateAsync(
        CreateWorkTaskResourceAssignmentRequest request)
    {
        var client = await GetClientAsync();

        var response = await client.PostAsJsonAsync(
            "work-task-resource-assignments",
            request);

        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Assignment creation failed: {body}");

        var result = System.Text.Json.JsonSerializer.Deserialize<WorkTaskResourceAssignmentResponse>(
            body,
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

        return result?.Id
            ?? throw new Exception("Assignment response did not contain an ID.");
    }

    public async Task UpdateAsync(
        Guid id,
        UpdateWorkTaskResourceAssignmentRequest request)
    {
        var client = await GetClientAsync();

        var response = await client.PutAsJsonAsync(
            $"work-task-resource-assignments/{id}",
            request);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new Exception($"Assignment update failed: {body}");
        }
    }

    public async Task DeleteAsync(Guid id)
    {
        var client = await GetClientAsync();

        var response = await client.DeleteAsync(
            $"work-task-resource-assignments/{id}");

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new Exception($"Assignment deletion failed: {body}");
        }
    }
}
