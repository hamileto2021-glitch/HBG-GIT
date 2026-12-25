using CSM.Domain.Common;
using CSM.Domain.Enums;

namespace CSM.Domain.Entities.Subscriptions;

public sealed class SubscriptionInvoice : BaseEntity
{
    public Guid CompanySubscriptionId { get; set; }
    public CompanySubscription CompanySubscription { get; set; } = null!;

    public Guid? SubscriptionBillingPeriodId { get; set; }

    public string InvoiceNumber { get; set; } = string.Empty;
    public string PlanNameSnapshot { get; set; } = string.Empty;

    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    public string? TaxDetailsJson { get; set; }

    public DateOnly IssuedDate { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly? PaidDate { get; set; }

    public SubscriptionPaymentStatus PaymentStatus { get; set; }
    public string? PdfDocumentUrl { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
