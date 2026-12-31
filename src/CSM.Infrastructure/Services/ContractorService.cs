using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.HRM.Contractors;
using CSM.Application.HRM.Contractors.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.HRM;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using CSM.Domain.Enums;
using CSM.Infrastructure.Security;

namespace CSM.Infrastructure.Services;

public sealed class ContractorService : IContractorService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;
    private readonly DocumentNumberGenerator _numberGenerator;

    public ContractorService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator,
        DocumentNumberGenerator numberGenerator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
        _numberGenerator = numberGenerator;
    }

    public async Task<IReadOnlyCollection<ContractorResponse>> GetAllAsync(
        Guid currentUserId,
        bool? isActive,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCompanyWideAccessAsync(actor, cancellationToken);

        var canRead =
            await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.HRM_Contractor_View.ToString(),
                cancellationToken);

        if (!canRead)
        {
            throw new ContractorManagementException(
                "You are not authorized to access contractors.");
        }

        var query = _dbContext.Contractors
            .AsNoTracking()
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(
                x => x.CompanyId == GetActorCompanyId(actor));
        }

        if (isActive.HasValue)
        {
            query = query.Where(
                x => x.IsActive == isActive.Value);
        }

        var contractors = await query
            .OrderBy(x => x.ContractorCode)
            .ThenBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return contractors
            .Select(Map)
            .ToList();
    }

    public async Task<ContractorResponse> GetByIdAsync(
        Guid currentUserId,
        Guid contractorId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCompanyWideAccessAsync(actor, cancellationToken);

        var canRead =
            await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.HRM_Contractor_View.ToString(),
                cancellationToken);

        if (!canRead)
        {
            throw new ContractorManagementException(
                "You are not authorized to access contractors.");
        }

        var contractor = await GetContractorAsync(
            actor,
            contractorId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            contractor.CompanyId);

        return Map(contractor);
    }

    public async Task<ContractorResponse> CreateAsync(
        Guid currentUserId,
        CreateContractorRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCompanyWideAccessAsync(actor, cancellationToken);

        await EnsureCanManageAsync(
            currentUserId,
            cancellationToken);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new ContractorManagementException(
                    "SuperAdmin must select a company to create a contractor.");
            }

            companyId = request.CompanyId.Value;

            var companyExists = await _dbContext.Companies
                .AnyAsync(
                    x =>
                        x.Id == companyId &&
                        x.IsActive &&
                        !x.IsDeleted,
                    cancellationToken);

            if (!companyExists)
            {
                throw new ContractorManagementException(
                    "The selected company was not found or is inactive.");
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        var name = Clean(request.Name);

        if (name is null)
        {
            throw new ContractorManagementException(
                "Contractor name is required.");
        }

        if (name.Length > 200)
        {
            throw new ContractorManagementException(
                "Contractor name cannot exceed 200 characters.");
        }

        var existingCodes = await _dbContext.Contractors
            .IgnoreQueryFilters()
            .Where(x =>
                x.CompanyId == companyId &&
                x.ContractorCode.StartsWith("CTR-"))
            .Select(x => x.ContractorCode)
            .ToListAsync(cancellationToken);

        long existingMaximum = 0;
        foreach (var code in existingCodes)
        {
            if (code.Length > 4 &&
                long.TryParse(code.AsSpan(4), out var parsed) &&
                parsed > existingMaximum)
            {
                existingMaximum = parsed;
            }
        }

        var contractorCode = await _numberGenerator.NextAsync(
            companyId,
            "Contractor",
            "CTR-",
            0,
            existingMaximum,
            cancellationToken);

        var contractor = new Contractor
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            ContractorCode = contractorCode,
            Name = name,
            ContactPerson = Clean(request.ContactPerson),
            PhoneNumber = Clean(request.PhoneNumber),
            Email = Clean(request.Email),
            TaxIdentificationNumber =
                Clean(request.TaxIdentificationNumber),
            RegistrationNumber =
                Clean(request.RegistrationNumber),
            Address = Clean(request.Address),
            IsActive = request.IsActive,
            CreatedBy = currentUserId
        };

        _dbContext.Contractors.Add(contractor);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(contractor);
    }

    public async Task<ContractorResponse> UpdateAsync(
        Guid currentUserId,
        Guid contractorId,
        UpdateContractorRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCompanyWideAccessAsync(actor, cancellationToken);

        await EnsureCanManageAsync(
            currentUserId,
            cancellationToken);

        var contractor = await GetContractorAsync(
            actor,
            contractorId,
            cancellationToken);

        EnsureCompanyAccess(
            actor,
            contractor.CompanyId);

        var contractorCode = Clean(request.ContractorCode);
        var name = Clean(request.Name);

        if (contractorCode is null)
        {
            throw new ContractorManagementException(
                "Contractor code is required.");
        }

        if (name is null)
        {
            throw new ContractorManagementException(
                "Contractor name is required.");
        }

        if (contractorCode.Length > 30)
        {
            throw new ContractorManagementException(
                "Contractor code cannot exceed 30 characters.");
        }

        if (name.Length > 200)
        {
            throw new ContractorManagementException(
                "Contractor name cannot exceed 200 characters.");
        }

        var duplicateExists =
            await _dbContext.Contractors
                .AnyAsync(
                    x =>
                        x.Id != contractor.Id &&
                        x.CompanyId == contractor.CompanyId &&
                        x.ContractorCode == contractorCode,
                    cancellationToken);

        if (duplicateExists)
        {
            throw new ContractorManagementException(
                "A contractor with this code already exists.");
        }

        contractor.ContractorCode = contractorCode;
        contractor.Name = name;
        contractor.ContactPerson =
            Clean(request.ContactPerson);
        contractor.PhoneNumber =
            Clean(request.PhoneNumber);
        contractor.Email =
            Clean(request.Email);
        contractor.TaxIdentificationNumber =
            Clean(request.TaxIdentificationNumber);
        contractor.RegistrationNumber =
            Clean(request.RegistrationNumber);
        contractor.Address =
            Clean(request.Address);
        contractor.IsActive = request.IsActive;
        contractor.UpdatedBy = currentUserId;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(contractor);
    }

    private async Task EnsureCompanyWideAccessAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        var companyId = GetActorCompanyId(actor);

        // Contractors are company-level master records.
        // HR Officers may manage their own company's contractors
        // regardless of construction site assignment.
        if (HasRole(actor, AppRoles.HrOfficer))
        {
            return;
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                null,
                cancellationToken))
        {
            throw new ContractorManagementException(
                "You are not authorized to access company-wide contractor records.");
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
            .FirstOrDefaultAsync(
                x => x.Id == currentUserId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new ContractorManagementException(
                "Current user was not found or is inactive.");
    }

    private async Task<Contractor> GetContractorAsync(
        User actor,
        Guid contractorId,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.Contractors
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }

        return await query
            .FirstOrDefaultAsync(
                x => x.Id == contractorId &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new ContractorManagementException(
                "Contractor was not found.");
    }


private async Task EnsureCanManageAsync(
    Guid currentUserId,
    CancellationToken cancellationToken)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    if (IsSuperAdmin(actor) ||
        HasRole(actor, AppRoles.CompanyAdmin))
    {
        return;
    }

    var canManage =
        await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            GranularPermission.HRM_Contractor_Manage.ToString(),
            cancellationToken);

    if (!canManage)
    {
        throw new ContractorManagementException(
            "You are not authorized to manage contractors.");
    }
}

    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new ContractorManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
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
            throw new ContractorManagementException(
                "You cannot access contractors outside your company.");
        }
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

    private static string? Clean(
        string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static ContractorResponse Map(
        Contractor contractor)
    {
        return new ContractorResponse
        {
            Id = contractor.Id,
            CompanyId = contractor.CompanyId,
            ContractorCode = contractor.ContractorCode,
            Name = contractor.Name,
            ContactPerson = contractor.ContactPerson,
            PhoneNumber = contractor.PhoneNumber,
            Email = contractor.Email,
            TaxIdentificationNumber =
                contractor.TaxIdentificationNumber,
            RegistrationNumber =
                contractor.RegistrationNumber,
            Address = contractor.Address,
            IsActive = contractor.IsActive,
            CreatedAtUtc = contractor.CreatedAtUtc,
            UpdatedAtUtc = contractor.UpdatedAtUtc
        };
    }
}
