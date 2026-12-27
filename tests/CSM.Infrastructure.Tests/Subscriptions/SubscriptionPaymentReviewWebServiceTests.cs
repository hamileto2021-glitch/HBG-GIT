using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using CSM.Web.Services;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class SubscriptionPaymentReviewWebServiceTests
{
    private sealed class FakeFactory(HttpClient client) : IHttpClientFactory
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

    private static AuthService CreateAuthService(IHttpClientFactory factory)
    {
        var auth = new AuthService(factory, null!);
        typeof(AuthService)
            .GetField("_cachedAccessToken", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(auth, "test-access-token");
        return auth;
    }

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new FakeHandler(send))
        {
            BaseAddress = new Uri("https://api.test/api/")
        };

    private static void AssertAuthenticated(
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
    public async Task GetPendingAsync_SendsAuthenticatedRequestAndDeserializesPayments()
    {
        var client = CreateClient(request =>
        {
            AssertAuthenticated(
                request, HttpMethod.Get, "/api/subscription-payment-review/pending");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    [{
                      "paymentId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
                      "companyId":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                      "companyCode":"ACME",
                      "companyName":"Acme Construction",
                      "subscriptionId":"cccccccc-cccc-cccc-cccc-cccccccccccc",
                      "planCode":"STARTER",
                      "planName":"Starter",
                      "billingCycle":"Monthly",
                      "amount":3500,
                      "currencyCode":"ETB",
                      "paymentDate":"2026-12-27",
                      "paymentReference":"BANK-REF-1",
                      "submittedAtUtc":"2026-12-27T10:00:00Z"
                    }]
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var result = await service.GetPendingAsync();

        var payment = Assert.Single(result);
        Assert.Equal("ACME", payment.CompanyCode);
        Assert.Equal("STARTER", payment.PlanCode);
        Assert.Equal(3500m, payment.Amount);
        Assert.Equal("BANK-REF-1", payment.PaymentReference);
    }

    [Fact]
    public async Task GetPendingAsync_WhenApiReturnsNull_ReturnsEmptyList()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("null", Encoding.UTF8, "application/json")
            }));
        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var result = await service.GetPendingAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task ApproveAsync_SendsAuthenticatedRequestAndDeserializesResult()
    {
        var paymentId = Guid.NewGuid();
        var client = CreateClient(request =>
        {
            AssertAuthenticated(
                request,
                HttpMethod.Post,
                $"/api/subscription-payment-review/{paymentId}/approve");
            Assert.Null(request.Content);

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""
                    {
                      "paymentId":"{{paymentId}}",
                      "status":"Approved",
                      "invoiceNumber":"SUB-PAY-2026-0001",
                      "periodStartUtc":"2026-12-27T00:00:00Z",
                      "periodEndUtc":"2027-01-26T00:00:00Z",
                      "amount":3500,
                      "currencyCode":"ETB"
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var result = await service.ApproveAsync(paymentId);

        Assert.Equal(paymentId, result.PaymentId);
        Assert.Equal("Approved", result.Status);
        Assert.Equal("SUB-PAY-2026-0001", result.InvoiceNumber);
        Assert.Equal(3500m, result.Amount);
    }

    [Fact]
    public async Task ApproveAsync_WhenApiReturnsNull_ThrowsInvalidOperationException()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("null", Encoding.UTF8, "application/json")
            }));
        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApproveAsync(Guid.NewGuid()));

        Assert.Equal("The approval response was empty.", exception.Message);
    }

    [Fact]
    public async Task RejectAsync_SendsAuthenticatedRequestAndReason()
    {
        var paymentId = Guid.NewGuid();
        var requestVerified = false;

        var client = CreateClient(async request =>
        {
            AssertAuthenticated(
                request,
                HttpMethod.Post,
                $"/api/subscription-payment-review/{paymentId}/reject");

            var body = await request.Content!.ReadAsStringAsync();
            Assert.Contains("\"reason\"", body);
            Assert.Contains("Receipt is not valid", body);
            requestVerified = true;

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        await service.RejectAsync(paymentId, "Receipt is not valid");

        Assert.True(requestVerified);
    }

    [Fact]
    public async Task ReviewRequest_WhenApiRejectsRequest_IncludesStatusAndBody()
    {
        var client = CreateClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("Payment has already been reviewed.")
            }));
        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetPendingAsync());

        Assert.Contains("409", exception.Message);
        Assert.Contains("Payment has already been reviewed.", exception.Message);
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    public async Task GetProofAsync_AcceptsSupportedContentTypes(string contentType)
    {
        var expected = Encoding.UTF8.GetBytes("proof-bytes");
        var paymentId = Guid.NewGuid();

        var client = CreateClient(request =>
        {
            AssertAuthenticated(
                request,
                HttpMethod.Get,
                $"/api/subscription-payment-review/{paymentId}/proof");

            var content = new ByteArrayContent(expected);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var result = await service.GetProofAsync(paymentId);

        Assert.Equal(expected, result.Content);
        Assert.Equal(contentType, result.ContentType);
    }

    [Fact]
    public async Task GetProofAsync_RejectsUnsupportedContentType()
    {
        var client = CreateClient(_ =>
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes("proof"));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetProofAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task GetProofAsync_RejectsEmptyProof()
    {
        var client = CreateClient(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        });

        var factory = new FakeFactory(client);
        var service = new SubscriptionPaymentReviewWebService(
            factory, CreateAuthService(factory));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetProofAsync(Guid.NewGuid()));

        Assert.Equal("The proof file is empty.", exception.Message);
    }
}
