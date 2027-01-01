using CSM.Application.Common.Exceptions;
using CSM.Application.Sites;
using CSM.Application.Sites.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class SiteService : ISiteService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public SiteService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }


public async Task<IReadOnlyCollection<BusinessUnitOptionResponse>> GetBusinessUnitsAsync(
    Guid currentUserId,
    Guid companyId,
    CancellationToken cancellationToken = default)
{
    if (companyId == Guid.Empty)
    {
        throw new SiteManagementException(
            "A valid company is required.",
            ManagementErrorType.Validation);
    }

    var actor = await GetActorAsync(currentUserId, cancellationToken);

    if (!IsSuperAdmin(actor))
    {
        await EnsurePermissionAsync(
            currentUserId,
            actor,
            GranularPermission.Sites_View,
            "You do not have permission to view business units.",
            cancellationToken);

        if (!actor.CompanyId.HasValue || actor.CompanyId.Value != companyId)
        {
            throw new SiteManagementException(
                "You cannot access business units outside your company.",
                ManagementErrorType.Forbidden);
        }
    }

    return await _dbContext.BusinessUnits
        .AsNoTracking()
        .Where(x => x.CompanyId == companyId && x.IsActive)
        .OrderBy(x => x.Code)
        .ThenBy(x => x.Name)
        .Select(x => new BusinessUnitOptionResponse(x.Id, x.Code, x.Name))
        .ToArrayAsync(cancellationToken);
}

public async Task<IReadOnlyCollection<SiteResponse>>
    GetOperationalSitesAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    var query = _dbContext.ConstructionSites
        .AsNoTracking()
        .Where(site => !site.IsDeleted);

    if (!IsSuperAdmin(actor))
    {
        var canViewProcurement =
            await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission
                    .Procurement_PurchaseOrder_View.ToString(),
                cancellationToken);

        var canViewInventory =
            await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission
                    .Procurement_Inventory_View.ToString(),
                cancellationToken);

        var canViewMaterialRequests =
            await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission
                    .Procurement_MaterialRequest_View.ToString(),
                cancellationToken);

        if (!canViewProcurement &&
            !canViewInventory &&
            !canViewMaterialRequests)
        {
            throw new SiteManagementException(
                "You do not have permission to view operational sites.",
                ManagementErrorType.Forbidden);
        }

        if (!actor.CompanyId.HasValue)
        {
            throw new SiteManagementException(
                "Current user is not assigned to a company.",
                ManagementErrorType.Forbidden);
        }

        var companyId = actor.CompanyId.Value;

        query = query.Where(
            site => site.CompanyId == companyId);

        var assignedSiteIds =
            await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

        if (assignedSiteIds.Count > 0)
        {
            query = query.Where(
                site => assignedSiteIds.Contains(site.Id));
        }
        else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(site => false);
        }
    }

    var sites = await query
        .OrderBy(site => site.Name)
        .ThenBy(site => site.Id)
        .ToListAsync(cancellationToken);

    return sites.Select(Map).ToArray();
}

public async Task<IReadOnlyCollection<SiteResponse>> GetAllAsync(
    Guid currentUserId,
    CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    IQueryable<ConstructionSite> query =
        _dbContext.ConstructionSites
            .AsNoTracking();

    if (!IsSuperAdmin(actor))
    {
        await EnsurePermissionAsync(
                    currentUserId,
                    actor,
                    GranularPermission.Sites_View,
                    "You do not have permission to view construction sites.",
                    cancellationToken);

        if (!actor.CompanyId.HasValue)
        {
            throw new SiteManagementException(
                "Current user is not assigned to a company.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        var companyId = actor.CompanyId.Value;

        if (HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.SiteManager) ||
                 HasRole(actor, AppRoles.Accountant) ||
                 HasRole(actor, AppRoles.HROfficer) ||
                 HasRole(actor, AppRoles.HrOfficer))
        {
            var assignedSiteIds = _dbContext.UserSiteAccesses
                .AsNoTracking()
                .Where(access =>
                    access.UserId == currentUserId &&
                    access.CompanyId == companyId &&
                    access.IsActive && !access.IsDeleted)
                .Select(access => access.SiteId);

            var hasSiteAssignments = await assignedSiteIds
                .AnyAsync(cancellationToken);

            query = query.Where(
                site => site.CompanyId == companyId);

            if (hasSiteAssignments)
            {
                query = query.Where(
                    site => assignedSiteIds.Contains(site.Id));
            }
            // Users without active assignments retain their role-based
            // company scope.
        }
        else
        {
            query = query.Where(
                site =>
                    site.CompanyId == companyId &&
                    _dbContext.UserSiteAccesses.Any(
                        access =>
                            access.UserId == currentUserId &&
                            access.SiteId == site.Id &&
                            access.CompanyId == companyId &&
                            access.IsActive && !access.IsDeleted));
        }
    }

    var sites = await query
        .OrderBy(x => x.Name)
        .ToListAsync(cancellationToken);

    return sites
        .Select(Map)
        .ToArray();
}

public async Task<IReadOnlyCollection<SiteResponse>>
    GetStockTransferOptionsAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    await EnsurePermissionAsync(
        currentUserId,
        actor,
        GranularPermission.Procurement_Inventory_Adjust,
        "You do not have permission to transfer stock.",
        cancellationToken);

    var sites = await GetOperationalSitesAsync(
        currentUserId,
        cancellationToken);

    return sites
        .Where(site =>
            site.IsActive &&
            site.Status is not SiteStatus.Completed
                and not SiteStatus.Closed)
        .ToArray();
}

public async Task<IReadOnlyCollection<SiteResponse>> GetMyAssignedSitesAsync(
    Guid currentUserId,
    CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    if (!actor.CompanyId.HasValue)
    {
        throw new SiteManagementException(
            "Current user is not assigned to a company.",
            CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
    }

    var companyId = actor.CompanyId.Value;

    IQueryable<ConstructionSite> query = _dbContext.ConstructionSites
        .AsNoTracking()
        .Where(site =>
            site.CompanyId == companyId &&
            site.IsActive &&
            !site.IsDeleted &&
            site.Status != SiteStatus.Completed &&
            site.Status != SiteStatus.Closed);

    if (HasRole(actor, AppRoles.Employee))
    {
        if (!actor.EmployeeId.HasValue)
        {
            throw new SiteManagementException(
                "A linked employee account is required to view assigned sites.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var employeeId = actor.EmployeeId.Value;

        query = query.Where(site =>
            _dbContext.SiteAssignments.Any(assignment =>
                assignment.EmployeeId == employeeId &&
                assignment.ConstructionSiteId == site.Id &&
                assignment.StartDate <= today &&
                (!assignment.EndDate.HasValue ||
                 assignment.EndDate.Value >= today)));
    }
    else
    {
        await EnsurePermissionAsync(
                    currentUserId,
                    actor,
                    GranularPermission.Sites_View,
                    "You do not have permission to view construction sites.",
                    cancellationToken);

        query = query.Where(site =>
            _dbContext.UserSiteAccesses.Any(access =>
                access.UserId == currentUserId &&
                access.CompanyId == companyId &&
                access.SiteId == site.Id &&
                access.IsActive && !access.IsDeleted));
    }

    var sites = await query
        .OrderBy(site => site.Name)
        .ToListAsync(cancellationToken);

    return sites.Select(Map).ToArray();
}

public async Task<SiteResponse> GetByIdAsync(
        Guid currentUserId,
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var site = await GetSiteAsync(
            siteId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            actor,
            GranularPermission.Sites_View,
            "You do not have permission to view construction sites.",
            cancellationToken);

        await EnsureSiteScopeAsync(actor, site, cancellationToken);

        return Map(site);
    }

    public async Task<SiteResponse> CreateAsync(
        Guid currentUserId,
        CreateSiteRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanCreateAsync(
            currentUserId,
            actor,
            cancellationToken);

        // Company Admins with active site assignments cannot create new sites.
        if (!IsSuperAdmin(actor) &&
            HasRole(actor, AppRoles.CompanyAdmin) &&
            actor.CompanyId.HasValue)
        {
            var hasActiveSiteAssignments = await _dbContext.UserSiteAccesses
                .AnyAsync(access =>
                    access.UserId == actor.Id &&
                    access.CompanyId == actor.CompanyId.Value &&
                    access.IsActive && !access.IsDeleted,
                    cancellationToken);

            if (hasActiveSiteAssignments)
            {
                throw new SiteManagementException(
                    "Company Admins with active site assignments cannot create new sites.",
                    ManagementErrorType.Forbidden);
            }
        }

        // Resolve company from the logged-in user
        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (request.CompanyId == Guid.Empty)
                throw new SiteManagementException("Company is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);

            companyId = request.CompanyId;
        }
        else
        {
            if (actor.CompanyId is null)
                throw new SiteManagementException("Your account is not assigned to a company.", ManagementErrorType.Forbidden);

            companyId = actor.CompanyId.Value;
        }

        ValidateSiteInput(
            request.SiteCode,
            request.Name,
            request.Latitude,
            request.Longitude,
            request.GeofenceRadiusMeters,
            request.PlannedStartDate,
            request.PlannedEndDate);

        var company = await _dbContext.Companies
            .SingleOrDefaultAsync(x => x.Id == companyId, cancellationToken);

        if (company is null)
            throw new SiteManagementException("Company was not found.", ManagementErrorType.NotFound);

        if (!company.IsActive)
            throw new SiteManagementException("Cannot create a site for an inactive company.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);

        var normalizedSiteCode = request.SiteCode.Trim().ToUpperInvariant();

        var siteCodeExists = await _dbContext.ConstructionSites
            .IgnoreQueryFilters()
            .AnyAsync(x =>
                x.CompanyId == companyId &&
                x.SiteCode.ToUpper() == normalizedSiteCode,
                cancellationToken);

        if (siteCodeExists)
            throw new SiteManagementException("A site with this code already exists in the company.", ManagementErrorType.Conflict);

        await ValidateBusinessUnitAsync(
            companyId,
            request.BusinessUnitId,
            cancellationToken);

        var site = new ConstructionSite
        {
            CompanyId = companyId,
            SiteCode = normalizedSiteCode,
            Name = request.Name.Trim(),
            Description = Clean(request.Description),
            BusinessUnitId = request.BusinessUnitId,
            Address = Clean(request.Address),
            City = Clean(request.City),
            Region = Clean(request.Region),
            Country = Clean(request.Country),
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            GeofenceRadiusMeters = request.GeofenceRadiusMeters,
            PlannedStartDate = request.PlannedStartDate,
            PlannedEndDate = request.PlannedEndDate,
            Status = SiteStatus.Planning,
            IsActive = true
        };

        _dbContext.ConstructionSites.Add(site);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Map(site);
    }

    public async Task<SiteResponse> UpdateAsync(
        Guid currentUserId,
        Guid siteId,
        UpdateSiteRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var site = await GetSiteAsync(
            siteId,
            cancellationToken);

        await EnsureCanModifyAsync(
            actor,
            site,
            currentUserId,
            cancellationToken);

        ValidateSiteInput(
            site.SiteCode,
            request.Name,
            request.Latitude,
            request.Longitude,
            request.GeofenceRadiusMeters,
            request.PlannedStartDate,
            request.PlannedEndDate);

        await ValidateBusinessUnitAsync(
            site.CompanyId,
            request.BusinessUnitId,
            cancellationToken);

        site.Name = request.Name.Trim();
        site.Description = Clean(request.Description);
        site.BusinessUnitId = request.BusinessUnitId;
        site.Address = Clean(request.Address);
        site.City = Clean(request.City);
        site.Region = Clean(request.Region);
        site.Country = Clean(request.Country);
        site.Latitude = request.Latitude;
        site.Longitude = request.Longitude;
        site.GeofenceRadiusMeters =
            request.GeofenceRadiusMeters;
        site.PlannedStartDate =
            request.PlannedStartDate;
        site.PlannedEndDate =
            request.PlannedEndDate;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(site);
    }

    public async Task<SiteResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid siteId,
        ChangeSiteStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var site = await GetSiteAsync(
            siteId,
            cancellationToken);

        await EnsureCanModifyAsync(
            actor,
            site,
            currentUserId,
            cancellationToken);

        if (site.Status == request.Status)
        {
            return Map(site);
        }

        if (!IsValidTransition(
                site.Status,
                request.Status))
        {
            throw new SiteManagementException(
                $"Invalid site status transition from {site.Status} to {request.Status}.");
        }

        var today = DateOnly.FromDateTime(
            DateTime.UtcNow);

        if (request.Status == SiteStatus.Active &&
            !site.ActualStartDate.HasValue)
        {
            site.ActualStartDate = today;
        }

        if (request.Status == SiteStatus.Completed &&
            !site.ActualEndDate.HasValue)
        {
            site.ActualEndDate = today;
        }

        site.Status = request.Status;

        if (request.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            site.IsActive = false;
        }

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(site);
    }

    public async Task SetActiveStatusAsync(
        Guid currentUserId,
        Guid siteId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var site = await GetSiteAsync(
            siteId,
            cancellationToken);

        await EnsureCanModifyAsync(
            actor,
            site,
            currentUserId,
            cancellationToken);

        if (isActive &&
            (site.Status is SiteStatus.Completed or SiteStatus.Closed))
        {
            throw new SiteManagementException(
                "Completed or closed construction sites cannot be reactivated.",
                ManagementErrorType.Conflict);
        }

        site.IsActive = isActive;

        await _dbContext.SaveChangesAsync(
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<SiteResponse>> GetAssignmentOptionsAsync(
    Guid currentUserId,
    CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    if (!IsSuperAdmin(actor))
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new SiteManagementException(
                "Current user is not assigned to a company.",
                ManagementErrorType.Forbidden);
        }

        await EnsurePermissionAsync(
            currentUserId,
            actor,
            GranularPermission.HRM_SiteAssignment_View,
            "You do not have permission to view site assignment options.",
            cancellationToken);
    }

    var query = _dbContext.ConstructionSites
        .AsNoTracking()
        .Where(x =>
            x.IsActive &&
            !x.IsDeleted &&
            x.Status != SiteStatus.Completed &&
            x.Status != SiteStatus.Closed);

    if (!IsSuperAdmin(actor))
    {
        var companyId = actor.CompanyId!.Value;

        query = query.Where(x => x.CompanyId == companyId);

        var assignedSiteIds = _dbContext.UserSiteAccesses
            .AsNoTracking()
            .Where(access =>
                access.UserId == currentUserId &&
                access.CompanyId == companyId &&
                access.IsActive && !access.IsDeleted)
            .Select(access => access.SiteId);

        if (await assignedSiteIds.AnyAsync(cancellationToken))
        {
            query = query.Where(
                site => assignedSiteIds.Contains(site.Id));
        }
    }

    var sites = await query
        .OrderBy(x => x.Name)
        .ToListAsync(cancellationToken);

    return sites.Select(Map).ToArray();
}

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new SiteManagementException(
                "Current user was not found or is inactive.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
        }

        return user;
    }

    private async Task<ConstructionSite> GetSiteAsync(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.ConstructionSites
            .SingleOrDefaultAsync(
                x => x.Id == siteId,
                cancellationToken)
            ?? throw new SiteManagementException(
                "Construction site was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
    }

    private async Task EnsureSiteScopeAsync(
        User actor,
        ConstructionSite site,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != site.CompanyId)
        {
            throw new SiteManagementException(
                "You cannot access a site outside your company.",
                ManagementErrorType.Forbidden);
        }

        var activeAssignments = _dbContext.UserSiteAccesses
            .Where(access =>
                access.UserId == actor.Id &&
                access.CompanyId == site.CompanyId &&
                access.IsActive &&
                !access.IsDeleted);

        var hasActiveAssignments = await activeAssignments
            .AnyAsync(cancellationToken);

        // Any active assignment narrows access, including for
        // Company Admins and Site Managers.
        if (hasActiveAssignments)
        {
            var hasAccessToSite = await activeAssignments
                .AnyAsync(
                    access => access.SiteId == site.Id,
                    cancellationToken);

            if (!hasAccessToSite)
            {
                throw new SiteManagementException(
                    "You are not assigned to this site.",
                    ManagementErrorType.Forbidden);
            }

            return;
        }

        // Without active assignments, these roles retain company scope.
        if (HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Administrator) ||
            HasRole(actor, AppRoles.Accountant) ||
            HasRole(actor, AppRoles.SiteManager) ||
            HasRole(actor, AppRoles.HrOfficer) ||
            HasRole(actor, AppRoles.HROfficer))
        {
            return;
        }

        throw new SiteManagementException(
            "You are not assigned to this site.",
            ManagementErrorType.Forbidden);
    }

    private async Task EnsureCanCreateAsync(
        Guid currentUserId,
        User actor,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        await EnsurePermissionAsync(
            currentUserId,
            actor,
            GranularPermission.Sites_Manage,
            "You do not have permission to create construction sites.",
            cancellationToken);

        if (!HasRole(actor, AppRoles.CompanyAdmin))
        {
            throw new SiteManagementException(
                "Only Super Admins and Company Admins can create construction sites.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureCanModifyAsync(
        User actor,
        ConstructionSite site,
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        await EnsurePermissionAsync(
            currentUserId,
            actor,
            GranularPermission.Sites_Manage,
            "You do not have permission to modify construction sites.",
            cancellationToken);

        await EnsureSiteScopeAsync(
            actor,
            site,
            cancellationToken);
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        User actor,
        GranularPermission permission,
        string message,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                permission.ToString(),
                cancellationToken))
        {
            throw new SiteManagementException(
                message,
                ManagementErrorType.Forbidden);
        }
    }

    private static bool IsSuperAdmin(User user)
    {
        return HasRole(user, AppRoles.SuperAdmin);
    }

    private static bool HasRole(
        User user,
        string roleName)
    {
        return user.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private async Task ValidateBusinessUnitAsync(
        Guid companyId,
        Guid? businessUnitId,
        CancellationToken cancellationToken)
    {
        if (!businessUnitId.HasValue)
        {
            return;
        }

        var valid = await _dbContext.BusinessUnits
            .AnyAsync(
                x =>
                    x.Id == businessUnitId.Value &&
                    x.CompanyId == companyId,
                cancellationToken);

        if (!valid)
        {
            throw new SiteManagementException(
                "The selected business unit does not belong to this company.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }
    }

    private static void ValidateSiteInput(
        string siteCode,
        string name,
        decimal? latitude,
        decimal? longitude,
        decimal? geofenceRadiusMeters,
        DateOnly? plannedStartDate,
        DateOnly? plannedEndDate)
    {
        if (string.IsNullOrWhiteSpace(siteCode))
        {
            throw new SiteManagementException(
                "Site code is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new SiteManagementException(
                "Site name is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (latitude.HasValue &&
            (latitude.Value < -90 ||
             latitude.Value > 90))
        {
            throw new SiteManagementException(
                "Latitude must be between -90 and 90.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (longitude.HasValue &&
            (longitude.Value < -180 ||
             longitude.Value > 180))
        {
            throw new SiteManagementException(
                "Longitude must be between -180 and 180.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (latitude.HasValue != longitude.HasValue)
        {
            throw new SiteManagementException(
                "Latitude and longitude must be provided together.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (geofenceRadiusMeters.HasValue &&
            geofenceRadiusMeters.Value <= 0)
        {
            throw new SiteManagementException(
                "Geofence radius must be greater than zero.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (geofenceRadiusMeters.HasValue &&
            (!latitude.HasValue || !longitude.HasValue))
        {
            throw new SiteManagementException(
                "A geofence requires latitude and longitude.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (plannedStartDate.HasValue &&
            plannedEndDate.HasValue &&
            plannedEndDate.Value <
            plannedStartDate.Value)
        {
            throw new SiteManagementException(
                "Planned end date cannot be earlier than planned start date.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }
    }

    private static bool IsValidTransition(
        SiteStatus current,
        SiteStatus next)
    {
        return current switch
        {
            SiteStatus.Planning =>
                next is SiteStatus.Active
                    or SiteStatus.OnHold,

            SiteStatus.Active =>
                next is SiteStatus.OnHold
                    or SiteStatus.Completed,

            SiteStatus.OnHold =>
                next is SiteStatus.Active
                    or SiteStatus.Completed,

            SiteStatus.Completed =>
                next == SiteStatus.Closed,

            SiteStatus.Closed => false,

            _ => false
        };
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static SiteResponse Map(
        ConstructionSite site)
    {
        return new SiteResponse(
            site.Id,
            site.CompanyId,
            site.SiteCode,
            site.Name,
            site.Description,
            site.BusinessUnitId,
            site.Address,
            site.City,
            site.Region,
            site.Country,
            site.Latitude,
            site.Longitude,
            site.GeofenceRadiusMeters,
            site.PlannedStartDate,
            site.PlannedEndDate,
            site.ActualStartDate,
            site.ActualEndDate,
            site.Status,
            site.IsActive,
            site.CreatedAtUtc);
    }
}
