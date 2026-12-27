using CSM.Web.Services;
using Microsoft.AspNetCore.Components.Forms;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class CustomerManualPaymentServiceTests
{
    private static CustomerManualPaymentService CreateService() =>
        new(null!, null!);

    private static FakeBrowserFile File(
        string name = "proof.pdf",
        string contentType = "application/pdf",
        long size = 100) =>
        new(name, contentType, size);

    private static Task SubmitAsync(
        Guid? planId = null,
        string billingCycle = "Monthly",
        string? paymentDate = null,
        string paymentReference = "BANK-REF-123",
        IBrowserFile? proofFile = null,
        string idempotencyKey = "a7f2a3c1-1a5e-4b8a-9f10-123456789abc") =>
        CreateService().SubmitManualEtbAsync(
            planId ?? Guid.NewGuid(),
            billingCycle,
            paymentDate ?? DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            paymentReference,
            proofFile ?? File(),
            idempotencyKey);

    [Fact]
    public async Task Submit_WhenPlanIdIsEmpty_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(planId: Guid.Empty));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Weekly")]
    [InlineData("monthly")]
    public async Task Submit_WhenBillingCycleIsInvalid_Throws(string cycle)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(billingCycle: cycle));
    }

    [Theory]
    [InlineData("")]
    [InlineData("27-12-2026")]
    [InlineData("2026/12/27")]
    public async Task Submit_WhenPaymentDateIsMalformed_Throws(string date)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(paymentDate: date));
    }

    [Fact]
    public async Task Submit_WhenPaymentDateIsInFuture_Throws()
    {
        var futureDate = DateOnly.FromDateTime(DateTime.UtcNow)
            .AddDays(1)
            .ToString("yyyy-MM-dd");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(paymentDate: futureDate));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Submit_WhenPaymentReferenceIsBlank_Throws(string reference)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(paymentReference: reference));
    }

    [Fact]
    public async Task Submit_WhenPaymentReferenceExceeds200Characters_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(paymentReference: new string('R', 201)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Submit_WhenIdempotencyKeyIsInvalid_Throws(string key)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(idempotencyKey: key));
    }

    [Fact]
    public async Task Submit_WhenProofFileIsEmpty_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(proofFile: File(size: 0)));
    }

    [Fact]
    public async Task Submit_WhenProofFileExceeds10Mb_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(proofFile: File(size: 10 * 1024 * 1024 + 1)));
    }

    [Fact]
    public async Task Submit_WhenProofExtensionIsUnsupported_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(proofFile: File("proof.txt", "text/plain")));
    }

    [Fact]
    public async Task Submit_WhenProofMimeTypeDoesNotMatchExtension_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SubmitAsync(proofFile: File("proof.pdf", "image/png")));
    }

    private sealed class FakeBrowserFile(
        string name,
        string contentType,
        long size) : IBrowserFile
    {
        public string Name { get; } = name;
        public DateTimeOffset LastModified { get; } = DateTimeOffset.UtcNow;
        public long Size { get; } = size;
        public string ContentType { get; } = contentType;

        public Stream OpenReadStream(
            long maxAllowedSize = 512000,
            CancellationToken cancellationToken = default) =>
            new MemoryStream();
    }
}
