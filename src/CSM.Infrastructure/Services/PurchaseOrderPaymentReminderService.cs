using CSM.Application.Notifications;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class PurchaseOrderPaymentReminderService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly INotificationPublisher _notificationPublisher;

    public PurchaseOrderPaymentReminderService(
        ApplicationDbContext dbContext,
        INotificationPublisher notificationPublisher)
    {
        _dbContext = dbContext;
        _notificationPublisher = notificationPublisher;
    }

    public async Task RefreshForPaymentChangeAsync(
        Payment payment,
        CancellationToken cancellationToken = default)
    {
        var purchaseOrderId = payment.PurchaseOrderId;

        if (!purchaseOrderId.HasValue && payment.InvoiceId.HasValue)
        {
            purchaseOrderId = await _dbContext.Invoices
                .Where(x => x.Id == payment.InvoiceId.Value && !x.IsDeleted)
                .Select(x => x.PurchaseOrderId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!purchaseOrderId.HasValue)
            return;

        var changingPaymentAmount =
            !payment.IsDeleted &&
            payment.Status == PaymentStatus.Completed &&
            payment.Direction == PaymentDirection.Outgoing
                ? payment.Amount
                : 0m;

        await RefreshPurchaseOrderAsync(
            purchaseOrderId.Value,
            payment.Id,
            null,
            changingPaymentAmount,
            cancellationToken);
    }

    public async Task RefreshForInvoiceAssociationChangeAsync(
        Guid invoiceId,
        Guid? previousPurchaseOrderId,
        Guid? newPurchaseOrderId,
        CancellationToken cancellationToken = default)
    {
        if (previousPurchaseOrderId == newPurchaseOrderId)
            return;

        // The invoice is still associated with its old PO in the database
        // until the caller saves. Exclude it from both calculations, then
        // add its completed outgoing payments to the new PO exactly once.
        var invoicePaidAmount = await _dbContext.Payments
            .Where(p =>
                p.InvoiceId == invoiceId &&
                !p.IsDeleted &&
                p.Status == PaymentStatus.Completed &&
                p.Direction == PaymentDirection.Outgoing)
            .SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m;

        if (previousPurchaseOrderId.HasValue)
        {
            await RefreshPurchaseOrderAsync(
                previousPurchaseOrderId.Value,
                null,
                invoiceId,
                0m,
                cancellationToken);
        }

        if (newPurchaseOrderId.HasValue)
        {
            await RefreshPurchaseOrderAsync(
                newPurchaseOrderId.Value,
                null,
                invoiceId,
                invoicePaidAmount,
                cancellationToken);
        }
    }

    private async Task RefreshPurchaseOrderAsync(
        Guid purchaseOrderId,
        Guid? excludedPaymentId,
        Guid? excludedInvoiceId,
        decimal additionalPaidAmount,
        CancellationToken cancellationToken)
    {
        var order = await _dbContext.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.Id == purchaseOrderId && !x.IsDeleted)
            .Select(x => new
            {
                x.Id,
                x.CompanyId,
                x.ConstructionSiteId,
                x.TotalAmount,
                DirectPayments = x.Payments
                    .Where(p =>
                        p.Id != excludedPaymentId &&
                        !p.IsDeleted &&
                        p.Status == PaymentStatus.Completed &&
                        p.Direction == PaymentDirection.Outgoing)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                InvoicePayments = x.Invoices
                    .Where(i =>
                        !i.IsDeleted &&
                        i.Id != excludedInvoiceId)
                    .SelectMany(i => i.Payments)
                    .Where(p =>
                        p.PurchaseOrderId == null &&
                        p.Id != excludedPaymentId &&
                        !p.IsDeleted &&
                        p.Status == PaymentStatus.Completed &&
                        p.Direction == PaymentDirection.Outgoing)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (order is null)
            return;

        var outstanding = Math.Max(
            0m,
            order.TotalAmount -
            order.DirectPayments -
            order.InvoicePayments -
            additionalPaidAmount);

        await _notificationPublisher.UpsertPurchaseOrderReminderAsync(
            order.CompanyId,
            order.ConstructionSiteId,
            GranularPermission.Finance_Payment_View,
            $"Purchase order payment outstanding: {order.Id}",
            $"Purchase order has {outstanding:N2} outstanding.",
            outstanding > 0m
                ? NotificationSeverity.Warning
                : NotificationSeverity.Info,
            "PurchaseOrderPaymentReminder",
            order.Id,
            outstanding <= 0m,
            cancellationToken);
    }
}
