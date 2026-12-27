using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Forms;

namespace CSM.Web.Services;

public sealed record CustomerManualPaymentSubmission(
    Guid PaymentId,
    string Status,
    decimal Amount,
    string CurrencyCode,
    string PlanName,
    string BillingCycle);

public sealed record CustomerSubscriptionPaymentHistoryItem(
    Guid PaymentId,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    string PaymentMethod,
    string Status,
    decimal Amount,
    string CurrencyCode,
    DateOnly PaymentDate,
    string? PaymentReference,
    string? RejectionReason,
    DateTime SubmittedAtUtc,
    DateTime? ReviewedAtUtc,
    DateTime? ProcessedAtUtc);

public sealed class CustomerManualPaymentService
{
    private const long MaxProofLength = 10 * 1024 * 1024;

    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;

    public CustomerManualPaymentService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    public async Task<IReadOnlyList<CustomerSubscriptionPaymentHistoryItem>>
        GetPaymentHistoryAsync()
    {
        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var response = await client.GetAsync("subscriptions/payments/history");

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "Payment history request failed.",
                null,
                response.StatusCode);
        }

        return await response.Content
            .ReadFromJsonAsync<List<CustomerSubscriptionPaymentHistoryItem>>()
            ?? [];
    }

    public async Task<CustomerManualPaymentSubmission> SubmitManualEtbAsync(
        Guid planId,
        string billingCycle,
        string paymentDate,
        string paymentReference,
        IBrowserFile proofFile,
        string idempotencyKey)
    {
        if (planId == Guid.Empty)
            throw new InvalidOperationException("Select a valid subscription plan.");

        if (billingCycle is not ("Monthly" or "Annual"))
            throw new InvalidOperationException("Select a valid billing cycle.");

        if (!DateOnly.TryParseExact(
            paymentDate,
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out var parsedPaymentDate) ||
            parsedPaymentDate > DateOnly.FromDateTime(DateTime.UtcNow))
        {
            throw new InvalidOperationException("Enter a valid payment date.");
        }

        if (string.IsNullOrWhiteSpace(paymentReference) ||
            paymentReference.Trim().Length > 200)
        {
            throw new InvalidOperationException(
                "Enter a payment reference of no more than 200 characters.");
        }

        if (!Guid.TryParse(idempotencyKey, out var parsedKey) ||
            parsedKey == Guid.Empty)
        {
            throw new InvalidOperationException("A valid idempotency key is required.");
        }

        if (proofFile is null)
            throw new InvalidOperationException("Select the payment proof file.");

        if (proofFile.Size <= 0 || proofFile.Size > MaxProofLength)
            throw new InvalidOperationException("Proof file must be between 1 byte and 10 MB.");

        var extension = Path.GetExtension(proofFile.Name).ToLowerInvariant();
        var expectedContentType = extension switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            _ => throw new InvalidOperationException(
                "Only PDF, JPEG, and PNG proof files are accepted.")
        };

        if (!string.Equals(
            proofFile.ContentType,
            expectedContentType,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The proof file content type does not match its extension.");
        }

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(planId.ToString()), "planId");
        form.Add(new StringContent(billingCycle), "billingCycle");
        form.Add(new StringContent(paymentDate), "paymentDate");
        form.Add(new StringContent(paymentReference), "paymentReference");

        await using var stream = proofFile.OpenReadStream(MaxProofLength);
        using var fileContent = new StreamContent(stream);
        fileContent.Headers.ContentType =
            new MediaTypeHeaderValue(expectedContentType);
        form.Add(fileContent, "proofFile", Path.GetFileName(proofFile.Name));

        var client = _factory.CreateClient("CSM.Api");
        await _authService.ApplyAuthenticationAsync(client);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "subscriptions/payments/manual-etb")
        {
            Content = form
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await client.SendAsync(request);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                string.IsNullOrWhiteSpace(body)
                    ? "Payment submission failed."
                    : body,
                null,
                response.StatusCode);
        }

        return await response.Content
            .ReadFromJsonAsync<CustomerManualPaymentSubmission>()
            ?? throw new InvalidOperationException(
                "The payment API returned an empty response.");
    }
}
