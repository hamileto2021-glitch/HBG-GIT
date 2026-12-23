using CSM.Application.Common.Audit;
using CSM.Application.Common.Exceptions;
using CSM.Application.Finance.Expenses;
using CSM.Application.Finance.Expenses.Dtos;
using CSM.Application.Finance.Budgets;
using CSM.Application.Notifications;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ExpenseService : IExpenseService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;
    private readonly INotificationPublisher _notifications;
    private readonly IBudgetAlertService _budgetAlerts;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ExpenseService(
        ApplicationDbContext dbContext,
        IAuditService auditService,
        INotificationPublisher notifications,
        IBudgetAlertService budgetAlerts,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _auditService = auditService;
        _notifications = notifications;
        _budgetAlerts = budgetAlerts;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<ExpenseResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        await EnsureSiteAccess(
            actor,
            null,
            cancellationToken);

        IQueryable<Expense> query =
            _dbContext.Expenses.AsNoTracking();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(
                x => x.CompanyId == companyId);
        }

        query = query.Where(
            x => x.ConstructionSiteId == null);

        var expenses = await query
            .OrderByDescending(x => x.ExpenseDate)
            .ThenBy(x => x.ExpenseNumber)
            .ToListAsync(cancellationToken);

        return expenses
            .Select(x => Map(x))
            .ToArray();
    }

    public async Task<IReadOnlyCollection<ExpenseResponse>> GetBySiteAsync(
        Guid currentUserId,
        Guid constructionSiteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        await EnsureSiteAccess(
            actor,
            constructionSiteId,
            cancellationToken);

        var companyId = await _dbContext.ConstructionSites
            .Where(x => x.Id == constructionSiteId && !x.IsDeleted)
            .Select(x => x.CompanyId)
            .SingleOrDefaultAsync(cancellationToken);

        if (companyId == Guid.Empty ||
            (!IsSuperAdmin(actor) &&
             companyId != GetActorCompanyId(actor)))
        {
            throw new ExpenseManagementException(
                "Construction site was not found or does not belong to the current company.", ManagementErrorType.NotFound);
        }

        var expenses = await _dbContext.Expenses
            .AsNoTracking()
            .Where(x =>
                x.CompanyId == companyId &&
                x.ConstructionSiteId == constructionSiteId &&
                !x.IsDeleted)
            .OrderByDescending(x => x.ExpenseDate)
            .ThenBy(x => x.ExpenseNumber)
            .ToListAsync(cancellationToken);

        return expenses
            .Select(x => Map(x))
            .ToArray();
    }

    public async Task<ExpenseResponse> GetByIdAsync(
        Guid currentUserId,
        Guid expenseId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(actor, cancellationToken);

        var expense = await GetExpenseAsync(
            expenseId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            expense.CompanyId);

        await EnsureSiteAccess(
            actor,
            expense.ConstructionSiteId,
            cancellationToken);

        var approvedByName = expense.ApprovedBy.HasValue
            ? await _dbContext.Users
                .Where(x => x.Id == expense.ApprovedBy.Value)
                .Select(x => x.FirstName + " " + x.LastName)
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        return Map(expense, approvedByName);
    }

    public async Task<ExpenseResponse> CreateAsync(
        Guid currentUserId,
        CreateExpenseRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanSubmitAsync(actor, cancellationToken);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (request.ConstructionSiteId.HasValue)
            {
                companyId = await _dbContext.ConstructionSites
                    .Where(x =>
                        x.Id == request.ConstructionSiteId.Value &&
                        !x.IsDeleted)
                    .Select(x => x.CompanyId)
                    .SingleOrDefaultAsync(cancellationToken);

                if (companyId == Guid.Empty)
                    throw new ExpenseManagementException(
                        "The selected construction site was not found.", ManagementErrorType.NotFound);

                if (request.CompanyId.HasValue &&
                    request.CompanyId.Value != companyId)
                    throw new ExpenseManagementException(
                        "The selected site does not belong to the selected company.", ManagementErrorType.NotFound);
            }
            else
            {
                if (!request.CompanyId.HasValue ||
                    request.CompanyId.Value == Guid.Empty)
                    throw new ExpenseManagementException(
                        "SuperAdmin must select a company for a company-level expense.");

                companyId = request.CompanyId.Value;

                var companyExists = await _dbContext.Companies
                    .AnyAsync(
                        x => x.Id == companyId && x.IsActive && !x.IsDeleted,
                        cancellationToken);

                if (!companyExists)
                    throw new ExpenseManagementException(
                        "The selected company was not found or is inactive.", ManagementErrorType.NotFound);
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        await EnsureSiteAccess(
            actor,
            request.ConstructionSiteId,
            cancellationToken);

        var expenseYear = request.ExpenseDate.Year;
        var expensePrefix = $"EXP-{expenseYear}-";

        var existingExpenseNumbers = await _dbContext.Expenses
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == companyId &&
                x.ExpenseNumber.StartsWith(expensePrefix))
            .Select(x => x.ExpenseNumber)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;
        foreach (var existingNumber in existingExpenseNumbers)
        {
            var suffix = existingNumber[expensePrefix.Length..];
            if (long.TryParse(suffix, out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var expenseNumber = await _numberGenerator.NextAsync(
            companyId,
            "Expense",
            "EXP",
            expenseYear,
            existingMaximum,
            cancellationToken);

        var description = CleanRequired(
            request.Description,
            "Expense description");

        ValidateAmounts(
            request.Amount,
            request.TaxAmount,
            request.ExchangeRate);

        await EnsureReferencesBelongToCompanyAsync(
            companyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.CostCodeId,
            request.VendorId,
            cancellationToken);

        var expense = new Expense
        {
            CompanyId = companyId,
            ConstructionSiteId =
                request.ConstructionSiteId,
            ProjectId = request.ProjectId,
            CostCodeId = request.CostCodeId,
            VendorId = request.VendorId,
            ExpenseNumber = expenseNumber,
            ExpenseDate = request.ExpenseDate,
            Description = description,
            Amount = request.Amount,
            TaxAmount = request.TaxAmount,
            CurrencyCode = CleanCurrencyCode(
                request.CurrencyCode),
            ExchangeRate = request.ExchangeRate,
            ReferenceNumber =
                Clean(request.ReferenceNumber),
            ReceiptDocumentUrl =
                Clean(request.ReceiptDocumentUrl),
            Status = ExpenseStatus.Draft
        };

        _dbContext.Expenses.Add(expense);

        _auditService.AddEvent(
            actor.Id,
            companyId,
            actor.Email,
            "Finance",
            "Create",
            "Expense",
            expense.Id.ToString(),
            $"Created expense {expense.ExpenseNumber}; amount: {expense.CurrencyCode} {expense.Amount:N2}; status: {expense.Status}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(expense);
    }

    public async Task<ExpenseResponse> UpdateAsync(
        Guid currentUserId,
        Guid expenseId,
        UpdateExpenseRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanSubmitAsync(actor, cancellationToken);

        var expense = await GetExpenseAsync(
            expenseId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            expense.CompanyId);

        await EnsureSiteAccess(
            actor,
            expense.ConstructionSiteId,
            cancellationToken);

        await EnsureSiteAccess(
            actor,
            request.ConstructionSiteId,
            cancellationToken);

        EnsureEditable(expense);

        if (request.ConstructionSiteId != expense.ConstructionSiteId)
        {
            throw new ExpenseManagementException(
                "An expense cannot be moved to another construction site.");
        }

        var description = CleanRequired(
            request.Description,
            "Expense description");

        ValidateAmounts(
            request.Amount,
            request.TaxAmount,
            request.ExchangeRate);

        await EnsureReferencesBelongToCompanyAsync(
            expense.CompanyId,
            request.ConstructionSiteId,
            request.ProjectId,
            request.CostCodeId,
            request.VendorId,
            cancellationToken);

        expense.ConstructionSiteId =
            request.ConstructionSiteId;
        expense.ProjectId =
            request.ProjectId;
        expense.CostCodeId =
            request.CostCodeId;
        expense.VendorId =
            request.VendorId;
        expense.ExpenseDate =
            request.ExpenseDate;
        expense.Description =
            description;
        expense.Amount =
            request.Amount;
        expense.TaxAmount =
            request.TaxAmount;
        expense.CurrencyCode =
            CleanCurrencyCode(
                request.CurrencyCode);
        expense.ExchangeRate =
            request.ExchangeRate;
        expense.ReferenceNumber =
            Clean(request.ReferenceNumber);
        expense.ReceiptDocumentUrl =
            Clean(request.ReceiptDocumentUrl);

        _auditService.AddEvent(
            actor.Id,
            expense.CompanyId,
            actor.Email,
            "Finance",
            "Update",
            "Expense",
            expense.Id.ToString(),
            $"Updated expense {expense.ExpenseNumber}; amount: {expense.CurrencyCode} {expense.Amount:N2}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(expense);
    }

    public async Task<ExpenseResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid expenseId,
        ChangeExpenseStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanChangeStatusAsync(actor, request.Status, cancellationToken);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

        await LockExpenseAsync(expenseId, cancellationToken);

        var expense = await GetExpenseAsync(
            expenseId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            expense.CompanyId);

        await EnsureSiteAccess(
            actor,
            expense.ConstructionSiteId,
            cancellationToken);

        var previousStatus = expense.Status;

        EnsureValidTransition(
            previousStatus,
            request.Status);

        if (request.Status == ExpenseStatus.Approved)
        {
            expense.ApprovedBy = currentUserId;
            expense.ApprovedAtUtc = DateTime.UtcNow;
        }

        expense.Status = request.Status;

        // Submitted: remember who submitted it, and tell the people who can
        // approve it. Staged on the same DbContext, so it is saved with the
        // status change below.
        if (request.Status == ExpenseStatus.Submitted)
        {
            expense.SubmittedByUserId = currentUserId;

            await _notifications.StageForPermissionHoldersAsync(
                expense.CompanyId,
                expense.ConstructionSiteId,
                GranularPermission.Finance_Expense_Approve,
                currentUserId,
                "Expense awaiting approval",
                $"{expense.ExpenseNumber} - " +
                $"{expense.CurrencyCode} {expense.Amount:N2}",
                NotificationSeverity.Info,
                "Expense",
                expense.Id,
                cancellationToken);
        }

        // Approved: warn if this pushes a budget past 80% or 100%. Staged
        // on the same DbContext, so it is saved with the approval.
        if (request.Status == ExpenseStatus.Approved)
        {
            await LockCompanyBudgetsAsync(
                expense.CompanyId,
                cancellationToken);

            await _budgetAlerts.StageForApprovedExpenseAsync(
                expense,
                cancellationToken);
        }

        // Decision: tell the person who submitted it (unless they did it).
        if (expense.SubmittedByUserId is Guid submitter &&
            submitter != currentUserId)
        {
            var decision = request.Status switch
            {
                ExpenseStatus.Approved => ("Expense approved", NotificationSeverity.Info),
                ExpenseStatus.Rejected => ("Expense rejected", NotificationSeverity.Warning),
                ExpenseStatus.Paid => ("Expense paid", NotificationSeverity.Info),
                ExpenseStatus.Cancelled => ("Expense cancelled", NotificationSeverity.Warning),
                _ => (null, NotificationSeverity.Info)
            };

            if (decision.Item1 is not null)
            {
                _notifications.StageForUser(
                    expense.CompanyId,
                    submitter,
                    decision.Item1,
                    $"{expense.ExpenseNumber} - " +
                    $"{expense.CurrencyCode} {expense.Amount:N2}",
                    decision.Item2,
                    "Expense",
                    expense.Id);
            }
        }

        _auditService.AddEvent(
            actor.Id,
            expense.CompanyId,
            actor.Email,
            "Finance",
            "Change Status",
            "Expense",
            expense.Id.ToString(),
            $"Changed expense {expense.ExpenseNumber} status from {previousStatus} to {expense.Status}.",
            null);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

                return Map(expense);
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
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new ExpenseManagementException(
                "Authenticated user was not found.", ManagementErrorType.NotFound);
    }

    private async Task EnsureCanReadAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Expense_View.ToString(),
            cancellationToken))
        {
            return;
        }

        throw new ExpenseManagementException(
            "You are not authorized to view expenses.", ManagementErrorType.Forbidden);
    }

    private async Task EnsureCanChangeStatusAsync(
        User actor,
        ExpenseStatus status,
        CancellationToken cancellationToken)
    {
        var submitterAction =
            status is ExpenseStatus.Submitted or ExpenseStatus.Cancelled;

        var allowed = await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Expense_Approve.ToString(),
            cancellationToken);

        if (!allowed && submitterAction)
        {
            allowed = await _permissionEvaluator.HasPermissionAsync(
                actor.Id,
                GranularPermission.Finance_Expense_Submit.ToString(),
                cancellationToken);
        }

        if (allowed)
        {
            return;
        }

        throw new ExpenseManagementException(
            "You are not authorized to change this expense status.",
            ManagementErrorType.Forbidden);
    }

    private async Task EnsureCanSubmitAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
            actor.Id,
            GranularPermission.Finance_Expense_Submit.ToString(),
            cancellationToken))
        {
            return;
        }

        throw new ExpenseManagementException(
            "You are not authorized to submit expenses.", ManagementErrorType.Forbidden);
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
            throw new ExpenseManagementException(
                "You are not authorized to access this expense.", ManagementErrorType.Forbidden);
        }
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
        var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            companyId,
            cancellationToken);

        if (assignedSiteIds.Count == 0 &&
            !UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            throw new ExpenseManagementException(
                "You have no active site assignments.", ManagementErrorType.Forbidden);
        }

        if (!siteId.HasValue)
        {
            if (assignedSiteIds.Count > 0)
            {
                throw new ExpenseManagementException(
                    "Company-level expenses are outside your assigned site scope.", ManagementErrorType.Forbidden);
            }

            return;
        }

        if (assignedSiteIds.Count > 0 &&
            !assignedSiteIds.Contains(siteId.Value))
        {
            throw new ExpenseManagementException(
                "You are not assigned to this site's expense scope.", ManagementErrorType.Forbidden);
        }
    }



    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new ExpenseManagementException(
                "Current user is not assigned to a company.", ManagementErrorType.Forbidden);
        }

        return actor.CompanyId.Value;
    }

    private async Task LockExpenseAsync(
        Guid expenseId,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "Expenses"
                WHERE "Id" = {expenseId}
                  AND "IsDeleted" = FALSE
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);
    }

    private async Task LockCompanyBudgetsAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database
            .SqlQuery<Guid>($"""
                SELECT "Id" AS "Value"
                FROM "Budgets"
                WHERE "CompanyId" = {companyId}
                  AND "IsDeleted" = FALSE
                ORDER BY "Id"
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);
    }

    private async Task<Expense> GetExpenseAsync(
        Guid expenseId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Expenses
            .SingleOrDefaultAsync(
                x =>
                    x.Id == expenseId &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new ExpenseManagementException(
                "Expense was not found.", ManagementErrorType.NotFound);
    }

    private async Task EnsureReferencesBelongToCompanyAsync(
        Guid companyId,
        Guid? constructionSiteId,
        Guid? projectId,
        Guid costCodeId,
        Guid? vendorId,
        CancellationToken cancellationToken)
    {
        if (projectId.HasValue && !constructionSiteId.HasValue)
        {
            throw new ExpenseManagementException(
                "A project cannot be selected without a construction site.");
        }

        if (constructionSiteId.HasValue)
        {
            var siteExists = await _dbContext.ConstructionSites
                .AnyAsync(
                    x =>
                        x.Id == constructionSiteId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!siteExists)
            {
                throw new ExpenseManagementException(
                    "Construction site was not found or does not belong to the current company.", ManagementErrorType.NotFound);
            }
        }

        var costCodeExists = await _dbContext.CostCodes
            .AnyAsync(
                x =>
                    x.Id == costCodeId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    (x.ConstructionSiteId == null || x.ConstructionSiteId == constructionSiteId) &&
                    !x.IsDeleted,
                cancellationToken);

        if (!costCodeExists)
        {
            throw new ExpenseManagementException(
                "Cost code was not found or does not belong to the current company.", ManagementErrorType.NotFound);
        }

        if (projectId.HasValue)
        {
            if (!constructionSiteId.HasValue)
            {
                throw new ExpenseManagementException(
                    "A project cannot be selected without a construction site.");
            }

            var projectExists = await _dbContext.Projects
                .AnyAsync(
                    x =>
                        x.Id == projectId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted &&
                        x.ConstructionSiteId == constructionSiteId.Value,
                    cancellationToken);

            if (!projectExists)
            {
                throw new ExpenseManagementException(
                    "Project was not found, does not belong to the selected construction site, or does not belong to the current company.", ManagementErrorType.NotFound);
            }
        }

        if (vendorId.HasValue)
        {
            var vendorExists = await _dbContext.Vendors
                .AnyAsync(
                    x =>
                        x.Id == vendorId.Value &&
                        x.CompanyId == companyId &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!vendorExists)
            {
                throw new ExpenseManagementException(
                    "Vendor was not found or does not belong to the current company.", ManagementErrorType.NotFound);
            }
        }
    }


    private static void EnsureEditable(Expense expense)
    {
        if (expense.Status != ExpenseStatus.Draft &&
            expense.Status != ExpenseStatus.Rejected)
        {
            throw new ExpenseManagementException(
                $"Expense cannot be modified when status is {expense.Status}.", ManagementErrorType.Conflict);
        }
    }

    private static void EnsureValidTransition(
        ExpenseStatus currentStatus,
        ExpenseStatus requestedStatus)
    {
        var valid = currentStatus switch
        {
            ExpenseStatus.Draft =>
                requestedStatus is
                    ExpenseStatus.Submitted or
                    ExpenseStatus.Cancelled,

            ExpenseStatus.Submitted =>
                requestedStatus is
                    ExpenseStatus.Approved or
                    ExpenseStatus.Rejected or
                    ExpenseStatus.Cancelled,

            ExpenseStatus.Approved =>
                requestedStatus is
                    ExpenseStatus.Paid,

            ExpenseStatus.Rejected =>
                requestedStatus is
                    ExpenseStatus.Submitted or
                    ExpenseStatus.Cancelled,

            ExpenseStatus.Paid => false,

            ExpenseStatus.Cancelled => false,

            _ => false
        };

        if (!valid)
        {
            throw new ExpenseManagementException(
                $"Invalid expense status transition: {currentStatus} -> {requestedStatus}.", ManagementErrorType.Conflict);
        }
    }

    private static void ValidateAmounts(
        decimal amount,
        decimal taxAmount,
        decimal exchangeRate)
    {
        if (amount < 0)
        {
            throw new ExpenseManagementException(
                "Expense amount cannot be negative.");
        }

        if (taxAmount < 0)
        {
            throw new ExpenseManagementException(
                "Tax amount cannot be negative.");
        }

        if (exchangeRate != 1m)
        {
            throw new ExpenseManagementException(
                "ETB is the only supported currency. Exchange rate must be 1.");
        }
    }

    private static string CleanRequired(
        string? value,
        string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ExpenseManagementException(
                $"{fieldName} is required.");
        }

        return value.Trim();
    }

    private static string? Clean(
        string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string CleanCurrencyCode(
        string? value)
    {
        var currency = CleanRequired(
            value,
            "Currency code")
            .ToUpperInvariant();

        if (currency != "ETB")
        {
            throw new ExpenseManagementException(
                "Only ETB is supported. Currency code must be ETB.");
        }

        return "ETB";
    }

    private static bool IsSuperAdmin(
        User actor)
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

    private static ExpenseResponse Map(
        Expense expense,
        string? approvedByName = null)
    {
        return new ExpenseResponse(
            expense.Id,
            expense.CompanyId,
            expense.ConstructionSiteId,
            expense.ProjectId,
            expense.CostCodeId,
            expense.VendorId,
            expense.ExpenseNumber,
            expense.ExpenseDate,
            expense.Description,
            expense.Amount,
            expense.TaxAmount,
            expense.CurrencyCode,
            expense.ExchangeRate,
            expense.ReferenceNumber,
            expense.ReceiptDocumentUrl,
            expense.Status,
            expense.ApprovedBy,
            approvedByName,
            expense.ApprovedAtUtc,
            expense.CreatedAtUtc,
            expense.UpdatedAtUtc);
    }
}
