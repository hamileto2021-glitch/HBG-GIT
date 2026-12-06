using CSM.Application.Features.Compliance.SafetyObservations.DTOs;
using CSM.Application.Features.Compliance.SafetyObservations.Services;
using CSM.Domain.Entities.Compliance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Features.Compliance.SafetyObservations;

public sealed class SafetyObservationService : ISafetyObservationService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public SafetyObservationService(
        ApplicationDbContext db,
        IPermissionEvaluator permissionEvaluator)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<SafetyObservationListItem>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Compliance_View,
            cancellationToken);

        var query = GetObservationQuery(actor);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            var companyId = actor.CompanyId.Value;

            query = query.Where(x => x.CompanyId == companyId);

            var siteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _db, actor, companyId, cancellationToken);

            if (siteIds.Count > 0)
                query = query.Where(x => siteIds.Contains(x.ConstructionSiteId));
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
                query = query.Where(x => false);
        }

        return await query
            .AsNoTracking()
            .OrderByDescending(x => x.ObservationDate)
            .Select(x => new SafetyObservationListItem
            {
                Id = x.Id,
                ObservationNumber = x.ObservationNumber,
                ConstructionSiteName = x.ConstructionSite.Name,
                ObservationDate = x.ObservationDate,
                Category = x.Category,
                RiskLevel = x.RiskLevel,
                Status = x.Status
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<SafetyObservationResponse> GetByIdAsync(
        Guid currentUserId,
        Guid observationId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Compliance_View,
            cancellationToken);

        var query = GetObservationQuery(actor)
            .Where(x => x.Id == observationId);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);
        }

        var entity = await query
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
            .Include(x => x.Observer)
            .Include(x => x.Employee)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Safety observation not found.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                entity.CompanyId,
                entity.ConstructionSiteId,
                cancellationToken))
        {
            throw new UnauthorizedAccessException();
        }

        return Map(entity);
    }

    public async Task<SafetyObservationResponse> CreateAsync(
        Guid currentUserId,
        CreateSafetyObservationRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Compliance_Manage,
            cancellationToken);

        var site = await GetSiteAsync(
            actor,
            request.ConstructionSiteId,
            cancellationToken);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                site.CompanyId,
                site.Id,
                cancellationToken))
        {
            throw new UnauthorizedAccessException();
        }

        await ValidateReferencesAsync(
            actor,
            site.CompanyId,
            site.Id,
            request.ProjectId,
            request.EmployeeId,
            cancellationToken);

        var entity = new SafetyObservation
        {
            CompanyId = site.CompanyId,
            ConstructionSiteId = site.Id,
            ProjectId = request.ProjectId,
            ObserverId = currentUserId,
            EmployeeId = request.EmployeeId,

            ObservationNumber = request.ObservationNumber.Trim(),
            Category = request.Category,
            ObservationDate = request.ObservationDate,
            Location = request.Location.Trim(),
            Description = request.Description.Trim(),
            RiskLevel = request.RiskLevel,
            PositiveObservation = request.PositiveObservation,
            ImmediateAction = Clean(request.ImmediateAction),
            RecommendedAction = Clean(request.RecommendedAction),
            Status = ObservationStatus.Open
        };

        _db.SafetyObservations.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);

        return await LoadSavedResponseAsync(
            actor,
            entity.Id,
            entity.CompanyId,
            cancellationToken);
    }

    public async Task<SafetyObservationResponse> UpdateAsync(
        Guid currentUserId,
        Guid observationId,
        UpdateSafetyObservationRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Compliance_Manage,
            cancellationToken);

        var query = GetObservationQuery(actor)
            .Where(x => x.Id == observationId);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);
        }

        var entity = await query.FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Safety observation not found.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                entity.CompanyId,
                entity.ConstructionSiteId,
                cancellationToken))
        {
            throw new UnauthorizedAccessException();
        }

        var site = await GetSiteAsync(
            actor,
            request.ConstructionSiteId,
            cancellationToken);

        if (site.CompanyId != entity.CompanyId)
        {
            throw new UnauthorizedAccessException(
                "A safety observation cannot be moved to another company.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                entity.CompanyId,
                site.Id,
                cancellationToken))
        {
            throw new UnauthorizedAccessException();
        }

        await ValidateReferencesAsync(
            actor,
            entity.CompanyId,
            site.Id,
            request.ProjectId,
            request.EmployeeId,
            cancellationToken);

        entity.ConstructionSiteId = site.Id;
        entity.ProjectId = request.ProjectId;
        entity.EmployeeId = request.EmployeeId;

        entity.ObservationNumber = request.ObservationNumber.Trim();
        entity.Category = request.Category;
        entity.ObservationDate = request.ObservationDate;
        entity.Location = request.Location.Trim();
        entity.Description = request.Description.Trim();
        entity.RiskLevel = request.RiskLevel;
        entity.PositiveObservation = request.PositiveObservation;
        entity.ImmediateAction = Clean(request.ImmediateAction);
        entity.RecommendedAction = Clean(request.RecommendedAction);
        entity.Status = request.Status;
        entity.ClosedAtUtc = request.ClosedAtUtc;

        await _db.SaveChangesAsync(cancellationToken);

        return await LoadSavedResponseAsync(
            actor,
            entity.Id,
            entity.CompanyId,
            cancellationToken);
    }

    private IQueryable<SafetyObservation> GetObservationQuery(User actor)
    {
        var query = _db.SafetyObservations.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        return query.Where(x => !x.IsDeleted);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _db.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(ur =>
                !ur.IsDeleted && !ur.Role.IsDeleted))
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new UnauthorizedAccessException(
                "Authenticated user was not found or is inactive.");
    }

    private async Task EnsurePermissionAsync(
        Guid userId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                userId,
                permission.ToString(),
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "You do not have permission to perform this operation.");
        }
    }

    private static bool IsSuperAdmin(User actor)
    {
        return actor.UserRoles.Any(ur =>
            !ur.IsDeleted &&
            !ur.Role.IsDeleted &&
            string.Equals(
                ur.Role.Name,
                "SuperAdmin",
                StringComparison.OrdinalIgnoreCase));
    }

    private async Task<CSM.Domain.Entities.Organization.ConstructionSite>
        GetSiteAsync(
            User actor,
            Guid siteId,
            CancellationToken cancellationToken)
    {
        var query = _db.ConstructionSites.AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            var companyId = actor.CompanyId.Value;

            query = query.Where(x => x.CompanyId == companyId);
        }

        return await query.FirstOrDefaultAsync(
            x => x.Id == siteId && x.IsActive && !x.IsDeleted,
            cancellationToken)
            ?? throw new KeyNotFoundException(
                "Construction site not found or inactive.");
    }

    private async Task ValidateReferencesAsync(
        User actor,
        Guid companyId,
        Guid siteId,
        Guid? projectId,
        Guid? employeeId,
        CancellationToken cancellationToken)
    {
        if (projectId.HasValue)
        {
            var projectQuery = _db.Projects.AsQueryable();

            if (IsSuperAdmin(actor))
                projectQuery = projectQuery.IgnoreQueryFilters();

            var validProject = await projectQuery.AnyAsync(
                x => x.Id == projectId.Value &&
                     x.CompanyId == companyId &&
                     x.ConstructionSiteId == siteId &&
                     !x.IsDeleted,
                cancellationToken);

            if (!validProject)
            {
                throw new KeyNotFoundException(
                    "Project does not belong to the selected site and company.");
            }
        }

        if (employeeId.HasValue)
        {
            var employeeQuery = _db.Employees.AsQueryable();

            if (IsSuperAdmin(actor))
                employeeQuery = employeeQuery.IgnoreQueryFilters();

            var validEmployee = await employeeQuery.AnyAsync(
                x => x.Id == employeeId.Value &&
                     x.CompanyId == companyId &&
                     !x.IsDeleted,
                cancellationToken);

            if (!validEmployee)
            {
                throw new KeyNotFoundException(
                    "Assigned employee does not belong to this company.");
            }
        }
    }

    private async Task<SafetyObservationResponse> LoadSavedResponseAsync(
        User actor,
        Guid observationId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var query = _db.SafetyObservations.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        var entity = await query
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
            .Include(x => x.Observer)
            .Include(x => x.Employee)
            .FirstOrDefaultAsync(
                x => x.Id == observationId &&
                     x.CompanyId == companyId &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new KeyNotFoundException("Safety observation not found.");

        return Map(entity);
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim();
    }

    private static SafetyObservationResponse Map(SafetyObservation x)
    {
        return new SafetyObservationResponse
        {
            Id = x.Id,
            CompanyId = x.CompanyId,
            ConstructionSiteId = x.ConstructionSiteId,
            ConstructionSiteName = x.ConstructionSite.Name,
            ProjectId = x.ProjectId,
            ProjectName = x.Project?.Name,
            ObserverId = x.ObserverId,
            ObserverName = x.Observer.Email,
            EmployeeId = x.EmployeeId,
            EmployeeName = x.Employee == null
                ? null
                : $"{x.Employee.FirstName} {x.Employee.LastName}",
            ObservationNumber = x.ObservationNumber,
            Category = x.Category,
            ObservationDate = x.ObservationDate,
            Location = x.Location,
            Description = x.Description,
            RiskLevel = x.RiskLevel,
            PositiveObservation = x.PositiveObservation,
            ImmediateAction = x.ImmediateAction,
            RecommendedAction = x.RecommendedAction,
            Status = x.Status,
            ClosedAtUtc = x.ClosedAtUtc,
            CreatedAtUtc = x.CreatedAtUtc,
            UpdatedAtUtc = x.UpdatedAtUtc
        };
    }
}
