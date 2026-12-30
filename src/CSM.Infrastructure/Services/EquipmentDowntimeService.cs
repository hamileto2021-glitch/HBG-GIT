using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Procurement.EquipmentDowntime;
using CSM.Application.Procurement.EquipmentDowntime.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class EquipmentDowntimeService
    : IEquipmentDowntimeService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentDowntimeService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<EquipmentDowntimeResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? equipmentId = null,
        Guid? constructionSiteId = null,
        bool? openOnly = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(currentUserId, GranularPermission.Equipment_View,
            "You are not authorized to view equipment downtime records.", cancellationToken);

        var query = _dbContext.EquipmentDowntimeRecords
            .AsNoTracking()
            .Include(x => x.Equipment)
            .Include(x => x.ConstructionSite)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(
                x => x.CompanyId == GetActorCompanyId(actor));
        }

        if (!IsSuperAdmin(actor))
        {
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                GetActorCompanyId(actor),
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(x => x.ConstructionSiteId.HasValue && assignedSiteIds.Contains(x.ConstructionSiteId.Value));
            } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (equipmentId.HasValue)
        {
            query = query.Where(
                x => x.EquipmentId == equipmentId.Value);
        }

        if (constructionSiteId.HasValue)
        {
            query = query.Where(
                x => x.ConstructionSiteId ==
                     constructionSiteId.Value);
        }

        if (openOnly.HasValue)
        {
            query = openOnly.Value
                ? query.Where(x => !x.EndedAtUtc.HasValue)
                : query.Where(x => x.EndedAtUtc.HasValue);
        }

        var records = await query
            .OrderByDescending(x => x.StartedAtUtc)
            .ToListAsync(cancellationToken);

        return records
            .Select(Map)
            .ToArray();
    }

    public async Task<EquipmentDowntimeResponse> GetByIdAsync(
        Guid currentUserId,
        Guid downtimeId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_View,
            "You are not authorized to view equipment downtime records.",
            cancellationToken);

        EnsureCanView(actor);

        var downtime = await GetDowntimeAsync(
            downtimeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            downtime.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                downtime.CompanyId,
                downtime.ConstructionSiteId,
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(
                "You are not assigned to this downtime record's site.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        return Map(downtime);
    }

    public async Task<EquipmentDowntimeResponse> CreateAsync(
        Guid currentUserId,
        CreateEquipmentDowntimeRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_Manage,
            "You are not authorized to manage equipment downtime records.",
            cancellationToken);

        EnsureCanManage(actor);

        static DateTime NormalizeUtc(DateTime value) =>
            value.Kind switch
            {
                DateTimeKind.Local => value.ToUniversalTime(),
                DateTimeKind.Unspecified => DateTime.SpecifyKind(
                    value, DateTimeKind.Utc),
                _ => value
            };

        request = request with
        {
            StartedAtUtc = NormalizeUtc(request.StartedAtUtc),
            EndedAtUtc = request.EndedAtUtc.HasValue
                ? NormalizeUtc(request.EndedAtUtc.Value)
                : null
        };

        ValidateRequest(
            request.DowntimeNumber,
            request.Reason,
            request.StartedAtUtc,
            request.EndedAtUtc,
            validateNumber: false);

        var equipment = await _dbContext.Equipment
            .SingleOrDefaultAsync(
                x => x.Id == request.EquipmentId,
                cancellationToken)
            ?? throw new EquipmentDowntimeManagementException(
                "Equipment was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

        EnsureCompanyAccess(
            actor,
            equipment.CompanyId);

        var existingDowntimeNumbers = await _dbContext.EquipmentDowntimeRecords
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == equipment.CompanyId &&
                x.DowntimeNumber.StartsWith("EDT-"))
            .Select(x => x.DowntimeNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;

        foreach (var code in existingDowntimeNumbers)
        {
            if (code.Length > 4 &&
                long.TryParse(code.AsSpan(4), out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var downtimeNumber = await _numberGenerator.NextAsync(
            equipment.CompanyId,
            "EquipmentDowntime",
            "EDT-",
            0,
            existingMaximum,
            cancellationToken);

        if (!equipment.IsActive)
        {
            throw new EquipmentDowntimeManagementException(
                "Inactive equipment cannot have downtime recorded.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        if (request.ConstructionSiteId.HasValue)
        {
            await EnsureConstructionSiteAccess(
                equipment.CompanyId,
                request.ConstructionSiteId.Value,
                cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                equipment.CompanyId,
                request.ConstructionSiteId,
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(
                "You are not assigned to this site's equipment downtime scope.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        if (!request.EndedAtUtc.HasValue)
        {
            var openDowntime = await _dbContext
                .EquipmentDowntimeRecords
                .AnyAsync(
                    x =>
                        x.CompanyId == equipment.CompanyId &&
                        x.EquipmentId == equipment.Id &&
                        !x.EndedAtUtc.HasValue,
                    cancellationToken);

            if (openDowntime)
            {
                throw new EquipmentDowntimeManagementException(
                    "This equipment already has an open downtime record.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
            }
        }

        var downtime = new EquipmentDowntime
        {
            CompanyId = equipment.CompanyId,
            EquipmentId = equipment.Id,
            ConstructionSiteId = request.ConstructionSiteId,
            StartedAtUtc = request.StartedAtUtc,
            EndedAtUtc = request.EndedAtUtc,
            DowntimeNumber = downtimeNumber,
            Reason = request.Reason.Trim(),
            Resolution = Clean(request.Resolution),
            Equipment = equipment
        };

        _dbContext.EquipmentDowntimeRecords.Add(downtime);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await _dbContext.Entry(downtime)
            .Reference(x => x.ConstructionSite)
            .LoadAsync(cancellationToken);

        return Map(downtime);
    }

    public async Task<EquipmentDowntimeResponse> UpdateAsync(
        Guid currentUserId,
        Guid downtimeId,
        UpdateEquipmentDowntimeRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_Manage,
            "You are not authorized to manage equipment downtime records.",
            cancellationToken);

        EnsureCanManage(actor);

        ValidateRequest(
            "VALID",
            request.Reason,
            request.StartedAtUtc,
            request.EndedAtUtc,
            validateNumber: false);

        var downtime = await GetDowntimeAsync(
            downtimeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            downtime.CompanyId);

        if (downtime.ConstructionSiteId.HasValue)
        {
            await EnsureConstructionSiteAccess(
                downtime.CompanyId,
                downtime.ConstructionSiteId.Value,
                cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                downtime.CompanyId,
                downtime.ConstructionSiteId,
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(
                "You are not assigned to this downtime record's site.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        if (request.ConstructionSiteId.HasValue)
        {
            await EnsureConstructionSiteAccess(
                downtime.CompanyId,
                request.ConstructionSiteId.Value,
                cancellationToken);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                downtime.CompanyId,
                request.ConstructionSiteId,
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(
                "You are not assigned to the selected downtime site.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        if (request.EndedAtUtc.HasValue &&
            request.EndedAtUtc.Value < request.StartedAtUtc)
        {
            throw new EquipmentDowntimeManagementException(
                "Downtime end time cannot be earlier than start time.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        downtime.ConstructionSiteId =
            request.ConstructionSiteId;

        downtime.StartedAtUtc =
            request.StartedAtUtc;

        downtime.EndedAtUtc =
            request.EndedAtUtc;

        downtime.Reason =
            request.Reason.Trim();

        downtime.Resolution =
            Clean(request.Resolution);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(downtime);
    }

    public async Task<EquipmentDowntimeResponse> CloseAsync(
        Guid currentUserId,
        Guid downtimeId,
        DateTime endedAtUtc,
        string? resolution,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_Manage,
            "You are not authorized to manage equipment downtime records.",
            cancellationToken);

        EnsureCanManage(actor);

        var downtime = await GetDowntimeAsync(
            downtimeId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            downtime.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                downtime.CompanyId,
                downtime.ConstructionSiteId,
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(
                "You are not assigned to this downtime record's site.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        if (downtime.EndedAtUtc.HasValue)
        {
            throw new EquipmentDowntimeManagementException(
                "This downtime record is already closed.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        var normalizedEndedAtUtc = endedAtUtc.Kind == DateTimeKind.Utc
            ? endedAtUtc
            : endedAtUtc.ToUniversalTime();

        if (normalizedEndedAtUtc < downtime.StartedAtUtc)
        {
            throw new EquipmentDowntimeManagementException(
                "Downtime end time cannot be earlier than start time.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        downtime.EndedAtUtc = normalizedEndedAtUtc;
        downtime.Resolution = Clean(resolution);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(downtime);
    }

    private async Task<EquipmentDowntime> GetDowntimeAsync(
        Guid downtimeId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.EquipmentDowntimeRecords
            .Include(x => x.Equipment)
            .Include(x => x.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == downtimeId,
                cancellationToken)
            ?? throw new EquipmentDowntimeManagementException(
                "Equipment downtime record was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
    }

    private async Task EnsureConstructionSiteAccess(
        Guid companyId,
        Guid constructionSiteId,
        CancellationToken cancellationToken)
    {
        var site = await _dbContext.ConstructionSites
            .SingleOrDefaultAsync(
                x =>
                    x.Id == constructionSiteId &&
                    x.CompanyId == companyId,
                cancellationToken);

        if (site is null)
        {
            throw new EquipmentDowntimeManagementException(
                "Construction site was not found in the equipment company.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
        }

        if (!site.IsActive ||
            site.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentDowntimeManagementException(
                "Equipment downtime cannot be recorded or modified at inactive, completed or closed construction sites.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }
    }

    private static void ValidateRequest(
        string downtimeNumber,
        string reason,
        DateTime startedAtUtc,
        DateTime? endedAtUtc,
        bool validateNumber = true)
    {
        if (validateNumber)
        {
            if (string.IsNullOrWhiteSpace(downtimeNumber))
            {
                throw new EquipmentDowntimeManagementException(
                    "Downtime number is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
            }

            if (downtimeNumber.Trim().Length > 30)
            {
                throw new EquipmentDowntimeManagementException(
                    "Downtime number cannot exceed 30 characters.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
            }
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new EquipmentDowntimeManagementException(
                "Downtime reason is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (reason.Trim().Length > 500)
        {
            throw new EquipmentDowntimeManagementException(
                "Downtime reason cannot exceed 500 characters.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (endedAtUtc.HasValue &&
            endedAtUtc.Value < startedAtUtc)
        {
            throw new EquipmentDowntimeManagementException(
                "Downtime end time cannot be earlier than start time.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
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
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new EquipmentDowntimeManagementException(
                "Authenticated user was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        string message,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                permission.ToString(),
                cancellationToken))
        {
            throw new EquipmentDowntimeManagementException(message);
        }
    }

    private static void EnsureCanView(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Administrator) ||
            HasRole(actor, AppRoles.SiteManager) ||
            HasRole(actor, AppRoles.Accountant))
        {
            return;
        }

        throw new EquipmentDowntimeManagementException(
            "You are not authorized to view equipment downtime.",
            CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
    }

    private static void EnsureCanManage(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Administrator) ||
            HasRole(actor, AppRoles.SiteManager))
        {
            return;
        }

        throw new EquipmentDowntimeManagementException(
            "You are not authorized to manage equipment downtime.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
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
            throw new EquipmentDowntimeManagementException(
                "You are not authorized to access this equipment downtime record.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new EquipmentDowntimeManagementException(
                "Current user is not assigned to a company.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        return actor.CompanyId.Value;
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

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static EquipmentDowntimeResponse Map(
        EquipmentDowntime downtime)
    {
        double? durationHours = null;

        if (downtime.EndedAtUtc.HasValue)
        {
            durationHours =
                (downtime.EndedAtUtc.Value -
                 downtime.StartedAtUtc)
                .TotalHours;
        }

        return new EquipmentDowntimeResponse(
            downtime.Id,
            downtime.CompanyId,
            downtime.EquipmentId,
            downtime.Equipment.EquipmentCode,
            downtime.Equipment.Name,
            downtime.ConstructionSiteId,
            downtime.ConstructionSite?.SiteCode,
            downtime.ConstructionSite?.Name,
            downtime.StartedAtUtc,
            downtime.EndedAtUtc,
            downtime.DowntimeNumber,
            downtime.Reason,
            downtime.Resolution,
            durationHours,
            downtime.CreatedAtUtc,
            downtime.UpdatedAtUtc);
    }
}
