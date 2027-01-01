using CSM.Application.Finance.Summaries;
using CSM.Application.Common.Exceptions;
using CSM.Application.Reporting;
using CSM.Application.Reporting.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

/// <summary>
/// Every report is built from ONE calculation (LoadRawBySiteAsync), so the
/// dashboards, the company summary, the site summaries and the total always
/// agree, and the total is exactly company level + sites.
///
/// THE RULES
///
///  1. Budget    Approved, Active and Closed budgets.
///
///  2. Expenses  = expense records + paid payroll + petty cash out
///       expense records  Approved and Paid expenses, including tax.
///       paid payroll     Payroll that has been paid, by either route:
///                          - completed payments linked to the payroll record
///                          - or, when the payroll was only marked as paid and
///                            has no completed payment, its net pay.
///                        Never both for the same record. A payment that has
///                        its own site keeps it; otherwise the amount is split
///                        across the sites the employee was assigned to during
///                        the pay period, by days. Days with no assignment go
///                        to company level.
///       petty cash out   Petty cash CashOut transactions.
///     Payments on vendor bills and other payments are NOT expenses.
///     Remaining = Budget - Expenses.      Used % = Expenses / Budget.
///
///  3. Invoices  Issued invoices only (not Draft, not Cancelled).
///     Invoiced               Client invoices.
///     Receivables / Payables Per invoice: total minus the COMPLETED payments
///                            on it (never below zero), then added up. This
///                            is the same sum PaymentService uses.
///
///  4. Petty cash   Opening + Cash In - Cash Out = Balance.
///     Cash In / Out are the recorded CashIn / CashOut transactions. Opening
///     is what an account was opened with (no transaction): balance - cash in
///     + cash out, never below zero.
///
///  Executive dashboard "Collected" = completed incoming client
///  invoice payments and standalone non-payroll incoming payments.
///
///  Where a record belongs
///     Every record belongs to its own site; no site = company level. A
///     payment on an invoice belongs to the invoice's effective site.
///     Otherwise a purchase order payment belongs to the purchase order's
///     site, including company-level orders with no construction site.
/// </summary>
public sealed class ReportingService : IReportingService
{
    private const string CompanyLevelKey = "";

    private readonly ApplicationDbContext _dbContext;

    public ReportingService(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    // ------------------------------------------------------------------
    // Dashboards
    // ------------------------------------------------------------------

    public async Task<ExecutiveDashboardResponse> GetExecutiveDashboardAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureHasPermission(actor, GranularPermission.Reports_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);

        return await BuildDashboardAsync(
            companyId,
            scope,
            onlySiteId: null,
            canViewFinancial: HasPermission(
                actor,
                GranularPermission.Reports_FinancialSummary_View),
            cancellationToken);
    }

    public async Task<ExecutiveDashboardResponse>
        GetSiteExecutiveDashboardAsync(
            Guid currentUserId,
            Guid constructionSiteId,
            CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureHasPermission(actor, GranularPermission.Reports_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);

        await EnsureSiteExistsAsync(
            companyId,
            constructionSiteId,
            cancellationToken);

        EnsureSiteInScope(scope, constructionSiteId);

        return await BuildDashboardAsync(
            companyId,
            scope,
            onlySiteId: constructionSiteId,
            canViewFinancial: HasPermission(
                actor,
                GranularPermission.Reports_FinancialSummary_View),
            cancellationToken);
    }

    private async Task<ExecutiveDashboardResponse> BuildDashboardAsync(
        Guid? companyId,
        Scope scope,
        Guid? onlySiteId,
        bool canViewFinancial,
        CancellationToken cancellationToken)
    {
        var rawBySite = canViewFinancial
            ? await LoadRawBySiteAsync(companyId, cancellationToken)
            : new Dictionary<string, Raw>();

        bool KeyInScope(string key)
        {
            if (onlySiteId.HasValue)
            {
                return key == onlySiteId.Value.ToString();
            }

            return key == CompanyLevelKey
                ? scope.All
                : scope.Includes(Guid.Parse(key));
        }

        var total = new Raw();

        foreach (var (key, raw) in rawBySite)
        {
            if (KeyInScope(key))
            {
                total.Add(raw);
            }
        }

        var sites = (await _dbContext.ConstructionSites
                .AsNoTracking()
                .Where(s => (!companyId.HasValue || s.CompanyId == companyId.Value) && !s.IsDeleted)
                .Select(s => new { s.Id, s.Status, s.IsActive })
                .ToListAsync(cancellationToken))
            .Where(s => onlySiteId.HasValue
                ? s.Id == onlySiteId.Value
                : scope.Includes(s.Id))
            .ToList();

        var projects = (await _dbContext.Projects
                .AsNoTracking()
                .Where(p => (!companyId.HasValue || p.CompanyId == companyId.Value) && !p.IsDeleted)
                .Select(p => new
                {
                    p.Status,
                    p.ContractValue,
                    p.ConstructionSiteId
                })
                .ToListAsync(cancellationToken))
            .Where(p => onlySiteId.HasValue
                ? p.ConstructionSiteId == onlySiteId.Value
                : scope.Includes(p.ConstructionSiteId))
            .ToList();

        if (canViewFinancial)
        {
            total.EnsureCurrencyIntegrity();
        }

        return new ExecutiveDashboardResponse(
            sites.Count,
            sites.Count(s => s.IsActive),
            projects.Count,
            projects.Sum(p => p.ContractValue),
            total.Budget,
            total.Spent,
            total.ClientInvoiced,
            total.PaymentsIn,
            total.ClientOutstanding,
            sites
                .GroupBy(s => s.Status)
                .ToDictionary(g => g.Key, g => g.Count()),
            projects
                .GroupBy(p => p.Status)
                .ToDictionary(g => g.Key, g => g.Count()));
    }

    // ------------------------------------------------------------------
    // Financial summaries
    // ------------------------------------------------------------------

    /// <summary>Company-level records (not tied to a site).</summary>
    public async Task<FinancialSummaryResponse> GetFinancialSummaryAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureHasPermission(
            actor,
            GranularPermission.Reports_FinancialSummary_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);

        // Company-level figures are not tied to any site, so only users with
        // company-wide access may see them.
        if (!scope.All)
        {
            throw new ReportingManagementException(
                "You are not authorized to view company-level financial reports.");
        }

        var rawBySite = await LoadRawBySiteAsync(companyId, cancellationToken);

        var raw = rawBySite.GetValueOrDefault(CompanyLevelKey) ?? new Raw();

        return ToResponse(raw);
    }

    public async Task<FinancialSummaryResponse>
        GetSiteFinancialSummaryAsync(
            Guid currentUserId,
            Guid constructionSiteId,
            CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureHasPermission(
            actor,
            GranularPermission.Reports_FinancialSummary_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);

        await EnsureSiteExistsAsync(
            companyId,
            constructionSiteId,
            cancellationToken);

        EnsureSiteInScope(scope, constructionSiteId);

        var rawBySite = await LoadRawBySiteAsync(companyId, cancellationToken);

        var raw = rawBySite.GetValueOrDefault(constructionSiteId.ToString())
                  ?? new Raw();

        return ToResponse(raw);
    }

    public async Task<AllFinancialSummaryResponse>
        GetAllFinancialSummariesAsync(
            Guid currentUserId,
            CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureHasPermission(
            actor,
            GranularPermission.Reports_FinancialSummary_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);

        // One load feeds the company summary, every site and the total.
        var rawBySite = await LoadRawBySiteAsync(companyId, cancellationToken);

        var sites = (await _dbContext.ConstructionSites
                .AsNoTracking()
                .Where(s => (!companyId.HasValue || s.CompanyId == companyId.Value) && !s.IsDeleted)
                .OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.Name, s.SiteCode })
                .ToListAsync(cancellationToken))
            .Where(s => scope.Includes(s.Id))
            .ToList();

        // Company-level figures: company-wide users only; others see zeros.
        var companyRaw = scope.All
            ? rawBySite.GetValueOrDefault(CompanyLevelKey) ?? new Raw()
            : new Raw();

        var companySummary = ToResponse(companyRaw);

        var siteSummaries = new List<SiteFinancialSummaryResponse>();

        foreach (var site in sites)
        {
            var raw = rawBySite.GetValueOrDefault(site.Id.ToString())
                      ?? new Raw();

            siteSummaries.Add(
                new SiteFinancialSummaryResponse(
                    site.Id,
                    site.Name,
                    site.SiteCode,
                    ToResponse(raw)));
        }

        // The total is the sum of the same raw figures, so it always equals
        // company + sites (plus records of deleted sites, for company-wide
        // users). Ratios are recalculated from the sums, never added.
        var total = new Raw();

        foreach (var (key, raw) in rawBySite)
        {
            var inScope = key == CompanyLevelKey
                ? scope.All
                : scope.Includes(Guid.Parse(key));

            if (inScope)
            {
                total.Add(raw);
            }
        }

        var totalSummary = ToResponse(total);

        return new AllFinancialSummaryResponse(
            companySummary,
            siteSummaries,
            totalSummary);
    }

    public async Task<ManagementReportsResponse> GetManagementReportsAsync(
        Guid currentUserId,
        Guid? constructionSiteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        EnsureHasPermission(actor, GranularPermission.Reports_View);

        var companyId = GetCompanyId(actor);
        var scope = await GetScopeAsync(actor, companyId, cancellationToken);
        if (constructionSiteId.HasValue)
        {
            await EnsureSiteExistsAsync(
                companyId,
                constructionSiteId.Value,
                cancellationToken);
            EnsureSiteInScope(scope, constructionSiteId.Value);
        }

        var sites = constructionSiteId.HasValue
            ? new[] { constructionSiteId.Value }
            : scope.SiteIds.ToArray();
        var siteScoped = constructionSiteId.HasValue || !scope.All;

        return new ManagementReportsResponse(
            HasPermission(actor, GranularPermission.Projects_View)
                ? await BuildProjectProgressReportAsync(
                    companyId,
                    sites,
                    siteScoped,
                    cancellationToken)
                : null,
            CanViewSiteOperations(actor)
                ? await BuildSiteOperationsReportAsync(
                    companyId,
                    sites,
                    siteScoped,
                    actor,
                    cancellationToken)
                : null,
            CanViewHrReports(actor)
                ? await BuildHrReportAsync(
                    companyId,
                    sites,
                    siteScoped,
                    actor,
                    cancellationToken)
                : null,
            CanViewProcurementReports(actor)
                ? await BuildProcurementReportAsync(
                    companyId,
                    sites,
                    siteScoped,
                    actor,
                    cancellationToken)
                : null,
            HasPermission(actor, GranularPermission.Compliance_View)
                ? await BuildSafetyComplianceReportAsync(
                    companyId,
                    sites,
                    siteScoped,
                    cancellationToken)
                : null);
    }

    private async Task<ManagementReportSectionResponse>
        BuildProjectProgressReportAsync(
            Guid? companyId,
            Guid[] sites,
            bool siteScoped,
            CancellationToken cancellationToken)
    {
        var projects = _dbContext.Projects
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        if (siteScoped)
        {
            projects = projects.Where(x => sites.Contains(x.ConstructionSiteId));
        }

        var projectRows = await projects
            .Select(x => new
            {
                x.Id,
                x.Status,
                x.ProgressPercentage,
                x.PlannedEndDate
            })
            .ToListAsync(cancellationToken);
        var projectIds = projectRows.Select(x => x.Id).ToArray();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var metrics = new List<ManagementReportMetricResponse>
        {
            Metric("Projects", projectRows.Count),
            Metric(
                "Average progress",
                projectRows.Count == 0
                    ? 0m
                    : projectRows.Average(x => x.ProgressPercentage),
                "percent"),
            Metric(
                "Overdue projects",
                projectRows.Count(x =>
                    x.PlannedEndDate < today &&
                    x.Status is not (ProjectStatus.Completed or
                        ProjectStatus.Closed or ProjectStatus.Cancelled)),
                hint: "Past planned end date and not completed")
        };
        var statuses = new List<ManagementReportStatusResponse>();

        AddStatusCounts(
            statuses,
            "Projects",
            projectRows.Select(x => x.Status));

        var phases = _dbContext.ProjectPhases
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                        !x.IsDeleted &&
                        projectIds.Contains(x.ProjectId));
        await AddStatusCountsAsync(
            statuses,
            "Phases",
            phases.Select(x => x.Status),
            cancellationToken);

        var milestones = _dbContext.Milestones
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                        !x.IsDeleted &&
                        projectIds.Contains(x.ProjectId));
        var milestoneGroups = await milestones
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count(),
                OverdueCount = group.Sum(x =>
                    x.PlannedDate < today &&
                    x.Status != MilestoneStatus.Completed ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        foreach (var group in milestoneGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Milestones",
                group.Status.ToString(),
                group.Count));
        }

        metrics.Add(Metric(
            "Overdue milestones",
            milestoneGroups.Sum(x => x.OverdueCount),
            hint: "Past planned date and not completed"));

        var tasks = _dbContext.WorkTasks
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                        !x.IsDeleted &&
                        projectIds.Contains(x.ProjectId));
        var taskGroups = await tasks
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count(),
                OverdueCount = group.Sum(x =>
                    x.PlannedEndDate < today &&
                    x.Status != WorkTaskStatus.Completed &&
                    x.Status != WorkTaskStatus.Cancelled ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        foreach (var group in taskGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Tasks",
                group.Status.ToString(),
                group.Count));
        }

        metrics.Add(Metric(
            "Overdue tasks",
            taskGroups.Sum(x => x.OverdueCount),
            hint: "Past planned end date and not completed"));

        var delays = _dbContext.ProjectDelays
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                        !x.IsDeleted &&
                        projectIds.Contains(x.ProjectId));
        var openDelayTotals = await delays
            .Where(x => !x.IsResolved)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                DelayDays = g.Sum(x => (int?)x.DelayDays) ?? 0
            })
            .SingleOrDefaultAsync(cancellationToken);

        metrics.Add(Metric("Open delays", openDelayTotals?.Count ?? 0));
        metrics.Add(Metric(
            "Open delay days",
            openDelayTotals?.DelayDays ?? 0,
            "days"));

        return new ManagementReportSectionResponse(metrics, statuses);
    }

    private async Task<ManagementReportSectionResponse>
        BuildSiteOperationsReportAsync(
            Guid? companyId,
            Guid[] sites,
            bool siteScoped,
            User actor,
            CancellationToken cancellationToken)
    {
        var metrics = new List<ManagementReportMetricResponse>();
        var statuses = new List<ManagementReportStatusResponse>();
        var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));

        if (HasPermission(actor, GranularPermission.Sites_View))
        {
            var sitesQuery = _dbContext.ConstructionSites
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                sitesQuery = sitesQuery.Where(x => sites.Contains(x.Id));
            }

            var siteRows = await sitesQuery
                .Select(x => x.IsActive)
                .ToListAsync(cancellationToken);
            metrics.Add(Metric("Construction sites", siteRows.Count));
            metrics.Add(Metric("Active sites", siteRows.Count(x => x)));
        }

        if (HasPermission(actor, GranularPermission.Projects_View))
        {
            var projects = _dbContext.Projects
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                projects = projects.Where(
                    x => sites.Contains(x.ConstructionSiteId));
            }

            metrics.Add(Metric(
                "Active projects",
                await projects.CountAsync(
                    x => x.Status == ProjectStatus.Active,
                    cancellationToken)));
        }

        if (HasPermission(actor, GranularPermission.Projects_DailyProgress_View))
        {
            var diaries = _dbContext.DailySiteDiaries
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            x.DiaryDate >= fromDate);
            if (siteScoped)
            {
                diaries = diaries.Where(x => sites.Contains(x.SiteId));
            }

            var diaryRows = await diaries
                .Select(x => new { x.WorkforceCount, x.DelayReason })
                .ToListAsync(cancellationToken);
            metrics.Add(Metric("Daily diaries (30 days)", diaryRows.Count));
            metrics.Add(Metric(
                "Average daily workforce",
                diaryRows.Count == 0
                    ? 0m
                    : diaryRows.Average(x => (decimal)x.WorkforceCount)));
            metrics.Add(Metric(
                "Diaries reporting delays",
                diaryRows.Count(x => !string.IsNullOrWhiteSpace(x.DelayReason))));
        }

        if (HasPermission(actor, GranularPermission.Equipment_View))
        {
            var assignments = _dbContext.EquipmentAssignments
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            !x.ReleasedAtUtc.HasValue);
            if (siteScoped)
            {
                assignments = assignments.Where(
                    x => sites.Contains(x.ConstructionSiteId));
            }

            metrics.Add(Metric(
                "Equipment currently assigned",
                await assignments.Select(x => x.EquipmentId)
                    .Distinct()
                    .CountAsync(cancellationToken)));
        }

        if (HasPermission(actor, GranularPermission.Procurement_Inventory_View))
        {
            var usage = _dbContext.DailyMaterialUsages
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            x.Date >= fromDate);
            var stock = _dbContext.StockItems
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                usage = usage.Where(x => sites.Contains(x.ConstructionSiteId));
                stock = stock.Where(x => (x.ConstructionSiteId.HasValue && sites.Contains(x.ConstructionSiteId.Value)));
            }

            var usageTotals = await usage
                .GroupBy(x => x.Unit)
                .Select(group => new
                {
                    Unit = group.Key,
                    Issued = group.Sum(x => x.QuantityIssued),
                    Used = group.Sum(x => x.QuantityUsed),
                    Returned = group.Sum(x => x.QuantityReturned),
                    Variance = group.Sum(x => x.QuantityVariance)
                })
                .ToListAsync(cancellationToken);

            foreach (var group in usageTotals)
            {
                metrics.Add(Metric(
                    $"Issued ({group.Unit}) - 30 days",
                    group.Issued,
                    "quantity"));
                metrics.Add(Metric(
                    $"Used ({group.Unit}) - 30 days",
                    group.Used,
                    "quantity"));
                metrics.Add(Metric(
                    $"Returned ({group.Unit}) - 30 days",
                    group.Returned,
                    "quantity"));
                metrics.Add(Metric(
                    $"Variance ({group.Unit}) - 30 days",
                    group.Variance,
                    "quantity"));
            }
            metrics.Add(Metric(
                "Low-stock items",
                await stock.CountAsync(
                    x => x.QuantityOnHand <= x.ReorderLevel,
                    cancellationToken)));
        }

        return new ManagementReportSectionResponse(metrics, statuses);
    }

    private async Task<ManagementReportSectionResponse>
        BuildHrReportAsync(
            Guid? companyId,
            Guid[] sites,
            bool siteScoped,
            User actor,
            CancellationToken cancellationToken)
    {
        var metrics = new List<ManagementReportMetricResponse>();
        var statuses = new List<ManagementReportStatusResponse>();
        var employees = _dbContext.Employees
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        var siteEmployeeIds = _dbContext.SiteAssignments
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                        !x.IsDeleted &&
                        (!siteScoped || sites.Contains(x.ConstructionSiteId)))
            .Select(x => x.EmployeeId)
            .Distinct();

        if (HasPermission(actor, GranularPermission.HRM_SiteAssignment_View))
        {
            var assignments = _dbContext.SiteAssignments
                .AsNoTracking()
                .Where(x =>
                    (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                    !x.IsDeleted &&
                    x.StartDate <= DateOnly.FromDateTime(DateTime.UtcNow) &&
                    (!x.EndDate.HasValue ||
                     x.EndDate >= DateOnly.FromDateTime(DateTime.UtcNow)));
            if (siteScoped)
            {
                assignments = assignments.Where(
                    x => sites.Contains(x.ConstructionSiteId));
            }

            metrics.Add(Metric(
                "Current site assignments",
                await assignments.CountAsync(cancellationToken)));
        }

        if (siteScoped)
        {
            employees = employees.Where(
                x => siteEmployeeIds.Contains(x.Id));
        }

        var employeeIds = await employees
            .Select(x => x.Id)
            .ToArrayAsync(cancellationToken);

        if (HasPermission(actor, GranularPermission.HRM_Employee_View))
        {
            metrics.Add(Metric(
                "Employees",
                await employees.CountAsync(cancellationToken)));
            await AddStatusCountsAsync(
                statuses,
                "Employees",
                employees.Select(x => x.Status),
                cancellationToken);
        }

        if (!siteScoped &&
            HasPermission(actor, GranularPermission.HRM_Contractor_View))
        {
            metrics.Add(Metric(
                "Active contractors",
                await _dbContext.Contractors
                    .CountAsync(
                        x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                             !x.IsDeleted &&
                             x.IsActive,
                        cancellationToken)));
        }

        if (!siteScoped &&
            HasPermission(actor, GranularPermission.HRM_Shift_View))
        {
            metrics.Add(Metric(
                "Active shifts",
                await _dbContext.Shifts
                    .CountAsync(
                        x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                             !x.IsDeleted &&
                             x.IsActive,
                        cancellationToken)));
        }

        var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));
        if (HasPermission(actor, GranularPermission.HRM_Attendance_View))
        {
            var attendance = _dbContext.Attendances
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            x.AttendanceDate >= fromDate);
            if (siteScoped)
            {
                attendance = attendance.Where(
                    x => x.ConstructionSiteId.HasValue &&
                    sites.Contains(x.ConstructionSiteId.Value));
            }

            var attendanceGroups = await attendance
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count(),
                    RegularHours = group.Sum(x => x.RegularHours),
                    OvertimeHours = group.Sum(x => x.OvertimeHours)
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Attendance records (30 days)",
                attendanceGroups.Sum(x => x.Count)));
            metrics.Add(Metric(
                "Regular hours (30 days)",
                attendanceGroups.Sum(x => x.RegularHours),
                "hours"));
            metrics.Add(Metric(
                "Overtime hours (30 days)",
                attendanceGroups.Sum(x => x.OvertimeHours),
                "hours"));

            foreach (var group in attendanceGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Attendance (30 days)",
                    group.Status.ToString(),
                    group.Count));
            }
        }

        if (HasPermission(actor, GranularPermission.HRM_Timesheet_View))
        {
            var timesheets = _dbContext.Timesheets
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            employeeIds.Contains(x.EmployeeId));
            var timesheetGroups = await timesheets
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count(),
                    Hours = group.Sum(x => x.TotalHours)
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Timesheets",
                timesheetGroups.Sum(x => x.Count)));
            metrics.Add(Metric(
                "Timesheet hours",
                timesheetGroups.Sum(x => x.Hours),
                "hours"));

            foreach (var group in timesheetGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Timesheets",
                    group.Status.ToString(),
                    group.Count));
            }
        }

        if (HasPermission(actor, GranularPermission.HRM_Leave_View))
        {
            var leaveRequests = _dbContext.LeaveRequests
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            employeeIds.Contains(x.EmployeeId));
            var leaveGroups = await leaveRequests
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count()
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Leave requests",
                leaveGroups.Sum(x => x.Count)));

            foreach (var group in leaveGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Leave requests",
                    group.Status.ToString(),
                    group.Count));
            }
        }

        if (HasPermission(actor, GranularPermission.HRM_Payroll_View))
        {
            var payrollRecords = _dbContext.PayrollRecords
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                            !x.IsDeleted &&
                            employeeIds.Contains(x.EmployeeId));
            var payrollGroups = await payrollRecords
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count()
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Payroll records",
                payrollGroups.Sum(x => x.Count)));

            foreach (var group in payrollGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Payroll",
                    group.Status.ToString(),
                    group.Count));
            }
        }

        return new ManagementReportSectionResponse(metrics, statuses);
    }

    private async Task<ManagementReportSectionResponse>
        BuildProcurementReportAsync(
            Guid? companyId,
            Guid[] sites,
            bool siteScoped,
            User actor,
            CancellationToken cancellationToken)
    {
        var metrics = new List<ManagementReportMetricResponse>();
        var statuses = new List<ManagementReportStatusResponse>();

        if (HasPermission(actor, GranularPermission.Procurement_MaterialRequest_View))
        {
            var requests = _dbContext.MaterialRequests
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                requests = requests.Where(
                    x => sites.Contains(x.ConstructionSiteId));
            }

            var requestGroups = await requests
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count()
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Material requests",
                requestGroups.Sum(x => x.Count)));

            foreach (var group in requestGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Material requests",
                    group.Status.ToString(),
                    group.Count));
            }
        }

        if (HasPermission(actor, GranularPermission.Procurement_PurchaseOrder_View))
        {
            var orders = _dbContext.PurchaseOrders
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            var receipts = _dbContext.GoodsReceipts
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                orders = orders.Where(
                    x => (x.ConstructionSiteId.HasValue && sites.Contains(x.ConstructionSiteId.Value)));
                receipts = receipts.Where(
                    x => (x.ConstructionSiteId.HasValue && sites.Contains(x.ConstructionSiteId.Value)));
            }

            var orderGroups = await orders
                .GroupBy(x => x.Status)
                .Select(group => new
                {
                    Status = group.Key,
                    Count = group.Count()
                })
                .ToListAsync(cancellationToken);

            metrics.Add(Metric(
                "Purchase orders",
                orderGroups.Sum(x => x.Count)));

            foreach (var group in orderGroups)
            {
                statuses.Add(new ManagementReportStatusResponse(
                    "Purchase orders",
                    group.Status.ToString(),
                    group.Count));
            }
            metrics.Add(Metric(
                "Goods receipts",
                await receipts.CountAsync(cancellationToken)));
        }

        if (HasPermission(actor, GranularPermission.Procurement_Vendor_View))
        {
            var vendorIds = _dbContext.PurchaseOrders
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                vendorIds = vendorIds.Where(
                    x => (x.ConstructionSiteId.HasValue && sites.Contains(x.ConstructionSiteId.Value)));
            }

            metrics.Add(Metric(
                "Suppliers used",
                await vendorIds.Select(x => x.VendorId)
                    .Distinct()
                    .CountAsync(cancellationToken),
                hint: "Suppliers referenced by purchase orders in this scope"));
        }

        if (HasPermission(actor, GranularPermission.Procurement_Inventory_View))
        {
            var stock = _dbContext.StockItems
                .AsNoTracking()
                .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
            if (siteScoped)
            {
                stock = stock.Where(
                    x => (x.ConstructionSiteId.HasValue && sites.Contains(x.ConstructionSiteId.Value)));
            }

            var stockTotals = await stock
                .GroupBy(_ => 1)
                .Select(group => new
                {
                    StockLines = group.Count(),
                    LowStockItems = group.Count(
                        x => x.QuantityOnHand <= x.ReorderLevel)
                })
                .SingleOrDefaultAsync(cancellationToken);

            metrics.Add(Metric(
                "Stock lines",
                stockTotals?.StockLines ?? 0));
            metrics.Add(Metric(
                "Materials in stock",
                await stock.Select(x => x.MaterialId)
                    .Distinct()
                    .CountAsync(cancellationToken)));
            metrics.Add(Metric(
                "Low-stock items",
                stockTotals?.LowStockItems ?? 0));
        }

        return new ManagementReportSectionResponse(metrics, statuses);
    }

    private async Task<ManagementReportSectionResponse>
        BuildSafetyComplianceReportAsync(
            Guid? companyId,
            Guid[] sites,
            bool siteScoped,
            CancellationToken cancellationToken)
    {
        var metrics = new List<ManagementReportMetricResponse>();
        var statuses = new List<ManagementReportStatusResponse>();
        var incidents = _dbContext.SafetyIncidents
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        var observations = _dbContext.SafetyObservations
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        var inspections = _dbContext.Inspections
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        var permits = _dbContext.Permits
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        var ncrs = _dbContext.NonConformanceReports
            .AsNoTracking()
            .Where(x => (!companyId.HasValue || x.CompanyId == companyId.Value) && !x.IsDeleted);
        if (siteScoped)
        {
            incidents = incidents.Where(x => sites.Contains(x.ConstructionSiteId));
            observations = observations.Where(x => sites.Contains(x.ConstructionSiteId));
            inspections = inspections.Where(x => sites.Contains(x.ConstructionSiteId));
            permits = permits.Where(x => sites.Contains(x.ConstructionSiteId));
            ncrs = ncrs.Where(x => sites.Contains(x.ConstructionSiteId));
        }

        var incidentGroups = await incidents
            .GroupBy(x => new { x.Status, x.Severity })
            .Select(group => new
            {
                group.Key.Status,
                group.Key.Severity,
                Count = group.Count(),
                LostTimeCount = group.Count(x => x.LostTimeIncident)
            })
            .ToListAsync(cancellationToken);

        metrics.Add(Metric(
            "Safety incidents",
            incidentGroups.Sum(x => x.Count)));

        foreach (var group in incidentGroups
                     .GroupBy(x => x.Status)
                     .Select(group => new
                     {
                         Status = group.Key,
                         Count = group.Sum(x => x.Count)
                     }))
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Incidents",
                group.Status.ToString(),
                group.Count));
        }

        foreach (var group in incidentGroups
                     .GroupBy(x => x.Severity)
                     .Select(group => new
                     {
                         Severity = group.Key,
                         Count = group.Sum(x => x.Count)
                     }))
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Incident severity",
                group.Severity.ToString(),
                group.Count));
        }

        metrics.Add(Metric(
            "Lost-time incidents",
            incidentGroups.Sum(x => x.LostTimeCount)));

        var observationGroups = await observations
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count()
            })
            .ToListAsync(cancellationToken);

        metrics.Add(Metric(
            "Safety observations",
            observationGroups.Sum(x => x.Count)));

        foreach (var group in observationGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Observations",
                group.Status.ToString(),
                group.Count));
        }

        var inspectionGroups = await inspections
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count()
            })
            .ToListAsync(cancellationToken);

        metrics.Add(Metric(
            "Inspections",
            inspectionGroups.Sum(x => x.Count)));

        foreach (var group in inspectionGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Inspections",
                group.Status.ToString(),
                group.Count));
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var permitGroups = await permits
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count(),
                ExpiredCount = group.Count(x =>
                    x.ExpiryDate < today &&
                    x.Status != PermitStatus.Revoked &&
                    x.Status != PermitStatus.Closed)
            })
            .ToListAsync(cancellationToken);

        metrics.Add(Metric(
            "Permits",
            permitGroups.Sum(x => x.Count)));
        metrics.Add(Metric(
            "Expired permits",
            permitGroups.Sum(x => x.ExpiredCount)));

        foreach (var group in permitGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Permits",
                group.Status.ToString(),
                group.Count));
        }

        var now = DateTime.UtcNow;
        var ncrGroups = await ncrs
            .GroupBy(x => x.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count(),
                OverdueCount = group.Count(x =>
                    x.DueDate < now &&
                    x.Status != NcrStatus.Closed)
            })
            .ToListAsync(cancellationToken);

        metrics.Add(Metric(
            "Non-conformance reports",
            ncrGroups.Sum(x => x.Count)));
        metrics.Add(Metric(
            "Overdue corrective actions",
            ncrGroups.Sum(x => x.OverdueCount)));

        foreach (var group in ncrGroups)
        {
            statuses.Add(new ManagementReportStatusResponse(
                "Non-conformance",
                group.Status.ToString(),
                group.Count));
        }

        return new ManagementReportSectionResponse(metrics, statuses);
    }

    private static bool CanViewSiteOperations(User actor) =>
        HasPermission(actor, GranularPermission.Sites_View) ||
        HasPermission(actor, GranularPermission.Projects_View) ||
        HasPermission(actor, GranularPermission.Projects_DailyProgress_View) ||
        HasPermission(actor, GranularPermission.Equipment_View) ||
        HasPermission(actor, GranularPermission.Procurement_Inventory_View);

    private static bool CanViewHrReports(User actor) =>
        HasPermission(actor, GranularPermission.HRM_Employee_View) ||
        HasPermission(actor, GranularPermission.HRM_Contractor_View) ||
        HasPermission(actor, GranularPermission.HRM_Shift_View) ||
        HasPermission(actor, GranularPermission.HRM_Payroll_View) ||
        HasPermission(actor, GranularPermission.HRM_SiteAssignment_View) ||
        HasPermission(actor, GranularPermission.HRM_Attendance_View) ||
        HasPermission(actor, GranularPermission.HRM_Leave_View) ||
        HasPermission(actor, GranularPermission.HRM_Timesheet_View);

    private static bool CanViewProcurementReports(User actor) =>
        HasPermission(actor, GranularPermission.Procurement_MaterialRequest_View) ||
        HasPermission(actor, GranularPermission.Procurement_PurchaseOrder_View) ||
        HasPermission(actor, GranularPermission.Procurement_Inventory_View) ||
        HasPermission(actor, GranularPermission.Procurement_Vendor_View);

    private static ManagementReportMetricResponse Metric(
        string label,
        decimal value,
        string unit = "count",
        string? hint = null) =>
        new(label, value, unit, hint);

    private static async Task AddStatusCountsAsync<TStatus>(
        ICollection<ManagementReportStatusResponse> target,
        string category,
        IQueryable<TStatus> statuses,
        CancellationToken cancellationToken)
        where TStatus : struct, Enum
    {
        var groupedStatuses = await statuses
            .GroupBy(x => x)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count()
            })
            .ToListAsync(cancellationToken);

        foreach (var group in groupedStatuses)
        {
            target.Add(new ManagementReportStatusResponse(
                category,
                group.Status.ToString(),
                group.Count));
        }
    }

    private static void AddStatusCounts<TStatus>(
        ICollection<ManagementReportStatusResponse> target,
        string category,
        IEnumerable<TStatus> statuses)
        where TStatus : struct, Enum
    {
        foreach (var group in statuses.GroupBy(x => x).OrderBy(x => x.Key))
        {
            target.Add(new ManagementReportStatusResponse(
                category,
                group.Key.ToString(),
                group.Count()));
        }
    }

    // The only place the response is built. Named arguments, so a value can
    // never land in the wrong field.
    private static FinancialSummaryResponse ToResponse(Raw r)
    {
        r.EnsureCurrencyIntegrity();

        return new FinancialSummaryResponse(
            TotalBudget: r.Budget,
            TotalExpenses: r.Spent,
            ExpenseRecords: r.Expenses,
            FuelCosts: r.FuelCosts,
            EquipmentMaintenanceCosts: r.EquipmentMaintenanceCosts,
            RentalCosts: r.RentalCosts,
            PayrollPaid: r.PayrollPaid,
            RemainingBudget: r.Budget - r.Spent,
            BudgetUsedPercent: r.Budget == 0m
                ? 0m
                : Math.Round(r.Spent / r.Budget * 100m, 2),
            TotalInvoiced: r.ClientInvoiced,
            TotalVendorBills: r.TotalVendorBills,
            PaidInvoices: r.PaidInvoices,
            TotalFinancialActivity: r.TotalFinancialActivity,
            OutstandingReceivables: r.ClientOutstanding,
            OutstandingPayables: r.VendorOutstanding,
            PurchaseOrderPayments: r.PurchaseOrderPayments,
            PettyCashOpeningBalance: r.PettyOpening,
            PettyCashIn: r.PettyIn,
            PettyCashOut: r.PettyOut,
            PettyCashBalance: r.PettyBalance,
            ActivePettyCashAccounts: r.PettyActive);
    }

    // ------------------------------------------------------------------
    // The shared calculation
    // ------------------------------------------------------------------

    private sealed class Raw
    {
        public bool HasCurrencyIntegrityViolation;

        public void EnsureCurrencyIntegrity()
        {
            if (HasCurrencyIntegrityViolation)
            {
                throw new FinancialCurrencyIntegrityException(
                    "Report unavailable: financial currency reconciliation is required.");
            }
        }

        public decimal Budget;

        // Expenses
        public decimal Expenses;      // approved and paid expense records
        public decimal FuelCosts;
        public decimal EquipmentMaintenanceCosts;
        public decimal RentalCosts;
        public decimal PayrollPaid;   // completed payroll payments
        public decimal PettyOut;      // petty cash out

        // Invoices
        public decimal ClientInvoiced;
        public decimal TotalVendorBills;
        public decimal PaidInvoices;
        public decimal NonPoInvoicePayments;
        public decimal ClientOutstanding;
        public decimal VendorOutstanding;
        public decimal PurchaseOrderPayments;

        // Completed incoming client payments (executive "Collected")
        public decimal PaymentsIn;

        // Petty cash
        public decimal PettyOpening;
        public decimal PettyIn;
        public decimal PettyBalance;
        public int PettyActive;

        // All spending.
        public decimal Spent => Expenses + PayrollPaid + PettyOut;
        public decimal TotalFinancialActivity => Spent + FuelCosts + EquipmentMaintenanceCosts + RentalCosts + PurchaseOrderPayments + NonPoInvoicePayments;

        public void Add(Raw o)
        {
            HasCurrencyIntegrityViolation |=
                o.HasCurrencyIntegrityViolation;

            Budget += o.Budget;
            Expenses += o.Expenses;
            FuelCosts += o.FuelCosts;
            EquipmentMaintenanceCosts += o.EquipmentMaintenanceCosts;
            RentalCosts += o.RentalCosts;
            PayrollPaid += o.PayrollPaid;
            PettyOut += o.PettyOut;
            ClientInvoiced += o.ClientInvoiced;
            TotalVendorBills += o.TotalVendorBills;
            PaidInvoices += o.PaidInvoices;
            NonPoInvoicePayments += o.NonPoInvoicePayments;
            ClientOutstanding += o.ClientOutstanding;
            VendorOutstanding += o.VendorOutstanding;
            PurchaseOrderPayments += o.PurchaseOrderPayments;
            PaymentsIn += o.PaymentsIn;
            PettyOpening += o.PettyOpening;
            PettyIn += o.PettyIn;
            PettyBalance += o.PettyBalance;
            PettyActive += o.PettyActive;
        }
    }

    private sealed record PayrollPaymentRow(
        Guid? PayrollRecordId,
        decimal Amount,
        Guid? Site,
        bool HasInvalidCurrency);

    private sealed record PayrollRow(
        Guid Id,
        Guid EmployeeId,
        EmployeeScope EmployeeScope,
        DateOnly PeriodStart,
        DateOnly PeriodEnd,
        PayrollStatus Status,
        decimal NetPay,
        bool HasInvalidCurrency);

    private sealed record AssignmentRow(
        Guid EmployeeId,
        Guid SiteId,
        DateOnly Start,
        DateOnly? End);

    // Company-scope payroll belongs entirely to company level.
    // Site-scope payroll is distributed only among sites assigned during
    // the payroll period. Unassigned days are redistributed proportionally.
    // If there are no assignments, the amount remains unallocated.
    private static List<(Guid? Site, decimal Amount)> AllocateByAssignment(
        decimal amount,
        PayrollRow record,
        List<AssignmentRow> assignments)
    {
        if (record.EmployeeScope == EmployeeScope.Company)
        {
            return new List<(Guid? Site, decimal Amount)>
            {
                (null, amount)
            };
        }

        var totalDays =
            record.PeriodEnd.DayNumber - record.PeriodStart.DayNumber + 1;

        if (totalDays <= 0 || assignments.Count == 0)
        {
            return new List<(Guid? Site, decimal Amount)>();
        }

        var sitesByDay = new List<Guid>?[totalDays];
        var seenSitesByDay = new HashSet<Guid>?[totalDays];

        foreach (var assignment in assignments)
        {
            var start = assignment.Start > record.PeriodStart
                ? assignment.Start
                : record.PeriodStart;

            var end = assignment.End.HasValue &&
                      assignment.End.Value < record.PeriodEnd
                ? assignment.End.Value
                : record.PeriodEnd;

            if (start > end)
            {
                continue;
            }

            for (var dayNumber = start.DayNumber;
                 dayNumber <= end.DayNumber;
                 dayNumber++)
            {
                var index = dayNumber - record.PeriodStart.DayNumber;

                sitesByDay[index] ??= new List<Guid>();
                seenSitesByDay[index] ??= new HashSet<Guid>();

                if (seenSitesByDay[index]!.Add(assignment.SiteId))
                {
                    sitesByDay[index]!.Add(assignment.SiteId);
                }
            }
        }

        var weights = new Dictionary<Guid, decimal>();

        for (var dayIndex = 0; dayIndex < totalDays; dayIndex++)
        {
            var sites = sitesByDay[dayIndex];

            if (sites == null || sites.Count == 0)
            {
                continue;
            }

            foreach (var site in sites)
            {
                weights[site] =
                    weights.GetValueOrDefault(site) + 1m / sites.Count;
            }
        }

        var totalWeight = weights.Values.Sum();

        if (totalWeight <= 0m)
        {
            return new List<(Guid? Site, decimal Amount)>();
        }

        var parts = weights
            .Select(w => ((Guid?)w.Key, w.Value))
            .ToList();

        var result = new List<(Guid? Site, decimal Amount)>();
        var allocated = 0m;

        for (var i = 0; i < parts.Count; i++)
        {
            var share = i == parts.Count - 1
                ? amount - allocated
                : Math.Round(
                    amount * parts[i].Item2 / totalWeight,
                    2);

            allocated += share;
            result.Add((parts[i].Item1, share));
        }

        return result;
    }

    // Key: "" for company-level records, otherwise the site id as text.
    private async Task<Dictionary<string, Raw>> LoadRawBySiteAsync(
        Guid? companyId,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Raw>();

        Raw For(Guid? siteId)
        {
            var key = siteId?.ToString() ?? CompanyLevelKey;

            if (!result.TryGetValue(key, out var raw))
            {
                raw = new Raw();
                result[key] = raw;
            }

            return raw;
        }

        // Budgets in force or finished (not Draft, PendingApproval, Cancelled).
        var budgets = await _dbContext.Budgets
            .AsNoTracking()
            .Where(b =>
                (!companyId.HasValue || b.CompanyId == companyId.Value) &&
                !b.IsDeleted &&
                (b.Status == BudgetStatus.Approved ||
                 b.Status == BudgetStatus.Active ||
                 b.Status == BudgetStatus.Closed))
            .GroupBy(b => b.ConstructionSiteId)
            .Select(g => new
            {
                Site = g.Key,
                Total = g.Sum(b => b.TotalAmount),
                HasInvalidCurrency = g.Any(b =>
                    b.CurrencyCode != "ETB")
            })
            .ToListAsync(cancellationToken);

        foreach (var b in budgets)
        {
            var raw = For(b.Site);
            raw.Budget += b.Total;
            raw.HasCurrencyIntegrityViolation |=
                b.HasInvalidCurrency;
        }

        // Spent = approved and paid expenses, including tax.
        var expenses = await _dbContext.Expenses
            .AsNoTracking()
            .Where(e =>
                (!companyId.HasValue || e.CompanyId == companyId.Value) &&
                !e.IsDeleted &&
                (e.Status == ExpenseStatus.Approved ||
                 e.Status == ExpenseStatus.Paid))
            .GroupBy(e => e.ConstructionSiteId)
            .Select(g => new
            {
                Site = g.Key,
                Total = g.Sum(e => e.Amount + e.TaxAmount),
                HasInvalidCurrency = g.Any(e =>
                    e.CurrencyCode != "ETB" ||
                    e.ExchangeRate != 1m)
            })
            .ToListAsync(cancellationToken);

        foreach (var e in expenses)
        {
            var raw = For(e.Site);
            raw.Expenses += e.Total;
            raw.HasCurrencyIntegrityViolation |=
                e.HasInvalidCurrency;
        }

        // Equipment fuel costs are recorded in ETB and belong to their recorded site.
        var fuelCosts = await _dbContext.EquipmentFuelLogs
            .AsNoTracking()
            .Where(f =>
                (!companyId.HasValue || f.CompanyId == companyId.Value) &&
                !f.IsDeleted)
            .GroupBy(f => f.SiteId)
            .Select(g => new
            {
                Site = g.Key,
                Total = g.Sum(f => f.TotalCost)
            })
            .ToListAsync(cancellationToken);

        foreach (var fuel in fuelCosts)
        {
            For(fuel.Site).FuelCosts += fuel.Total;
        }

        // Equipment rental costs are reported separately and only in ETB.
        var rentalCosts = await _dbContext.EquipmentRentalCosts
            .AsNoTracking()
            .Where(r =>
                (!companyId.HasValue || r.CompanyId == companyId.Value) &&
                !r.IsDeleted)
            .GroupBy(r => r.SiteId)
            .Select(g => new
            {
                Site = g.Key,
                Total = g.Sum(r => r.TotalCost),
                HasInvalidCurrency = g.Any(r =>
                    r.CurrencyCode != "ETB")
            })
            .ToListAsync(cancellationToken);

        foreach (var rental in rentalCosts)
        {
            var raw = For(rental.Site);
            raw.RentalCosts += rental.Total;
            raw.HasCurrencyIntegrityViolation |=
                rental.HasInvalidCurrency;
        }

        // Count only completed ETB maintenance work as an incurred cost.
        var maintenanceRecords = await _dbContext.EquipmentMaintenanceRecords
            .AsNoTracking()
            .Where(m =>
                (!companyId.HasValue || m.CompanyId == companyId.Value) &&
                !m.IsDeleted &&
                m.Cost.HasValue &&
                m.CompletedAtUtc.HasValue)
            .Select(m => new
            {
                m.EquipmentId,
                CompletedAt = m.CompletedAtUtc!.Value,
                Cost = m.Cost!.Value,
                HasInvalidCurrency =
                    m.CurrencyCode != "ETB"
            })
            .ToListAsync(cancellationToken);

        var maintenanceEquipmentIds = maintenanceRecords
            .Select(m => m.EquipmentId)
            .Distinct()
            .ToList();

        var equipmentAssignments = await _dbContext.EquipmentAssignments
            .AsNoTracking()
            .Where(a =>
                (!companyId.HasValue || a.CompanyId == companyId.Value) &&
                !a.IsDeleted &&
                maintenanceEquipmentIds.Contains(a.EquipmentId))
            .Select(a => new
            {
                a.EquipmentId,
                Site = a.ConstructionSiteId,
                a.AssignedAtUtc,
                a.ReleasedAtUtc
            })
            .ToListAsync(cancellationToken);

        var assignmentsByEquipment = equipmentAssignments
            .GroupBy(a => a.EquipmentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var maintenance in maintenanceRecords)
        {
            var matchingSites = assignmentsByEquipment.TryGetValue(
                    maintenance.EquipmentId,
                    out var assignments)
                ? assignments
                    .Where(a =>
                        a.AssignedAtUtc <= maintenance.CompletedAt &&
                        (!a.ReleasedAtUtc.HasValue ||
                         a.ReleasedAtUtc.Value >= maintenance.CompletedAt))
                    .Select(a => (Guid?)a.Site)
                    .Distinct()
                    .ToList()
                : new List<Guid?>();

            Guid? site = matchingSites.Count == 1
                ? matchingSites[0]
                : null;

            var raw = For(site);

            raw.EquipmentMaintenanceCosts +=
                maintenance.Cost;

            raw.HasCurrencyIntegrityViolation |=
                maintenance.HasInvalidCurrency;
        }

        // Issued invoices and their completed payments are aggregated in SQL.
        // Paid amounts deliberately include every completed linked payment,
        // regardless of direction, matching the existing reporting calculation.
        var completedInvoicePayments = _dbContext.Payments
            .AsNoTracking()
            .Where(p =>
                (!companyId.HasValue || p.CompanyId == companyId.Value) &&
                !p.IsDeleted &&
                p.Status == PaymentStatus.Completed &&
                p.InvoiceId.HasValue)
            .GroupBy(p => p.InvoiceId!.Value)
            .Select(g => new
            {
                InvoiceId = g.Key,
                Total = g.Sum(p => p.Amount),
                HasInvalidCurrency = g.Any(p =>
                    p.CurrencyCode != "ETB" ||
                    p.ExchangeRate != 1m)
            });

        var invoiceRows =
            from invoice in _dbContext.Invoices
                .AsNoTracking()
                .Where(i =>
                    (!companyId.HasValue || i.CompanyId == companyId.Value) &&
                    !i.IsDeleted &&
                    i.Status != InvoiceStatus.Cancelled &&
                    i.Status != InvoiceStatus.Draft)
            join project in _dbContext.Projects.AsNoTracking()
                on invoice.ProjectId equals (Guid?)project.Id into projectRows
            from project in projectRows.DefaultIfEmpty()
            join paid in completedInvoicePayments
                on invoice.Id equals paid.InvoiceId into paidRows
            from paid in paidRows.DefaultIfEmpty()
            select new
            {
                Site = invoice.ConstructionSiteId ??
                    (project == null
                        ? (Guid?)null
                        : (Guid?)project.ConstructionSiteId),
                invoice.Type,
                invoice.TotalAmount,
                Paid = paid == null ? 0m : paid.Total,
                HasInvalidCurrency =
                    invoice.CurrencyCode != "ETB" ||
                    invoice.ExchangeRate != 1m ||
                    (paid != null && paid.HasInvalidCurrency)
            };

        var invoiceRowList = await invoiceRows
            .ToListAsync(cancellationToken);

        var invoiceAggregates = invoiceRowList
            .GroupBy(x => x.Site)
            .Select(siteGroup => new
            {
                Site = siteGroup.Key,
                ClientInvoiced = siteGroup.Sum(x =>
                    x.Type == InvoiceType.ClientInvoice ? x.TotalAmount : 0m),
                TotalVendorBills = siteGroup.Sum(x =>
                    x.Type == InvoiceType.VendorBill ? x.TotalAmount : 0m),
                PaidInvoices = siteGroup.Sum(x => x.Paid),
                HasInvalidCurrency = siteGroup.Any(x =>
                    x.HasInvalidCurrency),
                ClientOutstanding = siteGroup.Sum(x =>
                    x.Type == InvoiceType.ClientInvoice
                        ? Math.Max(0m, x.TotalAmount - x.Paid)
                        : 0m),
                VendorOutstanding = siteGroup.Sum(x =>
                    x.Type == InvoiceType.VendorBill
                        ? Math.Max(0m, x.TotalAmount - x.Paid)
                        : 0m)
            })
            .ToList();

        foreach (var invoice in invoiceAggregates)
        {
            var raw = For(invoice.Site);
            raw.ClientInvoiced += invoice.ClientInvoiced;
            raw.TotalVendorBills += invoice.TotalVendorBills;
            raw.PaidInvoices += invoice.PaidInvoices;

            raw.HasCurrencyIntegrityViolation |=
                invoice.HasInvalidCurrency;
            raw.ClientOutstanding += invoice.ClientOutstanding;
            raw.VendorOutstanding += invoice.VendorOutstanding;
        }

        // Non-payroll payment categories are grouped in SQL by effective site.
        // Payroll payments remain separate because their site allocation uses
        // employee assignments over the payroll period.
        var paymentAggregates = await _dbContext.Payments
            .AsNoTracking()
            .Where(p =>
                (!companyId.HasValue || p.CompanyId == companyId.Value) &&
                !p.IsDeleted &&
                p.Status == PaymentStatus.Completed &&
                !p.PayrollRecordId.HasValue)
            .GroupBy(p =>
                p.Invoice != null
                    ? (p.Invoice.ConstructionSiteId ??
                        (p.Invoice.Project != null
                            ? (Guid?)p.Invoice.Project.ConstructionSiteId
                            : null))
                    : p.PurchaseOrder != null
                        ? p.PurchaseOrder.ConstructionSiteId
                        : p.ConstructionSiteId)
            .Select(g => new
            {
                Site = g.Key,
                HasInvalidCurrency = g.Any(p =>
                    p.CurrencyCode != "ETB" ||
                    p.ExchangeRate != 1m ||
                    (p.Invoice != null &&
                     (p.Invoice.CurrencyCode != "ETB" ||
                      p.Invoice.ExchangeRate != 1m)) ||
                    (p.PurchaseOrder != null &&
                     (p.PurchaseOrder.CurrencyCode != "ETB" ||
                      p.PurchaseOrder.ExchangeRate != 1m)) ||
                    (p.Invoice != null &&
                     p.Invoice.PurchaseOrder != null &&
                     (p.Invoice.PurchaseOrder.CurrencyCode != "ETB" ||
                      p.Invoice.PurchaseOrder.ExchangeRate != 1m))),
                PurchaseOrderPayments = g.Sum(p =>
                    p.Direction == PaymentDirection.Outgoing &&
                    (p.PurchaseOrderId.HasValue ||
                     (p.Invoice != null &&
                      p.Invoice.PurchaseOrderId.HasValue))
                        ? p.Amount
                        : 0m),
                NonPoInvoicePayments = g.Sum(p =>
                    p.Direction == PaymentDirection.Outgoing &&
                    p.Invoice != null &&
                    (p.Invoice.Type == InvoiceType.ClientInvoice ||
                     p.Invoice.Type == InvoiceType.VendorBill) &&
                    !p.PurchaseOrderId.HasValue &&
                    !p.Invoice.PurchaseOrderId.HasValue
                        ? p.Amount
                        : 0m),
                PaymentsIn = g.Sum(p =>
                    p.Direction == PaymentDirection.Incoming &&
                    (p.Invoice == null ||
                     p.Invoice.Type == InvoiceType.ClientInvoice)
                        ? p.Amount
                        : 0m)
            })
            .ToListAsync(cancellationToken);

        foreach (var payment in paymentAggregates)
        {
            var raw = For(payment.Site);
            raw.PurchaseOrderPayments += payment.PurchaseOrderPayments;
            raw.NonPoInvoicePayments += payment.NonPoInvoicePayments;
            raw.PaymentsIn += payment.PaymentsIn;

            raw.HasCurrencyIntegrityViolation |=
                payment.HasInvalidCurrency;
        }

        // Keep payroll payment details because their site allocation is
        // dependent on employee scope and dated site assignments.
        var payrollPayments = await _dbContext.Payments
            .AsNoTracking()
            .Where(p =>
                (!companyId.HasValue || p.CompanyId == companyId.Value) &&
                !p.IsDeleted &&
                p.Status == PaymentStatus.Completed &&
                p.PayrollRecordId.HasValue)
            .Select(p => new PayrollPaymentRow(
                p.PayrollRecordId,
                p.Amount,
                p.Invoice != null
                    ? (p.Invoice.ConstructionSiteId ??
                        (p.Invoice.Project != null
                            ? (Guid?)p.Invoice.Project.ConstructionSiteId
                            : null))
                    : p.ConstructionSiteId,
                p.CurrencyCode != "ETB" ||
                p.ExchangeRate != 1m))
            .ToListAsync(cancellationToken);

        var recordsWithPayment = payrollPayments
            .Select(p => p.PayrollRecordId!.Value)
            .ToHashSet();

        // Paid payroll. Two routes make payroll "paid": a completed payment
        // linked to the record, or the record being marked as paid with no
        // payment. Each record is counted once.
        var payrollRecords = (await _dbContext.PayrollRecords
                .AsNoTracking()
                .Where(r =>
                    (!companyId.HasValue || r.CompanyId == companyId.Value) &&
                    !r.IsDeleted &&
                    (r.Status == PayrollStatus.Paid ||
                     recordsWithPayment.Contains(r.Id)))
                .Select(r => new PayrollRow(
                    r.Id,
                    r.EmployeeId,
                    r.Employee.EmployeeScope,
                    r.PeriodStart,
                    r.PeriodEnd,
                    r.Status,
                    r.NetPay,
                    r.CurrencyCode != "ETB"))
                .ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id);

        var payrollEmployeeIds = payrollRecords.Values
            .Select(r => r.EmployeeId)
            .Distinct()
            .ToList();

        var assignmentsByEmployee = (await _dbContext.SiteAssignments
                .AsNoTracking()
                .Where(a =>
                    (!companyId.HasValue || a.CompanyId == companyId.Value) &&
                    payrollEmployeeIds.Contains(a.EmployeeId))
                .Select(a => new AssignmentRow(
                    a.EmployeeId,
                    a.ConstructionSiteId,
                    a.StartDate,
                    a.EndDate))
                .ToListAsync(cancellationToken))
            .GroupBy(a => a.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        List<AssignmentRow> AssignmentsOf(Guid employeeId) =>
            assignmentsByEmployee.TryGetValue(employeeId, out var list)
                ? list
                : new List<AssignmentRow>();

        // Route 1: completed payments linked to a payroll record.
        foreach (var payment in payrollPayments)
        {
            For(payment.Site);

            if (!payrollRecords.TryGetValue(
                    payment.PayrollRecordId!.Value,
                    out var record))
            {
                var raw = For(payment.Site);

                raw.PayrollPaid += payment.Amount;
                raw.HasCurrencyIntegrityViolation |=
                    payment.HasInvalidCurrency;

                continue;
            }

            var hasInvalidCurrency =
                payment.HasInvalidCurrency ||
                record.HasInvalidCurrency;

            // Company-scope payroll must always remain at company level.
            if (record.EmployeeScope == EmployeeScope.Company)
            {
                var raw = For(null);

                raw.PayrollPaid += payment.Amount;
                raw.HasCurrencyIntegrityViolation |=
                    hasInvalidCurrency;
                continue;
            }

            // For site-scope employees, an explicit payment site takes priority.
            if (payment.Site.HasValue)
            {
                var raw = For(payment.Site);

                raw.PayrollPaid += payment.Amount;
                raw.HasCurrencyIntegrityViolation |=
                    hasInvalidCurrency;
                continue;
            }

            foreach (var (site, amount) in AllocateByAssignment(
                         payment.Amount,
                         record,
                         AssignmentsOf(record.EmployeeId)))
            {
                var raw = For(site);

                raw.PayrollPaid += amount;
                raw.HasCurrencyIntegrityViolation |=
                    hasInvalidCurrency;
            }
        }

        // Petty cash, worked out per account so the figures always agree with
        // the balances. Only accounts of this company that are not deleted
        // are used, for the movement as well as the balance.
        var pettyMovement = await _dbContext.PettyCashTransactions
            .AsNoTracking()
            .Where(t =>
                (!companyId.HasValue || t.PettyCashAccount.CompanyId == companyId.Value) &&
                !t.PettyCashAccount.IsDeleted &&
                !t.IsDeleted &&
                t.IsApproved)
            .GroupBy(t => new
            {
                AccountId = t.PettyCashAccount.Id,
                t.TransactionType
            })
            .Select(g => new
            {
                g.Key.AccountId,
                Type = g.Key.TransactionType,
                Total = g.Sum(t => t.Amount)
            })
            .ToListAsync(cancellationToken);

        var pettyMovementByAccount = pettyMovement
            .GroupBy(m => m.AccountId)
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(m => m.Type, m => m.Total));

        var pettyAccounts = await _dbContext.PettyCashAccounts
            .AsNoTracking()
            .Where(a => (!companyId.HasValue || a.CompanyId == companyId.Value) && !a.IsDeleted)
            .Select(a => new
            {
                a.Id,
                a.ConstructionSiteId,
                a.CurrentBalance,
                a.IsActive
            })
            .ToListAsync(cancellationToken);

        foreach (var account in pettyAccounts)
        {
            var raw = For(account.ConstructionSiteId);

            pettyMovementByAccount.TryGetValue(account.Id, out var movements);

            var cashIn = movements != null &&
                         movements.TryGetValue("CashIn", out var cashInTotal)
                ? cashInTotal
                : 0m;

            var cashOut = movements != null &&
                          movements.TryGetValue("CashOut", out var cashOutTotal)
                ? cashOutTotal
                : 0m;

            // balance = opening + cash in - cash out, so the money an account
            // was opened with, which has no CashIn transaction, is
            // opening = balance - cash in + cash out.
            // It is shown as its own figure, never mixed into cash in. A
            // negative figure is left unexplained and the report page warns about it.
            var opening = Math.Max(
                0m,
                account.CurrentBalance - cashIn + cashOut);

            raw.PettyOpening += opening;
            raw.PettyIn += cashIn;
            raw.PettyOut += cashOut;
            raw.PettyBalance += account.CurrentBalance;

            if (account.IsActive)
            {
                raw.PettyActive++;
            }
        }

        return result;
    }

    // ------------------------------------------------------------------
    // Access
    // ------------------------------------------------------------------

    private sealed class Scope
    {
        public bool All { get; init; }

        public HashSet<Guid> SiteIds { get; init; } = new();

        public bool Includes(Guid? siteId) =>
            All || (siteId.HasValue && SiteIds.Contains(siteId.Value));
    }

    // Company-wide access is granted only when the user has no active
    // site assignments and holds an approved company-wide role.
    private async Task<Scope> GetScopeAsync(
        User actor,
        Guid? companyId,
        CancellationToken cancellationToken)
    {
        if (HasRole(actor, AppRoles.SuperAdmin))
        {
            return new Scope { All = true };
        }

        if (!companyId.HasValue)
        {
            throw new ReportingManagementException(
                "Current user is not assigned to a company.");
        }

        var siteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            companyId.Value,
            cancellationToken);

        if (siteIds.Count > 0)
        {
            return new Scope { SiteIds = siteIds.ToHashSet() };
        }

        return UserSiteScope.HasCompanyWideSiteAccess(actor)
            ? new Scope { All = true }
            : new Scope { SiteIds = new HashSet<Guid>() };
    }

    private static void EnsureSiteInScope(Scope scope, Guid siteId)
    {
        if (!scope.Includes(siteId))
        {
            throw new ReportingManagementException(
                "You are not assigned to this construction site.");
        }
    }

    private async Task EnsureSiteExistsAsync(
        Guid? companyId,
        Guid siteId,
        CancellationToken cancellationToken)
    {
        var exists = await _dbContext.ConstructionSites
            .AsNoTracking()
            .AnyAsync(
                s =>
                    s.Id == siteId &&
                    (!companyId.HasValue || s.CompanyId == companyId.Value) &&
                    !s.IsDeleted,
                cancellationToken);

        if (!exists)
        {
            throw new ReportingManagementException(
                "Construction site was not found or does not belong to the current company.");
        }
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
            .ThenInclude(x => x.GranularPermissions)
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new ReportingManagementException(
                "Authenticated user was not found.");
    }

    private static void EnsureHasPermission(
        User actor,
        GranularPermission permission)
    {
        if (HasPermission(actor, permission))
        {
            return;
        }

        throw new ReportingManagementException(
            "You are not authorized to view this report.");
    }

    private static bool HasPermission(
        User actor,
        GranularPermission permission)
    {
        return actor.UserRoles.Any(
            userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted &&
                userRole.Role.GranularPermissions.Any(
                    rolePermission =>
                        rolePermission.Permission == permission));
    }

    private static Guid? GetCompanyId(User actor)
    {
        if (HasRole(actor, AppRoles.SuperAdmin))
        {
            return null;
        }

        if (!actor.CompanyId.HasValue)
        {
            throw new ReportingManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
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
}
