using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Audit;
using CSM.Application.Finance.PettyCashTransactions;
using CSM.Application.Finance.PettyCashTransactions.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class PettyCashTransactionService
    : IPettyCashTransactionService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IAuditService _auditService;

    public PettyCashTransactionService(
        ApplicationDbContext dbContext,
        IAuditService auditService)
    {
        _dbContext = dbContext;
        _auditService = auditService;
    }

    public async Task<IReadOnlyCollection<PettyCashTransactionResponse>> GetAllAsync(
        Guid currentUserId,
        Guid pettyCashAccountId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var account = await GetAccountAsync(
            pettyCashAccountId,
            cancellationToken);

        EnsureCompanyAccess(actor, account.CompanyId);

        await EnsureAccountSiteAccessAsync(
            actor,
            account,
            cancellationToken);

        var records = await _dbContext.PettyCashTransactions
            .AsNoTracking()
            .Include(x => x.CostCode)
            .Where(x => x.PettyCashAccountId == pettyCashAccountId)
            .OrderByDescending(x => x.TransactionDateUtc)
            .ToListAsync(cancellationToken);

        return records
            .Select(Map)
            .ToList();
    }

    public async Task<PettyCashTransactionResponse> CreateAsync(
        Guid currentUserId,
        CreatePettyCashTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var account = await GetAccountAsync(
            request.PettyCashAccountId,
            cancellationToken);

        EnsureCompanyAccess(actor, account.CompanyId);

        await EnsureAccountSiteAccessAsync(
            actor,
            account,
            cancellationToken);

        if (request.Amount <= 0)
        {
            throw new PettyCashManagementException(
                "Amount must be greater than zero.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        var type = request.TransactionType?.Trim();

        if (string.Equals(type, "CashIn", StringComparison.OrdinalIgnoreCase))
        {
            type = "CashIn";
        }
        else if (string.Equals(type, "CashOut", StringComparison.OrdinalIgnoreCase))
        {
            type = "CashOut";
        }
        else
        {
            throw new PettyCashManagementException(
                "Transaction type must be CashIn or CashOut.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        var transaction = new PettyCashTransaction
        {
            PettyCashAccountId = account.Id,
            CostCodeId = request.CostCodeId,
            CreatedByUserId = currentUserId,
            ReferenceNumber = request.ReferenceNumber.Trim(),
            TransactionType = type,
            TransactionDateUtc = DateTime.UtcNow,
            Amount = request.Amount,
            BalanceBefore = account.CurrentBalance,
            BalanceAfter = account.CurrentBalance,
            Description = request.Description.Trim(),
            Remarks = string.IsNullOrWhiteSpace(request.Remarks)
                ? null
                : request.Remarks.Trim(),
            IsApproved = false,
            ApprovedAtUtc = null,
            ApprovedByUserId = null
        };


        _dbContext.PettyCashTransactions.Add(transaction);



        _auditService.AddEvent(


            actor.Id, account.CompanyId, actor.Email,


            "Finance", "Create", "PettyCashTransaction", transaction.Id.ToString(),


            $"Created {transaction.TransactionType} petty cash transaction {transaction.ReferenceNumber} for {transaction.Amount}.",


            null);

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (transaction.CostCodeId.HasValue)
        {
            transaction.CostCode = await _dbContext.CostCodes
                .FindAsync(
                    [transaction.CostCodeId.Value],
                    cancellationToken);
        }

        return Map(transaction);
    }


    public async Task<PettyCashTransactionResponse> ApproveAsync(
        Guid currentUserId,
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        return await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var dbTransaction =
                    await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var transaction = await _dbContext.PettyCashTransactions
            .Include(x => x.PettyCashAccount)
            .SingleOrDefaultAsync(
                x => x.Id == transactionId,
                cancellationToken)
            ?? throw new PettyCashManagementException(
                "Petty cash transaction not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);

        var account = transaction.PettyCashAccount;

        await _dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "PettyCashAccounts"
                WHERE "Id" = {account.Id}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        await _dbContext.Entry(account).ReloadAsync(cancellationToken);
        await _dbContext.Entry(transaction).ReloadAsync(cancellationToken);

        EnsureCompanyAccess(actor, account.CompanyId);

        await EnsureAccountSiteAccessAsync(
            actor,
            account,
            cancellationToken);

        if (transaction.IsApproved)
        {
            throw new PettyCashManagementException(
                "This petty cash transaction has already been approved.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        var before = account.CurrentBalance;

        decimal after;
        if (transaction.TransactionType == "CashIn")
        {
            after = before + transaction.Amount;
        }
        else if (transaction.TransactionType == "CashOut")
        {
            after = before - transaction.Amount;
        }
        else
        {
            throw new PettyCashManagementException(
                "Invalid petty cash transaction type.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (after < 0)
        {
            throw new PettyCashManagementException(
                "Insufficient petty cash balance.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        account.CurrentBalance = after;
        transaction.BalanceBefore = before;
        transaction.BalanceAfter = after;
        transaction.IsApproved = true;
        transaction.ApprovedAtUtc = DateTime.UtcNow;
        transaction.ApprovedByUserId = currentUserId;

        _auditService.AddEvent(
            actor.Id, account.CompanyId, actor.Email,
            "Finance", "Approve", "PettyCashTransaction", transaction.Id.ToString(),
            $"Approved {transaction.TransactionType} petty cash transaction {transaction.ReferenceNumber} for {transaction.Amount}. Balance changed from {before} to {after}.",
            null);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);

        return Map(transaction);
                });
    }

    private async Task EnsureAccountSiteAccessAsync(
        User actor,
        PettyCashAccount account,
        CancellationToken cancellationToken)
    {
        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                account.CompanyId,
                account.ConstructionSiteId,
                cancellationToken))
        {
            throw new PettyCashManagementException(
                "You are not authorized to access this petty cash scope.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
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
            .SingleAsync(x => x.Id == currentUserId && x.IsActive && !x.IsDeleted, cancellationToken);
    }

    private async Task<PettyCashAccount> GetAccountAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        return await _dbContext.PettyCashAccounts
            .SingleAsync(x => x.Id == id, cancellationToken);
    }

    private static void EnsureCompanyAccess(
        User actor,
        Guid companyId)
    {
        if (HasRole(actor, AppRoles.SuperAdmin))
            return;

        if (actor.CompanyId != companyId)
        {
            throw new PettyCashManagementException(
                "You are not authorized to access this petty cash account.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }
    }

    private static bool HasRole(User user, string role)
    {
        return user.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                role,
                StringComparison.OrdinalIgnoreCase));
    }

    private static PettyCashTransactionResponse Map(
        PettyCashTransaction tx)
    {
        return new PettyCashTransactionResponse
        {
            Id = tx.Id,
            PettyCashAccountId = tx.PettyCashAccountId,
            CostCodeId = tx.CostCodeId,
            CostCodeName = tx.CostCode?.Name,
            ReferenceNumber = tx.ReferenceNumber,
            TransactionType = tx.TransactionType,
            TransactionDateUtc = tx.TransactionDateUtc,
            Amount = tx.Amount,
            BalanceBefore = tx.BalanceBefore,
            BalanceAfter = tx.BalanceAfter,
            Description = tx.Description,
            Remarks = tx.Remarks,
            IsApproved = tx.IsApproved
        };
    }
}