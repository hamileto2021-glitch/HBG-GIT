using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Audit;
using CSM.Application.Finance.PettyCashAccounts;
using CSM.Application.Finance.PettyCashAccounts.Dtos;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using CSM.Domain.Constants;


namespace CSM.Infrastructure.Services;

public sealed class PettyCashAccountService : IPettyCashAccountService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;
    private readonly DocumentNumberGenerator _numberGenerator;

    public PettyCashAccountService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IAuditService auditService)
    {
        _dbContext = dbContext;
        _auditService = auditService;
        _numberGenerator = numberGenerator;
    }

    public async Task<IReadOnlyCollection<PettyCashAccountResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var query = _dbContext.PettyCashAccounts
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Where(x => !x.IsDeleted && x.ConstructionSiteId == null)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
            {
                throw new PettyCashManagementException(
                    "The current user is not associated with a company.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }

            var companyId = actor.CompanyId.Value;

            query = query.Where(x => x.CompanyId == companyId);

            if (HasRole(actor, AppRoles.SiteManager))
            {
                var activeSiteIds = await _dbContext.UserSiteAccesses
                    .Where(x => x.UserId == actor.Id
                             && x.CompanyId == companyId
                             && x.IsActive)
                    .Select(x => x.SiteId)
                    .ToListAsync(cancellationToken);

                if (activeSiteIds.Count > 0)
                {
                    query = query.Where(x =>
                        x.ConstructionSiteId == null ||
                        activeSiteIds.Contains(x.ConstructionSiteId.Value));
                }
            }
        }

        var accounts = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return accounts
            .Select(Map)
            .ToList();
    }

    public async Task<IReadOnlyCollection<PettyCashAccountResponse>> GetSiteAccountsAsync(
        Guid currentUserId,
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var site = await _dbContext.ConstructionSites
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == siteId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new PettyCashManagementException(
                "Construction site not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

        if (IsSuperAdmin(actor))
        {
            // SuperAdmin may access any site.
        }
        else
        {
            if (site.CompanyId != actor.CompanyId)
            {
                throw new PettyCashManagementException(
                    "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }


            if (HasRole(actor, AppRoles.SiteManager))
            {
                var activeSiteIds = await _dbContext.UserSiteAccesses
                    .Where(
                        x =>
                            x.UserId == actor.Id &&
                            x.CompanyId == actor.CompanyId &&
                            x.IsActive)
                    .Select(x => x.SiteId)
                    .ToListAsync(cancellationToken);

                // Company-level Site Managers can access sites within
                // their company when they have no active site assignments.
                if (activeSiteIds.Count > 0 &&
                    !activeSiteIds.Contains(siteId))
                {
                    throw new PettyCashManagementException(
                        "You are not assigned to this site's petty cash scope.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }
            }
        }

        var accounts = await _dbContext.PettyCashAccounts
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Where(
                x =>
                    x.CompanyId == site.CompanyId &&
                    x.ConstructionSiteId == siteId &&
                    !x.IsDeleted)
            .OrderBy(x => x.AccountCode)
            .ToListAsync(cancellationToken);

        return accounts
            .Select(Map)
            .ToList();
    }

    public async Task<PettyCashAccountResponse> GetByIdAsync(
        Guid currentUserId,
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var account = await _dbContext.PettyCashAccounts
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == accountId,
                cancellationToken)
            ?? throw new PettyCashManagementException(
                "Petty cash account not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

        if (IsSuperAdmin(actor))
        {
            return Map(account);
        }

        if (account.CompanyId != actor.CompanyId)
        {
            throw new PettyCashManagementException(
                "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        if (HasRole(actor, AppRoles.SiteManager))
        {
            if (!account.ConstructionSiteId.HasValue)
            {
                throw new PettyCashManagementException(
                    "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }

            var hasSiteAccess = await _dbContext.UserSiteAccesses
                .AnyAsync(
                    x =>
                        x.UserId == actor.Id &&
                        x.SiteId == account.ConstructionSiteId.Value &&
                        x.CompanyId == actor.CompanyId &&
                        x.IsActive,
                    cancellationToken);

            if (!hasSiteAccess)
            {
                throw new PettyCashManagementException(
                    "You are not assigned to this site's petty cash scope.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }
        }

        return Map(account);
    }

    public async Task<PettyCashAccountResponse> CreateAsync(
        Guid currentUserId,
        CreatePettyCashAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        Guid companyId;
        ConstructionSite? site = null;

        if (request.ConstructionSiteId.HasValue)
        {
            site = await _dbContext.ConstructionSites
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == request.ConstructionSiteId.Value &&
                        !x.IsDeleted,
                    cancellationToken)
                ?? throw new PettyCashManagementException(
                    "Construction site not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

            companyId = site.CompanyId;

            if (IsSuperAdmin(actor))
            {
                // SuperAdmin may create for any company/site.
            }
            else
            {
                if (companyId != actor.CompanyId)
                {
                    throw new PettyCashManagementException(
                        "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }

                if (HasRole(actor, AppRoles.SiteManager))
                {
                    var hasSiteAccess = await _dbContext.UserSiteAccesses
                        .AnyAsync(
                            x =>
                                x.UserId == actor.Id &&
                                x.SiteId == site.Id &&
                                x.CompanyId == actor.CompanyId &&
                                x.IsActive,
                            cancellationToken);

                    if (!hasSiteAccess)
                    {
                        throw new PettyCashManagementException(
                            "You are not assigned to this site's petty cash scope.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                    }
                }
            }
        }
        else
        {
            if (IsSuperAdmin(actor))
            {
                if (!request.CompanyId.HasValue)
                {
                    throw new PettyCashManagementException(
                        "Select a company before creating a company-level petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
                }

                var companyExists = await _dbContext.Companies
                    .AnyAsync(
                        x => x.Id == request.CompanyId.Value,
                        cancellationToken);

                if (!companyExists)
                {
                    throw new PettyCashManagementException(
                        "Selected company was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
                }

                companyId = request.CompanyId.Value;
            }
            else
            {
                if (!actor.CompanyId.HasValue)
                {
                    throw new PettyCashManagementException(
                        "The current user is not associated with a company.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }

                if (HasRole(actor, AppRoles.SiteManager))
                {
                    throw new PettyCashManagementException(
                        "Site Managers cannot create company-level petty cash accounts.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }

                companyId = actor.CompanyId.Value;
            }
        }

        var existingCodes = await _dbContext.PettyCashAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .Select(x => x.AccountCode)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;

        foreach (var code in existingCodes)
        {
            if (code.StartsWith("PCA-", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(code.AsSpan(4), out var parsed)
                && parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var accountCode = await _numberGenerator.NextAsync(
            companyId,
            "PettyCashAccount",
            "PCA-",
            0,
            existingMaximum,
            cancellationToken);

        var account = new PettyCashAccount
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            ConstructionSiteId = site?.Id,
            AccountCode = accountCode,
            AccountName = request.AccountName,
            OpeningBalance = request.OpeningBalance,
            CurrentBalance = request.OpeningBalance,
            IsActive = true,
            CreatedBy = currentUserId
        };

        _dbContext.PettyCashAccounts.Add(account);


        _auditService.AddEvent(

            actor.Id, account.CompanyId, actor.Email,

            "Finance", "Create", "PettyCashAccount", account.Id.ToString(),

            $"Created petty cash account {account.AccountCode} ({account.AccountName})"

                + (account.ConstructionSiteId.HasValue ? $" for site {account.ConstructionSiteId}." : " at company level."),

            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        account.ConstructionSite = site;

        return Map(account);
    }

    public async Task<PettyCashAccountResponse> UpdateAsync(
        Guid currentUserId,
        Guid accountId,
        UpdatePettyCashAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var account = await _dbContext.PettyCashAccounts
            .Include(x => x.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == accountId,
                cancellationToken)
            ?? throw new PettyCashManagementException(
                "Petty cash account not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

        if (IsSuperAdmin(actor))
        {
            // SuperAdmin may update any account.
        }
        else
        {
            if (account.CompanyId != actor.CompanyId)
            {
                throw new PettyCashManagementException(
                    "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }

            if (HasRole(actor, AppRoles.SiteManager))
            {
                if (!account.ConstructionSiteId.HasValue)
                {
                    throw new PettyCashManagementException(
                        "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }

                var hasSiteAccess = await _dbContext.UserSiteAccesses
                    .AnyAsync(
                        x =>
                            x.UserId == actor.Id &&
                            x.SiteId == account.ConstructionSiteId.Value &&
                            x.CompanyId == actor.CompanyId &&
                            x.IsActive,
                        cancellationToken);

                if (!hasSiteAccess)
                {
                    throw new PettyCashManagementException(
                        "You are not assigned to this site's petty cash scope.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }
            }
        }

        account.AccountName = request.AccountName;
        account.IsActive = request.IsActive;
        account.UpdatedBy = currentUserId;

        _auditService.AddEvent(
            actor.Id, account.CompanyId, actor.Email,
            "Finance", "Update", "PettyCashAccount", account.Id.ToString(),
            $"Updated petty cash account {account.AccountCode}; active status: {account.IsActive}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(account);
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
            .SingleAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken);
    }

    private static bool IsSuperAdmin(User user)
    {
        return user.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    "SuperAdmin",
                    StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasRole(User actor, string roleName)
    {
        return actor.UserRoles.Any(
            x => x.Role.Name == roleName);
    }

    private static PettyCashAccountResponse Map(
        PettyCashAccount account)
    {
        return new PettyCashAccountResponse
        {
            Id = account.Id,
            CompanyId = account.CompanyId,
            ConstructionSiteId = account.ConstructionSiteId,
            SiteName = account.ConstructionSite?.Name ?? string.Empty,
            AccountCode = account.AccountCode,
            AccountName = account.AccountName,
            OpeningBalance = account.OpeningBalance,
            CurrentBalance = account.CurrentBalance,
            IsActive = account.IsActive
        };
    }
}