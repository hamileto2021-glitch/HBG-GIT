using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using CSM.Web.Services;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class CustomerSubscriptionWebServiceTests
{
    private sealed class FakeHttpClientFactory(HttpClient client)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FakeHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request);
    }

    private sealed class FakeBrowserFile(
        string name,
        string contentType,
        byte[] bytes) : IBrowserFile
    {
        public string Name { get; } = name;
        public DateTimeOffset LastModified { get; } = DateTimeOffset.UtcNow;
        public long Size { get; } = bytes.Length;
        public string ContentType { get; } = contentType;

        public Stream OpenReadStream(
            long maxAllowedSize = 512000,
            CancellationToken cancellationToken = default)
        {
            if (Size > maxAllowedSize)
                throw new IOException("File exceeds the allowed size.");

            return new MemoryStream(bytes, writable: false);
        }
    }

    private static AuthService CreateAuthService(IHttpClientFactory factory)
    {
        var auth = new AuthService(factory, null!);

        typeof(AuthService)
            .GetField("_cachedAccessToken", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(auth, "test-access-token");

        return auth;
    }

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
    {
        return new HttpClient(new FakeHandler(send))
        {
            BaseAddress = new Uri("https://api.test/api/")
        };
    }

    private static void AssertAuthenticatedRequest(
        HttpRequestMessage request,
        HttpMethod method,
        string path)
    {
        Assert.Equal(method, request.Method);
        Assert.Equal(path, request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("test-access-token", request.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task GetMySubscription_SendsAuthenticatedRequestAndDeserializesResponse()
    {
        var client = CreateClient(request =>
        {
            AssertAuthenticatedRequest(
                request, HttpMethod.Get, "/api/subscriptions/me");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "hasSubscription": true,
                      "subscription": {
                        "id": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
                        "planCode": "PROFESSIONAL",
                        "planName": "Professional",
                        "status": "Trialing",
                        "billingCycle": "Monthly",
                        "paymentMethod": null,
                        "currencyCode": "ETB",
                        "priceAmount": 0,
                        "startedAtUtc": "2026-12-27T00:00:00Z",
                        "currentPeriodStartUtc": "2026-12-27T00:00:00Z",
                        "currentPeriodEndUtc": "2027-01-26T00:00:00Z",
                        "trialStartedAtUtc": "2026-12-27T00:00:00Z",
                        "trialEndsAtUtc": "2027-01-26T00:00:00Z",
                        "gracePeriodEndsAtUtc": null,
                        "autoRenew": false,
                        "cancelAtPeriodEnd": false,
                        "cancelledAtUtc": null
                      },
                      "access": {
                        "mode": "FullAccess",
                        "hasFullAccess": true,
                        "accessUntilUtc": "2027-01-26T00:00:00Z",
                        "reasonCode": "ACTIVE_TRIAL"
                      }
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerSubscriptionService(
            factory, CreateAuthService(factory));

        var result = await service.GetMySubscriptionAsync();

        Assert.True(result.HasSubscription);
        Assert.Equal("PROFESSIONAL", result.Subscription!.PlanCode);
        Assert.Equal("Trialing", result.Subscription.Status);
        Assert.True(result.Access!.HasFullAccess);
    }


    [Fact]
    public async Task GetMySubscription_WhenApiRejectsRequest_PreservesStatusCode()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerSubscriptionService(factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetMySubscriptionAsync());

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.Equal("Subscription overview request failed.", exception.Message);
    }

    [Fact]
    public async Task GetMySubscription_WhenApiReturnsEmptyBody_ThrowsJsonException()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(string.Empty)
            }));
        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerSubscriptionService(factory, CreateAuthService(factory));

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(
            () => service.GetMySubscriptionAsync());
    }

    [Fact]
    public async Task GetPaymentHistory_WhenApiRejectsRequest_PreservesStatusCode()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerManualPaymentService(factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetPaymentHistoryAsync());

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.Equal("Payment history request failed.", exception.Message);
    }

    [Fact]
    public async Task GetPaymentHistory_WhenApiReturnsNull_ReturnsEmptyList()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("null", Encoding.UTF8, "application/json")
            }));
        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerManualPaymentService(factory, CreateAuthService(factory));

        var result = await service.GetPaymentHistoryAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetAvailablePlans_SendsAuthenticatedRequestAndDeserializesPlans()
    {
        var client = CreateClient(request =>
        {
            AssertAuthenticatedRequest(
                request, HttpMethod.Get, "/api/subscription-plans/available");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "asOfUtc": "2026-12-27T00:00:00Z",
                      "plans": [
                        {
                          "id": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                          "code": "STARTER",
                          "name": "Starter",
                          "description": "Entry plan",
                          "sortOrder": 1,
                          "features": [
                            {
                              "code": "PROJECTS",
                              "name": "Project Management",
                              "description": "Manage projects",
                              "category": "Projects",
                              "configurationJson": null
                            }
                          ],
                          "prices": [
                            {
                              "billingCycle": "Monthly",
                              "paymentMethod": "ManualEtb",
                              "amount": 3500,
                              "currencyCode": "ETB",
                              "effectiveFromUtc": "2026-12-01T00:00:00Z",
                              "effectiveToUtc": null
                            }
                          ]
                        }
                      ]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerAvailablePlansService(
            factory, CreateAuthService(factory));

        var result = await service.GetAvailablePlansAsync();

        var plan = Assert.Single(result.Plans);
        Assert.Equal("STARTER", plan.Code);
        Assert.Equal("Project Management", Assert.Single(plan.Features).Name);
        var price = Assert.Single(plan.Prices);
        Assert.Equal(3500m, price.Amount);
        Assert.Equal("ETB", price.CurrencyCode);
    }

    [Fact]
    public async Task GetAvailablePlans_WhenApiRejectsRequest_PreservesStatusCode()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerAvailablePlansService(
            factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetAvailablePlansAsync());

        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            exception.StatusCode);
        Assert.Equal(
            "Available subscription plans request failed.",
            exception.Message);
    }

    [Fact]
    public async Task GetAvailablePlans_WhenApiReturnsEmptyBody_ThrowsJsonException()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(string.Empty)
            }));

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerAvailablePlansService(
            factory, CreateAuthService(factory));

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(
            () => service.GetAvailablePlansAsync());
    }

    [Fact]
    public async Task GetPaymentHistory_SendsAuthenticatedRequestAndDeserializesHistory()
    {
        var client = CreateClient(request =>
        {
            AssertAuthenticatedRequest(
                request, HttpMethod.Get, "/api/subscriptions/payments/history");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    [
                      {
                        "paymentId": "cccccccc-cccc-cccc-cccc-cccccccccccc",
                        "planCode": "STARTER",
                        "planName": "Starter",
                        "billingCycle": "Monthly",
                        "paymentMethod": "ManualEtb",
                        "status": "Pending",
                        "amount": 3500,
                        "currencyCode": "ETB",
                        "paymentDate": "2026-12-27",
                        "paymentReference": "BANK-REF-123",
                        "rejectionReason": null,
                        "submittedAtUtc": "2026-12-27T10:00:00Z",
                        "reviewedAtUtc": null,
                        "processedAtUtc": null
                      }
                    ]
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerManualPaymentService(
            factory, CreateAuthService(factory));

        var result = await service.GetPaymentHistoryAsync();

        var payment = Assert.Single(result);
        Assert.Equal("STARTER", payment.PlanCode);
        Assert.Equal("Pending", payment.Status);
        Assert.Equal("BANK-REF-123", payment.PaymentReference);
        Assert.Equal(3500m, payment.Amount);
    }

    [Fact]
    public async Task SubmitManualEtb_SendsAuthenticatedMultipartRequestAndIdempotencyKey()
    {
        const string idempotencyKey =
            "dddddddd-dddd-dddd-dddd-dddddddddddd";

        var planId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var requestVerified = false;

        var client = CreateClient(async request =>
        {
            AssertAuthenticatedRequest(
                request, HttpMethod.Post, "/api/subscriptions/payments/manual-etb");

            Assert.Equal(
                idempotencyKey,
                request.Headers.GetValues("Idempotency-Key").Single());

            Assert.Equal(
                "multipart/form-data",
                request.Content!.Headers.ContentType!.MediaType);

            var body = await request.Content.ReadAsStringAsync();

            static bool HasField(string body, string name) =>
                System.Text.RegularExpressions.Regex.IsMatch(
                    body,
                    $@"Content-Disposition:\s*form-data;\s*name=""?{System.Text.RegularExpressions.Regex.Escape(name)}""?",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            Assert.True(HasField(body, "planId"));
            Assert.Contains(planId.ToString(), body);
            Assert.True(HasField(body, "billingCycle"));
            Assert.Contains("Monthly", body);
            Assert.True(HasField(body, "paymentDate"));
            Assert.True(HasField(body, "paymentReference"));
            Assert.Contains("BANK-REF-123", body);
            Assert.True(HasField(body, "proofFile"));
            Assert.Contains("proof.pdf", body);
            Assert.Contains("application/pdf", body);
            Assert.Contains("proof-content-123", body);

            requestVerified = true;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""
                    {
                      "paymentId": "{{paymentId}}",
                      "status": "Pending",
                      "amount": 3500,
                      "currencyCode": "ETB",
                      "planName": "Starter",
                      "billingCycle": "Monthly"
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerManualPaymentService(
            factory, CreateAuthService(factory));

        var file = new FakeBrowserFile(
            "proof.pdf",
            "application/pdf",
            Encoding.UTF8.GetBytes("proof-content-123"));

        var result = await service.SubmitManualEtbAsync(
            planId,
            "Monthly",
            DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            "BANK-REF-123",
            file,
            idempotencyKey);

        Assert.True(requestVerified);
        Assert.Equal(paymentId, result.PaymentId);
        Assert.Equal("Pending", result.Status);
        Assert.Equal(3500m, result.Amount);
        Assert.Equal("ETB", result.CurrencyCode);
    }

    [Fact]
    public async Task SubmitManualEtb_WhenApiRejectsRequest_PreservesStatusAndResponseBody()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    "{\"message\":\"Idempotency key was already used.\"}")
            }));

        var factory = new FakeHttpClientFactory(client);
        var service = new CustomerManualPaymentService(
            factory, CreateAuthService(factory));

        var file = new FakeBrowserFile(
            "proof.pdf",
            "application/pdf",
            Encoding.UTF8.GetBytes("proof"));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.SubmitManualEtbAsync(
                Guid.NewGuid(),
                "Monthly",
                DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
                "BANK-REF-123",
                file,
                "eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("Idempotency key was already used", exception.Message);
    }
}
