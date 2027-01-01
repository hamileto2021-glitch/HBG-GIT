using CSM.Application.Common.Audit;
using CSM.Application.Common.Exceptions;
using CSM.Application.Finance.Invoices;
using CSM.Application.Finance.Invoices.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using CSM.Application.Finance.Payments.Dtos;

namespace CSM.Infrastructure.Services;

public sealed class InvoiceService : IInvoiceService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly PurchaseOrderPaymentReminderService _purchaseOrderPaymentReminderService;

    public InvoiceService(
        ApplicationDbContext dbContext,
        IAuditService auditService,
        DocumentNumberGenerator numberGenerator,
        PurchaseOrderPaymentReminderService purchaseOrderPaymentReminderService)
    {
        _dbContext = dbContext;
        _auditService = auditService;
        _numberGenerator = numberGenerator;
        _purchaseOrderPaymentReminderService = purchaseOrderPaymentReminderService;
    }

    public async Task<IReadOnlyCollection<InvoiceResponse>> GetAllAsync(
        Guid currentUserId,
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            var siteExists = await _dbContext.ConstructionSites.AnyAsync(
                x =>
                    x.Id == siteId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken);

            if (!siteExists)
            {
                throw new InvoiceManagementException(
                    "The requested site was not found or is inaccessible.");
            }

            if (!await UserSiteScope.HasAccessToSiteAsync(
                    _dbContext,
                    actor,
                    companyId,
                    siteId,
                    cancellationToken))
            {
                throw new InvoiceManagementException(
                    "You are not assigned to this site's invoice scope.");
            }
        }

        IQueryable<Invoice> query = _dbContext.Invoices
            .AsNoTracking()
            .Include(x => x.Project)
            .Include(x => x.Payments)
            .Where(x =>
                x.ConstructionSiteId == siteId ||
                (x.ConstructionSiteId == null &&
                 x.Project != null &&
                 x.Project.ConstructionSiteId == siteId));

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);
        }

        var invoices = await query
            .OrderByDescending(x => x.InvoiceDate)
            .ThenBy(x => x.InvoiceNumber)
            .ToListAsync(cancellationToken);

        return invoices
            .Select(invoice => Map(invoice))
            .ToArray();
    }

    public async Task<IReadOnlyCollection<InvoiceResponse>> GetCompanyInvoicesAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        var query = _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Vendor)
            .Include(i => i.Project)
            .Include(i => i.Payments)
            .Where(i =>
                i.ConstructionSiteId == null &&
                !i.IsDeleted);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(i => i.CompanyId == companyId);

            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0 ||
                !UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new InvoiceManagementException(
                    "Users with active site assignments cannot access company-level invoices.");
            }
        }

        var invoices = await query
            .OrderByDescending(i => i.InvoiceDate)
            .ToListAsync(cancellationToken);

        return invoices
            .Select(i => Map(i))
            .ToList();
    }

    public async Task<InvoiceResponse> GetByIdAsync(
        Guid currentUserId,
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        var invoice = await GetInvoiceAsync(
            invoiceId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            invoice.CompanyId);

        var previousPurchaseOrderId = invoice.PurchaseOrderId;

        Guid? invoiceSiteId = invoice.ConstructionSiteId;

        if (!invoiceSiteId.HasValue &&
            invoice.ProjectId.HasValue)
        {
            invoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == invoice.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                invoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "You are not assigned to this invoice's site scope.");
        }

        var paidAmount = invoice.Payments
            .Where(p => p.Status == PaymentStatus.Completed)
            .Sum(p => p.Amount);

        return Map(invoice, paidAmount);
    }

    public async Task<InvoiceResponse> CreateAsync(
        Guid currentUserId,
        CreateInvoiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (request.ConstructionSiteId.HasValue)
            {
                companyId = await _dbContext.ConstructionSites
                    .Where(x =>
                        x.Id == request.ConstructionSiteId.Value &&
                        !x.IsDeleted)
                    .Select(x => x.CompanyId)
                    .SingleOrDefaultAsync(cancellationToken);
            }
            else if (request.ProjectId.HasValue)
            {
                companyId = await _dbContext.Projects
                    .Where(x =>
                        x.Id == request.ProjectId.Value &&
                        !x.IsDeleted)
                    .Select(x => x.CompanyId)
                    .SingleOrDefaultAsync(cancellationToken);
            }
            else
            {
                if (!request.CompanyId.HasValue ||
                    request.CompanyId.Value == Guid.Empty)
                {
                    throw new InvoiceManagementException(
                        "SuperAdmin must select a company for a company-level invoice.");
                }

                companyId = request.CompanyId.Value;

                var companyExists = await _dbContext.Companies
                    .AnyAsync(
                        x => x.Id == companyId &&
                             x.IsActive &&
                             !x.IsDeleted,
                        cancellationToken);

                if (!companyExists)
                {
                    throw new InvoiceManagementException(
                        "The selected company was not found or is inactive.");
                }
            }

            if (companyId == Guid.Empty)
            {
                throw new InvoiceManagementException(
                    "The selected site or project was not found.");
            }

            if (request.CompanyId.HasValue &&
                request.CompanyId.Value != companyId)
            {
                throw new InvoiceManagementException(
                    "The selected company does not match the site or project.");
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        ValidateInvoice(
            request.InvoiceDate,
            request.DueDate,
            request.Subtotal,
            request.TaxAmount,
            request.TotalAmount,
            request.ExchangeRate,
            request.Type);

        await EnsureReferencesBelongToCompanyAsync(
            companyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.VendorId,
            request.PurchaseOrderId,
            request.Type,
            cancellationToken);

        Guid? invoiceSiteId = request.ConstructionSiteId;
        if (!invoiceSiteId.HasValue &&
            request.ProjectId.HasValue)
        {
            invoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == request.ProjectId.Value &&
                    project.CompanyId == companyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                invoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The invoice is outside your assigned site scope.");
        }

        var invoiceYear = request.InvoiceDate.Year;
        var invoicePrefix = $"INV-{invoiceYear}-";

        var existingInvoiceNumbers = await _dbContext.Invoices
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == companyId &&
                x.InvoiceNumber.StartsWith(invoicePrefix))
            .Select(x => x.InvoiceNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;
        foreach (var existingNumber in existingInvoiceNumbers)
        {
            var suffix = existingNumber[invoicePrefix.Length..];
            if (long.TryParse(suffix, out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var invoiceNumber = await _numberGenerator.NextAsync(
            companyId,
            "Invoice",
            "INV",
            invoiceYear,
            existingMaximum,
            cancellationToken);


        var invoice = new Invoice
        {
            CompanyId = companyId,
            ConstructionSiteId =
                request.ConstructionSiteId,
            ProjectId = request.ProjectId,
            VendorId = request.VendorId,
            PurchaseOrderId = request.PurchaseOrderId,
            InvoiceNumber = invoiceNumber,
            Type = request.Type,
            InvoiceDate = request.InvoiceDate,
            DueDate = request.DueDate,
            Subtotal = request.Subtotal,
            TaxAmount = request.TaxAmount,
            TotalAmount = request.TotalAmount,
            CurrencyCode = CleanCurrencyCode(
                request.CurrencyCode),
            ExchangeRate = request.ExchangeRate,
            Status = InvoiceStatus.Draft,
            Description = Clean(request.Description),
            ExternalReference =
                Clean(request.ExternalReference)
        };

        _dbContext.Invoices.Add(invoice);

        _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Create",
            "Invoice",
            invoice.Id.ToString(),
            $"Created invoice {invoice.InvoiceNumber}; type: {invoice.Type}; total: {invoice.CurrencyCode} {invoice.TotalAmount:N2}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(invoice);
    }

    public async Task<InvoiceResponse> UpdateAsync(
        Guid currentUserId,
        Guid invoiceId,
        UpdateInvoiceRequest request,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        EnsureCanModify(actor);

        var invoice = await GetInvoiceAsync(invoiceId, cancellationToken);
        EnsureCompanyAccess(actor, invoice.CompanyId);
        await LockInvoiceAsync(invoice, cancellationToken);

        var previousPurchaseOrderId = invoice.PurchaseOrderId;

        Guid? currentInvoiceSiteId = invoice.ConstructionSiteId;
        if (!currentInvoiceSiteId.HasValue &&
            invoice.ProjectId.HasValue)
        {
            currentInvoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == invoice.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                currentInvoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The invoice is outside your assigned site scope.");
        }

        var paidInvoicePoLinkOnly =
            invoice.Status == InvoiceStatus.Paid &&
            invoice.PurchaseOrderId == null &&
            request.PurchaseOrderId.HasValue;

        if (paidInvoicePoLinkOnly)
        {
            if (request.VendorId != invoice.VendorId ||
                request.Type != invoice.Type ||
                request.InvoiceDate != invoice.InvoiceDate ||
                request.DueDate != invoice.DueDate ||
                request.Subtotal != invoice.Subtotal ||
                request.TaxAmount != invoice.TaxAmount ||
                request.TotalAmount != invoice.TotalAmount ||
                request.CurrencyCode != invoice.CurrencyCode ||
                request.ExchangeRate != invoice.ExchangeRate)
            {
                throw new InvoiceManagementException(
                    "A paid invoice can only be linked to a purchase order without changing its financial details.");
            }
        }
        else
        {
            EnsureEditable(invoice);
        }

        ValidateInvoice(
            request.InvoiceDate,
            request.DueDate,
            request.Subtotal,
            request.TaxAmount,
            request.TotalAmount,
            request.ExchangeRate,
            request.Type);

        await EnsureReferencesBelongToCompanyAsync(
            invoice.CompanyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.VendorId,
            request.PurchaseOrderId,
            request.Type,
            cancellationToken);

        Guid? requestedInvoiceSiteId = request.ConstructionSiteId;
        if (!requestedInvoiceSiteId.HasValue &&
            request.ProjectId.HasValue)
        {
            requestedInvoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == request.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                requestedInvoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The selected invoice site is outside your assigned site scope.");
        }

        if (paidInvoicePoLinkOnly)
        {
            invoice.ConstructionSiteId = request.ConstructionSiteId;
            invoice.ProjectId = request.ProjectId;
            invoice.PurchaseOrderId = request.PurchaseOrderId;
            invoice.UpdatedAtUtc = DateTime.UtcNow;

            await _purchaseOrderPaymentReminderService.RefreshForInvoiceAssociationChangeAsync(
                invoice.Id,
                previousPurchaseOrderId,
                invoice.PurchaseOrderId,
                cancellationToken);

            _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Update",
            "Invoice",
            invoice.Id.ToString(),
            $"Updated invoice {invoice.InvoiceNumber}; total: {invoice.CurrencyCode} {invoice.TotalAmount:N2}; purchase order: {invoice.PurchaseOrderId}.",
            null);

            await _dbContext.SaveChangesAsync(cancellationToken);

            var currentPaidAmount = await GetPaidAmountAsync(
                invoice.Id,
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return Map(invoice, currentPaidAmount);
        }

        invoice.ConstructionSiteId =
            request.ConstructionSiteId;
        invoice.ProjectId =
            request.ProjectId;
        invoice.VendorId =
            request.VendorId;
        invoice.PurchaseOrderId =
            request.PurchaseOrderId;
        invoice.Type =
            request.Type;
        invoice.InvoiceDate =
            request.InvoiceDate;
        invoice.DueDate =
            request.DueDate;
        invoice.Subtotal =
            request.Subtotal;
        invoice.TaxAmount =
            request.TaxAmount;
        invoice.TotalAmount =
            request.TotalAmount;
        invoice.CurrencyCode =
            CleanCurrencyCode(
                request.CurrencyCode);
        invoice.ExchangeRate =
            request.ExchangeRate;
        invoice.Description =
            Clean(request.Description);
        invoice.ExternalReference =
            Clean(request.ExternalReference);

        await _purchaseOrderPaymentReminderService.RefreshForInvoiceAssociationChangeAsync(
            invoice.Id,
            previousPurchaseOrderId,
            invoice.PurchaseOrderId,
            cancellationToken);

        _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Update",
            "Invoice",
            invoice.Id.ToString(),
            $"Updated invoice {invoice.InvoiceNumber}; total: {invoice.CurrencyCode} {invoice.TotalAmount:N2}; purchase order: {invoice.PurchaseOrderId}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);

        var paidAmount = await GetPaidAmountAsync(
            invoice.Id,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Map(invoice, paidAmount);
                });
    }

    public async Task<InvoiceResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid invoiceId,
        ChangeInvoiceStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        EnsureCanModify(actor);

        var invoice = await GetInvoiceAsync(invoiceId, cancellationToken);
        EnsureCompanyAccess(actor, invoice.CompanyId);
        await LockInvoiceAsync(invoice, cancellationToken);
        Guid? effectiveInvoiceSiteId = invoice.ConstructionSiteId;

        if (!effectiveInvoiceSiteId.HasValue && invoice.ProjectId.HasValue)
        {
            effectiveInvoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == invoice.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                effectiveInvoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The invoice is outside your assigned site scope.");
        }

        var previousStatus = invoice.Status;
        EnsureValidTransition(previousStatus, request.Status);

        if (request.Status == InvoiceStatus.Cancelled)
        {
            var paid = await GetPaidAmountAsync(
                invoice.Id,
                cancellationToken);

            if (paid > 0)
            {
                throw new InvoiceManagementException(
                    "Cannot cancel an invoice that has payments.");
            }
        }

        invoice.Status = request.Status;
        invoice.UpdatedAtUtc = DateTime.UtcNow;

        _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Change Status",
            "Invoice",
            invoice.Id.ToString(),
            $"Changed invoice {invoice.InvoiceNumber} status from {previousStatus} to {invoice.Status}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);

        var paidAmount = await GetPaidAmountAsync(
            invoice.Id,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Map(invoice, paidAmount);
                });
    }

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
            ?? throw new InvoiceManagementException(
                "Authenticated user was not found.");
    }

    private static void EnsureEditable(Invoice invoice)
    {
        if (invoice.Status != InvoiceStatus.Draft)
        {
            throw new InvoiceManagementException(
                "Only draft invoices can be edited.");
        }
    }

    private static void EnsureCanRead(
        User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Accountant))
        {
            return;
        }

        throw new InvoiceManagementException(
            "You are not authorized to view invoices.");
    }

    private static void EnsureCanModify(
        User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Accountant))
        {
            return;
        }

        throw new InvoiceManagementException(
            "You are not authorized to manage invoices.");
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
            throw new InvoiceManagementException(
                "You are not authorized to access this invoice.");
        }
    }

    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new InvoiceManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
    }

    private async Task LockInvoiceAsync(
        Invoice invoice,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "Invoices"
                WHERE "Id" = {invoice.Id}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        await _dbContext.Entry(invoice)
            .ReloadAsync(cancellationToken);
    }

    private async Task<Invoice> GetInvoiceAsync(
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Invoices
            .Include(x => x.Payments)
            .SingleOrDefaultAsync(
                x => x.Id == invoiceId &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new InvoiceManagementException(
                "Invoice was not found.");
    }

    private async Task<decimal> GetPaidAmountAsync(
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        var invoiceType = await _dbContext.Invoices
            .Where(x => x.Id == invoiceId && !x.IsDeleted)
            .Select(x => x.Type)
            .SingleAsync(cancellationToken);

        var expectedDirection = invoiceType == InvoiceType.ClientInvoice
            ? PaymentDirection.Incoming
            : PaymentDirection.Outgoing;

        return await _dbContext.Payments
            .Where(x =>
                x.InvoiceId == invoiceId &&
                x.Direction == expectedDirection &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m;
    }

    private async Task EnsureReferencesBelongToCompanyAsync(
        Guid companyId,
        Guid? constructionSiteId,
        Guid? projectId,
        Guid? vendorId,
        Guid? purchaseOrderId,
        InvoiceType type,
        CancellationToken cancellationToken)
    {
        // Construction Site (optional for company invoices)
        if (constructionSiteId.HasValue)
        {
            var siteExists = await _dbContext.ConstructionSites
                .AnyAsync(
                    x => x.Id == constructionSiteId.Value &&
                         x.CompanyId == companyId &&
                         !x.IsDeleted,
                    cancellationToken);

            if (!siteExists)
            {
                throw new InvoiceManagementException(
                    "Construction site was not found or does not belong to the current company.");
            }
        }

        // Project
        if (projectId.HasValue)
        {
            var projectSiteId = await _dbContext.Projects
                .Where(x =>
                    x.Id == projectId.Value &&
                    x.CompanyId == companyId &&
                    !x.IsDeleted)
                .Select(x => (Guid?)x.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);

            if (!projectSiteId.HasValue)
            {
                throw new InvoiceManagementException(
                    "Project was not found or does not belong to the current company.");
            }

            if (constructionSiteId.HasValue &&
                constructionSiteId.Value != projectSiteId.Value)
            {
                throw new InvoiceManagementException(
                    "The selected project does not belong to the selected construction site.");
            }
        }

        // Vendor
        if (vendorId.HasValue)
        {
            var vendorExists = await _dbContext.Vendors
                .AnyAsync(
                    x => x.Id == vendorId.Value &&
                         x.CompanyId == companyId &&
                         !x.IsDeleted,
                    cancellationToken);

            if (!vendorExists)
            {
                throw new InvoiceManagementException(
                    "Vendor was not found or does not belong to the current company.");
            }
        }

        if (purchaseOrderId.HasValue)
        {
            if (type != InvoiceType.VendorBill)
            {
                throw new InvoiceManagementException(
                    "A purchase order can only be linked to a Vendor Bill.");
            }

            var purchaseOrder = await _dbContext.PurchaseOrders
                .Where(x =>
                    x.Id == purchaseOrderId.Value &&
                    x.CompanyId == companyId &&
                    !x.IsDeleted)
                .Select(x => new
                {
                    x.ConstructionSiteId,
                    x.ProjectId,
                    x.VendorId,
                    x.CurrencyCode,
                    x.ExchangeRate,
                    x.Status
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (purchaseOrder is null)
            {
                throw new InvoiceManagementException(
                    "Purchase order was not found or does not belong to the current company.");
            }

            if (!string.Equals(
                    purchaseOrder.CurrencyCode,
                    "ETB",
                    StringComparison.OrdinalIgnoreCase) ||
                purchaseOrder.ExchangeRate != 1m)
            {
                throw new InvoiceManagementException(
                    "Vendor bills require an ETB purchase order with exchange rate 1.");
            }

            if (purchaseOrder.Status == PurchaseOrderStatus.Draft ||
                purchaseOrder.Status == PurchaseOrderStatus.PendingApproval ||
                purchaseOrder.Status == PurchaseOrderStatus.Cancelled)
            {
                throw new InvoiceManagementException(
                    "The purchase order is not in a status that allows vendor invoices.");
            }

            if (vendorId != purchaseOrder.VendorId)
            {
                throw new InvoiceManagementException(
                    "The invoice vendor must match the purchase order vendor.");
            }

            if (constructionSiteId != purchaseOrder.ConstructionSiteId)
            {
                throw new InvoiceManagementException(
                    "The invoice must match the purchase order's company or site scope.");
            }

            if (projectId != purchaseOrder.ProjectId)
            {
                throw new InvoiceManagementException(
                    "The invoice project must match the purchase order project.");
            }
        }

        if (type == InvoiceType.VendorBill && !vendorId.HasValue)
        {
            throw new InvoiceManagementException(
                "Vendor is required for a Vendor Bill.");
        }

        if (type == InvoiceType.ClientInvoice && vendorId.HasValue)
        {
            throw new InvoiceManagementException(
                "Vendor must not be specified for a Client Invoice.");
        }
    }

    public async Task<InvoiceResponse> IssueAsync(
        Guid currentUserId,
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        EnsureCanModify(actor);

        var invoice = await GetInvoiceAsync(invoiceId, cancellationToken);
        EnsureCompanyAccess(actor, invoice.CompanyId);
        await LockInvoiceAsync(invoice, cancellationToken);
        Guid? effectiveInvoiceSiteId = invoice.ConstructionSiteId;

        if (!effectiveInvoiceSiteId.HasValue && invoice.ProjectId.HasValue)
        {
            effectiveInvoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == invoice.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                effectiveInvoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The invoice is outside your assigned site scope.");
        }

        if (invoice.Status != InvoiceStatus.Draft)
            throw new InvoiceManagementException(
                "Only Draft invoices can be issued.");

        invoice.Status = InvoiceStatus.Issued;
        invoice.UpdatedAtUtc = DateTime.UtcNow;

        _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Issue",
            "Invoice",
            invoice.Id.ToString(),
            $"Issued invoice {invoice.InvoiceNumber}; total: {invoice.CurrencyCode} {invoice.TotalAmount:N2}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);

        var paid = await GetPaidAmountAsync(
            invoice.Id,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Map(invoice, paid);
                });
    }

    public async Task<InvoiceResponse> CancelAsync(
        Guid currentUserId,
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable,
                        cancellationToken);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        EnsureCanModify(actor);

        var invoice = await GetInvoiceAsync(invoiceId, cancellationToken);
        EnsureCompanyAccess(actor, invoice.CompanyId);
        await LockInvoiceAsync(invoice, cancellationToken);
        Guid? effectiveInvoiceSiteId = invoice.ConstructionSiteId;

        if (!effectiveInvoiceSiteId.HasValue && invoice.ProjectId.HasValue)
        {
            effectiveInvoiceSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == invoice.ProjectId.Value &&
                    project.CompanyId == invoice.CompanyId &&
                    !project.IsDeleted)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                invoice.CompanyId,
                effectiveInvoiceSiteId,
                cancellationToken))
        {
            throw new InvoiceManagementException(
                "The invoice is outside your assigned site scope.");
        }

        var paid = await GetPaidAmountAsync(invoice.Id, cancellationToken);

        if (paid > 0)
            throw new InvoiceManagementException(
                "Cannot cancel an invoice that has payments.");

        if (invoice.Status == InvoiceStatus.Cancelled)
            throw new InvoiceManagementException(
                "Invoice is already cancelled.");

        invoice.Status = InvoiceStatus.Cancelled;
        invoice.UpdatedAtUtc = DateTime.UtcNow;

        _auditService.AddEvent(
            actor.Id,
            invoice.CompanyId,
            actor.Email,
            "Finance",
            "Cancel",
            "Invoice",
            invoice.Id.ToString(),
            $"Cancelled invoice {invoice.InvoiceNumber}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Map(invoice, paid);
                });
    }

    private static void EnsureValidTransition(
        InvoiceStatus currentStatus,
        InvoiceStatus requestedStatus)
    {
        var valid = currentStatus switch
        {
            InvoiceStatus.Draft =>
                requestedStatus is
                    InvoiceStatus.Issued or
                    InvoiceStatus.Cancelled,

            InvoiceStatus.Issued =>
                requestedStatus is
                    InvoiceStatus.Overdue or
                    InvoiceStatus.PartiallyPaid or
                    InvoiceStatus.Cancelled,

            InvoiceStatus.Overdue =>
                requestedStatus is
                    InvoiceStatus.PartiallyPaid or
                    InvoiceStatus.Cancelled,

            InvoiceStatus.PartiallyPaid =>
                requestedStatus is
                    InvoiceStatus.Cancelled,

            InvoiceStatus.Paid => false,

            InvoiceStatus.Cancelled => false,

            _ => false
        };

        if (!valid)
        {
            throw new InvoiceManagementException(
                $"Invalid invoice status transition: {currentStatus} -> {requestedStatus}.");
        }
    }

    private static void ValidateInvoice(
        DateOnly invoiceDate,
        DateOnly? dueDate,
        decimal subtotal,
        decimal taxAmount,
        decimal totalAmount,
        decimal exchangeRate,
        InvoiceType type)
    {
        if (!Enum.IsDefined(type))
        {
            throw new InvoiceManagementException(
                "Invoice type is invalid.");
        }

        if (dueDate.HasValue &&
            dueDate.Value < invoiceDate)
        {
            throw new InvoiceManagementException(
                "Due date cannot be earlier than invoice date.");
        }

        if (subtotal < 0)
        {
            throw new InvoiceManagementException(
                "Subtotal cannot be negative.");
        }

        if (taxAmount < 0)
        {
            throw new InvoiceManagementException(
                "Tax amount cannot be negative.");
        }

        if (totalAmount < 0)
        {
            throw new InvoiceManagementException(
                "Total amount cannot be negative.");
        }

        if (totalAmount != subtotal + taxAmount)
        {
            throw new InvoiceManagementException(
                "Total amount must equal subtotal plus tax amount.");
        }

        if (exchangeRate != 1m)
        {
            throw new InvoiceManagementException(
                "ETB is the only supported currency. Exchange rate must be 1.");
        }
    }

    private static string CleanRequired(
        string? value,
        string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvoiceManagementException(
                $"{fieldName} is required.");
        }

        return value.Trim();
    }

    private static string? Clean(
        string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string CleanCurrencyCode(
        string? value)
    {
        var currency = CleanRequired(
            value,
            "Currency code")
            .ToUpperInvariant();

        if (currency != "ETB")
        {
            throw new InvoiceManagementException(
                "Only ETB is supported. Currency code must be ETB.");
        }

        return "ETB";
    }

    private static bool IsSuperAdmin(
        User actor)
    {
        return HasRole(
            actor,
            AppRoles.SuperAdmin);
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
    private static void UpdateInvoiceStatus(Invoice invoice)
    {
        if (invoice.PaidAmount <= 0)
        {
            invoice.Status = InvoiceStatus.Issued;
            return;
        }

        if (invoice.PaidAmount >= invoice.TotalAmount)
        {
            invoice.Status = InvoiceStatus.Paid;
            return;
        }

        invoice.Status = InvoiceStatus.PartiallyPaid;
    }



    private static InvoiceResponse Map(Invoice invoice)
    {
        var paidAmount = invoice.Payments?
            .Where(p =>
                p.Status == PaymentStatus.Completed &&
                !p.IsDeleted)
            .Sum(p => p.Amount) ?? 0m;

        return Map(invoice, paidAmount);
    }
    private static PaymentResponse MapPayment(Payment payment)
    {
        return new PaymentResponse(
            payment.Id,
            payment.CompanyId,
            payment.ConstructionSiteId,
            payment.ProjectId,
            payment.InvoiceId,
            payment.Invoice?.InvoiceNumber,
            payment.VendorId,
            payment.PayrollRecordId,
            payment.PurchaseOrderId,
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
            null,
            null,
            null,
            null,
            null,
            null
        );
    }

    private static InvoiceResponse Map(
        Invoice invoice,
        decimal paidAmount)
    {
        var displayStatus = invoice.Status;

        if (displayStatus != InvoiceStatus.Draft &&
            displayStatus != InvoiceStatus.Cancelled)
        {
            if (invoice.TotalAmount > 0m &&
                paidAmount >= invoice.TotalAmount)
            {
                displayStatus = InvoiceStatus.Paid;
            }
            else if (paidAmount > 0m)
            {
                displayStatus = InvoiceStatus.PartiallyPaid;
            }
            else if (displayStatus != InvoiceStatus.Overdue)
            {
                displayStatus = InvoiceStatus.Issued;
            }
        }

        return new InvoiceResponse(
            invoice.Id,
            invoice.CompanyId,
            invoice.ConstructionSiteId,
            invoice.ProjectId,
            invoice.VendorId,
            invoice.PurchaseOrderId,
            invoice.InvoiceNumber,
            invoice.Type,
            invoice.InvoiceDate,
            invoice.DueDate,
            invoice.Subtotal,
            invoice.TaxAmount,
            invoice.TotalAmount,
            paidAmount,
            invoice.TotalAmount - paidAmount,
            invoice.CurrencyCode,
            invoice.ExchangeRate,
            displayStatus,
            invoice.Description,
            invoice.ExternalReference,
            invoice.CreatedAtUtc,
            invoice.UpdatedAtUtc,   // ← comma required

            invoice.Payments
                .OrderByDescending(p => p.PaymentDate)
                .Select(MapPayment)
                .ToList()
        );
    }
}
