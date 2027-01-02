using System.Net;
using System.Text.Json;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CSM.Infrastructure;

public static class ServiceHealth
{
    public const string ProbeClient = "CSM.HealthProbe";
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    public static void AddChecks(IServiceCollection services, Uri? apiBaseUri = null)
    {
        var checks = services.AddHealthChecks()
            .AddCheck<DatabaseReadinessCheck>("database", timeout: CheckTimeout);

        if (apiBaseUri is null)
            return;

        services.AddHttpClient(ProbeClient)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            });
        checks.AddTypeActivatedCheck<ApiReadinessCheck>("api",
            failureStatus: HealthStatus.Unhealthy, tags: Array.Empty<string>(),
            timeout: CheckTimeout, args: new object[] { new Uri(apiBaseUri, "../health/ready") });
    }

    // Register before redirection, authentication and status-code pages. Only
    // GET/HEAD health probes take this branch; other routes remain unchanged.
    public static void UseServiceHealth(this IApplicationBuilder app, bool includeApi)
    {
        app.UseWhen(context => HttpMethods.IsGet(context.Request.Method) ||
                               HttpMethods.IsHead(context.Request.Method), branch =>
        {
            branch.UseHealthChecks("/health/live", Options(live: true, includeApi));
            branch.UseHealthChecks("/health/ready", Options(live: false, includeApi));
            branch.UseHealthChecks("/health", Options(live: false, includeApi));
        });
    }

    public static HealthCheckOptions Options(bool live, bool includeApi)
    {
        return new HealthCheckOptions
        {
            Predicate = registration => !live &&
                (registration.Name == "database" || (includeApi && registration.Name == "api")),
            AllowCachingResponses = false,
            ResultStatusCodes = new Dictionary<HealthStatus, int>
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
            },
            ResponseWriter = async (context, report) =>
            {
                var result = new Dictionary<string, string>
                {
                    ["status"] = report.Status == HealthStatus.Healthy ? "healthy" : "unhealthy"
                };
                if (!live)
                {
                    result["database"] = Healthy(report, "database") ? "connected" : "unavailable";
                    if (includeApi)
                        result["api"] = Healthy(report, "api") ? "reachable" : "unavailable";
                }
                // Do not expose exception messages, endpoint addresses or check data.
                await context.Response.WriteAsJsonAsync(result, context.RequestAborted);
            }
        };
    }

    private static bool Healthy(HealthReport report, string name) =>
        report.Entries.TryGetValue(name, out var entry) && entry.Status == HealthStatus.Healthy;
}

public sealed class DatabaseReadinessCheck(ApplicationDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}

public sealed class ApiReadinessCheck(IHttpMessageHandlerFactory handlers, Uri readinessUri) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Bypass the Web's circuit-specific IHttpClientFactory wrapper.
            using var client = new HttpClient(handlers.CreateHandler(ServiceHealth.ProbeClient), false)
            {
                Timeout = ServiceHealth.CheckTimeout
            };
            using var response = await client.GetAsync(readinessUri,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentType?.MediaType != "application/json")
                return HealthCheckResult.Unhealthy();

            // Bound the response body and require the actual readiness contract.
            var bytes = new byte[4097];
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length,
                false, cancellationToken);
            if (count == bytes.Length)
                return HealthCheckResult.Unhealthy();
            using var json = JsonDocument.Parse(bytes.AsMemory(0, count));
            var root = json.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("status", out var status) &&
                status.ValueKind == JsonValueKind.String && status.GetString() == "healthy" &&
                root.TryGetProperty("database", out var database) &&
                database.ValueKind == JsonValueKind.String && database.GetString() == "connected"
                ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
