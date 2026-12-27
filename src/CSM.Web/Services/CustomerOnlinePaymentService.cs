using System.Net.Http.Json;

namespace CSM.Web.Services;

public sealed record CustomerOnlinePaymentGateway(
    string ProviderCode,
    string DisplayName,
    bool IsAvailable);

public sealed record CustomerOnlineCheckoutResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    string ProviderCode,
    Uri CheckoutUrl,
    DateTime? CheckoutExpiresAtUtc);

public sealed record CustomerOnlinePaymentResult(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string? InvoiceNumber,
    DateTime? PeriodStartUtc,
    DateTime? PeriodEndUtc);

public sealed class CustomerOnlinePaymentService
{
    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public CustomerOnlinePaymentService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<IReadOnlyList<CustomerOnlinePaymentGateway>>
        GetAvailableProvidersAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var response = await client.GetAsync(
            "subscriptions/payments/online-usd/providers");

        await EnsureSuccessAsync(response, "Payment providers could not be loaded.");

        return await response.Content
            .ReadFromJsonAsync<List<CustomerOnlinePaymentGateway>>()
            ?? [];
    }

    public async Task<CustomerOnlineCheckoutResult> CreateCheckoutAsync(
        Guid planId,
        string billingCycle,
        string providerCode,
        string idempotencyKey)
    {
        if (planId == Guid.Empty)
            throw new InvalidOperationException("Select a valid subscription plan.");

        if (billingCycle is not ("Monthly" or "Annual"))
            throw new InvalidOperationException("Select a valid billing cycle.");

        if (string.IsNullOrWhiteSpace(providerCode) ||
            providerCode.Trim().Length > 60)
            throw new InvalidOperationException("Select an available payment provider.");

        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
            throw new InvalidOperationException("A valid checkout request key is required.");

        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "subscriptions/payments/online-usd/checkout")
        {
            Content = JsonContent.Create(new
            {
                PlanId = planId,
                BillingCycle = billingCycle,
                ProviderCode = providerCode.Trim()
            })
        };

        request.Headers.Add("Idempotency-Key", key.ToString("D"));

        using var response = await client.SendAsync(request);
        await EnsureSuccessAsync(response, "Online checkout could not be created.");

        return await response.Content
            .ReadFromJsonAsync<CustomerOnlineCheckoutResult>()
            ?? throw new InvalidOperationException(
                "The checkout API returned an empty response.");
    }

    public async Task<CustomerOnlinePaymentResult> VerifyPaymentAsync(
        Guid paymentId,
        string providerCode)
    {
        if (paymentId == Guid.Empty)
            throw new InvalidOperationException("The payment identifier is invalid.");

        if (string.IsNullOrWhiteSpace(providerCode) ||
            providerCode.Trim().Length > 60)
            throw new InvalidOperationException("The payment provider is invalid.");

        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"subscriptions/payments/online-usd/{paymentId:D}/verify");

        request.Headers.Add("X-Payment-Provider", providerCode.Trim());

        using var response = await client.SendAsync(request);
        await EnsureSuccessAsync(response, "Payment verification could not be completed.");

        return await response.Content
            .ReadFromJsonAsync<CustomerOnlinePaymentResult>()
            ?? throw new InvalidOperationException(
                "The payment verification API returned an empty response.");
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string fallbackMessage)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await response.Content.ReadAsStringAsync();
        var message = string.IsNullOrWhiteSpace(body)
            ? fallbackMessage
            : body.Length > 1500 ? body[..1500] : body;

        throw new HttpRequestException(
            message,
            null,
            response.StatusCode);
    }
}
