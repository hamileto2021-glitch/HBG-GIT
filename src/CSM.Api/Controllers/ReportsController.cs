using CSM.Application.Finance.Summaries;
using System.Security.Claims;
using System.Globalization;
using System.Text;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Reporting;
using CSM.Application.Reporting.Dtos;
using CSM.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class ReportsController : ControllerBase
{
    private readonly IReportingService _reportingService;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ReportsController(
        IReportingService reportingService,
        IPermissionEvaluator permissionEvaluator)
    {
        _reportingService = reportingService;
        _permissionEvaluator = permissionEvaluator;
    }

    [HttpGet("executive-dashboard")]
    [Authorize(Policy = "Reports.View")]
    public async Task<ActionResult<ExecutiveDashboardResponse>> GetExecutiveDashboard(
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _reportingService.GetExecutiveDashboardAsync(
                    GetCurrentUserId(),
                    cancellationToken);

            return Ok(await FilterExecutiveDashboardAsync(
                result,
                cancellationToken));
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("financial-summary")]
    [Authorize(Policy = "Reports.FinancialSummary.View")]
    public async Task<ActionResult<FinancialSummaryResponse>> GetFinancialSummary(
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _reportingService.GetFinancialSummaryAsync(
                    GetCurrentUserId(),
                    cancellationToken);

            return Ok(result);
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("site/{constructionSiteId:guid}/executive-dashboard")]
    [Authorize(Policy = "Reports.View")]
    public async Task<ActionResult<ExecutiveDashboardResponse>>
        GetSiteExecutiveDashboard(
            Guid constructionSiteId,
            CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _reportingService.GetSiteExecutiveDashboardAsync(
                    GetCurrentUserId(),
                    constructionSiteId,
                    cancellationToken);

            return Ok(await FilterExecutiveDashboardAsync(
                result,
                cancellationToken));
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("site/{constructionSiteId:guid}/financial-summary")]
    [Authorize(Policy = "Reports.FinancialSummary.View")]
    public async Task<ActionResult<FinancialSummaryResponse>>
        GetSiteFinancialSummary(
            Guid constructionSiteId,
            CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _reportingService.GetSiteFinancialSummaryAsync(
                    GetCurrentUserId(),
                    constructionSiteId,
                    cancellationToken);

            return Ok(result);
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("financial-summary/all")]
    [Authorize(Policy = "Reports.FinancialSummary.View")]
    public async Task<ActionResult<AllFinancialSummaryResponse>>
        GetAllFinancialSummaries(
            CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _reportingService
                    .GetAllFinancialSummariesAsync(
                        GetCurrentUserId(),
                        cancellationToken);

            return Ok(result);
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("management")]
    [Authorize(Policy = "Reports.View")]
    public async Task<ActionResult<ManagementReportsResponse>>
        GetManagementReports(
            [FromQuery] Guid? constructionSiteId,
            CancellationToken cancellationToken)
    {
        try
        {
            var result = await _reportingService.GetManagementReportsAsync(
                GetCurrentUserId(),
                constructionSiteId,
                cancellationToken);

            return Ok(result);
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }


    [HttpGet("export")]
    [Authorize(Policy = "Reports.Export")]
    public async Task<IActionResult> Export(
        [FromQuery] string scope = "All",
        [FromQuery] Guid? constructionSiteId = null,
        CancellationToken cancellationToken = default)
    {
        scope = scope.Trim();

        if (!scope.Equals("All", StringComparison.OrdinalIgnoreCase) &&
            !scope.Equals("Company", StringComparison.OrdinalIgnoreCase) &&
            !scope.Equals("Site", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Invalid report scope.");
        }

        if (scope.Equals("Site", StringComparison.OrdinalIgnoreCase) &&
            !constructionSiteId.HasValue)
        {
            return BadRequest("A construction site is required for site exports.");
        }

        if (!scope.Equals("Site", StringComparison.OrdinalIgnoreCase) &&
            constructionSiteId.HasValue)
        {
            return BadRequest("A construction site can only be supplied for site exports.");
        }

        try
        {
            var permissions = (await _permissionEvaluator.GetPermissionsAsync(
                GetCurrentUserId(),
                cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

            var canViewReports = permissions.Contains("Reports_View");
            var canViewFinancial = permissions.Contains("Reports_FinancialSummary_View");

            if (!canViewReports && !canViewFinancial)
            {
                return Forbid();
            }

            if (scope.Equals("Company", StringComparison.OrdinalIgnoreCase) &&
                !canViewFinancial)
            {
                return Forbid();
            }

            var csv = new StringBuilder();
            AppendCsvRow(csv, "Section", "Metric", "Value", "Unit", "Details");

            if (scope.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                if (canViewReports)
                {
                    var executive = await _reportingService.GetExecutiveDashboardAsync(
                        GetCurrentUserId(),
                        cancellationToken);

                    AppendExecutiveDashboard(
                        csv,
                        FilterExecutiveDashboardAsync(executive, cancellationToken)
                            .GetAwaiter().GetResult());
                }

                if (canViewFinancial)
                {
                    var financial = await _reportingService.GetAllFinancialSummariesAsync(
                        GetCurrentUserId(),
                        cancellationToken);

                    AppendFinancialSummary(csv, "Company Financial Summary", financial.Company);

                    foreach (var site in financial.Sites)
                    {
                        AppendFinancialSummary(
                            csv,
                            $"Site: {site.SiteName} ({site.SiteCode})",
                            site.Financial);
                    }

                    AppendFinancialSummary(csv, "Combined Financial Summary", financial.Total);
                }

                if (canViewReports)
                {
                    var management = await _reportingService.GetManagementReportsAsync(
                        GetCurrentUserId(),
                        null,
                        cancellationToken);

                    AppendManagementReports(csv, management);
                }
            }
            else if (scope.Equals("Company", StringComparison.OrdinalIgnoreCase))
            {
                var financial = await _reportingService.GetFinancialSummaryAsync(
                    GetCurrentUserId(),
                    cancellationToken);

                AppendFinancialSummary(csv, "Company Financial Summary", financial);
            }
            else
            {
                var siteId = constructionSiteId!.Value;

                if (canViewReports)
                {
                    var executive = await _reportingService.GetSiteExecutiveDashboardAsync(
                        GetCurrentUserId(),
                        siteId,
                        cancellationToken);

                    AppendExecutiveDashboard(
                        csv,
                        FilterExecutiveDashboardAsync(executive, cancellationToken)
                            .GetAwaiter().GetResult());
                }

                if (canViewFinancial)
                {
                    var financial = await _reportingService.GetSiteFinancialSummaryAsync(
                        GetCurrentUserId(),
                        siteId,
                        cancellationToken);

                    AppendFinancialSummary(csv, "Site Financial Summary", financial);
                }

                if (canViewReports)
                {
                    var management = await _reportingService.GetManagementReportsAsync(
                        GetCurrentUserId(),
                        siteId,
                        cancellationToken);

                    AppendManagementReports(csv, management);
                }
            }

            var bytes = new UTF8Encoding(true).GetBytes(csv.ToString());
            var fileName = $"reports-{scope.ToLowerInvariant()}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";

            return File(bytes, "text/csv; charset=utf-8", fileName);
        }
        catch (FinancialCurrencyIntegrityException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    private static void AppendExecutiveDashboard(
        StringBuilder csv,
        ExecutiveDashboardResponse report)
    {
        AppendCsvRow(csv, "Executive Dashboard", "Total Sites", report.TotalSites?.ToString(CultureInfo.InvariantCulture));
        AppendCsvRow(csv, "Executive Dashboard", "Active Sites", report.ActiveSites?.ToString(CultureInfo.InvariantCulture));
        AppendCsvRow(csv, "Executive Dashboard", "Total Projects", report.TotalProjects?.ToString(CultureInfo.InvariantCulture));
        AppendCsvRow(csv, "Executive Dashboard", "Total Contract Value", Format(report.TotalContractValue));
        AppendCsvRow(csv, "Executive Dashboard", "Total Budget", Format(report.TotalBudget));
        AppendCsvRow(csv, "Executive Dashboard", "Total Expenses", Format(report.TotalExpenses));
        AppendCsvRow(csv, "Executive Dashboard", "Total Invoices", Format(report.TotalInvoices));
        AppendCsvRow(csv, "Executive Dashboard", "Completed Payments", Format(report.TotalCompletedPayments));
        AppendCsvRow(csv, "Executive Dashboard", "Outstanding Invoices", Format(report.OutstandingInvoices));

        if (report.SitesByStatus is not null)
        {
            foreach (var item in report.SitesByStatus)
            {
                AppendCsvRow(csv, "Sites by Status", item.Key.ToString(),
                    item.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (report.ProjectsByStatus is not null)
        {
            foreach (var item in report.ProjectsByStatus)
            {
                AppendCsvRow(csv, "Projects by Status", item.Key.ToString(),
                    item.Value.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private static void AppendFinancialSummary(
        StringBuilder csv,
        string section,
        FinancialSummaryResponse report)
    {
        AppendCsvRow(csv, section, "Total Budget", Format(report.TotalBudget));
        AppendCsvRow(csv, section, "Total Expenses", Format(report.TotalExpenses));
        AppendCsvRow(csv, section, "Expense Records", Format(report.ExpenseRecords));
        AppendCsvRow(csv, section, "Payroll Paid", Format(report.PayrollPaid));
        AppendCsvRow(csv, section, "Remaining Budget", Format(report.RemainingBudget));
        AppendCsvRow(csv, section, "Budget Used Percent", Format(report.BudgetUsedPercent), "%");
        AppendCsvRow(csv, section, "Total Invoiced", Format(report.TotalInvoiced));
        AppendCsvRow(csv, section, "Outstanding Receivables", Format(report.OutstandingReceivables));
        AppendCsvRow(csv, section, "Outstanding Payables", Format(report.OutstandingPayables));
        AppendCsvRow(csv, section, "Petty Cash Opening Balance", Format(report.PettyCashOpeningBalance));
        AppendCsvRow(csv, section, "Petty Cash In", Format(report.PettyCashIn));
        AppendCsvRow(csv, section, "Petty Cash Out", Format(report.PettyCashOut));
        AppendCsvRow(csv, section, "Petty Cash Balance", Format(report.PettyCashBalance));
        AppendCsvRow(csv, section, "Active Petty Cash Accounts",
            report.ActivePettyCashAccounts.ToString(CultureInfo.InvariantCulture));
    }

    private static void AppendManagementReports(
        StringBuilder csv,
        ManagementReportsResponse report)
    {
        AppendManagementSection(csv, "Project Progress", report.ProjectProgress);
        AppendManagementSection(csv, "Site Operations", report.SiteOperations);
        AppendManagementSection(csv, "Human Resources", report.HumanResources);
        AppendManagementSection(csv, "Procurement and Inventory", report.ProcurementInventory);
        AppendManagementSection(csv, "Safety and Compliance", report.SafetyCompliance);
    }

    private static void AppendManagementSection(
        StringBuilder csv,
        string section,
        ManagementReportSectionResponse? report)
    {
        if (report is null)
        {
            return;
        }

        foreach (var metric in report.Metrics)
        {
            AppendCsvRow(csv, section, metric.Label, Format(metric.Value),
                metric.Unit, metric.Hint);
        }

        foreach (var status in report.Statuses)
        {
            AppendCsvRow(csv, section, status.Category,
                status.Count.ToString(CultureInfo.InvariantCulture),
                "Count", status.Status);
        }
    }

    private static string Format(decimal? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static void AppendCsvRow(StringBuilder csv, params string?[] values)
    {
        csv.AppendLine(string.Join(",", values.Select(value =>
        {
            var safe = value ?? string.Empty;
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        })));
    }

    private Guid GetCurrentUserId()
    {
        var value = User.FindFirstValue(
            ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
        {
            throw new ReportingManagementException(
                "Authenticated user identifier is invalid.");
        }

        return userId;
    }

    private async Task<ExecutiveDashboardResponse>
        FilterExecutiveDashboardAsync(
            ExecutiveDashboardResponse dashboard,
            CancellationToken cancellationToken)
    {
        var permissions = (await _permissionEvaluator.GetPermissionsAsync(
                GetCurrentUserId(),
                cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var canViewSites = permissions.Contains("Sites_View");
        var canViewProjects = permissions.Contains("Projects_View");
        var canViewFinancialSummary =
            permissions.Contains("Reports_FinancialSummary_View");

        return dashboard with
        {
            TotalSites = canViewSites ? dashboard.TotalSites : null,
            ActiveSites = canViewSites ? dashboard.ActiveSites : null,
            SitesByStatus = canViewSites ? dashboard.SitesByStatus : null,
            TotalProjects = canViewProjects ? dashboard.TotalProjects : null,
            ProjectsByStatus = canViewProjects
                ? dashboard.ProjectsByStatus
                : null,
            TotalContractValue = canViewFinancialSummary
                ? dashboard.TotalContractValue
                : null,
            TotalBudget = canViewFinancialSummary
                ? dashboard.TotalBudget
                : null,
            TotalExpenses = canViewFinancialSummary
                ? dashboard.TotalExpenses
                : null,
            TotalInvoices = canViewFinancialSummary
                ? dashboard.TotalInvoices
                : null,
            TotalCompletedPayments = canViewFinancialSummary
                ? dashboard.TotalCompletedPayments
                : null,
            OutstandingInvoices = canViewFinancialSummary
                ? dashboard.OutstandingInvoices
                : null
        };
    }
}
