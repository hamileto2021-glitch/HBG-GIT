using System.Net;
using System.Text;
using System.Text.Json;
using CSM.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace CSM.Infrastructure.Tests;

public sealed class ServiceHealthTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void RegistersOnlyRequiredDependencies(bool web, int count)
    {
        var services = new ServiceCollection().AddLogging();
        ServiceHealth.AddChecks(services, web ? new Uri("https://api.example.test/api/") : null);
        using var provider = services.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations;
        Assert.Equal(count, registrations.Count);
        Assert.All(registrations, x => Assert.Equal(TimeSpan.FromSeconds(5), x.Timeout));
        Assert.Contains(registrations, x => x.Name == "database");
        Assert.Equal(web, registrations.Any(x => x.Name == "api"));
    }

    [Theory]
    [InlineData("/health/live", false, false, false, 200, 0, 0)]
    [InlineData("/health/live", true, false, false, 200, 0, 0)]
    [InlineData("/health/ready", false, true, false, 200, 1, 0)]
    [InlineData("/health/ready", false, false, true, 503, 1, 0)]
    [InlineData("/health", false, true, false, 200, 1, 0)]
    [InlineData("/health", false, false, true, 503, 1, 0)]
    [InlineData("/health/ready", true, true, true, 200, 1, 1)]
    [InlineData("/health/ready", true, true, false, 503, 1, 1)]
    [InlineData("/health/ready", true, false, true, 503, 1, 1)]
    [InlineData("/health", true, true, false, 503, 1, 1)]
    public async Task ProbePipelineUsesCorrectChecks(string path, bool web, bool database,
        bool api, int expectedCode, int databaseCalls, int apiCalls)
    {
        var dbCount = 0;
        var apiCount = 0;
        var services = new ServiceCollection().AddLogging();
        services.AddHealthChecks()
            .AddCheck("database", () =>
            {
                Interlocked.Increment(ref dbCount);
                return database ? HealthCheckResult.Healthy() :
                    HealthCheckResult.Unhealthy("Sensitive database connection information");
            })
            .AddCheck("api", () =>
            {
                Interlocked.Increment(ref apiCount);
                return api ? HealthCheckResult.Healthy() :
                    HealthCheckResult.Degraded("Sensitive API endpoint information");
            });
        using var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseServiceHealth(web);
        app.Run(context => { context.Response.StatusCode = 418; return Task.CompletedTask; });
        using var scope = provider.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = "GET";
        context.Request.Path = path;
        using var body = new MemoryStream();
        context.Response.Body = body;
        await app.Build()(context);
        Assert.Equal(expectedCode, context.Response.StatusCode);
        Assert.Equal(databaseCalls, dbCount);
        Assert.Equal(apiCalls, apiCount);
        Assert.Contains("no-store", context.Response.Headers.CacheControl.ToString());
        var content = Encoding.UTF8.GetString(body.ToArray());
        Assert.DoesNotContain("Sensitive", content);
        using var json = JsonDocument.Parse(content);
        var root = json.RootElement;
        Assert.Equal(expectedCode == 200 ? "healthy" : "unhealthy", root.GetProperty("status").GetString());
        if (path == "/health/live")
        {
            Assert.False(root.TryGetProperty("database", out _));
            Assert.False(root.TryGetProperty("api", out _));
        }
        else
        {
            Assert.Equal(database ? "connected" : "unavailable", root.GetProperty("database").GetString());
            if (web)
                Assert.Equal(api ? "reachable" : "unavailable", root.GetProperty("api").GetString());
            else
                Assert.False(root.TryGetProperty("api", out _));
        }
    }

    [Theory]
    [InlineData("POST", "/health/ready")]
    [InlineData("GET", "/health/ready/extra")]
    [InlineData("GET", "/api/example")]
    public async Task OtherRequestsContinueThroughPipeline(string method, string path)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddHealthChecks();
        using var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseServiceHealth(false);
        app.Run(context => { context.Response.StatusCode = 418; return Task.CompletedTask; });
        using var scope = provider.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = method;
        context.Request.Path = path;
        await app.Build()(context);
        Assert.Equal(418, context.Response.StatusCode);
    }

    [Theory]
    [InlineData(200, "application/json", "{\"status\":\"healthy\",\"database\":\"connected\"}", true)]
    [InlineData(503, "application/json", "{\"status\":\"healthy\",\"database\":\"connected\"}", false)]
    [InlineData(302, "application/json", "{\"status\":\"healthy\",\"database\":\"connected\"}", false)]
    [InlineData(200, "text/html", "<html>OK</html>", false)]
    [InlineData(200, "application/json", "{\"status\":\"healthy\"}", false)]
    [InlineData(200, "application/json", "{\"status\":\"unhealthy\",\"database\":\"unavailable\"}", false)]
    [InlineData(200, "application/json", "not-json", false)]
    [InlineData(200, "application/json", "[]", false)]
    public async Task ApiProbeRequiresSuccessfulReadinessContract(int code, string mediaType,
        string body, bool healthy)
    {
        var uri = new Uri("https://api.example.test/health/ready");
        Uri? observedUri = null;
        HttpMethod? observedMethod = null;
        string? observedAuthorization = null;
        using var handler = new StubHandler((request, _) =>
        {
            observedUri = request.RequestUri;
            observedMethod = request.Method;
            observedAuthorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            });
        });
        var factory = new StubFactory(handler);
        var check = new ApiReadinessCheck(factory, uri);
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(healthy ? HealthStatus.Healthy : HealthStatus.Unhealthy, result.Status);
        Assert.Equal(ServiceHealth.ProbeClient, factory.Name);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(uri, observedUri);
        Assert.Equal(HttpMethod.Get, observedMethod);
        Assert.Null(observedAuthorization);
    }

    [Fact]
    public async Task ApiProbeRejectsOversizedPayload()
    {
        using var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"status\":\"healthy\",\"database\":\"connected\"}" +
                new string(' ', 4096), Encoding.UTF8, "application/json")
        }));
        var result = await new ApiReadinessCheck(new StubFactory(handler),
            new Uri("https://api.example.test/health/ready")).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task ApiProbeHandlesCancellationWithoutExposingException()
    {
        using var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var result = await new ApiReadinessCheck(new StubFactory(handler),
            new Uri("https://api.example.test/health/ready")).CheckHealthAsync(new HealthCheckContext(), cancellation.Token);
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Null(result.Exception);
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpMessageHandlerFactory
    {
        public string? Name { get; private set; }
        public HttpMessageHandler CreateHandler(string name)
        {
            Name = name;
            return handler;
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return send(request, cancellationToken);
        }
    }
}
