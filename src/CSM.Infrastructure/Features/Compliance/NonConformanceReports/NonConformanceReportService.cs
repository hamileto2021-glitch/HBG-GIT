using System.Linq.Expressions;
using CSM.Application.Features.Compliance.NonConformanceReports;
using CSM.Domain.Entities.Compliance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Features.Compliance.NonConformanceReports;

public class NonConformanceReportService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public NonConformanceReportService(
        ApplicationDbContext db,
        IPermissionEvaluator permissionEvaluator)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<List<NonConformanceReportResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_View, ct);

        var query = GetNcrQuery(actor);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);

            var siteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _db, actor, actor.CompanyId.Value, ct);

            if (siteIds.Count > 0)
                query = query.Where(x => siteIds.Contains(x.ConstructionSiteId));
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
                query = query.Where(x => false);
        }

        return await query
            .AsNoTracking()
            .OrderByDescending(x => x.ReportedDate)
            .Select(Map())
            .ToListAsync(ct);
    }

    public async Task<NonConformanceReportResponse?> GetByIdAsync(
        Guid currentUserId,
        Guid id,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_View, ct);

        var query = GetNcrQuery(actor)
            .Where(x => x.Id == id);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);
        }

        var entity = await query.FirstOrDefaultAsync(ct);

        if (entity is null)
            return null;

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, entity.CompanyId, entity.ConstructionSiteId, ct))
            throw new UnauthorizedAccessException();

        var resultQuery = _db.NonConformanceReports.AsQueryable();

        if (IsSuperAdmin(actor))
            resultQuery = resultQuery.IgnoreQueryFilters();

        return await resultQuery
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        x.Id == id &&
                        x.CompanyId == entity.CompanyId)
            .Select(Map())
            .FirstOrDefaultAsync(ct);
    }

    public async Task<NonConformanceReportResponse> CreateAsync(
        Guid currentUserId,
        CreateNonConformanceReportRequest request,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_Manage, ct);

        var site = await GetSiteAsync(
            actor, request.ConstructionSiteId, ct);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, site.CompanyId, site.Id, ct))
            throw new UnauthorizedAccessException();

        await ValidateReferencesAsync(
            actor,
            site.CompanyId,
            site.Id,
            request.ProjectId,
            request.AssignedToEmployeeId,
            ct);

        var entity = new NonConformanceReport
        {
            CompanyId = site.CompanyId,
            ConstructionSiteId = site.Id,
            ProjectId = request.ProjectId,
            AssignedToEmployeeId = request.AssignedToEmployeeId,
            RaisedById = currentUserId,

            NcrNumber = request.NcrNumber.Trim(),
            Title = request.Title.Trim(),
            Description = request.Description.Trim(),
            Location = request.Location.Trim(),

            Severity = request.Severity,
            Status = NcrStatus.Open,
            ReportedDate = request.ReportedDate,
            DueDate = request.DueDate
        };

        _db.NonConformanceReports.Add(entity);
        await _db.SaveChangesAsync(ct);

        return (await GetByIdAsync(currentUserId, entity.Id, ct))!;
    }

    public async Task<NonConformanceReportResponse> UpdateAsync(
        Guid currentUserId,
        Guid id,
        UpdateNonConformanceReportRequest request,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_Manage, ct);

        var query = GetNcrQuery(actor)
            .Where(x => x.Id == id);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);
        }

        var entity = await query.FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("NCR not found.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, entity.CompanyId, entity.ConstructionSiteId, ct))
            throw new UnauthorizedAccessException();

        var site = await GetSiteAsync(
            actor, request.ConstructionSiteId, ct);

        if (site.CompanyId != entity.CompanyId)
            throw new UnauthorizedAccessException(
                "An NCR cannot be moved to another company.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, entity.CompanyId, site.Id, ct))
            throw new UnauthorizedAccessException();

        await ValidateReferencesAsync(
            actor,
            entity.CompanyId,
            site.Id,
            request.ProjectId,
            request.AssignedToEmployeeId,
            ct);

        entity.ConstructionSiteId = site.Id;
        entity.ProjectId = request.ProjectId;
        entity.AssignedToEmployeeId = request.AssignedToEmployeeId;

        entity.NcrNumber = request.NcrNumber.Trim();
        entity.Title = request.Title.Trim();
        entity.Description = request.Description.Trim();
        entity.Location = request.Location.Trim();

        entity.Severity = request.Severity;
        entity.Status = request.Status;
        entity.ReportedDate = request.ReportedDate;
        entity.DueDate = request.DueDate;
        entity.ClosedDate = request.ClosedDate;

        entity.RootCause = request.RootCause;
        entity.CorrectiveAction = request.CorrectiveAction;
        entity.PreventiveAction = request.PreventiveAction;

        await _db.SaveChangesAsync(ct);

        return (await GetByIdAsync(currentUserId, id, ct))!;
    }

    private IQueryable<NonConformanceReport> GetNcrQuery(User actor)
    {
        var query = _db.NonConformanceReports.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        return query.Where(x => !x.IsDeleted);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken ct)
    {
        return await _db.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(ur =>
                !ur.IsDeleted && !ur.Role.IsDeleted))
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                ct)
            ?? throw new UnauthorizedAccessException(
                "Authenticated user was not found or is inactive.");
    }

    private async Task EnsurePermissionAsync(
        Guid userId,
        GranularPermission permission,
        CancellationToken ct)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, permission.ToString(), ct))
            throw new UnauthorizedAccessException(
                "You do not have permission to perform this operation.");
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
        GetSiteAsync(User actor, Guid siteId, CancellationToken ct)
    {
        var query = _db.ConstructionSites.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else if (!actor.CompanyId.HasValue)
            throw new UnauthorizedAccessException();

        var isSuperAdmin = IsSuperAdmin(actor);

        var site = await query.FirstOrDefaultAsync(
            x => x.Id == siteId &&
                 x.IsActive &&
                 !x.IsDeleted &&
                 (isSuperAdmin ||
                  x.CompanyId == actor.CompanyId!.Value),
            ct);

        return site ?? throw new KeyNotFoundException(
            "Construction site not found or inactive.");
    }

    private async Task ValidateReferencesAsync(
        User actor,
        Guid companyId,
        Guid siteId,
        Guid? projectId,
        Guid? employeeId,
        CancellationToken ct)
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
                ct);

            if (!validProject)
                throw new KeyNotFoundException(
                    "Project does not belong to the selected site and company.");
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
                ct);

            if (!validEmployee)
                throw new KeyNotFoundException(
                    "Assigned employee does not belong to this company.");
        }
    }

    private static Expression<Func<NonConformanceReport,
        NonConformanceReportResponse>> Map()
    {
        return x => new NonConformanceReportResponse
        {
            Id = x.Id,
            CompanyId = x.CompanyId,

            ConstructionSiteId = x.ConstructionSiteId,
            ConstructionSiteName = x.ConstructionSite.Name,

            ProjectId = x.ProjectId,
            ProjectName = x.Project != null ? x.Project.Name : null,

            RaisedById = x.RaisedById,
            RaisedByName = x.RaisedBy.FirstName + " " + x.RaisedBy.LastName,

            AssignedToEmployeeId = x.AssignedToEmployeeId,
            AssignedToEmployeeName = x.AssignedToEmployee != null
                ? x.AssignedToEmployee.FirstName + " " +
                  x.AssignedToEmployee.LastName
                : null,

            NcrNumber = x.NcrNumber,
            Title = x.Title,
            Description = x.Description,
            Location = x.Location,

            Severity = x.Severity,
            Status = x.Status,

            ReportedDate = x.ReportedDate,
            DueDate = x.DueDate,
            ClosedDate = x.ClosedDate,

            RootCause = x.RootCause,
            CorrectiveAction = x.CorrectiveAction,
            PreventiveAction = x.PreventiveAction,

            CreatedAtUtc = x.CreatedAtUtc,
            UpdatedAtUtc = x.UpdatedAtUtc
        };
    }
}
