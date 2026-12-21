using CSM.Application.Common.Exceptions;
using CSM.Application.Payroll.Calculations;
using CSM.Domain.Constants;
using CSM.Domain.Entities.HRM;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Application.Payroll.Calculations.Dtos;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class PayrollCalculationService : IPayrollCalculationService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public PayrollCalculationService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<PayrollCalculationResponse> CalculateAsync(
        Guid currentUserId,
        CalculatePayrollRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(currentUserId, cancellationToken);
        var employee = await GetEmployeeAsync(request.EmployeeId, cancellationToken);
        EnsureCompanyAccess(actor, employee.CompanyId);
        EnsureEmployeeAccess(actor, employee.Id);
        await EnsureSiteScopeAccessAsync(actor, employee, cancellationToken);

        // Optional debug
        Console.WriteLine($"OT Hours: {request.OvertimeHours}");
        Console.WriteLine($"Pension: {request.PensionDeduction}, Tax: {request.TaxDeduction}, Other: {request.OtherDeduction}");



        var salary = await _context.SalaryStructures
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.EmployeeId == employee.Id && x.IsActive && !x.IsDeleted,
                cancellationToken);

        if (salary is null)
            throw new CompanyManagementException(
                $"Salary structure is not configured for employee {employee.EmployeeNumber}.");

        // Monthly salary → hourly rate
        var hourlyRate = salary.BasicSalary / (30m * 8m);

        // Overtime pay
        var overtimeAmount = request.OvertimeHours <= 0
            ? 0m
            : hourlyRate * request.OvertimeHours * salary.OvertimeMultiplier;

        // Gross salary
        var grossSalary =
            salary.BasicSalary +
            salary.HousingAllowance +
            salary.TransportAllowance +
            salary.PositionAllowance +
            overtimeAmount;

        var calculatedPension =
            grossSalary * salary.PensionPercentage / 100m;

        var pension =
            request.PensionDeduction ?? calculatedPension;

        var tax =
            request.TaxDeduction ?? 0m;

        var other =
            request.OtherDeduction ?? 0m;

        var totalDeductions =
            pension + tax + other;

        var netSalary =
            grossSalary - totalDeductions;

        return new PayrollCalculationResponse
        {
            EmployeeId = employee.Id,
            EmployeeName = $"{employee.FirstName} {employee.LastName}",

            BasicSalary = salary.BasicSalary,
            HousingAllowance = salary.HousingAllowance,
            TransportAllowance = salary.TransportAllowance,
            PositionAllowance = salary.PositionAllowance,

            OvertimeHours = request.OvertimeHours,
            OvertimeAmount = overtimeAmount,

            GrossSalary = grossSalary,

            PensionDeduction = pension,
            TaxDeduction = tax,

            OtherDeduction = other,
            TotalDeductions = totalDeductions,
            NetSalary = netSalary
        };
    }

    private async Task<User> GetActorAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await _context.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .FirstOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new PayrollManagementException("Current user was not found.");
    }

    private async Task<Employee> GetEmployeeAsync(
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        return await _context.Employees
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                x => x.Id == employeeId && !x.IsDeleted,
                cancellationToken)
            ?? throw new PayrollManagementException("Employee was not found.");
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.HRM_Payroll_Approve.ToString(),
                cancellationToken))
        {
            throw new PayrollManagementException(
                "You are not authorized to calculate payroll.");
        }
    }

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (HasRole(actor, AppRoles.SuperAdmin))
            return;

        if (!actor.CompanyId.HasValue || actor.CompanyId.Value != companyId)
            throw new PayrollManagementException(
                "You cannot calculate payroll outside your company.");
    }

    private static void EnsureEmployeeAccess(User actor, Guid employeeId)
    {
        if (HasRole(actor, AppRoles.Employee))
        {
            if (!actor.EmployeeId.HasValue || actor.EmployeeId.Value != employeeId)
                throw new PayrollManagementException(
                    "You are only authorized to calculate your own payroll.");
        }
    }

    private async Task EnsureSiteScopeAccessAsync(
        User actor,
        Employee employee,
        CancellationToken cancellationToken)
    {
        if (HasRole(actor, AppRoles.SuperAdmin) ||
            HasRole(actor, AppRoles.Employee))
        {
            return;
        }

        if (!actor.CompanyId.HasValue)
        {
            throw new PayrollManagementException(
                "Current user is not assigned to a company.");
        }

        var authorizedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _context,
            actor,
            actor.CompanyId.Value,
            cancellationToken);

        if (authorizedSiteIds.Count == 0)
        {
            if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new PayrollManagementException(
                    "You are not authorized to access company-wide payroll.");
            }

            return;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var hasActiveSiteAssignment = await _context.SiteAssignments
            .AnyAsync(x =>
                x.EmployeeId == employee.Id &&
                authorizedSiteIds.Contains(x.ConstructionSiteId) &&
                !x.IsDeleted &&
                x.StartDate <= today &&
                (!x.EndDate.HasValue || x.EndDate.Value >= today),
                cancellationToken);

        if (!hasActiveSiteAssignment)
            throw new PayrollManagementException(
                "You are not authorized to calculate payroll outside your assigned sites.");
    }

    private static bool HasRole(User actor, string roleName)
    {
        return actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(x.Role.Name, roleName, StringComparison.OrdinalIgnoreCase));
    }

}
