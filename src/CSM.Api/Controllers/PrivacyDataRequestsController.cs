
using System.Security.Claims;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/privacy-data-requests")]
[Authorize]
public sealed class PrivacyDataRequestsController : ControllerBase
{
    private readonly ApplicationDbContext _dbContext;

    private readonly CSM.Infrastructure.Email.AccountAlerts? _alerts;
    public PrivacyDataRequestsController(ApplicationDbContext dbContext,
        CSM.Infrastructure.Email.AccountAlerts? alerts = null)
    {
        _dbContext = dbContext;
        _alerts = alerts;
    }

    private async Task<(Guid UserId, Guid? CompanyId)?> ResolveScopeAsync(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || userId == Guid.Empty) return null;

        var claim = User.FindFirst("company_id");
        Guid? companyId = null;
        if (claim != null)
        {
            if (!Guid.TryParse(claim.Value, out var id) || id == Guid.Empty) return null;
            companyId = id;
        }
        else if (!User.IsInRole(CSM.Domain.Constants.AppRoles.SuperAdmin))
        {
            return null;
        }

        var accounts = _dbContext.Users.AsNoTracking().Where(u =>
            u.Id == userId && u.IsActive && !u.IsDeleted && u.CompanyId == companyId);

        // A missing company is never a wildcard. Recheck current role membership.
        if (companyId == null)
        {
            accounts = accounts.Where(u => u.UserRoles.Any(link =>
                !link.IsDeleted && !link.Role.IsDeleted &&
                link.Role.Name == CSM.Domain.Constants.AppRoles.SuperAdmin));
        }

        if (!await accounts.AnyAsync(ct)) return null;
        return (userId, companyId);
    }

    [HttpGet("mine")]
    public async Task<IActionResult> GetMine(
        CancellationToken cancellationToken)
    {
        var scope = await ResolveScopeAsync(cancellationToken);
        if (scope is null) return Forbid();
        var (userId, companyId) = scope.Value;

        var requests = await _dbContext.PrivacyDataRequests
            .AsNoTracking()
            .Where(request =>
                !request.IsDeleted && request.UserId == userId &&
                request.CompanyId == companyId)
            .OrderByDescending(request => request.RequestedAtUtc)
            .Select(request => new
            {
                request.Id,
                request.RequestType,
                request.Status,
                request.Description,
                request.RequestedAtUtc,
                request.CompletedAtUtc,
                request.ResolutionNotes
            })
            .ToListAsync(cancellationToken);

        return Ok(requests);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreatePrivacyDataRequest input,
        CancellationToken cancellationToken)
    {
        var scope = await ResolveScopeAsync(cancellationToken);
        if (scope is null) return Forbid();
        var (userId, companyId) = scope.Value;

        var allowedRequestTypes = new[]
        {
            "DataAccess",
            "DataCorrection",
            "DataDeletion",
            "PrivacyInquiry"
        };

        if (string.IsNullOrWhiteSpace(input.RequestType) ||
            !allowedRequestTypes.Contains(
                input.RequestType,
                StringComparer.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                message = "The requested privacy request type is invalid."
            });
        }

        var description = input.Description?.Trim();

        if (description?.Length > 2000)
        {
            return BadRequest(new
            {
                message = "Description cannot exceed 2000 characters."
            });
        }

        var request = new PrivacyDataRequest
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CompanyId = companyId,
            RequestType = allowedRequestTypes.First(type =>
                string.Equals(
                    type,
                    input.RequestType,
                    StringComparison.OrdinalIgnoreCase)),
            Status = "Submitted",
            Description = description,
            RequestedAtUtc = DateTime.UtcNow
        };

        _dbContext.PrivacyDataRequests.Add(request);
        await _dbContext.SaveChangesAsync(cancellationToken);
        if (_alerts != null) await _alerts.ReceiptAsync(userId, request.Id);

        return CreatedAtAction(
            nameof(GetMine),
            new { },
            new
            {
                request.Id,
                request.RequestType,
                request.Status,
                request.RequestedAtUtc
            });
    }

    public sealed class CreatePrivacyDataRequest
    {
        public string RequestType { get; set; } = string.Empty;

        public string? Description { get; set; }
    }
}
