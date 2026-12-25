using System.Security.Claims;
using CSM.Api.Middleware;
using CSM.Application.Subscriptions;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionAccessMiddlewareTests
{
    private static readonly Guid CompanyId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly SubscriptionAccessDecision FullAccess =
        new(SubscriptionAccessMode.FullAccess, Guid.NewGuid(),
            "PROFESSIONAL", null, "SUBSCRIPTION_ACTIVE");

    private static readonly SubscriptionAccessDecision Restricted =
        new(SubscriptionAccessMode.SubscriptionRequired, Guid.NewGuid(),
            "PROFESSIONAL", null, "SUBSCRIPTION_EXPIRED");

    private static DefaultHttpContext CreateContext(
        string path,
        bool authenticated = true,
        string? companyId = null,
        string? role = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;

        var claims = new List<Claim>();

        if (companyId is not null)
            claims.Add(new Claim("company_id", companyId));

        if (role is not null)
            claims.Add(new Claim(ClaimTypes.Role, role));

        context.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                claims,
                authenticated ? "TestAuthentication" : null));

        return context;
    }

    private static async Task<(DefaultHttpContext Context, int NextCalls,
        FakeEvaluator Evaluator)> ExecuteAsync(
        DefaultHttpContext context,
        SubscriptionAccessDecision decision)
    {
        var nextCalls = 0;
        var evaluator = new FakeEvaluator(decision);

        var middleware = new SubscriptionAccessMiddleware(_ =>
        {
            nextCalls++;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, evaluator);

        return (context, nextCalls, evaluator);
    }

    [Fact]
    public async Task InvokeAsync_WhenSuperAdmin_BypassesSubscriptionCheck()
    {
        var context = CreateContext(
            "/api/projects",
            companyId: CompanyId.ToString(),
            role: "SuperAdmin");

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(1, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenUnauthenticated_BypassesSubscriptionCheck()
    {
        var context = CreateContext(
            "/api/projects",
            authenticated: false);

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(1, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenTenantHasFullAccess_ContinuesRequest()
    {
        var context = CreateContext(
            "/api/projects",
            companyId: CompanyId.ToString());

        var result = await ExecuteAsync(context, FullAccess);

        Assert.Equal(1, result.NextCalls);
        Assert.Equal(1, result.Evaluator.CallCount);
        Assert.Equal(CompanyId, result.Evaluator.LastCompanyId);
    }

    [Fact]
    public async Task InvokeAsync_WhenSubscriptionIsExpired_Returns402()
    {
        var context = CreateContext(
            "/api/projects",
            companyId: CompanyId.ToString());

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(StatusCodes.Status402PaymentRequired,
            result.Context.Response.StatusCode);
        Assert.Equal(0, result.NextCalls);
        Assert.Equal(1, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenCompanyIdentityIsMissing_Returns403()
    {
        var context = CreateContext("/api/projects");

        var result = await ExecuteAsync(context, FullAccess);

        Assert.Equal(StatusCodes.Status403Forbidden,
            result.Context.Response.StatusCode);
        Assert.Equal(0, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenCompanyIdentityIsInvalid_Returns403()
    {
        var context = CreateContext(
            "/api/projects",
            companyId: "not-a-guid");

        var result = await ExecuteAsync(context, FullAccess);

        Assert.Equal(StatusCodes.Status403Forbidden,
            result.Context.Response.StatusCode);
        Assert.Equal(0, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    [Theory]
    [InlineData("/api/subscriptions")]
    [InlineData("/api/subscription-plans")]
    [InlineData("/api/subscription-payments")]
    [InlineData("/api/subscription-invoices")]
    [InlineData("/api/billing")]
    [InlineData("/api/auth/refresh")]
    [InlineData("/api/auth/logout")]
    [InlineData("/api/auth/forgot-password")]
    [InlineData("/api/auth/reset-password")]
    [InlineData("/api/auth/change-password")]
    [InlineData("/api/auth/me")]
    public async Task InvokeAsync_WhenSubscriptionRoute_ContinuesWithoutEvaluation(
        string path)
    {
        var context = CreateContext(path);

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(1, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenAuthMeProfileRoute_DoesNotBypassSubscription()
    {
        var context = CreateContext(
            "/api/auth/me/profile",
            companyId: CompanyId.ToString());

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(StatusCodes.Status402PaymentRequired,
            result.Context.Response.StatusCode);
        Assert.Equal(0, result.NextCalls);
        Assert.Equal(1, result.Evaluator.CallCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenPathIsOutsideApi_DoesNotEvaluateSubscription()
    {
        var context = CreateContext(
            "/health",
            companyId: CompanyId.ToString());

        var result = await ExecuteAsync(context, Restricted);

        Assert.Equal(1, result.NextCalls);
        Assert.Equal(0, result.Evaluator.CallCount);
    }

    private sealed class FakeEvaluator : ISubscriptionAccessEvaluator
    {
        private readonly SubscriptionAccessDecision _decision;

        public FakeEvaluator(SubscriptionAccessDecision decision)
        {
            _decision = decision;
        }

        public int CallCount { get; private set; }
        public Guid? LastCompanyId { get; private set; }

        public Task<SubscriptionAccessDecision> EvaluateAsync(
            Guid companyId,
            DateTime? utcNow = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCompanyId = companyId;
            return Task.FromResult(_decision);
        }
    }
}
