using CSM.Application.Common.Exceptions;
using CSM.Application.Payroll;
using CSM.Application.Payroll.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.HRM;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SalaryStructureService : ISalaryStructureService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public SalaryStructureService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<SalaryStructureDto?> GetByEmployeeAsync(
        Guid currentUserId,
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.HRM_Payroll_View,
            cancellationToken);

        var employee = await GetEmployeeAsync(employeeId, cancellationToken);
        EnsureCompanyAccess(actor, employee.CompanyId);
        EnsureEmployeeAccess(actor, employee.Id);
        await EnsureSiteScopeAccessAsync(actor, employee, cancellationToken);

        var entity = await _context.SalaryStructures
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.EmployeeId == employeeId && !x.IsDeleted,
                cancellationToken);

        return entity is null ? null : Map(entity);
    }

    public async Task<SalaryStructureDto> CreateOrUpdateAsync(
        Guid currentUserId,
        UpdateSalaryStructureRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.HRM_Payroll_Approve,
            cancellationToken);

        var employee = await GetEmployeeAsync(
            request.EmployeeId,
            cancellationToken);

        EnsureCompanyAccess(actor, employee.CompanyId);
        EnsureEmployeeAccess(actor, employee.Id);
        await EnsureSiteScopeAccessAsync(actor, employee, cancellationToken);

        var entity = await _context.SalaryStructures
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                x => x.EmployeeId == request.EmployeeId && !x.IsDeleted,
                cancellationToken);

        if (entity is null)
        {
            entity = new SalaryStructure
            {
                EmployeeId = request.EmployeeId
            };
            _context.SalaryStructures.Add(entity);
        }

        entity.BasicSalary = request.BasicSalary;
        entity.HousingAllowance = request.HousingAllowance;
        entity.TransportAllowance = request.TransportAllowance;
        entity.PositionAllowance = request.PositionAllowance;
        entity.OvertimeMultiplier = request.OvertimeMultiplier;
        entity.PensionPercentage = request.PensionPercentage;
        entity.BankName = request.BankName;
        entity.BankAccountNumber = request.BankAccountNumber;
        entity.IsActive = request.IsActive;

        await _context.SaveChangesAsync(cancellationToken);
        return Map(entity);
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
            ?? throw new PayrollManagementException(
                "Current user was not found.");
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
            ?? throw new PayrollManagementException(
                "Employee was not found.");
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                permission.ToString(),
                cancellationToken))
        {
            throw new PayrollManagementException(
                "You are not authorized to access or manage salary structures.");
        }
    }

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (HasRole(actor, AppRoles.SuperAdmin))
            return;

        if (!actor.CompanyId.HasValue || actor.CompanyId.Value != companyId)
        {
            throw new PayrollManagementException(
                "You cannot access salary structures outside your company.");
        }
    }

    private static void EnsureEmployeeAccess(User actor, Guid employeeId)
    {
        if (!HasRole(actor, AppRoles.Employee))
            return;

        if (!actor.EmployeeId.HasValue || actor.EmployeeId.Value != employeeId)
        {
            throw new PayrollManagementException(
                "You are only authorized to access your own salary structure.");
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

        var companyId = actor.CompanyId.Value;
        var authorizedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _context,
            actor,
            companyId,
            cancellationToken);

        if (authorizedSiteIds.Count == 0)
        {
            if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new PayrollManagementException(
                    "You are not authorized to access company-wide salary structures.");
            }

            return;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var hasActiveSiteAssignment = employee.EmployeeScope == EmployeeScope.Site &&
            await _context.SiteAssignments
                .AnyAsync(x =>
                    x.EmployeeId == employee.Id &&
                    authorizedSiteIds.Contains(x.ConstructionSiteId) &&
                    !x.IsDeleted &&
                    x.StartDate <= today &&
                    (!x.EndDate.HasValue || x.EndDate.Value >= today),
                    cancellationToken);

        if (!hasActiveSiteAssignment)
        {
            throw new PayrollManagementException(
                "You are not authorized to access salary structures outside your assigned sites.");
        }
    }

    private static bool HasRole(User actor, string roleName)
    {
        return actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                roleName,
                StringComparison.OrdinalIgnoreCase));
    }

    private static SalaryStructureDto Map(SalaryStructure entity)
    {
        return new SalaryStructureDto
        {
            Id = entity.Id,
            EmployeeId = entity.EmployeeId,
            BasicSalary = entity.BasicSalary,
            HousingAllowance = entity.HousingAllowance,
            TransportAllowance = entity.TransportAllowance,
            PositionAllowance = entity.PositionAllowance,
            OvertimeMultiplier = entity.OvertimeMultiplier,
            PensionPercentage = entity.PensionPercentage,
            BankName = entity.BankName,
            BankAccountNumber = entity.BankAccountNumber,
            IsActive = entity.IsActive
        };
    }
}
