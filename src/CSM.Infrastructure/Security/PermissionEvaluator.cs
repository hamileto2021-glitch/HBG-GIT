using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Security;

public sealed class PermissionEvaluator : IPermissionEvaluator
{
    private readonly ApplicationDbContext _db;

    public PermissionEvaluator(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<bool> HasPermissionAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<GranularPermission>(
                permission,
                ignoreCase: true,
                out var parsedPermission))
        {
            return false;
        }

        var isSuperAdmin = await _db.UserRoles
            .AsNoTracking()
            .AnyAsync(
                userRole =>
                    userRole.UserId == userId &&
                    !userRole.IsDeleted &&
                    !userRole.Role.IsDeleted &&
                    userRole.Role.Name == "SuperAdmin",
                cancellationToken);

        if (isSuperAdmin)
            return true;

        return await _db.UserRoles
            .AsNoTracking()
            .AnyAsync(
                userRole =>
                    userRole.UserId == userId &&
                    !userRole.IsDeleted &&
                    !userRole.Role.IsDeleted &&
                    userRole.Role.GranularPermissions.Any(
                        rolePermission =>
                            rolePermission.Permission == parsedPermission),
                cancellationToken);
    }

    public async Task<IReadOnlyCollection<string>> GetPermissionsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var isSuperAdmin = await _db.UserRoles
            .AsNoTracking()
            .AnyAsync(
                userRole =>
                    userRole.UserId == userId &&
                    !userRole.IsDeleted &&
                    !userRole.Role.IsDeleted &&
                    userRole.Role.Name == "SuperAdmin",
                cancellationToken);

        if (isSuperAdmin)
            return Enum.GetNames<GranularPermission>();

        return await _db.UserRoles
            .AsNoTracking()
            .Where(
                userRole =>
                    userRole.UserId == userId &&
                    !userRole.IsDeleted &&
                    !userRole.Role.IsDeleted)
            .SelectMany(
                userRole => userRole.Role.GranularPermissions)
            .Select(
                rolePermission =>
                    rolePermission.Permission.ToString())
            .Distinct()
            .OrderBy(permissionName => permissionName)
            .ToListAsync(cancellationToken);
    }
}
