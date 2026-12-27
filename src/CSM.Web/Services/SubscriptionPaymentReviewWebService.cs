using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record PendingSubscriptionPayment(
    Guid PaymentId,
    Guid CompanyId,
    string CompanyCode,
    string CompanyName,
    Guid SubscriptionId,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    decimal Amount,
    string CurrencyCode,
    DateOnly PaymentDate,
    string PaymentReference,
    DateTime SubmittedAtUtc);

public sealed record SubscriptionPaymentApprovalResult(
    Guid PaymentId,
    string Status,
    string InvoiceNumber,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    decimal Amount,
    string CurrencyCode);

public sealed record SubscriptionPaymentProof(
    byte[] Content,
    string ContentType);

public sealed class SubscriptionPaymentReviewWebService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public SubscriptionPaymentReviewWebService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    private async Task<HttpClient> GetClientAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);
        return client;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var error = await response.Content.ReadAsStringAsync();

        throw new HttpRequestException(
            $"Subscription payment review request failed " +
            $"({(int)response.StatusCode}): {error}");
    }

    public async Task<IReadOnlyList<PendingSubscriptionPayment>>
        GetPendingAsync()
    {
        var client = await GetClientAsync();

        using var response = await client.GetAsync(
            "subscription-payment-review/pending");

        await EnsureSuccessAsync(response);

        return await response.Content
            .ReadFromJsonAsync<List<PendingSubscriptionPayment>>() ?? [];
    }

    public async Task<SubscriptionPaymentApprovalResult> ApproveAsync(
        Guid paymentId)
    {
        var client = await GetClientAsync();

        using var response = await client.PostAsync(
            $"subscription-payment-review/{paymentId}/approve",
            content: null);

        await EnsureSuccessAsync(response);

        return await response.Content
            .ReadFromJsonAsync<SubscriptionPaymentApprovalResult>()
            ?? throw new InvalidOperationException(
                "The approval response was empty.");
    }

    public async Task RejectAsync(Guid paymentId, string reason)
    {
        var client = await GetClientAsync();

        using var response = await client.PostAsJsonAsync(
            $"subscription-payment-review/{paymentId}/reject",
            new { reason });

        await EnsureSuccessAsync(response);
    }

    public async Task<SubscriptionPaymentProof> GetProofAsync(
        Guid paymentId)
    {
        var client = await GetClientAsync();

        using var response = await client.GetAsync(
            $"subscription-payment-review/{paymentId}/proof");

        await EnsureSuccessAsync(response);

        var contentType = response.Content.Headers.ContentType?.MediaType
            ?.ToLowerInvariant();

        if (contentType is not (
            "application/pdf" or "image/jpeg" or "image/png"))
        {
            throw new InvalidOperationException(
                "The proof file has an unsupported content type.");
        }

        var content = await response.Content.ReadAsByteArrayAsync();

        if (content.Length == 0)
            throw new InvalidOperationException(
                "The proof file is empty.");

        return new SubscriptionPaymentProof(content, contentType);
    }
}
