using CSM.Application.Subscriptions;

namespace CSM.Api.Middleware;

public sealed class SubscriptionAccessMiddleware
{
    private readonly RequestDelegate _next;

    public SubscriptionAccessMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ISubscriptionAccessEvaluator evaluator)
    {
        if (!context.Request.Path.StartsWithSegments("/api") ||
            context.User.Identity?.IsAuthenticated != true ||
            context.User.IsInRole("SuperAdmin"))
        {
            await _next(context);
            return;
        }

        var path = context.Request.Path;

        var subscriptionAccessRoutes =
            path.StartsWithSegments("/api/subscriptions") ||
            path.StartsWithSegments("/api/subscription-plans") ||
            path.StartsWithSegments("/api/subscription-payments") ||
            path.StartsWithSegments("/api/subscription-invoices") ||
            path.StartsWithSegments("/api/billing") ||
            path.StartsWithSegments("/api/auth/refresh") ||
            path.StartsWithSegments("/api/auth/logout") ||
            path.StartsWithSegments("/api/auth/forgot-password") ||
            path.StartsWithSegments("/api/auth/reset-password") ||
            path.StartsWithSegments("/api/auth/change-password") ||
            path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase);

        if (subscriptionAccessRoutes)
        {
            await _next(context);
            return;
        }

        var companyIdValue = context.User.FindFirst("company_id")?.Value;

        if (!Guid.TryParse(companyIdValue, out var companyId) ||
            companyId == Guid.Empty)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                message = "A valid company identity is required.",
                code = "COMPANY_ID_REQUIRED"
            });
            return;
        }

        var decision = await evaluator.EvaluateAsync(
            companyId,
            cancellationToken: context.RequestAborted);

        if (!decision.HasFullAccess)
        {
            context.Response.StatusCode = StatusCodes.Status402PaymentRequired;
            await context.Response.WriteAsJsonAsync(new
            {
                message = "An active subscription is required to access this resource.",
                code = decision.ReasonCode,
                subscriptionId = decision.CompanySubscriptionId,
                planCode = decision.PlanCode,
                accessUntilUtc = decision.AccessUntilUtc
            });
            return;
        }

        await _next(context);
    }
}
