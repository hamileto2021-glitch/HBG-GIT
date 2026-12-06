using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Domain.Constants;
using CSM.Application.Procurement.EquipmentUtilization;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = "Equipment.View")]
public sealed class EquipmentUtilizationController : ControllerBase
{
    private readonly EquipmentUtilizationService _service;
    private readonly ApplicationDbContext _dbContext;

    public EquipmentUtilizationController(
        EquipmentUtilizationService service,
        ApplicationDbContext dbContext)
    {
        _service = service;
        _dbContext = dbContext;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EquipmentUtilizationResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        try
        {
            var userId = GetCurrentUserId();

            var user = await _dbContext.Users
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(x => x.UserRoles.Where(userRole =>
                    !userRole.IsDeleted &&
                    !userRole.Role.IsDeleted))
                    .ThenInclude(x => x.Role)
                .SingleOrDefaultAsync(
                    x => x.Id == userId &&
                         x.IsActive &&
                         !x.IsDeleted,
                    cancellationToken);

            if (user is null)
            {
                throw new EquipmentManagementException(
                    "Authenticated user was not found.");
            }

            var isSuperAdmin = user.UserRoles.Any(role =>
                !role.IsDeleted &&
                !role.Role.IsDeleted &&
                string.Equals(
                    role.Role.Name,
                    AppRoles.SuperAdmin,
                    StringComparison.OrdinalIgnoreCase));

            if (!isSuperAdmin && !user.CompanyId.HasValue)
            {
                throw new EquipmentManagementException(
                    "Current user is not assigned to a company.");
            }

            IReadOnlyCollection<Guid>? authorizedSiteIds = null;

            var isCompanyAdmin = user.UserRoles.Any(role =>
                !role.IsDeleted &&
                !role.Role.IsDeleted &&
                string.Equals(
                    role.Role.Name,
                    AppRoles.CompanyAdmin,
                    StringComparison.OrdinalIgnoreCase));

            if (!isSuperAdmin && !isCompanyAdmin)
            {
                var assignedSiteIds = await _dbContext.UserSiteAccesses
                    .AsNoTracking()
                    .Where(access =>
                        access.UserId == userId &&
                        access.CompanyId == user.CompanyId &&
                        access.IsActive &&
                        !access.IsDeleted &&
                        access.Site.IsActive &&
                        !access.Site.IsDeleted)
                    .Select(access => access.SiteId)
                    .Distinct()
                    .ToListAsync(cancellationToken);

                if (assignedSiteIds.Count > 0)
                {
                    authorizedSiteIds = assignedSiteIds;
                }
                else
                {
                    var hasCompanyWideSiteAccess = user.UserRoles.Any(role =>
                        !role.IsDeleted &&
                        !role.Role.IsDeleted &&
                        (string.Equals(role.Role.Name, AppRoles.Accountant, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(role.Role.Name, AppRoles.SiteManager, StringComparison.OrdinalIgnoreCase)));

                    if (!hasCompanyWideSiteAccess)
                    {
                        authorizedSiteIds = Array.Empty<Guid>();
                    }
                }
            }

            var result = await _service.GetAllAsync(
                userId,
                isSuperAdmin ? null : user.CompanyId,
                authorizedSiteIds,
                cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    private Guid GetCurrentUserId()
    {
        var value =
            User.FindFirstValue(ClaimTypes.NameIdentifier) ??
            User.FindFirstValue("sub");

        if (!Guid.TryParse(
                value,
                out var userId))
        {
            throw new EquipmentManagementException(
                "Current user identity is invalid.");
        }

        return userId;
    }
}