using CSM.Application.Finance.Summaries;
using CSM.Application.Finance.Summaries.Dtos;
using CSM.Domain.Entities;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class FinancialSummaryService : IFinancialSummaryService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public FinancialSummaryService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<CompanyFinancialSummaryResponse> GetCompanySummaryAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Reports_FinancialSummary_View.ToString(),
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "You do not have permission to view financial summaries.");
        }

        var actor = await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new UnauthorizedAccessException();

        var isSuperAdmin = HasRole(actor, AppRoles.SuperAdmin);

        if (!isSuperAdmin && actor.CompanyId == null)
        {
            throw new InvalidOperationException(
                "The current user is not associated with a company.");
        }

        Guid? companyId = isSuperAdmin ? null : actor.CompanyId;

        if (!isSuperAdmin && !companyId.HasValue)
        {
            throw new UnauthorizedAccessException(
                "Current user is not assigned to a company.");
        }

        if (!isSuperAdmin)
        {
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId!.Value,
                cancellationToken);

            if (assignedSiteIds.Count > 0 ||
                !UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new UnauthorizedAccessException(
                    "Company-wide financial summaries are outside your assigned site scope.");
            }
        }

        // ============================================================
        // COMPANY TOTALS
        // Includes company-level records AND all site-level records.
        // ============================================================

        await EnsureCurrencyIntegrityAsync(
            companyId,
            null,
            cancellationToken);

        var totalBudget = await _dbContext.Budgets
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.Status != BudgetStatus.Cancelled &&
                x.Status != BudgetStatus.Draft &&
                !x.IsDeleted)
            .SumAsync(
                x => x.TotalAmount,
                cancellationToken);

        var totalExpenses = await _dbContext.Expenses
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                (x.Status == ExpenseStatus.Approved ||
                 x.Status == ExpenseStatus.Paid) &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount + x.TaxAmount,
                cancellationToken);

        var totalInvoiceAmount = await _dbContext.Invoices
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.Status != InvoiceStatus.Draft &&
                x.Status != InvoiceStatus.Cancelled &&
                !x.IsDeleted)
            .SumAsync(
                x => x.TotalAmount,
                cancellationToken);

        var totalPayments = await _dbContext.Payments
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var totalPettyCashBalance = await _dbContext.PettyCashAccounts
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.IsActive)
            .SumAsync(
                x => x.CurrentBalance,
                cancellationToken);

        // ============================================================
        // COMPANY RECEIVABLES
        // Client invoices minus completed incoming invoice payments.
        // ============================================================

        var outstandingReceivables =
            await _dbContext.Invoices
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.Type == InvoiceType.ClientInvoice &&
                    x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken)
            -
            await _dbContext.Payments
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.Direction == PaymentDirection.Incoming &&
                    x.Status == PaymentStatus.Completed &&
                    x.InvoiceId != null &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

        // ============================================================
        // COMPANY PAYABLES
        // Vendor bills minus completed outgoing invoice payments.
        // ============================================================

        var outstandingPayables =
            await _dbContext.Invoices
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.Type == InvoiceType.VendorBill &&
                    x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken)
            -
            await _dbContext.Payments
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.Direction == PaymentDirection.Outgoing &&
                    x.Status == PaymentStatus.Completed &&
                    x.InvoiceId != null &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

        // ============================================================
        // COMPANY NET CASH FLOW
        // Completed incoming cash minus completed outgoing cash.
        // ============================================================

        var incomingCash = await _dbContext.Payments
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.Direction == PaymentDirection.Incoming &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var outgoingCash = await _dbContext.Payments
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                x.Direction == PaymentDirection.Outgoing &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var netCashFlow = incomingCash - outgoingCash;

        // ============================================================
        // SITE BREAKDOWN
        // Each site contains ONLY its own records.
        // ============================================================

        var sites = await _dbContext.ConstructionSites
            .AsNoTracking()
            .Where(x =>
                (companyId == null || x.CompanyId == companyId) &&
                !x.IsDeleted)
            .ToListAsync(cancellationToken);

        var siteSummaries =
            new List<SiteFinancialSummaryResponse>();

        foreach (var site in sites)
        {
            var budget = await _dbContext.Budgets
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.ConstructionSiteId == site.Id &&
                    x.Status != BudgetStatus.Cancelled &&
                    x.Status != BudgetStatus.Draft &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken);

            var expenses = await _dbContext.Expenses
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.ConstructionSiteId == site.Id &&
                    (x.Status == ExpenseStatus.Approved ||
                     x.Status == ExpenseStatus.Paid) &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount + x.TaxAmount,
                    cancellationToken);

            var invoices = await _dbContext.Invoices
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    (x.ConstructionSiteId == site.Id ||
                                         (x.ConstructionSiteId == null &&
                                          x.ProjectId.HasValue &&
                                          _dbContext.Projects.Any(project =>
                                              project.Id == x.ProjectId.Value &&
                                              project.CompanyId == x.CompanyId &&
                                              project.ConstructionSiteId == site.Id &&
                                              !project.IsDeleted))) &&
                    x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken);

            var payments = await _dbContext.Payments
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    (x.InvoiceId.HasValue
                                         ? _dbContext.Invoices.Any(invoice =>
                                             invoice.Id == x.InvoiceId.Value &&
                                             invoice.CompanyId == x.CompanyId &&
                                             !invoice.IsDeleted &&
                                             (invoice.ConstructionSiteId == site.Id ||
                                              (invoice.ConstructionSiteId == null &&
                                               invoice.ProjectId.HasValue &&
                                               _dbContext.Projects.Any(project =>
                                                   project.Id == invoice.ProjectId.Value &&
                                                   project.CompanyId == invoice.CompanyId &&
                                                   project.ConstructionSiteId == site.Id &&
                                                   !project.IsDeleted))))
                                         : x.PurchaseOrderId.HasValue
                                             ? _dbContext.PurchaseOrders.Any(po =>
                                                 po.Id == x.PurchaseOrderId.Value &&
                                                 po.CompanyId == x.CompanyId &&
                                                 po.ConstructionSiteId == site.Id &&
                                                 !po.IsDeleted)
                                             : x.ConstructionSiteId == site.Id) &&
                    x.Status == PaymentStatus.Completed &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

            var pettyCash = await _dbContext.PettyCashAccounts
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    x.ConstructionSiteId == site.Id &&
                    x.IsActive)
                .SumAsync(
                    x => x.CurrentBalance,
                    cancellationToken);

            // --------------------------------------------------------
            // SITE RECEIVABLES
            // --------------------------------------------------------

            var siteOutstandingReceivables =
                await _dbContext.Invoices
                    .Where(x =>
                        (companyId == null || x.CompanyId == companyId) &&
                        (x.ConstructionSiteId == site.Id ||
                                             (x.ConstructionSiteId == null &&
                                              x.ProjectId.HasValue &&
                                              _dbContext.Projects.Any(project =>
                                                  project.Id == x.ProjectId.Value &&
                                                  project.CompanyId == x.CompanyId &&
                                                  project.ConstructionSiteId == site.Id &&
                                                  !project.IsDeleted))) &&
                        x.Type == InvoiceType.ClientInvoice &&
                        x.Status != InvoiceStatus.Draft &&
                        x.Status != InvoiceStatus.Cancelled &&
                        !x.IsDeleted)
                    .SumAsync(
                        x => x.TotalAmount,
                        cancellationToken)
                -
                await _dbContext.Payments
                    .Where(x =>
                        (companyId == null || x.CompanyId == companyId) &&
                        (x.InvoiceId.HasValue
                                             ? _dbContext.Invoices.Any(invoice =>
                                                 invoice.Id == x.InvoiceId.Value &&
                                                 invoice.CompanyId == x.CompanyId &&
                                                 !invoice.IsDeleted &&
                                                 (invoice.ConstructionSiteId == site.Id ||
                                                  (invoice.ConstructionSiteId == null &&
                                                   invoice.ProjectId.HasValue &&
                                                   _dbContext.Projects.Any(project =>
                                                       project.Id == invoice.ProjectId.Value &&
                                                       project.CompanyId == invoice.CompanyId &&
                                                       project.ConstructionSiteId == site.Id &&
                                                       !project.IsDeleted))))
                                             : x.PurchaseOrderId.HasValue
                                                 ? _dbContext.PurchaseOrders.Any(po =>
                                                     po.Id == x.PurchaseOrderId.Value &&
                                                     po.CompanyId == x.CompanyId &&
                                                     po.ConstructionSiteId == site.Id &&
                                                     !po.IsDeleted)
                                                 : x.ConstructionSiteId == site.Id) &&
                        x.Direction == PaymentDirection.Incoming &&
                        x.Status == PaymentStatus.Completed &&
                        x.InvoiceId != null &&
                        !x.IsDeleted)
                    .SumAsync(
                        x => x.Amount,
                        cancellationToken);

            // --------------------------------------------------------
            // SITE PAYABLES
            // --------------------------------------------------------

            var siteOutstandingPayables =
                await _dbContext.Invoices
                    .Where(x =>
                        (companyId == null || x.CompanyId == companyId) &&
                        (x.ConstructionSiteId == site.Id ||
                                             (x.ConstructionSiteId == null &&
                                              x.ProjectId.HasValue &&
                                              _dbContext.Projects.Any(project =>
                                                  project.Id == x.ProjectId.Value &&
                                                  project.CompanyId == x.CompanyId &&
                                                  project.ConstructionSiteId == site.Id &&
                                                  !project.IsDeleted))) &&
                        x.Type == InvoiceType.VendorBill &&
                        x.Status != InvoiceStatus.Draft &&
                        x.Status != InvoiceStatus.Cancelled &&
                        !x.IsDeleted)
                    .SumAsync(
                        x => x.TotalAmount,
                        cancellationToken)
                -
                await _dbContext.Payments
                    .Where(x =>
                        (companyId == null || x.CompanyId == companyId) &&
                        (x.InvoiceId.HasValue
                                             ? _dbContext.Invoices.Any(invoice =>
                                                 invoice.Id == x.InvoiceId.Value &&
                                                 invoice.CompanyId == x.CompanyId &&
                                                 !invoice.IsDeleted &&
                                                 (invoice.ConstructionSiteId == site.Id ||
                                                  (invoice.ConstructionSiteId == null &&
                                                   invoice.ProjectId.HasValue &&
                                                   _dbContext.Projects.Any(project =>
                                                       project.Id == invoice.ProjectId.Value &&
                                                       project.CompanyId == invoice.CompanyId &&
                                                       project.ConstructionSiteId == site.Id &&
                                                       !project.IsDeleted))))
                                             : x.PurchaseOrderId.HasValue
                                                 ? _dbContext.PurchaseOrders.Any(po =>
                                                     po.Id == x.PurchaseOrderId.Value &&
                                                     po.CompanyId == x.CompanyId &&
                                                     po.ConstructionSiteId == site.Id &&
                                                     !po.IsDeleted)
                                                 : x.ConstructionSiteId == site.Id) &&
                        x.Direction == PaymentDirection.Outgoing &&
                        x.Status == PaymentStatus.Completed &&
                        x.InvoiceId != null &&
                        !x.IsDeleted)
                    .SumAsync(
                        x => x.Amount,
                        cancellationToken);

            // --------------------------------------------------------
            // SITE NET CASH FLOW
            // --------------------------------------------------------

            var siteIncomingCash = await _dbContext.Payments
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    (x.InvoiceId.HasValue
                                         ? _dbContext.Invoices.Any(invoice =>
                                             invoice.Id == x.InvoiceId.Value &&
                                             invoice.CompanyId == x.CompanyId &&
                                             !invoice.IsDeleted &&
                                             (invoice.ConstructionSiteId == site.Id ||
                                              (invoice.ConstructionSiteId == null &&
                                               invoice.ProjectId.HasValue &&
                                               _dbContext.Projects.Any(project =>
                                                   project.Id == invoice.ProjectId.Value &&
                                                   project.CompanyId == invoice.CompanyId &&
                                                   project.ConstructionSiteId == site.Id &&
                                                   !project.IsDeleted))))
                                         : x.PurchaseOrderId.HasValue
                                             ? _dbContext.PurchaseOrders.Any(po =>
                                                 po.Id == x.PurchaseOrderId.Value &&
                                                 po.CompanyId == x.CompanyId &&
                                                 po.ConstructionSiteId == site.Id &&
                                                 !po.IsDeleted)
                                             : x.ConstructionSiteId == site.Id) &&
                    x.Direction == PaymentDirection.Incoming &&
                    x.Status == PaymentStatus.Completed &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

            var siteOutgoingCash = await _dbContext.Payments
                .Where(x =>
                    (companyId == null || x.CompanyId == companyId) &&
                    (x.InvoiceId.HasValue
                                         ? _dbContext.Invoices.Any(invoice =>
                                             invoice.Id == x.InvoiceId.Value &&
                                             invoice.CompanyId == x.CompanyId &&
                                             !invoice.IsDeleted &&
                                             (invoice.ConstructionSiteId == site.Id ||
                                              (invoice.ConstructionSiteId == null &&
                                               invoice.ProjectId.HasValue &&
                                               _dbContext.Projects.Any(project =>
                                                   project.Id == invoice.ProjectId.Value &&
                                                   project.CompanyId == invoice.CompanyId &&
                                                   project.ConstructionSiteId == site.Id &&
                                                   !project.IsDeleted))))
                                         : x.PurchaseOrderId.HasValue
                                             ? _dbContext.PurchaseOrders.Any(po =>
                                                 po.Id == x.PurchaseOrderId.Value &&
                                                 po.CompanyId == x.CompanyId &&
                                                 po.ConstructionSiteId == site.Id &&
                                                 !po.IsDeleted)
                                             : x.ConstructionSiteId == site.Id) &&
                    x.Direction == PaymentDirection.Outgoing &&
                    x.Status == PaymentStatus.Completed &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

            var siteNetCashFlow =
                siteIncomingCash - siteOutgoingCash;

            siteSummaries.Add(
                new SiteFinancialSummaryResponse
                {
                    ConstructionSiteId = site.Id,
                    ConstructionSiteName = site.Name,
                    BudgetAmount = budget,
                    ExpenseAmount = expenses,
                    InvoiceAmount = invoices,
                    PaymentAmount = payments,
                    PettyCashBalance = pettyCash,
                    OutstandingReceivables =
                        siteOutstandingReceivables,
                    OutstandingPayables =
                        siteOutstandingPayables,
                    NetCashFlow =
                        siteNetCashFlow
                });
        }

        return new CompanyFinancialSummaryResponse
        {
            TotalBudget = totalBudget,
            TotalExpenses = totalExpenses,
            TotalInvoiceAmount = totalInvoiceAmount,
            TotalPayments = totalPayments,
            TotalPettyCashBalance = totalPettyCashBalance,
            OutstandingReceivables = outstandingReceivables,
            OutstandingPayables = outstandingPayables,
            NetCashFlow = netCashFlow,
            Sites = siteSummaries
        };
    }

    public async Task<SiteFinancialSummaryResponse> GetSiteSummaryAsync(
        Guid currentUserId,
        Guid constructionSiteId,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Reports_FinancialSummary_View.ToString(),
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "You do not have permission to view financial summaries.");
        }

        var actor = await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new UnauthorizedAccessException();

        var isSuperAdmin = HasRole(actor, AppRoles.SuperAdmin);

        if (!isSuperAdmin && actor.CompanyId == null)
        {
            throw new InvalidOperationException(
                "The current user is not associated with a company.");
        }

        var site = await _dbContext.ConstructionSites
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == constructionSiteId &&
                    (isSuperAdmin || x.CompanyId == actor.CompanyId) &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new KeyNotFoundException(
                "Construction site not found.");

        var companyId = site.CompanyId;

        if (!isSuperAdmin &&
            !await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                constructionSiteId,
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "The requested site is outside your assigned site scope.");
        }

        await EnsureCurrencyIntegrityAsync(
            companyId,
            constructionSiteId,
            cancellationToken);

        var budget = await _dbContext.Budgets
            .Where(x =>
                x.CompanyId == companyId &&
                x.ConstructionSiteId == constructionSiteId &&
                x.Status != BudgetStatus.Cancelled &&
                x.Status != BudgetStatus.Draft &&
                !x.IsDeleted)
            .SumAsync(
                x => x.TotalAmount,
                cancellationToken);

        var expenses = await _dbContext.Expenses
            .Where(x =>
                x.CompanyId == companyId &&
                x.ConstructionSiteId == constructionSiteId &&
                (x.Status == ExpenseStatus.Approved ||
                 x.Status == ExpenseStatus.Paid) &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount + x.TaxAmount,
                cancellationToken);

        var invoices = await _dbContext.Invoices
            .Where(x =>
                x.CompanyId == companyId &&
                (x.ConstructionSiteId == constructionSiteId ||
                                 (x.ConstructionSiteId == null &&
                                  x.ProjectId.HasValue &&
                                  _dbContext.Projects.Any(project =>
                                      project.Id == x.ProjectId.Value &&
                                      project.CompanyId == x.CompanyId &&
                                      project.ConstructionSiteId == constructionSiteId &&
                                      !project.IsDeleted))) &&
                x.Status != InvoiceStatus.Draft &&
                x.Status != InvoiceStatus.Cancelled &&
                !x.IsDeleted)
            .SumAsync(
                x => x.TotalAmount,
                cancellationToken);

        var payments = await _dbContext.Payments
            .Where(x =>
                x.CompanyId == companyId &&
                (x.InvoiceId.HasValue
                                 ? _dbContext.Invoices.Any(invoice =>
                                     invoice.Id == x.InvoiceId.Value &&
                                     invoice.CompanyId == x.CompanyId &&
                                     !invoice.IsDeleted &&
                                     (invoice.ConstructionSiteId == constructionSiteId ||
                                      (invoice.ConstructionSiteId == null &&
                                       invoice.ProjectId.HasValue &&
                                       _dbContext.Projects.Any(project =>
                                           project.Id == invoice.ProjectId.Value &&
                                           project.CompanyId == invoice.CompanyId &&
                                           project.ConstructionSiteId == constructionSiteId &&
                                           !project.IsDeleted))))
                                 : x.PurchaseOrderId.HasValue
                                     ? _dbContext.PurchaseOrders.Any(po =>
                                         po.Id == x.PurchaseOrderId.Value &&
                                         po.CompanyId == x.CompanyId &&
                                         po.ConstructionSiteId == constructionSiteId &&
                                         !po.IsDeleted)
                                     : x.ConstructionSiteId == constructionSiteId) &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var pettyCash = await _dbContext.PettyCashAccounts
            .Where(x =>
                x.CompanyId == companyId &&
                x.ConstructionSiteId == constructionSiteId &&
                x.IsActive)
            .SumAsync(
                x => x.CurrentBalance,
                cancellationToken);

        // ============================================================
        // SITE RECEIVABLES
        // ============================================================

        var outstandingReceivables =
            await _dbContext.Invoices
                .Where(x =>
                    x.CompanyId == companyId &&
                    (x.ConstructionSiteId == constructionSiteId ||
                                     (x.ConstructionSiteId == null &&
                                      x.ProjectId.HasValue &&
                                      _dbContext.Projects.Any(project =>
                                          project.Id == x.ProjectId.Value &&
                                          project.CompanyId == x.CompanyId &&
                                          project.ConstructionSiteId == constructionSiteId &&
                                          !project.IsDeleted))) &&
                    x.Type == InvoiceType.ClientInvoice &&
                    x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken)
            -
            await _dbContext.Payments
                .Where(x =>
                    x.CompanyId == companyId &&
                    (x.InvoiceId.HasValue
                                     ? _dbContext.Invoices.Any(invoice =>
                                         invoice.Id == x.InvoiceId.Value &&
                                         invoice.CompanyId == x.CompanyId &&
                                         !invoice.IsDeleted &&
                                         (invoice.ConstructionSiteId == constructionSiteId ||
                                          (invoice.ConstructionSiteId == null &&
                                           invoice.ProjectId.HasValue &&
                                           _dbContext.Projects.Any(project =>
                                               project.Id == invoice.ProjectId.Value &&
                                               project.CompanyId == invoice.CompanyId &&
                                               project.ConstructionSiteId == constructionSiteId &&
                                               !project.IsDeleted))))
                                     : x.PurchaseOrderId.HasValue
                                         ? _dbContext.PurchaseOrders.Any(po =>
                                             po.Id == x.PurchaseOrderId.Value &&
                                             po.CompanyId == x.CompanyId &&
                                             po.ConstructionSiteId == constructionSiteId &&
                                             !po.IsDeleted)
                                         : x.ConstructionSiteId == constructionSiteId) &&
                    x.Direction == PaymentDirection.Incoming &&
                    x.Status == PaymentStatus.Completed &&
                    x.InvoiceId != null &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

        // ============================================================
        // SITE PAYABLES
        // ============================================================

        var outstandingPayables =
            await _dbContext.Invoices
                .Where(x =>
                    x.CompanyId == companyId &&
                    (x.ConstructionSiteId == constructionSiteId ||
                                     (x.ConstructionSiteId == null &&
                                      x.ProjectId.HasValue &&
                                      _dbContext.Projects.Any(project =>
                                          project.Id == x.ProjectId.Value &&
                                          project.CompanyId == x.CompanyId &&
                                          project.ConstructionSiteId == constructionSiteId &&
                                          !project.IsDeleted))) &&
                    x.Type == InvoiceType.VendorBill &&
                    x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.TotalAmount,
                    cancellationToken)
            -
            await _dbContext.Payments
                .Where(x =>
                    x.CompanyId == companyId &&
                    (x.InvoiceId.HasValue
                                     ? _dbContext.Invoices.Any(invoice =>
                                         invoice.Id == x.InvoiceId.Value &&
                                         invoice.CompanyId == x.CompanyId &&
                                         !invoice.IsDeleted &&
                                         (invoice.ConstructionSiteId == constructionSiteId ||
                                          (invoice.ConstructionSiteId == null &&
                                           invoice.ProjectId.HasValue &&
                                           _dbContext.Projects.Any(project =>
                                               project.Id == invoice.ProjectId.Value &&
                                               project.CompanyId == invoice.CompanyId &&
                                               project.ConstructionSiteId == constructionSiteId &&
                                               !project.IsDeleted))))
                                     : x.PurchaseOrderId.HasValue
                                         ? _dbContext.PurchaseOrders.Any(po =>
                                             po.Id == x.PurchaseOrderId.Value &&
                                             po.CompanyId == x.CompanyId &&
                                             po.ConstructionSiteId == constructionSiteId &&
                                             !po.IsDeleted)
                                         : x.ConstructionSiteId == constructionSiteId) &&
                    x.Direction == PaymentDirection.Outgoing &&
                    x.Status == PaymentStatus.Completed &&
                    x.InvoiceId != null &&
                    !x.IsDeleted)
                .SumAsync(
                    x => x.Amount,
                    cancellationToken);

        // ============================================================
        // SITE NET CASH FLOW
        // ============================================================

        var incomingCash = await _dbContext.Payments
            .Where(x =>
                x.CompanyId == companyId &&
                (x.InvoiceId.HasValue
                                 ? _dbContext.Invoices.Any(invoice =>
                                     invoice.Id == x.InvoiceId.Value &&
                                     invoice.CompanyId == x.CompanyId &&
                                     !invoice.IsDeleted &&
                                     (invoice.ConstructionSiteId == constructionSiteId ||
                                      (invoice.ConstructionSiteId == null &&
                                       invoice.ProjectId.HasValue &&
                                       _dbContext.Projects.Any(project =>
                                           project.Id == invoice.ProjectId.Value &&
                                           project.CompanyId == invoice.CompanyId &&
                                           project.ConstructionSiteId == constructionSiteId &&
                                           !project.IsDeleted))))
                                 : x.PurchaseOrderId.HasValue
                                     ? _dbContext.PurchaseOrders.Any(po =>
                                         po.Id == x.PurchaseOrderId.Value &&
                                         po.CompanyId == x.CompanyId &&
                                         po.ConstructionSiteId == constructionSiteId &&
                                         !po.IsDeleted)
                                     : x.ConstructionSiteId == constructionSiteId) &&
                x.Direction == PaymentDirection.Incoming &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var outgoingCash = await _dbContext.Payments
            .Where(x =>
                x.CompanyId == companyId &&
                (x.InvoiceId.HasValue
                                 ? _dbContext.Invoices.Any(invoice =>
                                     invoice.Id == x.InvoiceId.Value &&
                                     invoice.CompanyId == x.CompanyId &&
                                     !invoice.IsDeleted &&
                                     (invoice.ConstructionSiteId == constructionSiteId ||
                                      (invoice.ConstructionSiteId == null &&
                                       invoice.ProjectId.HasValue &&
                                       _dbContext.Projects.Any(project =>
                                           project.Id == invoice.ProjectId.Value &&
                                           project.CompanyId == invoice.CompanyId &&
                                           project.ConstructionSiteId == constructionSiteId &&
                                           !project.IsDeleted))))
                                 : x.PurchaseOrderId.HasValue
                                     ? _dbContext.PurchaseOrders.Any(po =>
                                         po.Id == x.PurchaseOrderId.Value &&
                                         po.CompanyId == x.CompanyId &&
                                         po.ConstructionSiteId == constructionSiteId &&
                                         !po.IsDeleted)
                                     : x.ConstructionSiteId == constructionSiteId) &&
                x.Direction == PaymentDirection.Outgoing &&
                x.Status == PaymentStatus.Completed &&
                !x.IsDeleted)
            .SumAsync(
                x => x.Amount,
                cancellationToken);

        var netCashFlow = incomingCash - outgoingCash;

        return new SiteFinancialSummaryResponse
        {
            ConstructionSiteId = site.Id,
            ConstructionSiteName = site.Name,
            BudgetAmount = budget,
            ExpenseAmount = expenses,
            InvoiceAmount = invoices,
            PaymentAmount = payments,
            PettyCashBalance = pettyCash,
            OutstandingReceivables = outstandingReceivables,
            OutstandingPayables = outstandingPayables,
            NetCashFlow = netCashFlow
        };
    }

    private static bool HasRole(User actor, string roleName)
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

    private async Task EnsureCurrencyIntegrityAsync(
        Guid? companyId,
        Guid? siteId,
        CancellationToken cancellationToken)
    {
        var invalidBudgets = await _dbContext.Budgets
            .AnyAsync(x =>
                (!companyId.HasValue ||
                 x.CompanyId == companyId) &&
                (!siteId.HasValue ||
                 x.ConstructionSiteId == siteId) &&
                !x.IsDeleted &&
                x.Status != BudgetStatus.Cancelled &&
                x.Status != BudgetStatus.Draft &&
                x.CurrencyCode != "ETB",
                cancellationToken);

        if (invalidBudgets)
        {
            throw new FinancialCurrencyIntegrityException(
                "Financial summary unavailable: budget currency reconciliation is required.");
        }

        var invalidExpenses = await _dbContext.Expenses
            .AnyAsync(x =>
                (!companyId.HasValue ||
                 x.CompanyId == companyId) &&
                (!siteId.HasValue ||
                 x.ConstructionSiteId == siteId) &&
                !x.IsDeleted &&
                (x.Status == ExpenseStatus.Approved ||
                 x.Status == ExpenseStatus.Paid) &&
                (x.CurrencyCode != "ETB" ||
                 x.ExchangeRate != 1m),
                cancellationToken);

        if (invalidExpenses)
        {
            throw new FinancialCurrencyIntegrityException(
                "Financial summary unavailable: expense currency reconciliation is required.");
        }

        var invalidInvoices = await _dbContext.Invoices
            .AnyAsync(x =>
                (!companyId.HasValue ||
                 x.CompanyId == companyId) &&
                !x.IsDeleted &&
                (!siteId.HasValue ||
                 x.ConstructionSiteId == siteId ||
                 (x.ConstructionSiteId == null &&
                  x.ProjectId.HasValue &&
                  _dbContext.Projects.Any(project =>
                      project.Id == x.ProjectId.Value &&
                      project.CompanyId == x.CompanyId &&
                      project.ConstructionSiteId == siteId &&
                      !project.IsDeleted))) &&
                x.Status != InvoiceStatus.Draft &&
                x.Status != InvoiceStatus.Cancelled &&
                (x.CurrencyCode != "ETB" ||
                 x.ExchangeRate != 1m),
                cancellationToken);

        if (invalidInvoices)
        {
            throw new FinancialCurrencyIntegrityException(
                "Financial summary unavailable: invoice currency reconciliation is required.");
        }

        var invalidPayments = await _dbContext.Payments
            .AnyAsync(x =>
                (!companyId.HasValue ||
                 x.CompanyId == companyId) &&
                !x.IsDeleted &&
                x.Status == PaymentStatus.Completed &&
                (!siteId.HasValue ||
                 (x.InvoiceId.HasValue
                    ? _dbContext.Invoices.Any(invoice =>
                        invoice.Id == x.InvoiceId.Value &&
                        invoice.CompanyId == x.CompanyId &&
                        !invoice.IsDeleted &&
                        (invoice.ConstructionSiteId == siteId ||
                         (invoice.ConstructionSiteId == null &&
                          invoice.ProjectId.HasValue &&
                          _dbContext.Projects.Any(project =>
                              project.Id == invoice.ProjectId.Value &&
                              project.CompanyId == invoice.CompanyId &&
                              project.ConstructionSiteId == siteId &&
                              !project.IsDeleted))))
                    : x.PurchaseOrderId.HasValue
                        ? _dbContext.PurchaseOrders.Any(po =>
                            po.Id == x.PurchaseOrderId.Value &&
                            po.CompanyId == x.CompanyId &&
                            po.ConstructionSiteId == siteId &&
                            !po.IsDeleted)
                        : x.ConstructionSiteId == siteId)) &&
                (x.CurrencyCode != "ETB" ||
                 x.ExchangeRate != 1m),
                cancellationToken);

        if (invalidPayments)
        {
            throw new FinancialCurrencyIntegrityException(
                "Financial summary unavailable: payment currency reconciliation is required.");
        }
    }

}