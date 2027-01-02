using CSM.Api.Middleware;
using CSM.Application.Common.Exceptions;
using CSM.Application.Subscriptions;
using CSM.Infrastructure;
using CSM.Infrastructure.Persistence;
using System.Text.Json.Serialization;
using CSM.Application.Finance.Invoices;
using CSM.Application.Finance.Payments;
using CSM.Infrastructure.Services;
using CSM.Api.Controllers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var trustedProxyOptions = TrustedReverseProxy.CreateOptions(builder.Configuration);

if (!builder.Environment.IsDevelopment())
{
    ProductionConfigurationValidator.ValidateApi(builder.Configuration);
}


builder.Services
    .AddDataProtection()
    .PersistKeysToDbContext<ApplicationDbContext>()
    .Configure(builder.Configuration, builder.Environment.IsDevelopment(),
        isApi: true);

// Infrastructure
builder.Services.AddInfrastructure(builder.Configuration,
    requireVerifiedTls: !builder.Environment.IsDevelopment());
builder.Services.AddScoped<NotificationHelper>();
builder.Services.AddScoped<EquipmentFuelLogService>();
builder.Services.AddScoped<EquipmentRentalCostService>();
builder.Services.AddScoped<EquipmentHourLogService>();
builder.Services.AddScoped<EquipmentUtilizationService>();
builder.Services.AddScoped<ComplianceDashboardService>();
builder.Services.AddScoped<ComplianceViolationService>();
builder.Services.AddScoped<ComplianceAlertService>();
builder.Services.AddScoped<ComplianceReportService>();
builder.Services.AddScoped<IInvoicePdfService, InvoicePdfService>();
builder.Services.AddScoped<
    IPaymentReceiptPdfService,
    PaymentReceiptPdfService>();

builder.Services.AddHostedService<CSM.Api.BackgroundServices.MissedCheckInNotifier>();

// Controllers
builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(
            new JsonStringEnumConverter());
    });




// Built-in OpenAPI (.NET 10)
builder.Services.AddOpenApi();

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

var invalidOrigins = allowedOrigins
    .Where(origin =>
        !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttps &&
         !(builder.Environment.IsDevelopment() &&
           uri.Scheme == Uri.UriSchemeHttp)) ||
        uri.AbsolutePath != "/" ||
        !string.IsNullOrEmpty(uri.Query) ||
        !string.IsNullOrEmpty(uri.Fragment) ||
        !string.IsNullOrEmpty(uri.UserInfo))
    .ToArray();

if (invalidOrigins.Length > 0)
{
    throw new InvalidOperationException(
        "Cors:AllowedOrigins must contain exact HTTPS origins (HTTP is allowed only in Development).");
}

var allowedHosts =
    builder.Configuration["AllowedHosts"];
if (!builder.Environment.IsDevelopment() &&
    (string.IsNullOrWhiteSpace(allowedHosts) ||
     allowedHosts.Split(';', StringSplitOptions.TrimEntries)
         .Any(host => host.Length == 0 || host.Contains('*') ||
                      host.Contains(','))))
{
    throw new InvalidOperationException(
        "Configure AllowedHosts with the deployed API hostname(s).");
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("BrowserClients", policy =>
    {
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});


builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.OnRejected = async (context, cancellationToken) =>
    {
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Too many requests. Please try again later." },
            cancellationToken);
    };

    options.AddPolicy("google-ticket", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("refresh", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("forgot-password", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("reset-password", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

});

ServiceHealth.AddChecks(builder.Services);

var app = builder.Build();

app.UseTrustedReverseProxy(trustedProxyOptions);

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseServiceHealth(includeApi: false);

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (ManagementException ex)
    {
        app.Logger.LogWarning(
            "Request rejected ({ErrorType}): {Message}",
            ex.ErrorType,
            ex.Message);

        if (context.Response.HasStarted)
        {
            throw;
        }

        context.Response.Clear();
        context.Response.StatusCode = ex.ErrorType switch
        {
            ManagementErrorType.Validation => StatusCodes.Status400BadRequest,
            ManagementErrorType.NotFound => StatusCodes.Status404NotFound,
            ManagementErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ManagementErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };
        context.Response.ContentType = "application/json";

        await context.Response.WriteAsJsonAsync(
            new { message = ex.Message });
    }
    catch (Exception ex)
    {
        app.Logger.LogError(
            ex,
            "An unhandled exception occurred while processing the request.");

        if (context.Response.HasStarted)
        {
            throw;
        }

        context.Response.Clear();
        context.Response.StatusCode =
            StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";

        await context.Response.WriteAsJsonAsync(
            new
            {
                message = "An unexpected server error occurred."
            });
    }
});

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";

    await next();
});

// OpenAPI endpoint
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!app.Environment.IsDevelopment() &&
    builder.Configuration.GetValue<bool>(
        "HttpsRedirection:Enabled", true))
{
    app.UseHttpsRedirection();
}

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments(
            "/uploads/daily-progress") ||
        context.Request.Path.StartsWithSegments(
            "/uploads/documents"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await next();
});

app.UseRouting();
app.UseStaticFiles();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        context.Response.Headers["Pragma"] = "no-cache";
        context.Response.Headers["Expires"] = "0";
    }

    await next();
});

app.UseCors("BrowserClients");
app.UseRateLimiter();

app.UseAuthentication();
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (UnauthorizedAccessException)
    {
        app.Logger.LogWarning(
            "A project-data access check denied an authenticated request.");
        if (context.Response.HasStarted)
            throw;

        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            message = "You are not authorized to access this resource."
        });
    }
});
app.Use(async (context, next) =>
{
    var mustChangePassword = string.Equals(
        context.User.FindFirst("must_change_password")?.Value,
        "true",
        StringComparison.OrdinalIgnoreCase);

    var endpointAllowsPasswordChange =
        context.GetEndpoint()?.Metadata
            .GetMetadata<MustChangePasswordAllowedAttribute>() is not null;

    if (context.User.Identity?.IsAuthenticated == true &&
        mustChangePassword &&
        !endpointAllowsPasswordChange)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            message = "Change your password before using this resource."
        });
        return;
    }

    await next();
});


app.UseAuthorization();

app.MapControllers();

var databaseStartup = DatabaseStartupPolicy.Resolve(
    app.Configuration, app.Environment.IsDevelopment());

if (!await databaseStartup.ExecuteAsync(
    async cancellationToken =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    },
    async cancellationToken =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider
            .GetRequiredService<ApplicationDbContext>();
        await DatabaseStartupPolicy.VerifySchemaAsync(dbContext, cancellationToken);
    },
    cancellationToken => DatabaseInitializer.InitializeAsync(
        app.Services, cancellationToken),
    app.Lifetime.ApplicationStopping))
{
    app.Logger.LogInformation("Database maintenance completed; API will not listen.");
    await app.DisposeAsync();
    return;
}

app.Run();