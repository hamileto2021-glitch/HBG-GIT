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

    public ExecutiveDashboardService(ApplicationDbContext context)
    {
        _context = context;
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

        var financialTotals = await _context.Users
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
                    .Sum(x => (decimal?)x.Amount) ?? 0m
            })
            .SingleAsync(cancellationToken);

        var totalBudget = financialTotals.TotalBudget;
        var totalExpenses = financialTotals.TotalExpenses;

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

        var operationalMetrics = await _context.Users
            .AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(_ => new
            {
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
                         authorizedSiteIds.Contains(x.ConstructionSiteId))),

                OpenSafetyIncidents = _context.SafetyIncidents
                    .Count(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        x.Status != Domain.Enums.SafetyIncidentStatus.Resolved &&
                        (!isSiteScoped ||
                         authorizedSiteIds.Contains(x.ConstructionSiteId)))
            })
            .SingleAsync(cancellationToken);

        var totalEmployees = operationalMetrics.TotalEmployees;
        var lowStockItems = operationalMetrics.LowStockItems;
        var openSafetyIncidents = operationalMetrics.OpenSafetyIncidents;


        var purchaseOrders = await _context.PurchaseOrders
            .AsNoTracking()
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                    authorizedSiteIds.Contains(x.ConstructionSiteId)) &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Draft &&
                x.Status != Domain.Enums.PurchaseOrderStatus.PendingApproval &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Cancelled &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Closed)
            .Select(x => new
            {
                x.Id,
                x.PurchaseOrderNumber,
                x.TotalAmount,
                VendorName = x.Vendor.Name,
                SiteName = x.ConstructionSite.Name
            })
            .ToListAsync(cancellationToken);

        var purchaseOrderIds = purchaseOrders
            .Select(x => x.Id)
            .ToArray();

        var directPayments = await _context.Payments
            .AsNoTracking()
            .Where(p =>
                p.PurchaseOrderId.HasValue &&
                purchaseOrderIds.Contains(p.PurchaseOrderId.Value) &&
                p.Status == Domain.Enums.PaymentStatus.Completed &&
                p.Direction == Domain.Enums.PaymentDirection.Outgoing)
            .GroupBy(p => p.PurchaseOrderId!.Value)
            .Select(g => new
            {
                PurchaseOrderId = g.Key,
                PaidAmount = g.Sum(p => p.Amount)
            })
            .ToDictionaryAsync(
                x => x.PurchaseOrderId,
                x => x.PaidAmount,
                cancellationToken);

        var invoicePurchaseOrders = await _context.Invoices
            .AsNoTracking()
            .Where(invoice =>
                invoice.PurchaseOrderId.HasValue &&
                purchaseOrderIds.Contains(invoice.PurchaseOrderId.Value))
            .Select(invoice => new
            {
                InvoiceId = invoice.Id,
                PurchaseOrderId = invoice.PurchaseOrderId!.Value
            })
            .ToListAsync(cancellationToken);

        var invoiceIds = invoicePurchaseOrders
            .Select(invoice => invoice.InvoiceId)
            .ToArray();

        var invoicePaymentRows = await _context.Payments
            .AsNoTracking()
            .Where(payment =>
                payment.PurchaseOrderId == null &&
                payment.InvoiceId.HasValue &&
                invoiceIds.Contains(payment.InvoiceId.Value) &&
                payment.Status == Domain.Enums.PaymentStatus.Completed &&
                payment.Direction == Domain.Enums.PaymentDirection.Outgoing)
            .Select(payment => new
            {
                InvoiceId = payment.InvoiceId!.Value,
                payment.Amount
            })
            .ToListAsync(cancellationToken);

        var purchaseOrderByInvoiceId = invoicePurchaseOrders
            .ToDictionary(invoice => invoice.InvoiceId, invoice => invoice.PurchaseOrderId);

        var invoicePayments = invoicePaymentRows
            .GroupBy(payment => purchaseOrderByInvoiceId[payment.InvoiceId])
            .ToDictionary(
                group => group.Key,
                group => group.Sum(payment => payment.Amount));

        var purchaseOrderPaymentReminders = purchaseOrders
            .Select(po =>
            {
                directPayments.TryGetValue(po.Id, out var directPaid);
                invoicePayments.TryGetValue(po.Id, out var invoicePaid);

                var outstanding = Math.Max(
                    0m, po.TotalAmount - directPaid - invoicePaid);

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

        var remainingMaterialLines = await _context.PurchaseOrderLines
            .AsNoTracking()
            .Where(line =>
                purchaseOrderIds.Contains(line.PurchaseOrderId) &&
                line.OrderedQuantity > line.ReceivedQuantity)
            .Select(line => new
            {
                line.PurchaseOrderId,
                RemainingQuantity =
                    line.OrderedQuantity - line.ReceivedQuantity,
                MaterialName = line.Material.Name
            })
            .ToListAsync(cancellationToken);

        var materialRemindersByOrder = remainingMaterialLines
            .GroupBy(line => line.PurchaseOrderId)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    LineCount = group.Count(),
                    TotalRemainingQuantity =
                        group.Sum(line => line.RemainingQuantity),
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