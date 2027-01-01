using System.Data;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Audit;
using CSM.Application.Notifications;
using CSM.Application.Finance.Payments;
using CSM.Application.Finance.Payments.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

/// <summary>
/// Payment rules
///   - A payment is created Pending. Only Completed payments are cash and
///     only they count toward an invoice's paid amount.
///   - A payment linked to an invoice follows the invoice: a client invoice
///     is money in, a vendor bill is money out.
///   - Every status change goes through ApplyStatusAsync, which also
///     recalculates the invoice (paid amount and status) and the payroll
///     record in the SAME save.
/// </summary>
public sealed class PaymentService : IPaymentService
{
    private const decimal Tolerance = 0.005m;

    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;
    private readonly PurchaseOrderPaymentReminderService _purchaseOrderPaymentReminderService;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public PaymentService(
        ApplicationDbContext dbContext,
        PurchaseOrderPaymentReminderService purchaseOrderPaymentReminderService,
        DocumentNumberGenerator numberGenerator,
        IAuditService auditService,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _auditService = auditService;
        _purchaseOrderPaymentReminderService = purchaseOrderPaymentReminderService;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    // ------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------

    public async Task<IReadOnlyCollection<PaymentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        IQueryable<Payment> query = _dbContext.Payments
            .AsNoTracking()
            .Include(x => x.Invoice)
            .ThenInclude(i => i!.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(x => x.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(x => x.PayrollRecord)
            .ThenInclude(pr => pr!.Employee);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);
        }

        // Site managers only see payments of the sites they are assigned to.
        var visibleSites = await GetVisibleSiteIdsAsync(actor, cancellationToken);

        if (visibleSites is not null)
        {
            query = query.Where(x =>
                x.Invoice != null
                    ? (
                        (x.Invoice.ConstructionSiteId.HasValue &&
                         visibleSites.Contains(x.Invoice.ConstructionSiteId.Value)) ||
                        (x.Invoice.ConstructionSiteId == null &&
                         x.Invoice.ProjectId != Guid.Empty &&
                         _dbContext.Projects.Any(project =>
                             project.Id == x.Invoice.ProjectId &&
                             project.CompanyId == x.Invoice.CompanyId &&
                             project.ConstructionSiteId != Guid.Empty &&
                             visibleSites.Contains(project.ConstructionSiteId) &&
                             !project.IsDeleted))
                      )
                    : x.PurchaseOrder != null
                        ? x.PurchaseOrder.ConstructionSiteId.HasValue &&
                          visibleSites.Contains(x.PurchaseOrder.ConstructionSiteId.Value)
                        : x.ConstructionSiteId.HasValue &&
                          visibleSites.Contains(x.ConstructionSiteId.Value));
        }

        var payments = await query
            .OrderByDescending(x => x.PaymentDate)
            .ThenBy(x => x.PaymentNumber)
            .ToListAsync(cancellationToken);

        return payments.Select(Map).ToArray();
    }

    public async Task<PaymentResponse> GetByIdAsync(
        Guid currentUserId,
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        var payment = await GetPaymentAsync(paymentId, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await EnsureSiteAccess(
            actor,
            await GetEffectiveSiteIdAsync(payment, cancellationToken),
            cancellationToken);

        return Map(payment);
    }

    // Company-level payments: not tied to a construction site. The site is
    // taken from the invoice when there is one, otherwise from the payment.
    public async Task<IReadOnlyCollection<PaymentResponse>> GetCompanyPaymentsAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        // Same rule as EnsureSiteAccess: site managers cannot see
        // company-level payments.
        await EnsureSiteAccess(actor, null, cancellationToken);

        var companyPaymentsQuery = _dbContext.Payments
            .AsNoTracking()
            .Include(p => p.Invoice)
            .ThenInclude(i => i!.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(p => p.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(p => p.PayrollRecord)
            .ThenInclude(pr => pr!.Employee)
            .Where(p =>
                !p.IsDeleted &&
                (p.Invoice != null
                    ? p.Invoice.ConstructionSiteId == null &&
                      (p.Invoice.ProjectId == null ||
                       !_dbContext.Projects.Any(project =>
                           project.Id == p.Invoice.ProjectId &&
                           project.CompanyId == p.Invoice.CompanyId &&
                           project.ConstructionSiteId != Guid.Empty &&
                           !project.IsDeleted))
                    : p.PurchaseOrder != null
                        ? p.PurchaseOrder.ConstructionSiteId == null
                        : p.ConstructionSiteId == null));

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            companyPaymentsQuery = companyPaymentsQuery.Where(
                p => p.CompanyId == companyId);
        }

        var payments = await companyPaymentsQuery
            .OrderByDescending(p => p.PaymentDate)
            .ToListAsync(cancellationToken);

        return payments.Select(Map).ToList();
    }

    // ------------------------------------------------------------------
    // Create / update / delete
    // ------------------------------------------------------------------

    public async Task<PaymentResponse> CreateAsync(
        Guid currentUserId,
        CreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var payment = await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        IsolationLevel.ReadCommitted,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanManageAsync(actor, cancellationToken);

        Guid companyId;
        if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new PaymentManagementException(
                    "SuperAdmin must select a company to create a payment.");
            }

            companyId = request.CompanyId.Value;

            var companyExists = await _dbContext.Companies.AnyAsync(
                x => x.Id == companyId && x.IsActive && !x.IsDeleted,
                cancellationToken);

            if (!companyExists)
            {
                throw new PaymentManagementException(
                    "The selected company was not found or is inactive.", ManagementErrorType.NotFound);
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        var paymentYear = request.PaymentDate.Year;
        var paymentPrefix = $"PAY-{paymentYear}-";

        var existingPaymentNumbers = await _dbContext.Payments
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == companyId &&
                x.PaymentNumber.StartsWith(paymentPrefix))
            .Select(x => x.PaymentNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;
        foreach (var existingNumber in existingPaymentNumbers)
        {
            var suffix = existingNumber[paymentPrefix.Length..];
            if (long.TryParse(suffix, out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var paymentNumber = await _numberGenerator.NextAsync(
            companyId,
            "Payment",
            "PAY",
            paymentYear,
            existingMaximum,
            cancellationToken);

        // Create now runs the same checks as update. Before, it ran none:
        // wrong directions, zero amounts and other companies' invoices
        // could be saved.
        ValidatePayment(
            request.PaymentDate,
            request.Amount,
            request.ExchangeRate,
            request.Direction);

        await EnsureReferencesAsync(
            companyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.InvoiceId,
            request.VendorId,
            request.PayrollRecordId,
            request.PurchaseOrderId,
            request.Amount,
            request.Direction,
            null,
            cancellationToken);

        await EnsureRequestedPaymentScopeAsync(
            actor,
            companyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.InvoiceId,
            cancellationToken);

        var payment = new Payment
        {
            CompanyId = companyId,
            ConstructionSiteId = request.ConstructionSiteId,
            ProjectId = request.ProjectId,
            InvoiceId = request.InvoiceId,
            VendorId = request.VendorId,
            PayrollRecordId = request.PayrollRecordId,
            PurchaseOrderId = request.PurchaseOrderId,
            PaymentNumber = paymentNumber,
            PaymentDate = request.PaymentDate,
            Direction = request.Direction,
            Amount = request.Amount,
            CurrencyCode = CleanCurrencyCode(request.CurrencyCode),
            ExchangeRate = request.ExchangeRate,
            PaymentMethod = Clean(request.PaymentMethod),
            ReferenceNumber = Clean(request.ReferenceNumber),
            Notes = Clean(request.Notes),
            Status = PaymentStatus.Pending
        };

        _dbContext.Payments.Add(payment);

        _auditService.AddEvent(
            actor.Id, payment.CompanyId, actor.Email,
            "Finance", "Create", "Payment", payment.Id.ToString(),
            $"Created payment {payment.PaymentNumber} for {payment.Amount} {payment.CurrencyCode}.",
            null);

        // A Pending payment is not cash, so it changes nothing on the
        // invoice. (It used to trigger a recalculation that reset Draft and
        // Cancelled invoices to Issued.)
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

                return payment;
            });

        if (payment.InvoiceId.HasValue)
        {
            await _dbContext.Entry(payment)
                .Reference(x => x.Invoice)
                .LoadAsync(cancellationToken);
        }

        return Map(payment);
    }

    public async Task<PaymentResponse> UpdateAsync(
        Guid currentUserId,
        Guid paymentId,
        UpdatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var payment = await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanManageAsync(actor, cancellationToken);

        var payment = await GetPaymentAsync(paymentId, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await EnsureSiteAccess(actor, await GetEffectiveSiteIdAsync(payment, cancellationToken), cancellationToken);

        await LockPaymentAsync(payment, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await EnsureSiteAccess(actor, await GetEffectiveSiteIdAsync(payment, cancellationToken), cancellationToken);

        EnsureEditable(payment);

        ValidatePayment(
            request.PaymentDate,
            request.Amount,
            request.ExchangeRate,
            request.Direction);

        await EnsureReferencesAsync(
            payment.CompanyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.InvoiceId,
            request.VendorId,
            request.PayrollRecordId,
            request.PurchaseOrderId,
            request.Amount,
            request.Direction,
            payment.Id,
            cancellationToken);

        await EnsureRequestedPaymentScopeAsync(
            actor,
            payment.CompanyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.InvoiceId,
            cancellationToken);

        payment.ConstructionSiteId = request.ConstructionSiteId;
        payment.ProjectId = request.ProjectId;
        payment.InvoiceId = request.InvoiceId;
        payment.VendorId = request.VendorId;
        payment.PayrollRecordId = request.PayrollRecordId;
        payment.PurchaseOrderId = request.PurchaseOrderId;
        payment.PaymentDate = request.PaymentDate;
        payment.Direction = request.Direction;
        payment.Amount = request.Amount;
        payment.CurrencyCode = CleanCurrencyCode(request.CurrencyCode);
        payment.ExchangeRate = request.ExchangeRate;
        payment.PaymentMethod = Clean(request.PaymentMethod);
        payment.ReferenceNumber = Clean(request.ReferenceNumber);
        payment.Notes = Clean(request.Notes);

        _auditService.AddEvent(
            actor.Id, payment.CompanyId, actor.Email,
            "Finance", "Update", "Payment", payment.Id.ToString(),
            $"Updated payment {payment.PaymentNumber}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

                return payment;
            });

        if (payment.InvoiceId.HasValue)
        {
            await _dbContext.Entry(payment)
                .Reference(x => x.Invoice)
                .LoadAsync(cancellationToken);
        }

        return Map(payment);
    }

    public async Task DeleteAsync(
        Guid currentUserId,
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanManageAsync(actor, cancellationToken);

        var payment = await GetPaymentAsync(paymentId, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await LockPaymentAsync(payment, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await EnsureSiteAccess(actor, await GetEffectiveSiteIdAsync(payment, cancellationToken), cancellationToken);

        if (payment.Status != PaymentStatus.Pending)
        {
            throw new PaymentManagementException(
                "Only recorded payments can be deleted.", ManagementErrorType.Conflict);
        }

        // Only Pending payments can be deleted and they are not cash, so
        // no invoice recalculation is needed.
        payment.IsDeleted = true;
        payment.DeletedAtUtc = DateTime.UtcNow;

        _auditService.AddEvent(
            actor.Id, payment.CompanyId, actor.Email,
            "Finance", "Delete", "Payment", payment.Id.ToString(),
            $"Deleted pending payment {payment.PaymentNumber}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
    }

    // ------------------------------------------------------------------
    // Status changes: ONE path for all three entry points
    // ------------------------------------------------------------------

    public Task<PaymentResponse> ChangeStatusAsync(
    Guid currentUserId,
    Guid paymentId,
    ChangePaymentStatusRequest request,
    CancellationToken cancellationToken = default)
{
    return ChangeStatusInTransactionAsync(
        currentUserId,
        paymentId,
        request.Status,
        cancellationToken);
}

public async Task CompletePaymentAsync(
    Guid currentUserId,
    Guid paymentId,
    CancellationToken cancellationToken = default)
{
    await ChangeStatusInTransactionAsync(
        currentUserId,
        paymentId,
        PaymentStatus.Completed,
        cancellationToken);
}

public async Task ReversePaymentAsync(
    Guid currentUserId,
    Guid paymentId,
    CancellationToken cancellationToken = default)
{
    await ChangeStatusInTransactionAsync(
        currentUserId,
        paymentId,
        PaymentStatus.Reversed,
        cancellationToken);
}

private async Task<(Payment Payment, User Actor)> LoadForStatusChangeAsync(
        Guid currentUserId,
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanManageAsync(actor, cancellationToken);

        var payment = await GetPaymentAsync(paymentId, cancellationToken);

        EnsureCompanyAccess(actor, payment.CompanyId);

        await EnsureSiteAccess(actor, await GetEffectiveSiteIdAsync(payment, cancellationToken), cancellationToken);

        return (payment, actor);
    }

    private async Task<PaymentResponse> ChangeStatusInTransactionAsync(
    Guid currentUserId,
    Guid paymentId,
    PaymentStatus newStatus,
    CancellationToken cancellationToken)
{
    return await _dbContext.Database.CreateExecutionStrategy()
        .ExecuteAsync(async () =>
        {
            await using var transaction =
                await _dbContext.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

    var (payment, actor) = await LoadForStatusChangeAsync(
        currentUserId,
        paymentId,
        cancellationToken);

    await LockPaymentAsync(payment, cancellationToken);

    EnsureCompanyAccess(actor, payment.CompanyId);

    await EnsureSiteAccess(
        actor,
        await GetEffectiveSiteIdAsync(payment, cancellationToken),
        cancellationToken);

    if (payment.InvoiceId.HasValue)
    {
        await LockInvoiceAsync(payment, cancellationToken);
    }

    var linkedPurchaseOrderId =
        payment.PurchaseOrderId ?? payment.Invoice?.PurchaseOrderId;

    if (linkedPurchaseOrderId.HasValue)
    {
        await LockPurchaseOrderAsync(
            linkedPurchaseOrderId.Value,
            cancellationToken);
    }

    EnsureValidTransition(payment.Status, newStatus);

    if (newStatus == PaymentStatus.Completed)
    {
        ValidatePayment(
            payment.PaymentDate,
            payment.Amount,
            payment.ExchangeRate,
            payment.Direction);

        await EnsureReferencesAsync(
            payment.CompanyId,
            payment.ConstructionSiteId,
            payment.ProjectId,
            payment.InvoiceId,
            payment.VendorId,
            payment.PayrollRecordId,
            payment.PurchaseOrderId,
            payment.Amount,
            payment.Direction,
            payment.Id,
            cancellationToken);

        await EnsureSiteAccess(
            actor,
            await GetEffectiveSiteIdAsync(
                payment,
                cancellationToken),
            cancellationToken);

        await EnsureCanCompleteAsync(
            payment,
            cancellationToken);
    }

    var previousStatus = payment.Status;
    payment.Status = newStatus;
    payment.UpdatedAtUtc = DateTime.UtcNow;

    if (payment.PayrollRecordId.HasValue)
    {
        if (newStatus == PaymentStatus.Completed)
        {
            await MarkPayrollPaidAsync(payment, cancellationToken);
        }
        else if (newStatus == PaymentStatus.Reversed)
        {
            await RevertPayrollAsync(payment, cancellationToken);
        }
    }

    if (payment.InvoiceId.HasValue)
    {
        await RecalculateInvoiceAsync(
            payment.InvoiceId.Value,
            payment,
            cancellationToken);
    }

    await UpdatePurchaseOrderPaymentReminderAsync(
        payment,
        cancellationToken);

    _auditService.AddEvent(
        actor.Id,
        payment.CompanyId,
        actor.Email,
        "Finance",
        "Change Status",
        "Payment",
        payment.Id.ToString(),
        $"Changed payment {payment.PaymentNumber} status from {previousStatus} to {newStatus}.",
        null);

    await _dbContext.SaveChangesAsync(cancellationToken);
    await transaction.CommitAsync(cancellationToken);

            return Map(payment);
        });
}

private Task UpdatePurchaseOrderPaymentReminderAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        return _purchaseOrderPaymentReminderService.RefreshForPaymentChangeAsync(
            payment,
            cancellationToken);
    }

    private async Task LockPayrollAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        var payrollRecordId = payment.PayrollRecordId!.Value;

        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "PayrollRecords"
                WHERE "Id" = {payrollRecordId}
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);

        if (payment.PayrollRecord is not null)
        {
            await _dbContext.Entry(payment.PayrollRecord)
                .ReloadAsync(cancellationToken);
        }
    }

    private async Task LockPurchaseOrderAsync(
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "PurchaseOrders"
                WHERE "Id" = {purchaseOrderId}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        var trackedOrders = _dbContext.ChangeTracker
            .Entries<PurchaseOrder>()
            .Where(entry =>
                entry.Entity.Id == purchaseOrderId)
            .ToArray();

        foreach (var entry in trackedOrders)
        {
            await entry.ReloadAsync(cancellationToken);
        }
    }

    private async Task LockInvoiceAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "Invoices"
                WHERE "Id" = {payment.InvoiceId!.Value}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        if (payment.Invoice is not null)
        {
            await _dbContext.Entry(payment.Invoice)
                .ReloadAsync(cancellationToken);
        }
    }

    // The single recalculation. Stages changes only; the caller saves.
    private async Task RecalculateInvoiceAsync(
        Guid invoiceId,
        Payment changing,
        CancellationToken cancellationToken)
    {
        var invoice = await _dbContext.Invoices
            .SingleOrDefaultAsync(
                x =>
                    x.Id == invoiceId &&
                    x.CompanyId == changing.CompanyId &&
                    !x.IsDeleted,
                cancellationToken);

        if (invoice is null)
        {
            throw new PaymentManagementException(
                "The linked invoice was not found in the payment company.",
                ManagementErrorType.NotFound);
        }

        var expectedDirection = invoice.Type == InvoiceType.ClientInvoice
            ? PaymentDirection.Incoming
            : PaymentDirection.Outgoing;

        // Completed payments already saved, except the one being changed...
        var paid = await _dbContext.Payments
            .Where(x =>
                x.InvoiceId == invoiceId &&
                x.CompanyId == invoice.CompanyId &&
                x.Id != changing.Id &&
                x.Direction == expectedDirection &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

        // ...plus that one, at its new status.
        if (changing.Status == PaymentStatus.Completed &&
            !changing.IsDeleted)
        {
            if (changing.Direction != expectedDirection ||
                changing.InvoiceId != invoiceId ||
                changing.CompanyId != invoice.CompanyId)
            {
                throw new PaymentManagementException(
                    "The completed payment does not match the invoice accounting scope.",
                    ManagementErrorType.Validation);
            }

            paid += changing.Amount;
        }

        invoice.PaidAmount = paid;

        // Only invoices that are open for payment are re-statused. A
        // cancelled or not-yet-issued invoice keeps its status.
        if (invoice.Status is
            InvoiceStatus.Issued or
            InvoiceStatus.PartiallyPaid or
            InvoiceStatus.Paid)
        {
            invoice.Status =
                paid <= 0m
                    ? InvoiceStatus.Issued
                    : paid + Tolerance < invoice.TotalAmount
                        ? InvoiceStatus.PartiallyPaid
                        : InvoiceStatus.Paid;
        }

        invoice.UpdatedAtUtc = DateTime.UtcNow;
    }

    // A payment cannot be completed against a cancelled invoice, or in a
    // way that pays more than the invoice total.
    private async Task EnsureCanCompleteAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                payment.CurrencyCode,
                "ETB",
                StringComparison.OrdinalIgnoreCase) ||
            payment.ExchangeRate != 1m)
        {
            throw new PaymentManagementException(
                "Only ETB payments with exchange rate 1 can be completed.",
                ManagementErrorType.Validation);
        }

        if (payment.PurchaseOrderId.HasValue)
        {
            var purchaseOrder = await _dbContext.PurchaseOrders
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == payment.PurchaseOrderId.Value &&
                        x.CompanyId == payment.CompanyId &&
                        !x.IsDeleted,
                    cancellationToken)
                ?? throw new PaymentManagementException(
                    "The purchase order for this payment was not found.", ManagementErrorType.NotFound);

            if (!string.Equals(
                    purchaseOrder.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase) ||
                purchaseOrder.ExchangeRate != 1m)
            {
                throw new PaymentManagementException(
                    "Payments require an ETB purchase order with exchange rate 1.",
                    ManagementErrorType.Validation);
            }

            if (purchaseOrder.Status is not (
                PurchaseOrderStatus.Approved or
                PurchaseOrderStatus.SentToVendor or
                PurchaseOrderStatus.PartiallyDelivered or
                PurchaseOrderStatus.Delivered))
            {
                throw new PaymentManagementException(
                    $"A payment cannot be completed against a purchase order with status {purchaseOrder.Status}.", ManagementErrorType.Conflict);
            }

            var directPoPaid = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == purchaseOrder.Id &&
                    x.CompanyId == payment.CompanyId &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var invoicePaid = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == null &&
                    x.CompanyId == payment.CompanyId &&
                    x.InvoiceId.HasValue &&
                    _dbContext.Invoices.Any(invoice =>
                        invoice.Id == x.InvoiceId.Value &&
                        invoice.PurchaseOrderId == purchaseOrder.Id &&
                        invoice.CompanyId == purchaseOrder.CompanyId &&
                        !invoice.IsDeleted) &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var poPaidByOthers = directPoPaid + invoicePaid;

            var poRemaining = purchaseOrder.TotalAmount - poPaidByOthers;

            if (payment.Amount > poRemaining + Tolerance)
            {
                throw new PaymentManagementException(
                    $"This payment exceeds the purchase order outstanding balance. Remaining balance: {Math.Max(0m, poRemaining):N2}.", ManagementErrorType.Conflict);
            }
        }

        if (!payment.InvoiceId.HasValue)
        {
            return;
        }

        var invoice = await _dbContext.Invoices
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == payment.InvoiceId.Value &&
                    x.CompanyId == payment.CompanyId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new PaymentManagementException(
                "The invoice for this payment was not found.", ManagementErrorType.NotFound);

        if (!string.Equals(
                invoice.CurrencyCode,
                "ETB",
                StringComparison.OrdinalIgnoreCase) ||
            invoice.ExchangeRate != 1m)
        {
            throw new PaymentManagementException(
                "The linked invoice must use ETB and exchange rate 1.",
                ManagementErrorType.Validation);
        }

        if (invoice.Status == InvoiceStatus.Cancelled)
        {
            throw new PaymentManagementException(
                "A payment cannot be completed against a cancelled invoice.", ManagementErrorType.Conflict);
        }

        var expectedDirection =
            invoice.Type == InvoiceType.ClientInvoice
                ? PaymentDirection.Incoming
                : PaymentDirection.Outgoing;

        var paidByOthers = await _dbContext.Payments
            .Where(x =>
                x.InvoiceId == invoice.Id &&
                x.CompanyId == invoice.CompanyId &&
                x.Direction == expectedDirection &&
                x.Id != payment.Id &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

        var remaining = invoice.TotalAmount - paidByOthers;

        if (payment.Amount > remaining + Tolerance)
        {
            throw new PaymentManagementException(
                $"This payment exceeds the invoice balance. Remaining balance: {Math.Max(0m, remaining):N2}.", ManagementErrorType.Conflict);
        }
        if (invoice.PurchaseOrderId.HasValue)
        {
            var linkedPurchaseOrder = await _dbContext.PurchaseOrders
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == invoice.PurchaseOrderId.Value &&
                        x.CompanyId == payment.CompanyId &&
                        !x.IsDeleted,
                    cancellationToken)
                ?? throw new PaymentManagementException(
                    "The purchase order linked to this invoice was not found.", ManagementErrorType.NotFound);

            if (!string.Equals(
                    linkedPurchaseOrder.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase) ||
                linkedPurchaseOrder.ExchangeRate != 1m)
            {
                throw new PaymentManagementException(
                    "The invoice purchase order must use ETB and exchange rate 1.",
                    ManagementErrorType.Validation);
            }

            if (invoice.Type != InvoiceType.VendorBill ||
                payment.Direction != PaymentDirection.Outgoing)
            {
                throw new PaymentManagementException(
                    "Only outgoing vendor bill payments may reference an invoice-linked purchase order.",
                    ManagementErrorType.Validation);
            }

            if (!invoice.VendorId.HasValue ||
                invoice.VendorId != linkedPurchaseOrder.VendorId)
            {
                throw new PaymentManagementException(
                    "The invoice vendor does not match the linked purchase order vendor.",
                    ManagementErrorType.Validation);
            }

            if (invoice.ConstructionSiteId !=
                linkedPurchaseOrder.ConstructionSiteId)
            {
                throw new PaymentManagementException(
                    "The invoice and linked purchase order have inconsistent company or site scopes.",
                    ManagementErrorType.Validation);
            }

            if (invoice.ProjectId != linkedPurchaseOrder.ProjectId)
            {
                throw new PaymentManagementException(
                    "The invoice project does not match the linked purchase order project.",
                    ManagementErrorType.Validation);
            }

            if (linkedPurchaseOrder.Status is
                PurchaseOrderStatus.Draft or
                PurchaseOrderStatus.PendingApproval or
                PurchaseOrderStatus.Cancelled)
            {
                throw new PaymentManagementException(
                    "The invoice-linked purchase order is not eligible for payment.",
                    ManagementErrorType.Conflict);
            }

            var directPoPaid = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == linkedPurchaseOrder.Id &&
                    x.CompanyId == payment.CompanyId &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var linkedInvoicePaid = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == null &&
                    x.CompanyId == payment.CompanyId &&
                    x.InvoiceId.HasValue &&
                    _dbContext.Invoices.Any(i =>
                        i.Id == x.InvoiceId.Value &&
                        i.PurchaseOrderId == linkedPurchaseOrder.Id &&
                        i.CompanyId == linkedPurchaseOrder.CompanyId &&
                        !i.IsDeleted) &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var poRemaining = linkedPurchaseOrder.TotalAmount
                - directPoPaid
                - linkedInvoicePaid;

            if (payment.Amount > poRemaining + Tolerance)
            {
                throw new PaymentManagementException(
                    $"This invoice payment exceeds the linked purchase order outstanding balance. Remaining balance: {Math.Max(0m, poRemaining):N2}.", ManagementErrorType.Conflict);
            }
        }

    }

    // ------------------------------------------------------------------
    // Payroll
    // ------------------------------------------------------------------

    private async Task MarkPayrollPaidAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        await LockPayrollAsync(
            payment,
            cancellationToken);

        var payroll = await _dbContext.PayrollRecords
            .SingleOrDefaultAsync(
                x =>
                    x.Id == payment.PayrollRecordId!.Value &&
                    x.CompanyId == payment.CompanyId &&
                    !x.IsDeleted,
                cancellationToken);

        if (payroll is null)
        {
            throw new PaymentManagementException(
                "Linked payroll record was not found or does not belong to the current company.", ManagementErrorType.NotFound);
        }

        if (!string.Equals(
                payroll.CurrencyCode,
                "ETB",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new PaymentManagementException(
                "Only ETB payroll records can be paid.",
                ManagementErrorType.Validation);
        }

        if (payment.Amount != payroll.NetPay)
        {
            throw new PaymentManagementException(
                "Payment amount no longer matches the linked payroll net pay. Update the payment before completing it.",
                ManagementErrorType.Conflict);
        }

        if (payroll.Status != PayrollStatus.Approved)
        {
            throw new PaymentManagementException(
                "Linked payroll must be approved and not already paid.", ManagementErrorType.Conflict);
        }

        var paidByAnother = await _dbContext.Payments
            .AnyAsync(
                x =>
                    x.PayrollRecordId == payroll.Id &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    !x.IsDeleted,
                cancellationToken);

        if (paidByAnother)
        {
            throw new PaymentManagementException(
                "This payroll already has another completed payment.", ManagementErrorType.Conflict);
        }

        payroll.Status = PayrollStatus.Paid;
        payroll.PaidAtUtc = DateTime.UtcNow;

        // The payment number, on every path. One path used to store the
        // word "Completed" here.
        payroll.PaymentReference = payment.PaymentNumber;
    }

    private async Task RevertPayrollAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        await LockPayrollAsync(
            payment,
            cancellationToken);

        var payroll = await _dbContext.PayrollRecords
            .SingleOrDefaultAsync(
                x =>
                    x.Id == payment.PayrollRecordId!.Value &&
                    x.CompanyId == payment.CompanyId &&
                    !x.IsDeleted,
                cancellationToken);

        if (payroll is null || payroll.Status != PayrollStatus.Paid)
        {
            return;
        }

        var paidByAnother = await _dbContext.Payments
            .AnyAsync(
                x =>
                    x.PayrollRecordId == payroll.Id &&
                    x.Id != payment.Id &&
                    x.Status == PaymentStatus.Completed &&
                    !x.IsDeleted,
                cancellationToken);

        if (paidByAnother)
        {
            return;
        }

        payroll.Status = PayrollStatus.Approved;
        payroll.PaidAtUtc = null;
        payroll.PaymentReference = null;
    }

    // ------------------------------------------------------------------
    // Access
    // ------------------------------------------------------------------

    private async Task<User> GetActorAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
            .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new PaymentManagementException(
                "Authenticated user was not found.", ManagementErrorType.NotFound);
    }

    private async Task EnsureCanReadAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Payment_View.ToString(),
            cancellationToken))
        {
            return;
        }

        throw new PaymentManagementException(
            "You are not authorized to view payments.",
            ManagementErrorType.Forbidden);
    }

    private async Task EnsureCanManageAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Payment_Manage.ToString(),
            cancellationToken))
        {
            return;
        }

        throw new PaymentManagementException(
            "You are not authorized to manage payments.",
            ManagementErrorType.Forbidden);
    }

    private static void EnsureCompanyAccess(
        User actor,
        Guid companyId)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != companyId)
        {
            throw new PaymentManagementException(
                "You are not authorized to access this payment.", ManagementErrorType.Forbidden);
        }
    }

    // null = sees every site; otherwise only these sites.
    private async Task<List<Guid>?> GetVisibleSiteIdsAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return null;
        }

        var companyId = GetActorCompanyId(actor);

        var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            companyId,
            cancellationToken);

        if (assignedSiteIds.Count > 0)
        {
            return assignedSiteIds;
        }

        if (UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            return null;
        }

        return assignedSiteIds;
    }

    private async Task EnsureRequestedPaymentScopeAsync(
        User actor,
        Guid companyId,
        Guid? constructionSiteId,
        Guid? projectId,
        Guid? invoiceId,
        CancellationToken cancellationToken)
    {
        EnsureCompanyAccess(actor, companyId);

        var effectiveSiteId = constructionSiteId;

        // Preserve legacy invoice project-site resolution.
        if (invoiceId.HasValue &&
            !effectiveSiteId.HasValue &&
            projectId.HasValue)
        {
            effectiveSiteId = await _dbContext.Projects
                .AsNoTracking()
                .Where(project =>
                    project.Id == projectId.Value &&
                    project.CompanyId == companyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);

            if (!effectiveSiteId.HasValue ||
                effectiveSiteId.Value == Guid.Empty)
            {
                throw new PaymentManagementException(
                    "The invoice project site could not be resolved.",
                    ManagementErrorType.Validation);
            }
        }

        await EnsureSiteAccess(
            actor,
            effectiveSiteId,
            cancellationToken);
    }

    private async Task EnsureSiteAccess(
        User actor,
        Guid? siteId,
        CancellationToken cancellationToken)
    {
        // A user with active site assignments cannot access unscoped payments.
        if (!siteId.HasValue)
        {
            var assignedSites = await GetVisibleSiteIdsAsync(
                actor,
                cancellationToken);

            if (assignedSites is not null &&
                (assignedSites.Count > 0 ||
                 !UserSiteScope.HasCompanyWideSiteAccess(actor)))
            {
                throw new PaymentManagementException(
                    "Company-level payments are outside your assigned site scope.", ManagementErrorType.Forbidden);
            }

            return;
        }

        var visibleSites = await GetVisibleSiteIdsAsync(
            actor,
            cancellationToken);

        if (visibleSites is not null &&
            (visibleSites.Count == 0 ||
             !visibleSites.Contains(siteId.Value)))
        {
            throw new PaymentManagementException(
                "You are not assigned to this site's payment scope.", ManagementErrorType.Forbidden);
        }
    }

    // Resolve the effective site for authorization. Invoice site takes
    // precedence, followed by its project's site when the direct site is null.
    private async Task<Guid?> GetEffectiveSiteIdAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        if (payment.Invoice is not null)
        {
            if (payment.Invoice.ConstructionSiteId.HasValue)
                return payment.Invoice.ConstructionSiteId;

            if (payment.Invoice.ProjectId.HasValue)
            {
                return await _dbContext.Projects
                    .Where(p =>
                        p.Id == payment.Invoice.ProjectId.Value &&
                        p.CompanyId == payment.CompanyId &&
                        !p.IsDeleted)
                    .Select(p => (Guid?)p.ConstructionSiteId)
                    .SingleOrDefaultAsync(cancellationToken);
            }

            return null;
        }

        if (payment.PurchaseOrder is not null)
            return payment.PurchaseOrder.ConstructionSiteId;

        return payment.ConstructionSiteId;
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new PaymentManagementException(
                "Current user is not assigned to a company.", ManagementErrorType.Forbidden);
        }

        return actor.CompanyId.Value;
    }

    private async Task LockPaymentAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "Payments"
                WHERE "Id" = {payment.Id}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        await _dbContext.Entry(payment)
            .ReloadAsync(cancellationToken);

        var invoiceReference = _dbContext.Entry(payment)
            .Reference(x => x.Invoice);

        if (payment.InvoiceId.HasValue)
        {
            if (invoiceReference.CurrentValue is { } invoice &&
                invoice.Id == payment.InvoiceId.Value)
            {
                await _dbContext.Entry(invoice)
                    .ReloadAsync(cancellationToken);
            }
            else
            {
                await invoiceReference.LoadAsync(
                    cancellationToken);
            }
        }

        var purchaseOrderReference = _dbContext.Entry(payment)
            .Reference(x => x.PurchaseOrder);

        if (payment.PurchaseOrderId.HasValue)
        {
            if (purchaseOrderReference.CurrentValue is { } order &&
                order.Id == payment.PurchaseOrderId.Value)
            {
                await _dbContext.Entry(order)
                    .ReloadAsync(cancellationToken);
            }
            else
            {
                await purchaseOrderReference.LoadAsync(
                    cancellationToken);
            }
        }
    }

    private async Task<Payment> GetPaymentAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Payments
            .Include(x => x.Invoice)
            .ThenInclude(i => i!.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(x => x.PurchaseOrder)
            .ThenInclude(po => po!.Vendor)
            .Include(x => x.PayrollRecord)
            .ThenInclude(pr => pr!.Employee)
            .SingleOrDefaultAsync(
                x =>
                    x.Id == paymentId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new PaymentManagementException(
                "Payment was not found.", ManagementErrorType.NotFound);
    }

    // ------------------------------------------------------------------
    // Validation
    // ------------------------------------------------------------------

    private async Task EnsureReferencesAsync(
        Guid companyId,
        Guid? constructionSiteId,
        Guid? projectId,
        Guid? invoiceId,
        Guid? vendorId,
        Guid? payrollRecordId,
        Guid? purchaseOrderId,
        decimal amount,
        PaymentDirection direction,
        Guid? currentPaymentId,
        CancellationToken cancellationToken)
    {
        if (constructionSiteId.HasValue)
        {
            var siteExists = await _dbContext.ConstructionSites
                .AnyAsync(
                    x =>
                        x.Id == constructionSiteId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!siteExists)
            {
                throw new PaymentManagementException(
                    "Construction site was not found or does not belong to the current company.", ManagementErrorType.NotFound);
            }
        }

        if (projectId.HasValue)
        {
            var projectSiteId = await _dbContext.Projects
                .AsNoTracking()
                .Where(x =>
                    x.Id == projectId.Value &&
                    x.CompanyId == companyId &&
                    !x.IsDeleted)
                .Select(x => (Guid?)x.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);

            if (!projectSiteId.HasValue ||
                projectSiteId.Value == Guid.Empty)
            {
                throw new PaymentManagementException(
                    "Project was not found or does not belong to the current company.",
                    ManagementErrorType.NotFound);
            }

            if (constructionSiteId.HasValue &&
                constructionSiteId.Value != projectSiteId.Value)
            {
                throw new PaymentManagementException(
                    "The selected project does not belong to the payment construction site.",
                    ManagementErrorType.Validation);
            }

            if (!constructionSiteId.HasValue &&
                !invoiceId.HasValue)
            {
                throw new PaymentManagementException(
                    "A payment linked to a site project must specify its construction site.",
                    ManagementErrorType.Validation);
            }
        }

        if (invoiceId.HasValue)
        {
            var invoice = await _dbContext.Invoices
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == invoiceId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (invoice is null)
            {
                throw new PaymentManagementException(
                    "Invoice was not found or does not belong to the current company.", ManagementErrorType.NotFound);
            }

            if (!string.Equals(
                    invoice.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase) ||
                invoice.ExchangeRate != 1m)
            {
                throw new PaymentManagementException(
                    "Payments require an ETB invoice with exchange rate 1.",
                    ManagementErrorType.Validation);
            }

            if (invoice.Status is
                InvoiceStatus.Cancelled or
                InvoiceStatus.Paid)
            {
                throw new PaymentManagementException(
                    $"Payments cannot be added to an invoice with status {invoice.Status}.", ManagementErrorType.Conflict);
            }

            if (invoice.Type == InvoiceType.ClientInvoice &&
                direction != PaymentDirection.Incoming)
            {
                throw new PaymentManagementException(
                    "Client Invoice payments must use Incoming direction.", ManagementErrorType.Validation);
            }

            if (invoice.Type == InvoiceType.VendorBill &&
                direction != PaymentDirection.Outgoing)
            {
                throw new PaymentManagementException(
                    "Vendor Bill payments must use Outgoing direction.", ManagementErrorType.Validation);
            }

            if (invoice.Type == InvoiceType.VendorBill)
            {
                if (!invoice.VendorId.HasValue)
                {
                    throw new PaymentManagementException(
                        "Vendor Bill does not have an associated vendor.", ManagementErrorType.Validation);
                }

                if (vendorId != invoice.VendorId)
                {
                    throw new PaymentManagementException(
                        "Payment vendor must match the Vendor Bill vendor.", ManagementErrorType.Validation);
                }
            }

            if (invoice.Type == InvoiceType.ClientInvoice &&
                vendorId.HasValue)
            {
                throw new PaymentManagementException(
                    "Client Invoice payments must not specify a vendor.", ManagementErrorType.Validation);
            }

            if (invoice.ConstructionSiteId != constructionSiteId)
            {
                throw new PaymentManagementException(
                    "Payment construction site must match the invoice construction site.", ManagementErrorType.Validation);
            }

            if (invoice.ProjectId != projectId)
            {
                throw new PaymentManagementException(
                    "Payment project must match the invoice project.", ManagementErrorType.Validation);
            }
        }

        if (vendorId.HasValue)
        {
            var vendorExists = await _dbContext.Vendors
                .AnyAsync(
                    x =>
                        x.Id == vendorId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!vendorExists)
            {
                throw new PaymentManagementException(
                    "Vendor was not found or does not belong to the current company.", ManagementErrorType.NotFound);
            }
        }


        if (purchaseOrderId.HasValue)
        {
            if (invoiceId.HasValue || payrollRecordId.HasValue)
                throw new PaymentManagementException(
                    "Purchase order payments cannot reference an invoice or payroll record.", ManagementErrorType.Validation);

            if (direction != PaymentDirection.Outgoing)
                throw new PaymentManagementException(
                    "Purchase order payments must use Outgoing direction.", ManagementErrorType.Validation);

            var purchaseOrder = await _dbContext.PurchaseOrders
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == purchaseOrderId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (purchaseOrder is null)
                throw new PaymentManagementException(
                    "Purchase order was not found or does not belong to the current company.", ManagementErrorType.NotFound);

            if (!string.Equals(
                    purchaseOrder.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase) ||
                purchaseOrder.ExchangeRate != 1m)
            {
                throw new PaymentManagementException(
                    "Payments require an ETB purchase order with exchange rate 1.",
                    ManagementErrorType.Validation);
            }

            if (purchaseOrder.Status is not (
                PurchaseOrderStatus.Approved or
                PurchaseOrderStatus.SentToVendor or
                PurchaseOrderStatus.PartiallyDelivered or
                PurchaseOrderStatus.Delivered))
                throw new PaymentManagementException(
                    $"Purchase order payments are not allowed when status is {purchaseOrder.Status}.", ManagementErrorType.Conflict);

            if (constructionSiteId != purchaseOrder.ConstructionSiteId)
                throw new PaymentManagementException(
                    "Payment construction site must match the purchase order site.", ManagementErrorType.Validation);

            if (projectId != purchaseOrder.ProjectId)
                throw new PaymentManagementException(
                    "Payment project must match the purchase order project.", ManagementErrorType.Validation);

            if (vendorId != purchaseOrder.VendorId)
                throw new PaymentManagementException(
                    "Payment vendor must match the purchase order vendor.", ManagementErrorType.Validation);

            var directCompletedAmount = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == purchaseOrder.Id &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted &&
                    (!currentPaymentId.HasValue || x.Id != currentPaymentId.Value))
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var invoiceCompletedAmount = await _dbContext.Payments
                .Where(x =>
                    x.PurchaseOrderId == null &&
                    x.InvoiceId.HasValue &&
                    _dbContext.Invoices.Any(invoice =>
                        invoice.Id == x.InvoiceId.Value &&
                        invoice.PurchaseOrderId == purchaseOrder.Id &&
                        invoice.CompanyId == purchaseOrder.CompanyId &&
                        !invoice.IsDeleted) &&
                    x.Status == PaymentStatus.Completed &&
                    x.Direction == PaymentDirection.Outgoing &&
                    !x.IsDeleted &&
                    (!currentPaymentId.HasValue || x.Id != currentPaymentId.Value))
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;

            var completedAmount = directCompletedAmount + invoiceCompletedAmount;

            var outstanding = purchaseOrder.TotalAmount - completedAmount;

            if (amount - outstanding > Tolerance)
                throw new PaymentManagementException(
                    $"Payment amount exceeds the purchase order outstanding balance ({Math.Max(0m, outstanding):N2}).", ManagementErrorType.Conflict);
        }

        if (payrollRecordId.HasValue)
        {
            if (invoiceId.HasValue || vendorId.HasValue || purchaseOrderId.HasValue)
                throw new PaymentManagementException(
                    "Payroll payments cannot specify an invoice, vendor, or purchase order.", ManagementErrorType.Validation);

            if (direction != PaymentDirection.Outgoing)
                throw new PaymentManagementException(
                    "Payroll payments must use Outgoing direction.", ManagementErrorType.Validation);

            var payroll = await _dbContext.PayrollRecords
                .Include(x => x.Employee)
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == payrollRecordId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (payroll is null)
                throw new PaymentManagementException(
                    "Payroll record was not found or does not belong to the current company.", ManagementErrorType.NotFound);

            if (!string.Equals(
                    payroll.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new PaymentManagementException(
                    "Only ETB payroll records can be paid.",
                    ManagementErrorType.Validation);
            }

            if (payroll.Status != PayrollStatus.Approved)
                throw new PaymentManagementException(
                    "Only approved payroll can be paid.", ManagementErrorType.Conflict);

            if (amount != payroll.NetPay)
                throw new PaymentManagementException(
                    $"Payment amount must equal payroll net pay ({payroll.NetPay:N2}).", ManagementErrorType.Validation);

            var hasCompletedPayment = await _dbContext.Payments
                .AnyAsync(
                    x =>
                        x.PayrollRecordId == payroll.Id &&
                        x.Status == PaymentStatus.Completed &&
                        !x.IsDeleted,
                    cancellationToken);

            if (hasCompletedPayment)
                throw new PaymentManagementException(
                    "This payroll already has a completed payment.", ManagementErrorType.Conflict);

            if (!constructionSiteId.HasValue)
            {
                if (payroll.Employee.EmployeeScope != EmployeeScope.Company)
                    throw new PaymentManagementException(
                        "Site employee payroll cannot be paid through a company-level payment.", ManagementErrorType.Validation);
            }
            else
            {
                if (payroll.Employee.EmployeeScope != EmployeeScope.Site)
                    throw new PaymentManagementException(
                        "Company employee payroll cannot be paid through a site-level payment.", ManagementErrorType.Validation);

                var hasMatchingAssignment = await _dbContext.SiteAssignments
                    .AnyAsync(
                        a =>
                            a.EmployeeId == payroll.EmployeeId &&
                            a.CompanyId == companyId &&
                            !a.IsDeleted &&
                            a.ConstructionSiteId == constructionSiteId.Value &&
                            a.StartDate <= payroll.PeriodEnd &&
                            (!a.EndDate.HasValue ||
                             a.EndDate.Value >= payroll.PeriodStart),
                        cancellationToken);

                if (!hasMatchingAssignment)
                    throw new PaymentManagementException(
                        "The employee was not assigned to this site during the payroll period.", ManagementErrorType.Validation);
            }
        }

        if (!invoiceId.HasValue &&
            !vendorId.HasValue &&
            !payrollRecordId.HasValue &&
            !purchaseOrderId.HasValue)
        {
            throw new PaymentManagementException(
                "Payment must reference an invoice, vendor, payroll record, or purchase order.", ManagementErrorType.Validation);
        }
    }

    private static void ValidatePayment(
        DateOnly paymentDate,
        decimal amount,
        decimal exchangeRate,
        PaymentDirection direction)
    {
        if (!Enum.IsDefined(direction))
        {
            throw new PaymentManagementException(
                "Payment direction is invalid.", ManagementErrorType.Validation);
        }

        if (amount <= 0)
        {
            throw new PaymentManagementException(
                "Payment amount must be greater than zero.", ManagementErrorType.Validation);
        }

        if (exchangeRate != 1m)
        {
            throw new PaymentManagementException(
                "ETB is the only supported currency. Exchange rate must be 1.", ManagementErrorType.Validation);
        }

        if (paymentDate > DateOnly.FromDateTime(DateTime.UtcNow.Date))
        {
            throw new PaymentManagementException(
                "Payment date cannot be in the future.", ManagementErrorType.Validation);
        }
    }

    private static void EnsureEditable(Payment payment)
    {
        if (payment.Status != PaymentStatus.Pending)
        {
            throw new PaymentManagementException(
                $"Payment cannot be modified when status is {payment.Status}.", ManagementErrorType.Conflict);
        }
    }

    private static void EnsureValidTransition(
        PaymentStatus currentStatus,
        PaymentStatus requestedStatus)
    {
        var valid = currentStatus switch
        {
            PaymentStatus.Pending =>
                requestedStatus is
                    PaymentStatus.Completed or
                    PaymentStatus.Failed or
                    PaymentStatus.Cancelled,

            PaymentStatus.Completed =>
                requestedStatus is PaymentStatus.Reversed,

            PaymentStatus.Failed => false,
            PaymentStatus.Cancelled => false,
            PaymentStatus.Reversed => false,

            _ => false
        };

        if (!valid)
        {
            throw new PaymentManagementException(
                $"Invalid payment status transition: {currentStatus} -> {requestedStatus}.", ManagementErrorType.Conflict);
        }
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string CleanRequired(
        string? value,
        string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new PaymentManagementException(
                $"{fieldName} is required.", ManagementErrorType.Validation);
        }

        return value.Trim();
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string CleanCurrencyCode(string? value)
    {
        var currency = CleanRequired(value, "Currency code")
            .ToUpperInvariant();

        if (currency != "ETB")
        {
            throw new PaymentManagementException(
                "Only ETB is supported. Currency code must be ETB.", ManagementErrorType.Validation);
        }

        return "ETB";
    }

    private static bool IsSuperAdmin(User actor)
    {
        return HasRole(actor, AppRoles.SuperAdmin);
    }

    private static bool HasRole(
        User actor,
        string roleName)
    {
        return actor.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private static PaymentResponse Map(Payment payment)
    {
        var purchaseOrder = payment.PurchaseOrder
            ?? payment.Invoice?.PurchaseOrder;

        var payroll = payment.PayrollRecord;
        var employee = payroll?.Employee;

        return new PaymentResponse(
            payment.Id,
            payment.CompanyId,
            payment.ConstructionSiteId,
            payment.ProjectId,
            payment.InvoiceId,
            payment.Invoice?.InvoiceNumber,
            payment.VendorId,
            payment.PayrollRecordId,
            payment.PurchaseOrderId ?? payment.Invoice?.PurchaseOrderId,
            payment.PaymentNumber,
            payment.PaymentDate,
            payment.Direction,
            payment.Amount,
            payment.CurrencyCode,
            payment.ExchangeRate,
            payment.PaymentMethod,
            payment.ReferenceNumber,
            payment.Notes,
            payment.Status,
            payment.CreatedAtUtc,
            payment.UpdatedAtUtc,
            purchaseOrder?.PurchaseOrderNumber,
            purchaseOrder?.Vendor?.Name,
            employee?.EmployeeNumber,
            employee is null ? null : $"{employee.FirstName} {employee.LastName}".Trim(),
            payroll?.PeriodStart,
            payroll?.PeriodEnd);
    }
}
