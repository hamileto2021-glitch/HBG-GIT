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

        var activeProjects = await _context.Projects
            .CountAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                x.Status != Domain.Enums.ProjectStatus.Completed &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.ConstructionSiteId)),
                cancellationToken);

        var completedProjects = await _context.Projects
            .CountAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                x.Status == Domain.Enums.ProjectStatus.Completed &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.ConstructionSiteId)),
                cancellationToken);

        var totalBudget = await _context.Budgets
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                 (x.ConstructionSiteId.HasValue &&
                  authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                 (x.ProjectId.HasValue &&
                  authorizedProjectIds.Contains(x.ProjectId.Value))))
            .SumAsync(x => (decimal?)x.TotalAmount ?? 0,
                cancellationToken);

        var totalExpenses = await _context.Expenses
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                (!isSiteScoped ||
                 (x.ConstructionSiteId.HasValue &&
                  authorizedSiteIds.Contains(x.ConstructionSiteId.Value)) ||
                 (x.ProjectId.HasValue &&
                  authorizedProjectIds.Contains(x.ProjectId.Value))))
            .SumAsync(x => (decimal?)x.Amount ?? 0,
                cancellationToken);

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

        int? totalEmployees = null;
        if (!isEmployee)
        {
            totalEmployees = isSiteScoped
                ? await _context.SiteAssignments
                    .Where(x =>
                        (isSuperAdmin || x.CompanyId == companyId) &&
                        authorizedSiteIds.Contains(x.ConstructionSiteId) &&
                        x.StartDate <= DateOnly.FromDateTime(DateTime.UtcNow) &&
                        (!x.EndDate.HasValue ||
                         x.EndDate.Value >= DateOnly.FromDateTime(DateTime.UtcNow)))
                    .Select(x => x.EmployeeId)
                    .Distinct()
                    .CountAsync(cancellationToken)
                : await _context.Employees
                    .CountAsync(
                        x => (isSuperAdmin || x.CompanyId == companyId),
                        cancellationToken);
        }

        var lowStockItems = await _context.StockItems
            .CountAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                x.QuantityOnHand <= x.ReorderLevel &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.ConstructionSiteId)),
                cancellationToken);

        var openSafetyIncidents = await _context.SafetyIncidents
            .CountAsync(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                x.Status != Domain.Enums.SafetyIncidentStatus.Resolved &&
                (!isSiteScoped ||
                 authorizedSiteIds.Contains(x.ConstructionSiteId)),
                cancellationToken);


        var purchaseOrders = await _context.PurchaseOrders
            .AsNoTracking()
            .Where(x =>
                (isSuperAdmin || x.CompanyId == companyId) &&
                !x.IsDeleted &&
                (!isSiteScoped ||
                    authorizedSiteIds.Contains(x.ConstructionSiteId)) &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Draft &&
                x.Status != Domain.Enums.PurchaseOrderStatus.PendingApproval &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Cancelled &&
                x.Status != Domain.Enums.PurchaseOrderStatus.Closed)
            .Include(x => x.Vendor)
            .Include(x => x.ConstructionSite)
            .Include(x => x.Lines)
        .ThenInclude(line => line.Material)
            .Include(x => x.Payments)
            .Include(x => x.Invoices)
                .ThenInclude(x => x.Payments)
            .ToListAsync(cancellationToken);

        var purchaseOrderPaymentReminders = purchaseOrders
            .Select(po =>
            {
                var directPaid = po.Payments
                    .Where(p => !p.IsDeleted &&
                                p.Status == Domain.Enums.PaymentStatus.Completed &&
                                p.Direction == Domain.Enums.PaymentDirection.Outgoing)
                    .Sum(p => p.Amount);

                var invoicePaid = po.Invoices
                    .Where(i => !i.IsDeleted)
                    .SelectMany(i => i.Payments)
                    .Where(p => !p.IsDeleted &&
                                p.Status == Domain.Enums.PaymentStatus.Completed &&
                                p.Direction == Domain.Enums.PaymentDirection.Outgoing)
                    .Sum(p => p.Amount);

                var outstanding = Math.Max(
                    0m, po.TotalAmount - directPaid - invoicePaid);

                return new PurchaseOrderReminderResponse(
                    po.Id,
                    po.PurchaseOrderNumber,
                    po.Vendor.Name,
                    po.ConstructionSite.Name,
                    outstanding,
                    0,
                    0m,
                    []);
            })
            .Where(x => x.OutstandingAmount > 0m)
            .ToList();

        var purchaseOrderMaterialReminders = purchaseOrders
            .Select(po =>
            {
                var remainingLines = po.Lines
                    .Where(line => !line.IsDeleted)
                    .Select(line => Math.Max(
                        0m, line.OrderedQuantity - line.ReceivedQuantity))
                    .Where(quantity => quantity > 0m)
                    .ToList();

                return new PurchaseOrderReminderResponse(
                    po.Id,
                    po.PurchaseOrderNumber,
                    po.Vendor.Name,
                    po.ConstructionSite.Name,
                    0m,
                    remainingLines.Count,
                    remainingLines.Sum(),
                    po.Lines
                        .Where(line =>
                            !line.IsDeleted &&
                            line.OrderedQuantity > line.ReceivedQuantity)
                        .Select(line => line.Material.Name)
                        .Distinct()
                        .ToList());
            })
            .Where(x => x.RemainingMaterialLineCount > 0)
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