using CSM.Application.Common.Exceptions;
using CSM.Application.HRM.Employees;
using CSM.Application.HRM.Employees.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.HRM;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class EmployeeService : IEmployeeService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EmployeeService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<EmployeeResponse>> GetAllAsync(
        Guid currentUserId,
        EmployeeStatus? status = null,
        EmployeeScope? employeeScope = null,
        Guid? siteId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var employeeId = actor.EmployeeId;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        if (HasRole(actor, AppRoles.Employee))
        {
            if (employeeId is null)
                throw new EmployeeManagementException(
                    "No employee record is linked to this user.");
        }


IQueryable<Employee> query =
    _dbContext.Employees.AsNoTracking();

if (IsSuperAdmin(actor))
{
    query = query.IgnoreQueryFilters()
        .Where(x => !x.IsDeleted);
}

  if (HasRole(actor, AppRoles.Employee))
  {
      query = query.Where(
          x => x.Id == employeeId.GetValueOrDefault());
  }

if (!IsSuperAdmin(actor))
{
    var companyId = GetActorCompanyId(actor);

    query = query.Where(x => x.CompanyId == companyId);

    var authorizedSiteIds = await GetAuthorizedSiteIdsAsync(
        actor,
        cancellationToken);

    if (!HasRole(actor, AppRoles.Employee))
    {
        if (authorizedSiteIds.Count > 0)
        {
            query = query.Where(employee =>
                employee.EmployeeScope == EmployeeScope.Site &&
                _dbContext.SiteAssignments.Any(assignment =>
                    assignment.EmployeeId == employee.Id &&
                    !assignment.IsDeleted &&
                    assignment.ConstructionSite.IsActive &&
                    !assignment.ConstructionSite.IsDeleted &&
                    assignment.StartDate <= today &&
                    (assignment.EndDate == null || assignment.EndDate >= today) &&
                    authorizedSiteIds.Contains(assignment.ConstructionSiteId)));

            if (siteId.HasValue &&
                !authorizedSiteIds.Contains(siteId.Value))
            {
                throw new EmployeeManagementException(
                    "You are not assigned to this site's employee scope.");
            }
        }
        else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(employee => false);
        }

        if (siteId.HasValue &&
            !await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                GetActorCompanyId(actor),
                siteId.Value,
                cancellationToken))
        {
            throw new EmployeeManagementException(
                "You are not authorized to access this site's employee scope.");
        }
    }
}

if (siteId.HasValue)
{
    query = query.Where(
        employee =>
            _dbContext.SiteAssignments.Any(
                assignment =>
                    assignment.EmployeeId == employee.Id &&
                    !assignment.IsDeleted &&
                    assignment.ConstructionSite.IsActive &&
                    !assignment.ConstructionSite.IsDeleted &&
                    assignment.StartDate <= today &&
                    assignment.ConstructionSiteId == siteId.Value &&
                    (assignment.EndDate == null || assignment.EndDate >= today)));
}



        if (status.HasValue)
        {
            query = query.Where(x => x.Status == status.Value);
        }

        if (employeeScope.HasValue)
        {
            query = query.Where(
                x => x.EmployeeScope == employeeScope.Value);
        }

        var employees = await query
            .OrderBy(x => x.EmployeeNumber)
            .ToListAsync(cancellationToken);

        return employees.Select(Map).ToArray();
    }

    public async Task<PagedEmployeeResponse> GetPagedAsync(
        Guid currentUserId,
        int pageNumber = 1,
        int pageSize = 20,
        EmployeeStatus? status = null,
        EmployeeScope? employeeScope = null,
        Guid? siteId = null,
        CancellationToken cancellationToken = default)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var employeeId = actor.EmployeeId;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        if (HasRole(actor, AppRoles.Employee) && employeeId is null)
        {
            throw new EmployeeManagementException(
                "No employee record is linked to this user.");
        }

        IQueryable<Employee> query =
            _dbContext.Employees.AsNoTracking();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters()
                .Where(x => !x.IsDeleted);
        }

        if (HasRole(actor, AppRoles.Employee))
        {
            query = query.Where(
                x => x.Id == employeeId.GetValueOrDefault());
        }

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);

            var authorizedSiteIds = await GetAuthorizedSiteIdsAsync(
                actor,
                cancellationToken);

            if (!HasRole(actor, AppRoles.Employee))
            {
                if (authorizedSiteIds.Count > 0)
                {
                    query = query.Where(employee =>
                        employee.EmployeeScope == EmployeeScope.Site &&
                        _dbContext.SiteAssignments.Any(assignment =>
                            assignment.EmployeeId == employee.Id &&
                            !assignment.IsDeleted &&
                            assignment.ConstructionSite.IsActive &&
                            !assignment.ConstructionSite.IsDeleted &&
                            assignment.StartDate <= today &&
                            (assignment.EndDate == null || assignment.EndDate >= today) &&
                            authorizedSiteIds.Contains(assignment.ConstructionSiteId)));

                    if (siteId.HasValue &&
                        !authorizedSiteIds.Contains(siteId.Value))
                    {
                        throw new EmployeeManagementException(
                            "You are not assigned to this site's employee scope.");
                    }
                }
                else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
                {
                    query = query.Where(employee => false);
                }

                if (siteId.HasValue &&
                    !await UserSiteScope.HasAccessToSiteAsync(
                        _dbContext,
                        actor,
                        GetActorCompanyId(actor),
                        siteId.Value,
                        cancellationToken))
                {
                    throw new EmployeeManagementException(
                        "You are not authorized to access this site's employee scope.");
                }
            }
        }

        if (siteId.HasValue)
        {
            query = query.Where(employee =>
                _dbContext.SiteAssignments.Any(assignment =>
                    assignment.EmployeeId == employee.Id &&
                    !assignment.IsDeleted &&
                    assignment.ConstructionSite.IsActive &&
                    !assignment.ConstructionSite.IsDeleted &&
                    assignment.StartDate <= today &&
                    assignment.ConstructionSiteId == siteId.Value &&
                    (assignment.EndDate == null || assignment.EndDate >= today)));
        }

        if (status.HasValue)
        {
            query = query.Where(x => x.Status == status.Value);
        }

        if (employeeScope.HasValue)
        {
            query = query.Where(
                x => x.EmployeeScope == employeeScope.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var skip = (int)Math.Min(
            (long)(pageNumber - 1) * pageSize,
            int.MaxValue);

        var employees = await query
            .OrderBy(x => x.EmployeeNumber)
            .ThenBy(x => x.Id)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var totalPages = (int)Math.Ceiling(
            totalCount / (double)pageSize);

        return new PagedEmployeeResponse(
            employees.Select(Map).ToArray(),
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<EmployeeResponse> GetByIdAsync(
        Guid currentUserId,
        Guid employeeId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var employee = await GetEmployeeAsync(
            actor,
            employeeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            employee.CompanyId);

        EnsureEmployeeAccess(
            actor,
            employee.Id);

        if (!HasRole(actor, AppRoles.Employee))
        {
            await EnsureEmployeeScopeAccessAsync(
                actor,
                employee,
                cancellationToken);
        }

        return Map(employee);
    }

    public async Task<EmployeeResponse> CreateAsync(
        Guid currentUserId,
        CreateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);
        await EnsureCanManageAsync(currentUserId, cancellationToken);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new EmployeeManagementException(
                    "SuperAdmin must select a company to create an employee.");
            }

            companyId = request.CompanyId.Value;

            var companyExists = await _dbContext.Companies.IgnoreQueryFilters().AnyAsync(
                x => x.Id == companyId && x.IsActive && !x.IsDeleted,
                cancellationToken);

            if (!companyExists)
            {
                throw new EmployeeManagementException(
                    "The selected company was not found or is inactive.");
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        if (request.EmployeeScope == EmployeeScope.Site)
        {
            if (!request.SiteId.HasValue ||
                request.SiteId.Value == Guid.Empty)
            {
                throw new EmployeeManagementException(
                    "A construction site is required for a site-scope employee.");
            }

            await EnsureCanAccessSiteAsync(
                actor,
                request.SiteId.Value,
                companyId,
                cancellationToken);
        }
        else if (request.EmployeeScope == EmployeeScope.Company)
        {
            var authorizedSiteIds = await GetAuthorizedSiteIdsAsync(
                actor,
                cancellationToken);

            if (authorizedSiteIds.Count > 0)
            {
                throw new EmployeeManagementException(
                    "Users with active site assignments cannot create company-scope employees.");
            }

            if (!IsSuperAdmin(actor) &&
                !UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new EmployeeManagementException(
                    "You are not authorized to create company-scope employees.");
            }

            if (request.SiteId.HasValue)
            {
                throw new EmployeeManagementException(
                    "A company-scope employee cannot have a site specified during creation.");
            }
        }
        else
        {
            throw new EmployeeManagementException(
                "Employee scope is invalid.");
        }

        var existingEmployeeNumbers = await _dbContext.Employees
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .Select(x => x.EmployeeNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;

        foreach (var existingNumber in existingEmployeeNumbers)
        {
            if (existingNumber.StartsWith("EMP-", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(existingNumber.AsSpan(4), out var number))
            {
                existingMaximum = Math.Max(existingMaximum, number);
            }
        }

        var employeeNumber = await _numberGenerator.NextAsync(
            companyId,
            "Employee",
            "EMP-",
            0,
            existingMaximum,
            cancellationToken);

        var firstName = CleanRequired(
            request.FirstName,
            "First name");

        var lastName = CleanRequired(
            request.LastName,
            "Last name");

        var currencyCode = NormalizeCurrencyCode(
            request.CurrencyCode);

        ValidateEmployeeData(
            request.DateOfBirth,
            request.HireDate,
            request.BaseWage,
            currencyCode);

        var employee = new Employee
        {
            CompanyId = companyId,
            EmployeeNumber = employeeNumber,
            FirstName = firstName,
            MiddleName = Clean(request.MiddleName),
            LastName = lastName,
            PhoneNumber = Clean(request.PhoneNumber),
            Email = NormalizeEmail(request.Email),
            NationalIdNumber =
                Clean(request.NationalIdNumber),
            TaxIdentificationNumber =
                Clean(request.TaxIdentificationNumber),
            DateOfBirth = request.DateOfBirth,
            HireDate = request.HireDate,
            TerminationDate = null,
            JobTitle = Clean(request.JobTitle),
            Department = Clean(request.Department),
            EmployeeType = request.EmployeeType,
            EmployeeScope = request.EmployeeScope,
            Status = EmployeeStatus.Active,
            WageType = request.WageType,
            BaseWage = request.BaseWage,
            CurrencyCode = currencyCode,
            BankName = Clean(request.BankName),
            BankAccountNumber =
                Clean(request.BankAccountNumber),
            EmergencyContactName =
                Clean(request.EmergencyContactName),
            EmergencyContactPhone =
                Clean(request.EmergencyContactPhone)
        };

        _dbContext.Employees.Add(employee);

        if (request.EmployeeScope == EmployeeScope.Site)
        {
            var siteId = request.SiteId!.Value;

            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            var assignment = new SiteAssignment
            {
                CompanyId = companyId,
                Employee = employee,
                ConstructionSiteId = siteId,
                StartDate = request.HireDate > today
                    ? request.HireDate
                    : today,
                EndDate = null,
                IsPrimaryAssignment = true,
                RoleAtSite = Clean(employee.JobTitle),
                Remarks = "Created with employee record"
            };

            _dbContext.SiteAssignments.Add(assignment);
        }

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(employee);
    }

    public async Task<EmployeeResponse> UpdateAsync(
        Guid currentUserId,
        Guid employeeId,
        UpdateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);
        await EnsureCanManageAsync(currentUserId, cancellationToken);

        var employee = await GetEmployeeAsync(
            actor,
            employeeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            employee.CompanyId);

        await EnsureEmployeeScopeAccessAsync(actor, employee, cancellationToken);

        if (employee.Status == EmployeeStatus.Terminated)
        {
            throw new EmployeeManagementException(
                "A terminated employee cannot be modified.");
        }


        if (request.EmployeeScope != EmployeeScope.Company &&
            request.EmployeeScope != EmployeeScope.Site)
        {
            throw new EmployeeManagementException(
                "Employee scope is invalid.");
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        if (request.EmployeeScope == EmployeeScope.Company)
        {
            if (request.SiteId.HasValue)
                throw new EmployeeManagementException(
                    "A company-scope employee cannot have a site specified.");

            if (employee.EmployeeScope == EmployeeScope.Site)
            {
                var hasActiveOrFutureAssignment =
                    await _dbContext.SiteAssignments.AnyAsync(
                        x => x.EmployeeId == employee.Id &&
                             x.CompanyId == employee.CompanyId &&
                             (x.EndDate == null || x.EndDate >= today),
                        cancellationToken);

                if (hasActiveOrFutureAssignment)
                    throw new EmployeeManagementException(
                        "An employee with active or future site assignments cannot be moved to company scope.");
            }
        }
        else if (employee.EmployeeScope == EmployeeScope.Company)
        {
            if (!request.SiteId.HasValue || request.SiteId.Value == Guid.Empty)
                throw new EmployeeManagementException(
                    "A construction site is required when moving an employee to site scope.");

            await EnsureCanAccessSiteAsync(
                actor, request.SiteId.Value, employee.CompanyId, cancellationToken);

            var hasActiveOrFutureAssignment =
                await _dbContext.SiteAssignments.AnyAsync(
                    x => x.EmployeeId == employee.Id &&
                         x.CompanyId == employee.CompanyId &&
                         (x.EndDate == null || x.EndDate >= today),
                    cancellationToken);

            if (hasActiveOrFutureAssignment)
                throw new EmployeeManagementException(
                    "An employee with existing active or future site assignments cannot be moved to site scope.");

            _dbContext.SiteAssignments.Add(new SiteAssignment
            {
                CompanyId = employee.CompanyId,
                EmployeeId = employee.Id,
                ConstructionSiteId = request.SiteId.Value,
                StartDate = request.HireDate > today ? request.HireDate : today,
                EndDate = null,
                IsPrimaryAssignment = true,
                RoleAtSite = Clean(request.JobTitle),
                Remarks = "Created with employee scope change"
            });
        }
        else if (request.SiteId.HasValue)
        {
            throw new EmployeeManagementException(
                "Site assignments for existing site-scope employees must be changed through Site Assignments.");
        }

        var firstName = CleanRequired(
            request.FirstName,
            "First name");

        var lastName = CleanRequired(
            request.LastName,
            "Last name");

        var currencyCode = NormalizeCurrencyCode(
            request.CurrencyCode);

        ValidateEmployeeData(
            request.DateOfBirth,
            request.HireDate,
            request.BaseWage,
            currencyCode);

        employee.FirstName = firstName;
        employee.MiddleName =
            Clean(request.MiddleName);
        employee.LastName = lastName;
        employee.PhoneNumber =
            Clean(request.PhoneNumber);
        employee.Email =
            NormalizeEmail(request.Email);
        employee.NationalIdNumber =
            Clean(request.NationalIdNumber);
        employee.TaxIdentificationNumber =
            Clean(request.TaxIdentificationNumber);
        employee.DateOfBirth =
            request.DateOfBirth;
        employee.HireDate =
            request.HireDate;
        employee.JobTitle =
            Clean(request.JobTitle);
        employee.Department =
            Clean(request.Department);
        employee.EmployeeType =
            request.EmployeeType;
        employee.EmployeeScope =
            request.EmployeeScope;

        employee.WageType =
            request.WageType;
        employee.BaseWage =
            request.BaseWage;
        employee.CurrencyCode =
            currencyCode;
        employee.BankName =
            Clean(request.BankName);
        employee.BankAccountNumber =
            Clean(request.BankAccountNumber);
        employee.EmergencyContactName =
            Clean(request.EmergencyContactName);
        employee.EmergencyContactPhone =
            Clean(request.EmergencyContactPhone);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(employee);
    }

    public async Task<EmployeeResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid employeeId,
        ChangeEmployeeStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);
        await EnsureCanManageAsync(currentUserId, cancellationToken);

        var employee = await GetEmployeeAsync(
            actor,
            employeeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            employee.CompanyId);

        await EnsureEmployeeScopeAccessAsync(actor, employee, cancellationToken);

        ValidateStatusTransition(
            employee.Status,
            request.Status);

        if (request.Status == EmployeeStatus.Terminated)
        {
            if (!request.TerminationDate.HasValue)
            {
                throw new EmployeeManagementException(
                    "Termination date is required when terminating an employee.");
            }

            if (request.TerminationDate.Value <
                employee.HireDate)
            {
                throw new EmployeeManagementException(
                    "Termination date cannot be earlier than hire date.");
            }

            employee.TerminationDate =
                request.TerminationDate.Value;
        }
        else
        {
            employee.TerminationDate = null;
        }

        employee.Status = request.Status;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(employee);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new EmployeeManagementException(
                "Current user was not found or is inactive.");
    }

    private async Task<Employee> GetEmployeeAsync(
        User actor,
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        IQueryable<Employee> query =
            _dbContext.Employees.AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }

        return await query.SingleOrDefaultAsync(
            x => x.Id == employeeId && !x.IsDeleted,
            cancellationToken)
            ?? throw new EmployeeManagementException(
                "Employee was not found.");
    }

    private Task<List<Guid>> GetAuthorizedSiteIdsAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return Task.FromResult(new List<Guid>());
        }

        var companyId = GetActorCompanyId(actor);

        return UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            companyId,
            cancellationToken);
    }

    private async Task EnsureEmployeeScopeAccessAsync(
        User actor,
        Employee employee,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.Employee))
        {
            return;
        }

        var authorizedSiteIds = await GetAuthorizedSiteIdsAsync(
            actor,
            cancellationToken);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        if (authorizedSiteIds.Count == 0)
        {
            if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                throw new EmployeeManagementException(
                    "You are not authorized to access company-wide employee records.");
            }

            return;
        }

        var isAssignedSiteEmployee = employee.EmployeeScope == EmployeeScope.Site &&
            await _dbContext.SiteAssignments.AnyAsync(assignment =>
                assignment.EmployeeId == employee.Id &&
                !assignment.IsDeleted &&
                assignment.ConstructionSite.IsActive &&
                !assignment.ConstructionSite.IsDeleted &&
                assignment.StartDate <= today &&
                (assignment.EndDate == null || assignment.EndDate >= today) &&
                authorizedSiteIds.Contains(assignment.ConstructionSiteId),
                cancellationToken);

        if (!isAssignedSiteEmployee)
        {
            throw new EmployeeManagementException(
                "You are not authorized to access this employee outside your assigned sites.");
        }
    }

    private async Task EnsureCanAccessSiteAsync(
        User actor,
        Guid siteId,
        Guid companyId,
        CancellationToken cancellationToken)
    {

        var siteQuery = _dbContext.ConstructionSites.AsQueryable();

        if (IsSuperAdmin(actor))
        {
            siteQuery = siteQuery.IgnoreQueryFilters();
        }

        var siteExists = await siteQuery.AnyAsync(
            x => x.Id == siteId &&
                 x.CompanyId == companyId &&
                 x.IsActive &&
                 !x.IsDeleted &&
                 x.Status != SiteStatus.Completed &&
                 x.Status != SiteStatus.Closed,
            cancellationToken);

        if (!siteExists)
        {
            throw new EmployeeManagementException(
                "Construction site was not found in your company.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                siteId,
                cancellationToken))
        {
            throw new EmployeeManagementException(
                "You are not authorized to manage employees for this site.");
        }
    }

    private async Task EnsureCanReadAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        var allowed = await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            GranularPermission.HRM_Employee_View.ToString(),
            cancellationToken);

        if (!allowed)
        {
            throw new EmployeeManagementException(
                "You are not authorized to access employees.");
        }
    }

    private static void EnsureEmployeeAccess(
        User actor,
        Guid employeeId)
    {
        if (!HasRole(actor, AppRoles.Employee))
        {
            return;
        }

        if (!actor.EmployeeId.HasValue)
        {
            throw new EmployeeManagementException(
                "No employee record is linked to this user.");
        }

        if (actor.EmployeeId.Value != employeeId)
        {
            throw new EmployeeManagementException(
                "You are only authorized to access your own employee record.");
        }
    }

    private async Task EnsureCanManageAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        var allowed = await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            GranularPermission.HRM_Employee_Manage.ToString(),
            cancellationToken);

        if (!allowed)
        {
            throw new EmployeeManagementException(
                "You are not authorized to manage employees.");
        }
    }

    private static void EnsureCanModify(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.HrOfficer) ||
            HasRole(actor, AppRoles.HROfficer))
        {
            return;
        }

        throw new EmployeeManagementException(
            "You are not authorized to create or modify employees.");
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new EmployeeManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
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
            throw new EmployeeManagementException(
                "You cannot access employees outside your company.");
        }
    }

    private static void ValidateEmployeeData(
        DateOnly? dateOfBirth,
        DateOnly hireDate,
        decimal baseWage,
        string currencyCode)
    {
        var today = DateOnly.FromDateTime(
            DateTime.UtcNow);

        if (hireDate > today)
        {
            throw new EmployeeManagementException(
                "Hire date cannot be in the future.");
        }

        if (dateOfBirth.HasValue)
        {
            if (dateOfBirth.Value >= today)
            {
                throw new EmployeeManagementException(
                    "Date of birth must be earlier than today.");
            }

            if (dateOfBirth.Value >= hireDate)
            {
                throw new EmployeeManagementException(
                    "Date of birth must be earlier than hire date.");
            }
        }

        if (baseWage < 0m)
        {
            throw new EmployeeManagementException(
                "Base wage cannot be negative.");
        }

        if (currencyCode.Length != 3)
        {
            throw new EmployeeManagementException(
                "Currency code must contain exactly three characters.");
        }
    }

    private static void ValidateStatusTransition(
        EmployeeStatus current,
        EmployeeStatus next)
    {
        if (current == next)
        {
            return;
        }

        var allowed = current switch
        {
            EmployeeStatus.Active =>
                next is
                    EmployeeStatus.OnLeave or
                    EmployeeStatus.Suspended or
                    EmployeeStatus.Inactive or
                    EmployeeStatus.Terminated,

            EmployeeStatus.OnLeave =>
                next is
                    EmployeeStatus.Active or
                    EmployeeStatus.Terminated,

            EmployeeStatus.Suspended =>
                next is
                    EmployeeStatus.Active or
                    EmployeeStatus.Inactive or
                    EmployeeStatus.Terminated,

            EmployeeStatus.Inactive =>
                next is
                    EmployeeStatus.Active or
                    EmployeeStatus.Terminated,

            EmployeeStatus.Terminated => false,

            _ => false
        };

        if (!allowed)
        {
            throw new EmployeeManagementException(
                $"Employee status transition from {current} to {next} is not allowed.");
        }
    }

    private static string NormalizeCurrencyCode(
        string? value)
    {
        var currencyCode = CleanRequired(
            value,
            "Currency code")
            .ToUpperInvariant();

        if (currencyCode != "ETB")
        {
            throw new EmployeeManagementException(
                "Only ETB is supported for employee wages.");
        }

        return "ETB";
    }

    private static string? NormalizeEmail(
        string? value)
    {
        var email = Clean(value);

        return email?.ToLowerInvariant();
    }

    private static string CleanRequired(
        string? value,
        string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EmployeeManagementException(
                $"{fieldName} is required.");
        }

        return value.Trim();
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static bool IsSuperAdmin(User actor)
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

    private static EmployeeResponse Map(
        Employee employee)
    {
        return new EmployeeResponse(
            employee.Id,
            employee.CompanyId,
            employee.EmployeeNumber,
            employee.FirstName,
            employee.MiddleName,
            employee.LastName,
            employee.PhoneNumber,
            employee.Email,
            employee.NationalIdNumber,
            employee.TaxIdentificationNumber,
            employee.DateOfBirth,
            employee.HireDate,
            employee.TerminationDate,
            employee.JobTitle,
            employee.Department,
            employee.EmployeeType,
            employee.EmployeeScope,
            employee.Status,
            employee.WageType,
            employee.BaseWage,
            employee.CurrencyCode,
            employee.BankName,
            employee.BankAccountNumber,
            employee.EmergencyContactName,
            employee.EmergencyContactPhone,
            employee.CreatedAtUtc);
    }
}
