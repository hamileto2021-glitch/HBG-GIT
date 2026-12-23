using CSM.Application.Common.Audit;
using CSM.Application.Common.Exceptions;
using CSM.Application.Finance.BudgetLines;
using CSM.Application.Finance.BudgetLines.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class BudgetLineService : IBudgetLineService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;

    public BudgetLineService(
        ApplicationDbContext dbContext,
        IAuditService auditService)
    {
        _dbContext = dbContext;
        _auditService = auditService;
    }

    public async Task<IReadOnlyCollection<BudgetLineResponse>> GetByBudgetAsync(
        Guid currentUserId,
        Guid budgetId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        var budget = await GetBudgetAsync(
            budgetId,
            cancellationToken);

        EnsureCompanyAccess(actor, budget.CompanyId);

        var lines = await _dbContext.BudgetLines
            .AsNoTracking()
            .Include(x => x.CostCode)
            .Where(x => x.BudgetId == budgetId)
            .OrderBy(x => x.CostCode.Code)
            .ToListAsync(cancellationToken);

        return lines
            .Select(Map)
            .ToArray();
    }

    public async Task<BudgetLineResponse> GetByIdAsync(
        Guid currentUserId,
        Guid budgetLineId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        var line = await GetBudgetLineAsync(
            budgetLineId,
            cancellationToken);

        EnsureCompanyAccess(actor, line.CompanyId);

        return Map(line);
    }

    public async Task<BudgetLineResponse> CreateAsync(
        Guid currentUserId,
        CreateBudgetLineRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);

        ValidateAmounts(
            request.BudgetedAmount,
            request.RevisedAmount);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        await LockBudgetAsync(request.BudgetId, cancellationToken);

        var budget = await GetBudgetAsync(
            request.BudgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        var companyId = IsSuperAdmin(actor)
            ? budget.CompanyId
            : GetActorCompanyId(actor);

        if (budget.CompanyId != companyId)
        {
            throw new BudgetLineManagementException(
                "Budget does not belong to the current company.");
        }

        EnsureBudgetEditable(budget);

        var costCode = await GetCostCodeAsync(
            request.CostCodeId,
            companyId,
            budget.ConstructionSiteId,
            cancellationToken);

        var duplicateExists = await _dbContext.BudgetLines
            .AnyAsync(
                x =>
                    x.BudgetId == request.BudgetId &&
                    x.CostCodeId == request.CostCodeId &&
                    !x.IsDeleted,
                cancellationToken);

        if (duplicateExists)
        {
            throw new BudgetLineManagementException(
                "This cost code already exists on the selected budget.");
        }

        var line = new BudgetLine
        {
            CompanyId = companyId,
            BudgetId = budget.Id,
            CostCodeId = costCode.Id,
            Description = Clean(request.Description),
            BudgetedAmount = request.BudgetedAmount,
            RevisedAmount = request.RevisedAmount
        };

        _dbContext.BudgetLines.Add(line);

        _auditService.AddEvent(
            actor.Id,
            companyId,
            actor.Email,
            "Finance",
            "Create",
            "BudgetLine",
            line.Id.ToString(),
            $"Added budget line to budget {budget.BudgetNumber}; cost code: {costCode.Code}; budgeted: {line.BudgetedAmount}; revised: {line.RevisedAmount}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await _dbContext.Entry(line)
            .Reference(x => x.CostCode)
            .LoadAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

                return Map(line);
            });
    }

    public async Task<BudgetLineResponse> UpdateAsync(
        Guid currentUserId,
        Guid budgetLineId,
        UpdateBudgetLineRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        var line = await GetBudgetLineAsync(
            budgetLineId,
            cancellationToken);
        await LockBudgetAsync(line.BudgetId, cancellationToken);

        await _dbContext.Entry(line).ReloadAsync(cancellationToken);

        if (line.IsDeleted)
        {
            throw new BudgetLineManagementException(
                "Budget line was not found.");
        }


        EnsureCompanyAccess(
            actor,
            line.CompanyId);

        var budget = await GetBudgetAsync(
            line.BudgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        EnsureBudgetEditable(budget);

        ValidateAmounts(
            request.BudgetedAmount,
            request.RevisedAmount);

        var costCode = await GetCostCodeAsync(
            request.CostCodeId,
            line.CompanyId,
            budget.ConstructionSiteId,
            cancellationToken);

        var duplicateExists = await _dbContext.BudgetLines
            .AnyAsync(
                x =>
                    x.Id != line.Id &&
                    x.BudgetId == line.BudgetId &&
                    x.CostCodeId == costCode.Id &&
                    !x.IsDeleted,
                cancellationToken);

        if (duplicateExists)
        {
            throw new BudgetLineManagementException(
                "This cost code already exists on the selected budget.");
        }

        line.CostCodeId = costCode.Id;
        line.Description = Clean(request.Description);
        line.BudgetedAmount = request.BudgetedAmount;
        line.RevisedAmount = request.RevisedAmount;

        _auditService.AddEvent(
            actor.Id,
            line.CompanyId,
            actor.Email,
            "Finance",
            "Update",
            "BudgetLine",
            line.Id.ToString(),
            $"Updated budget line on budget {budget.BudgetNumber}; cost code: {costCode.Code}; budgeted: {line.BudgetedAmount}; revised: {line.RevisedAmount}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await _dbContext.Entry(line)
            .Reference(x => x.CostCode)
            .LoadAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

                return Map(line);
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
            ?? throw new BudgetLineManagementException(
                "Authenticated user was not found or is inactive.");
    }

    private static void EnsureCanRead(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Accountant) ||
            HasRole(actor, AppRoles.SiteManager))
        {
            return;
        }

        throw new BudgetLineManagementException(
            "You are not authorized to view budget lines.");
    }

    private static void EnsureCanModify(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.Accountant))
        {
            return;
        }

        throw new BudgetLineManagementException(
            "You are not authorized to manage budget lines.");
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
            throw new BudgetLineManagementException(
                "You are not authorized to access this budget line.");
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new BudgetLineManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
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

    private async Task<Budget> GetBudgetAsync(
        Guid budgetId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Budgets
            .SingleOrDefaultAsync(
                x =>
                    x.Id == budgetId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new BudgetLineManagementException(
                "Budget was not found.");
    }

    private async Task<BudgetLine> GetBudgetLineAsync(
        Guid budgetLineId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.BudgetLines
            .Include(x => x.CostCode)
            .SingleOrDefaultAsync(
                x =>
                    x.Id == budgetLineId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new BudgetLineManagementException(
                "Budget line was not found.");
    }

    private async Task<CostCode> GetCostCodeAsync(
        Guid costCodeId,
        Guid companyId,
        Guid? constructionSiteId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.CostCodes
            .SingleOrDefaultAsync(
                x =>
                    x.Id == costCodeId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    (x.ConstructionSiteId == null || x.ConstructionSiteId == constructionSiteId) &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new BudgetLineManagementException(
                "Cost code was not found or does not belong to the current company.");
    }

    public async Task DeleteAsync(
        Guid currentUserId,
        Guid budgetLineId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanModify(actor);

        await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        var line = await GetBudgetLineAsync(
            budgetLineId,
            cancellationToken);
        await LockBudgetAsync(line.BudgetId, cancellationToken);

        await _dbContext.Entry(line).ReloadAsync(cancellationToken);

        if (line.IsDeleted)
        {
            throw new BudgetLineManagementException(
                "Budget line was not found.");
        }


        EnsureCompanyAccess(
            actor,
            line.CompanyId);

        var budget = await GetBudgetAsync(
            line.BudgetId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            budget.CompanyId);

        EnsureBudgetEditable(budget);

        line.IsDeleted = true;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            });
    }

    private static void EnsureBudgetEditable(
        Budget budget)
    {
        if (budget.Status == BudgetStatus.Closed ||
            budget.Status == BudgetStatus.Cancelled)
        {
            throw new BudgetLineManagementException(
                $"Budget lines cannot be modified when the budget is {budget.Status}.");
        }
    }

    private static void ValidateAmounts(
        decimal budgetedAmount,
        decimal revisedAmount)
    {
        if (budgetedAmount < 0)
        {
            throw new BudgetLineManagementException(
                "Budgeted amount cannot be negative.");
        }

        if (revisedAmount < 0)
        {
            throw new BudgetLineManagementException(
                "Revised amount cannot be negative.");
        }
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

    private static BudgetLineResponse Map(
        BudgetLine line)
    {
        return new BudgetLineResponse(
            line.Id,
            line.CompanyId,
            line.BudgetId,
            line.CostCodeId,
            line.CostCode.Code,
            line.Description,
            line.BudgetedAmount,
            line.RevisedAmount,
            line.CreatedAtUtc,
            line.UpdatedAtUtc);
    }
}
