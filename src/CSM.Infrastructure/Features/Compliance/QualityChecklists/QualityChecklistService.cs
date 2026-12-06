using System.Linq.Expressions;
using CSM.Application.Features.Compliance.QualityChecklists;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Compliance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Features.Compliance.QualityChecklists;

public class QualityChecklistService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public QualityChecklistService(
        ApplicationDbContext db,
        IPermissionEvaluator permissionEvaluator)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<List<QualityChecklistResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_View, ct);

        var query = GetChecklistQuery(actor);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            var companyId = actor.CompanyId.Value;
            query = query.Where(x => x.CompanyId == companyId);

            var siteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _db, actor, companyId, ct);

            if (siteIds.Count > 0)
                query = query.Where(x => siteIds.Contains(x.ConstructionSiteId));
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
                query = query.Where(x => false);
        }

        return await query
            .AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(Map())
            .ToListAsync(ct);
    }

    public async Task<QualityChecklistResponse?> GetByIdAsync(
        Guid currentUserId,
        Guid id,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_View, ct);

        var query = GetChecklistQuery(actor).Where(x => x.Id == id);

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

        return await GetChecklistQuery(actor)
            .AsNoTracking()
            .Where(x => x.Id == id && x.CompanyId == entity.CompanyId)
            .Select(Map())
            .FirstOrDefaultAsync(ct);
    }

    public async Task<QualityChecklistResponse> CreateAsync(
        Guid currentUserId,
        CreateQualityChecklistRequest request,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_Manage, ct);

        var site = await GetSiteAsync(actor, request.ConstructionSiteId, ct);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, site.CompanyId, site.Id, ct))
            throw new UnauthorizedAccessException();

        var entity = new QualityChecklist
        {
            CompanyId = site.CompanyId,
            ConstructionSiteId = site.Id,
            Name = request.Name.Trim(),
            Category = request.Category.Trim(),
            Description = request.Description?.Trim(),
            IsActive = true
        };

        foreach (var item in request.Items)
        {
            entity.Items.Add(new QualityChecklistItem
            {
                Sequence = item.Sequence,
                Requirement = item.Requirement.Trim(),
                IsMandatory = item.IsMandatory
            });
        }

        _db.QualityChecklists.Add(entity);
        await _db.SaveChangesAsync(ct);

        return await MapSavedAsync(entity.CompanyId, entity.Id, ct);
    }

    public async Task<QualityChecklistResponse> UpdateAsync(
        Guid currentUserId,
        Guid id,
        UpdateQualityChecklistRequest request,
        CancellationToken ct = default)
    {
        var actor = await GetActorAsync(currentUserId, ct);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Compliance_Manage, ct);

        var query = GetChecklistQuery(actor);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
                throw new UnauthorizedAccessException();

            query = query.Where(x => x.CompanyId == actor.CompanyId.Value);
        }

        var entity = await query.FirstOrDefaultAsync(
            x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Checklist not found.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, entity.CompanyId, entity.ConstructionSiteId, ct))
            throw new UnauthorizedAccessException();

        var site = await GetSiteAsync(actor, request.ConstructionSiteId, ct);

        if (site.CompanyId != entity.CompanyId)
            throw new UnauthorizedAccessException(
                "A checklist cannot be moved to another company.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db, actor, entity.CompanyId, site.Id, ct))
            throw new UnauthorizedAccessException();

        entity.ConstructionSiteId = site.Id;
        entity.Name = request.Name.Trim();
        entity.Category = request.Category.Trim();
        entity.Description = request.Description?.Trim();
        entity.IsActive = request.IsActive;

        await _db.SaveChangesAsync(ct);

        await _db.QualityChecklistItems
            .Where(x => x.QualityChecklistId == id && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsDeleted, true)
                .SetProperty(x => x.DeletedAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), ct);

        var newItems = request.Items
            .OrderBy(x => x.Sequence)
            .Select(x => new QualityChecklistItem
            {
                QualityChecklistId = id,
                Sequence = x.Sequence,
                Requirement = x.Requirement.Trim(),
                IsMandatory = x.IsMandatory
            });

        await _db.QualityChecklistItems.AddRangeAsync(newItems, ct);
        await _db.SaveChangesAsync(ct);

        return await MapSavedAsync(entity.CompanyId, entity.Id, ct);
    }

    private IQueryable<QualityChecklist> GetChecklistQuery(User actor)
    {
        var query = _db.QualityChecklists.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        return query.Where(x => !x.IsDeleted);
    }

    private async Task<QualityChecklistResponse> MapSavedAsync(
        Guid companyId,
        Guid id,
        CancellationToken ct)
    {
        return await _db.QualityChecklists
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        x.CompanyId == companyId &&
                        x.Id == id)
            .Select(Map())
            .FirstAsync(ct);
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
                x => x.Id == userId && x.IsActive && !x.IsDeleted, ct)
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
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));
    }

    private async Task<CSM.Domain.Entities.Organization.ConstructionSite>
        GetSiteAsync(User actor, Guid siteId, CancellationToken ct)
    {
        var query = _db.ConstructionSites.AsQueryable();
        var isSuperAdmin = IsSuperAdmin(actor);

        if (isSuperAdmin)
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
            x => x.Id == siteId && x.IsActive && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException(
                "Construction site not found or inactive.");
    }

    private static Expression<Func<QualityChecklist,
        QualityChecklistResponse>> Map()
    {
        return x => new QualityChecklistResponse
        {
            Id = x.Id,
            ConstructionSiteId = x.ConstructionSiteId,
            ConstructionSiteName = x.ConstructionSite.Name,
            CompanyId = x.CompanyId,
            Name = x.Name,
            Category = x.Category,
            Description = x.Description,
            IsActive = x.IsActive,
            Items = x.Items
                .Where(i => !i.IsDeleted)
                .OrderBy(i => i.Sequence)
                .Select(i => new QualityChecklistItemDto
                {
                    Id = i.Id,
                    Sequence = i.Sequence,
                    Requirement = i.Requirement,
                    IsMandatory = i.IsMandatory
                })
                .ToList()
        };
    }
}
