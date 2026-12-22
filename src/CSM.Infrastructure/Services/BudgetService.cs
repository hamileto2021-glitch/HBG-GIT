using CSM.Application.Common.Audit;
using CSM.Application.Common.Exceptions;
using CSM.Application.Finance.Budgets;
using CSM.Application.Finance.Budgets.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using CSM.Infrastructure.Security;

namespace CSM.Infrastructure.Services;

public sealed class BudgetService : IBudgetService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;
    private readonly IPermissionEvaluator _permissionEvaluator;
    private readonly DocumentNumberGenerator _numberGenerator;

    public BudgetService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator,
        DocumentNumberGenerator numberGenerator,
        IAuditService auditService)
    {
        _dbContext = dbContext;
        _auditService = auditService;
        _permissionEvaluator = permissionEvaluator;
        _numberGenerator = numberGenerator;
    }

    public async Task<IReadOnlyCollection<BudgetResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanRead(
            actor,
            cancellationToken);

        IQueryable<Budget> query = _dbContext.Budgets
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
                .ThenInclude(x => x!.ConstructionSite)
            .Where(x => !x.IsDeleted);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);

            var siteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (siteIds.Count > 0)
            {
                query = query.Where(x =>
                    (x.ConstructionSiteId.HasValue &&
                     siteIds.Contains(x.ConstructionSiteId.Value)) ||
                    (!x.ConstructionSiteId.HasValue &&
                     x.Project != null &&
                     siteIds.Contains(x.Project.ConstructionSiteId)));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                query = query.Where(x => false);
            }

        }

        var budgets = await query
            .OrderBy(x => x.BudgetNumber)
            .ToListAsync(cancellationToken);

        return budgets
            .Select(Map)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<BudgetResponse>> GetBySiteAsync(
        Guid currentUserId,
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanRead(
            actor,
            cancellationToken);

        await EnsureSiteAccess(
            actor,
            siteId,
            cancellationToken);

        var query = _dbContext.Budgets
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
                .ThenInclude(x => x!.ConstructionSite)
            .Where(x =>
                (x.ConstructionSiteId == siteId ||
                 (x.Project != null &&
                  x.Project.ConstructionSiteId == siteId)) &&
                !x.IsDeleted);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);
        }

        var budgets = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return budgets.Select(Map).ToArray();
    }

    public async Task<BudgetResponse> GetByIdAsync(
        Guid currentUserId,
        Guid budgetId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanRead(
            actor,
            cancellationToken);

        var budget = await GetBudgetAsync(
            budgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        await EnsureSiteAccess(
            actor,
            budget.ConstructionSiteId ?? budget.Project?.ConstructionSiteId,
            cancellationToken);

        return Map(budget);
    }


    public async Task<BudgetResponse> CreateAsync(
        Guid currentUserId,
        CreateBudgetRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanModify(
            actor,
            cancellationToken);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (!request.ConstructionSiteId.HasValue)
            {
                throw new BudgetManagementException(
                    "SuperAdmin must select a construction site to create a budget.");
            }

            var selectedCompanyId = await _dbContext.ConstructionSites
                .Where(x =>
                    x.Id == request.ConstructionSiteId.Value &&
                    x.IsActive &&
                    !x.IsDeleted)
                .Select(x => (Guid?)x.CompanyId)
                .SingleOrDefaultAsync(cancellationToken);

            if (!selectedCompanyId.HasValue)
            {
                throw new BudgetManagementException(
                    "The selected construction site was not found or is inactive.", ManagementErrorType.NotFound);
            }

            companyId = selectedCompanyId.Value;
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        var budgetYear = request.EffectiveFrom?.Year ?? DateTime.UtcNow.Year;
        var budgetPrefix = $"BUD-{budgetYear}-";

        var existingBudgetNumbers = await _dbContext.Budgets
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == companyId &&
                x.BudgetNumber.StartsWith(budgetPrefix))
            .Select(x => x.BudgetNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;
        foreach (var existingNumber in existingBudgetNumbers)
        {
            var suffix = existingNumber[budgetPrefix.Length..];
            if (long.TryParse(suffix, out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var budgetNumber = await _numberGenerator.NextAsync(
            companyId,
            "Budget",
            "BUD",
            budgetYear,
            existingMaximum,
            cancellationToken);

        var name = CleanRequired(
            request.Name,
            "Budget name");

        var currencyCode = CleanRequired(
            request.CurrencyCode,
            "Currency code")
            .ToUpperInvariant();

        ValidateMoney(
            request.TotalAmount,
            "Total amount");

        ValidateDates(
            request.EffectiveFrom,
            request.EffectiveTo);

        if (currencyCode != "ETB")
        {
            throw new BudgetManagementException(
                "Only ETB is supported. Currency code must be ETB.");
        }

        await EnsureSiteAccess(
            actor,
            request.ConstructionSiteId,
            cancellationToken);

        if (request.ConstructionSiteId.HasValue)
        {
            await EnsureProjectAccess(
                companyId,
                request.ConstructionSiteId.Value,
                request.ProjectId,
                cancellationToken);
        }
        else if (request.ProjectId.HasValue)
        {
            throw new BudgetManagementException(
                "A company-level budget cannot be assigned to a project.");
        }

        var budget = new Budget
        {
            CompanyId = companyId,
            ConstructionSiteId =
                request.ConstructionSiteId,
            ProjectId = request.ProjectId,
            BudgetNumber = budgetNumber,
            Name = name,
            Description = Clean(request.Description),
            TotalAmount = request.TotalAmount,
            CurrencyCode = currencyCode,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Status = BudgetStatus.Draft
        };

        _dbContext.Budgets.Add(budget);

        _auditService.AddEvent(
            actor.Id,
            companyId,
            actor.Email,
            "Finance",
            "Create",
            "Budget",
            budget.Id.ToString(),
            $"Created budget {budget.BudgetNumber} ({budget.Name}); site: {budget.ConstructionSiteId?.ToString() ?? "Company-level"}; amount: {budget.TotalAmount} {budget.CurrencyCode}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(budget);
    }

    public async Task<BudgetResponse> UpdateAsync(
        Guid currentUserId,
        Guid budgetId,
        UpdateBudgetRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanModify(
            actor,
            cancellationToken);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        await LockBudgetAsync(budgetId, cancellationToken);

        var budget = await GetBudgetForUpdateAsync(
            budgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        await EnsureSiteAccess(
            actor,
            budget.ConstructionSiteId ?? budget.Project?.ConstructionSiteId,
            cancellationToken);

        EnsureEditable(budget);

        var name = CleanRequired(
            request.Name,
            "Budget name");

        var currencyCode = CleanRequired(
            request.CurrencyCode,
            "Currency code")
            .ToUpperInvariant();

        ValidateMoney(
            request.TotalAmount,
            "Total amount");

        ValidateDates(
            request.EffectiveFrom,
            request.EffectiveTo);

        if (currencyCode != "ETB")
        {
            throw new BudgetManagementException(
                "Only ETB is supported. Currency code must be ETB.");
        }

        budget.Name = name;
        budget.Description = Clean(request.Description);
        budget.TotalAmount = request.TotalAmount;
        budget.CurrencyCode = currencyCode;
        budget.EffectiveFrom = request.EffectiveFrom;
        budget.EffectiveTo = request.EffectiveTo;

        _auditService.AddEvent(
            actor.Id,
            budget.CompanyId,
            actor.Email,
            "Finance",
            "Update",
            "Budget",
            budget.Id.ToString(),
            $"Updated budget {budget.BudgetNumber}; name: {budget.Name}; amount: {budget.TotalAmount} {budget.CurrencyCode}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

                return Map(budget);
            });
    }

    public async Task<BudgetResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid budgetId,
        ChangeBudgetStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanModify(
            actor,
            cancellationToken);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        await LockBudgetAsync(budgetId, cancellationToken);

        var budget = await GetBudgetForUpdateAsync(
            budgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        await EnsureSiteAccess(
            actor,
            budget.ConstructionSiteId ?? budget.Project?.ConstructionSiteId,
            cancellationToken);

        ValidateStatusTransition(
            budget.Status,
            request.Status);

        if (request.Status == BudgetStatus.Approved)
        {
            budget.ApprovedBy = currentUserId;
            budget.ApprovedAtUtc = DateTime.UtcNow;
        }

        budget.Status = request.Status;

        _auditService.AddEvent(
            actor.Id,
            budget.CompanyId,
            actor.Email,
            "Finance",
            "Change Status",
            "Budget",
            budget.Id.ToString(),
            $"Budget {budget.BudgetNumber} status changed to {budget.Status}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

                return Map(budget);
            });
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
                x => x.Id == currentUserId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new BudgetManagementException(
                "Authenticated user was not found or is inactive.");
    }

    private async Task EnsureCanRead(
        User actor,
        CancellationToken cancellationToken)
    {
        var hasPermission = await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Budget_View.ToString(),
            cancellationToken);

        if (!hasPermission)
        {
            throw new BudgetManagementException(
                "You are not authorized to view budgets.", ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureCanModify(
        User actor,
        CancellationToken cancellationToken)
    {
        var hasPermission = await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Budget_Manage.ToString(),
            cancellationToken);

        if (!hasPermission)
        {
            throw new BudgetManagementException(
                "You are not authorized to manage budgets.", ManagementErrorType.Forbidden);
        }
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
            throw new BudgetManagementException(
                "You are not authorized to access this budget.", ManagementErrorType.Forbidden);
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new BudgetManagementException(
                "Current user is not assigned to a company.", ManagementErrorType.Forbidden);
        }

        return actor.CompanyId.Value;
    }

    private async Task<Budget> GetBudgetAsync(
        Guid budgetId,
        CancellationToken cancellationToken)
    {
        var budget = await _dbContext.Budgets
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
                .ThenInclude(x => x!.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == budgetId && !x.IsDeleted,
                cancellationToken);

        if (budget is null)
        {
            throw new BudgetManagementException("Budget not found.", ManagementErrorType.NotFound);
        }

        return budget;
    }

    private async Task LockBudgetAsync(
        Guid budgetId,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "Budgets"
                WHERE "Id" = {budgetId}
                  AND "IsDeleted" = FALSE
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);
    }

    private async Task<Budget> GetBudgetForUpdateAsync(
        Guid budgetId,
        CancellationToken cancellationToken)
    {
        var budget = await _dbContext.Budgets
            .Include(x => x.ConstructionSite)
            .Include(x => x.Project)
                .ThenInclude(x => x!.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == budgetId && !x.IsDeleted,
                cancellationToken);

        if (budget is null)
        {
            throw new BudgetManagementException(
                "Budget not found.", ManagementErrorType.NotFound);
        }

        return budget;
    }

    private async Task EnsureSiteAccess(
        User actor,
        Guid? siteId,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        var companyId = GetActorCompanyId(actor);

        if (siteId.HasValue)
        {
            var siteExists = await _dbContext.ConstructionSites
                .AnyAsync(
                    x =>
                        x.Id == siteId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!siteExists)
            {
                throw new BudgetManagementException(
                    "The selected construction site is invalid or inaccessible.",
                    ManagementErrorType.NotFound);
            }
        }

        var hasAccess = await UserSiteScope.HasAccessToSiteAsync(
            _dbContext,
            actor,
            companyId,
            siteId,
            cancellationToken);

        if (!hasAccess)
        {
            throw new BudgetManagementException(
                "You are not authorized to access this budget scope.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureProjectAccess(
        Guid companyId,
        Guid siteId,
        Guid? projectId,
        CancellationToken cancellationToken)
    {
        if (!projectId.HasValue)
        {
            return;
        }

        var exists = await _dbContext.Projects
            .AnyAsync(
                x =>
                    x.Id == projectId.Value &&
                    x.CompanyId == companyId &&
                    x.ConstructionSiteId == siteId &&
                    !x.IsDeleted,
                cancellationToken);

        if (!exists)
        {
            throw new BudgetManagementException(
                "The selected project is invalid, inaccessible, or belongs to another construction site.", ManagementErrorType.NotFound);
        }
    }

    private static void EnsureEditable(Budget budget)
    {
        if (budget.Status != BudgetStatus.Draft &&
            budget.Status != BudgetStatus.PendingApproval)
        {
            throw new BudgetManagementException(
                "Only Draft or PendingApproval budgets can be edited.", ManagementErrorType.Conflict);
        }
    }

    private static void ValidateStatusTransition(
        BudgetStatus current,
        BudgetStatus next)
    {
        if (current == next)
        {
            throw new BudgetManagementException(
                $"Budget is already in {next} status.", ManagementErrorType.Conflict);
        }

        var valid = current switch
        {
            BudgetStatus.Draft =>
                next == BudgetStatus.PendingApproval ||
                next == BudgetStatus.Cancelled,

            BudgetStatus.PendingApproval =>
                next == BudgetStatus.Approved ||
                next == BudgetStatus.Draft ||
                next == BudgetStatus.Cancelled,

            BudgetStatus.Approved =>
                next == BudgetStatus.Active ||
                next == BudgetStatus.Cancelled,

            BudgetStatus.Active =>
                next == BudgetStatus.Closed,

            BudgetStatus.Closed =>
                false,

            BudgetStatus.Cancelled =>
                false,

            _ => false
        };

        if (!valid)
        {
            throw new BudgetManagementException(
                $"Invalid budget status transition from {current} to {next}.", ManagementErrorType.Conflict);
        }
    }

    private static void ValidateMoney(
        decimal amount,
        string fieldName)
    {
        if (amount < 0)
        {
            throw new BudgetManagementException(
                $"{fieldName} cannot be negative.");
        }
    }

    private static void ValidateDates(
        DateOnly? from,
        DateOnly? to)
    {
        if (from.HasValue &&
            to.HasValue &&
            to.Value < from.Value)
        {
            throw new BudgetManagementException(
                "EffectiveTo cannot be earlier than EffectiveFrom.");
        }
    }

    private static string CleanRequired(
        string? value,
        string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new BudgetManagementException(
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
        return HasRole(actor, AppRoles.SuperAdmin);
    }

    private static bool IsCompanyWide(User actor)
    {
        return IsSuperAdmin(actor) ||
               HasRole(actor, AppRoles.CompanyAdmin) ||
               HasRole(actor, AppRoles.Accountant);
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

    private static BudgetResponse Map(Budget budget)
    {
        return new BudgetResponse
        {
            Id = budget.Id,
            CompanyId = budget.CompanyId,

            ConstructionSiteId = budget.ConstructionSiteId ??
                budget.Project?.ConstructionSiteId,
            ConstructionSiteName = budget.ConstructionSite?.Name ??
                budget.Project?.ConstructionSite?.Name ?? string.Empty,

            ProjectId = budget.ProjectId,
            ProjectName = budget.Project == null
                ? null
                : $"{budget.Project.ProjectCode} - {budget.Project.Name}",

            BudgetNumber = budget.BudgetNumber,
            Name = budget.Name,
            Description = budget.Description,

            TotalAmount = budget.TotalAmount,
            CurrencyCode = budget.CurrencyCode,

            EffectiveFrom = budget.EffectiveFrom
                            ?? DateOnly.FromDateTime(budget.CreatedAtUtc),
            EffectiveTo = budget.EffectiveTo ?? budget.EffectiveFrom,

            Status = budget.Status,

            ApprovedBy = budget.ApprovedBy,
            ApprovedAtUtc = budget.ApprovedAtUtc,

            CreatedAtUtc = budget.CreatedAtUtc,
            UpdatedAtUtc = budget.UpdatedAtUtc
        };
    }
}
