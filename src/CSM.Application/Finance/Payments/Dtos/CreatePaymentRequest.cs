using CSM.Domain.Enums;

namespace CSM.Application.Finance.Payments.Dtos;

public sealed record CreatePaymentRequest(
    Guid? ConstructionSiteId,
    Guid? ProjectId,
    Guid? InvoiceId,
    Guid? VendorId,
    Guid? PayrollRecordId,
    Guid? PurchaseOrderId,
    string PaymentNumber,
    DateOnly PaymentDate,
    PaymentDirection Direction,
    decimal Amount,
    string CurrencyCode,
    decimal ExchangeRate,
    string? PaymentMethod,
    string? ReferenceNumber,
    string? Notes)
{
    public Guid? CompanyId { get; init; }
}
