using CSM.Infrastructure.Security;
using CSM.Application.Finance.Summaries;
using CSM.Application.Dashboard;
using CSM.Application.Dashboard.Dtos;
using CSM.Domain.Constants;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ExecutiveDashboardService
    : IExecutiveDashboardService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ExecutiveDashboardService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<ExecutiveDashboardResponse> GetAsync(
        Guid? companyId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var actor = await _context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException(
                "The authenticated user was not found.");

        var isEmployee = actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                AppRoles.Employee,
                StringComparison.OrdinalIgnoreCase));

        var isSuperAdmin = actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        List<Guid> authorizedSiteIds = isSuperAdmin
            ? []
            : await _context.UserSiteAccesses
                .AsNoTracking()
                .Where(x =>
                    x.UserId == userId &&
                    (isSuperAdmin || x.CompanyId == companyId) &&
                    x.IsActive &&
                    !x.IsDeleted &&
                    x.Site.IsActive &&
                    !x.Site.IsDeleted)
                .Select(x => x.SiteId)
                .Distinct()
                .ToListAsync(cancellationToken);
        if (!isSuperAdmin && !companyId.HasValue)
            throw new InvalidOperationException("A company is required for non-SuperAdmin dashboard access.");

        var isSiteScoped = !isSuperAdmin &&
            (authorizedSiteIds.Count > 0 ||
             !UserSiteScope.HasCompanyWideSiteAccess(actor));
        List<Guid> authorizedProjectIds = isSiteScoped
            ? await _context.Projects
                .AsNoTracking()
                .Where(x =>
                    (isSuperAdmin || x.CompanyId == companyId) &&
                    authorizedSiteIds.Contains(x.ConstructionSiteId))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken)
            : [];

        var permissions = (await _permissionEvaluator
            .GetPermissionsAsync(userId, cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var canViewFinancial = permissions.Contains(
            "Reports_FinancialSummary_View");

        var canViewPayments = permissions.Contains(
            "Finance_Payment_View");

        var invalidBudgetCurrency =
            canViewFinancial && await _context.Budgets
            .AsNoTracking()
            .AnyAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                 (x.ConstructionSiteId.HasValue &&
                  authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                 (x.ProjectId.HasValue &&
                  authorizedProjectIds.Contains(x.ProjectId.Value))) &&
                x.CurrencyCode != "ETB",
                cancellationToken);

        if (invalidBudgetCurrency)
        {
            throw new FinancialCurrencyIntegrityException(
                "Dashboard unavailable: budget currency reconciliation is required.");
        }

        var invalidExpenseCurrency =
            canViewFinancial && await _context.Expenses
            .AsNoTracking()
            .AnyAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                 (x.ConstructionSiteId.HasValue &&
                  authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                 (x.ProjectId.HasValue &&
                  authorizedProjectIds.Contains(x.ProjectId.Value))) &&
                (x.CurrencyCode != "ETB" ||
                 x.ExchangeRate != 1m),
                cancellationToken);

        if (invalidExpenseCurrency)
        {
            throw new FinancialCurrencyIntegrityException(
                "Dashboard unavailable: expense currency reconciliation is required.");
        }

        var projectStatusCounts = await _context.Projects
            .AsNoTracking()
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.ConstructionSiteId)))
            .GroupBy(x => x.Status == Domain.Enums.ProjectStatus.Completed)
            .Select(group => new
            {
                IsCompleted = group.Key,
                Count = group.Count()
            })
            .ToDictionaryAsync(
                x => x.IsCompleted,
                x => x.Count,
                cancellationToken);

        var activeProjects = projectStatusCounts
            .GetValueOrDefault(false);

        var completedProjects = projectStatusCounts
            .GetValueOrDefault(true);

        var dashboardMetrics = await _context.Users
            .AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(_ => new
            {
                TotalBudget = _context.Budgets
                    .Where(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        (!isSiteScoped ||
                         (x.ConstructionSiteId.HasValue &&
                          authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                         (x.ProjectId.HasValue &&
                          authorizedProjectIds.Contains(x.ProjectId.Value))))
                    .Sum(x => (decimal?)x.TotalAmount) ?? 0m,

                TotalExpenses = _context.Expenses
                    .Where(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        (!isSiteScoped ||
                         (x.ConstructionSiteId.HasValue &&
                          authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                         (x.ProjectId.HasValue &&
                          authorizedProjectIds.Contains(x.ProjectId.Value))))
                    .Sum(x => (decimal?)x.Amount) ?? 0m,

                TotalEmployees = isEmployee
                    ? (int?)null
                    : isSiteScoped
                        ? _context.SiteAssignments
                            .Where(x =>
                                (isSuperAdmin || x.CompanyId == companyId) &&
                                authorizedSiteIds.Contains(x.ConstructionSiteId) &&
                                x.StartDate <= DateOnly.FromDateTime(DateTime.UtcNow) &&
                                (!x.EndDate.HasValue ||
                                 x.EndDate.Value >= DateOnly.FromDateTime(DateTime.UtcNow)))
                            .Select(x => x.EmployeeId)
                            .Distinct()
                            .Count()
                        : _context.Employees
                            .Count(x => isSuperAdmin || x.CompanyId == companyId),

                LowStockItems = _context.StockItems
                    .Count(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        x.QuantityOnHand <= x.ReorderLevel &&
                        (!isSiteScoped ||
                         (x.ConstructionSiteId.HasValue && authorizedSiteIds.Contains(x.ConstructionSiteId.Value)))),

                OpenSafetyIncidents = _context.SafetyIncidents
                    .Count(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        x.Status != Domain.Enums.SafetyIncidentStatus.Resolved &&
                        (!isSiteScoped ||
                         authorizedSiteIds.Contains(x.ConstructionSiteId)))
            })
            .SingleAsync(cancellationToken);

        var totalBudget = dashboardMetrics.TotalBudget;
        var totalExpenses = dashboardMetrics.TotalExpenses;
        var totalEmployees = dashboardMetrics.TotalEmployees;
        var lowStockItems = dashboardMetrics.LowStockItems;
        var openSafetyIncidents = dashboardMetrics.OpenSafetyIncidents;

        var budgetUtilization = totalBudget == 0
            ? 0
            : Math.Round((totalExpenses / totalBudget) * 100, 2);

        var openDelays = await _context.ProjectDelays
            .CountAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                !x.IsResolved &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.Project.ConstructionSiteId)),
                cancellationToken);

        var purchaseOrders = await _context.PurchaseOrders
            .AsNoTracking()
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                    (x.ConstructionSiteId.HasValue && authorizedSiteIds.Contains(x.ConstructionSiteId.Value))) &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Draft &&
                x.Status != Domain.Enums.PurchaseOrderStatus.PendingApproval &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Cancelled &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Closed)
            .Select(x => new
            {
                x.Id,
                x.PurchaseOrderNumber,
                x.TotalAmount,
                x.CompanyId,
                x.CurrencyCode,
                x.ExchangeRate,
                VendorName = x.Vendor.Name,
                SiteName = x.ConstructionSite == null ? "Company" : x.ConstructionSite.Name
            })
            .ToListAsync(cancellationToken);

        if (canViewPayments && purchaseOrders.Any(x =>
                x.CurrencyCode != "ETB" ||
                x.ExchangeRate != 1m))
        {
            throw new FinancialCurrencyIntegrityException(
                "Dashboard unavailable: purchase order currency reconciliation is required.");
        }

        var purchaseOrderIds = purchaseOrders
            .Select(x => x.Id)
            .ToArray();

        var purchaseOrderPaymentQuery = _context.Payments
            .AsNoTracking()
            .Where(payment =>
                (isSuperAdmin || payment.CompanyId == companyId) &&
                payment.Status == Domain.Enums.PaymentStatus.Completed &&
                payment.Direction == Domain.Enums.PaymentDirection.Outgoing &&
                (
                    (payment.PurchaseOrderId.HasValue &&
                     purchaseOrderIds.Contains(payment.PurchaseOrderId.Value) &&
                     payment.PurchaseOrder!.CompanyId == payment.CompanyId)
                    ||
                    (payment.PurchaseOrderId == null &&
                     payment.InvoiceId.HasValue &&
                     payment.Invoice!.CompanyId == payment.CompanyId &&
                     payment.Invoice.PurchaseOrderId.HasValue &&
                     payment.Invoice.PurchaseOrder!.CompanyId == payment.CompanyId &&
                     purchaseOrderIds.Contains(
                         payment.Invoice.PurchaseOrderId.Value))
                ));

        if (canViewPayments &&
            await purchaseOrderPaymentQuery.AnyAsync(
                payment =>
                    payment.CurrencyCode != "ETB" ||
                    payment.ExchangeRate != 1m ||
                    (payment.InvoiceId.HasValue &&
                     (payment.Invoice!.CurrencyCode != "ETB" ||
                      payment.Invoice.ExchangeRate != 1m)),
                cancellationToken))
        {
            throw new FinancialCurrencyIntegrityException(
                "Dashboard unavailable: purchase order payment currency reconciliation is required.");
        }

        var purchaseOrderPayments =
            await purchaseOrderPaymentQuery
            .GroupBy(payment =>
                payment.PurchaseOrderId ??
                payment.Invoice!.PurchaseOrderId!.Value)
            .Select(group => new
            {
                PurchaseOrderId = group.Key,
                PaidAmount = group.Sum(payment => payment.Amount)
            })
            .ToDictionaryAsync(
                x => x.PurchaseOrderId,
                x => x.PaidAmount,
                cancellationToken);

        var purchaseOrderPaymentReminders = purchaseOrders
            .Select(po =>
            {
                purchaseOrderPayments.TryGetValue(
                    po.Id,
                    out var paidAmount);

                var outstanding = Math.Max(
                    0m, po.TotalAmount - paidAmount);

                return new PurchaseOrderReminderResponse(
                    po.Id,
                    po.PurchaseOrderNumber,
                    po.VendorName,
                    po.SiteName,
                    outstanding,
                    0,
                    0m,
                    []);
            })
            .Where(x => x.OutstandingAmount > 0m)
            .ToList();

        var remainingMaterialGroups = await _context.PurchaseOrderLines
            .AsNoTracking()
            .Where(line =>
                purchaseOrderIds.Contains(line.PurchaseOrderId) &&
                line.OrderedQuantity > line.ReceivedQuantity)
            .GroupBy(line => new
            {
                line.PurchaseOrderId,
                MaterialName = line.Material.Name
            })
            .Select(group => new
            {
                group.Key.PurchaseOrderId,
                group.Key.MaterialName,
                LineCount = group.Count(),
                TotalRemainingQuantity = group.Sum(line =>
                    line.OrderedQuantity - line.ReceivedQuantity)
            })
            .ToListAsync(cancellationToken);

        var materialRemindersByOrder = remainingMaterialGroups
            .GroupBy(line => line.PurchaseOrderId)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    LineCount = group.Sum(line => line.LineCount),
                    TotalRemainingQuantity =
                        group.Sum(line => line.TotalRemainingQuantity),
                    MaterialNames = group
                        .Select(line => line.MaterialName)
                        .Distinct()
                        .ToList()
                });

        var purchaseOrderMaterialReminders = purchaseOrders
            .Where(po => materialRemindersByOrder.ContainsKey(po.Id))
            .Select(po =>
            {
                var remaining = materialRemindersByOrder[po.Id];

                return new PurchaseOrderReminderResponse(
                    po.Id,
                    po.PurchaseOrderNumber,
                    po.VendorName,
                    po.SiteName,
                    0m,
                    remaining.LineCount,
                    remaining.TotalRemainingQuantity,
                    remaining.MaterialNames);
            })
            .ToList();

        return new ExecutiveDashboardResponse(
            activeProjects,
            completedProjects,
            totalBudget,
            totalExpenses,
            budgetUtilization,
            openDelays,
            totalEmployees,
            lowStockItems,
            openSafetyIncidents,
            DateTime.UtcNow,
            purchaseOrderPaymentReminders,
            purchaseOrderMaterialReminders);
    }
}