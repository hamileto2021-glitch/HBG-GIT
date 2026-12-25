using System.ComponentModel.DataAnnotations;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Companies;
using CSM.Application.Companies.Dtos;
using CSM.Application.Users.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class CustomerOnboardingService : ICustomerOnboardingService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;

    public CustomerOnboardingService(
        ApplicationDbContext dbContext,
        IPasswordHasher passwordHasher)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
    }

    public async Task<ProvisionCustomerResponse> ProvisionAsync(
        Guid currentUserId,
        ProvisionCustomerRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(link =>
                !link.IsDeleted && !link.Role.IsDeleted))
                .ThenInclude(link => link.Role)
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new CompanyManagementException(
                "Current user was not found or is inactive.",
                ManagementErrorType.Forbidden);

        var isSuperAdmin = actor.UserRoles.Any(link =>
            !link.IsDeleted &&
            !link.Role.IsDeleted &&
            string.Equals(
                link.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        if (!isSuperAdmin)
        {
            throw new CompanyManagementException(
                "Only Super Admins can provision customer companies.",
                ManagementErrorType.Forbidden);
        }

        Validate(request);

        var companyCode = request.Code.Trim().ToUpperInvariant();
        var normalizedEmail = request.AdministratorEmail.Trim().ToUpperInvariant();

        if (await _dbContext.Companies
            .IgnoreQueryFilters()
            .AnyAsync(x => x.Code.ToUpper() == companyCode, cancellationToken))
        {
            throw new CompanyManagementException(
                "A company with this code already exists.");
        }

        if (await _dbContext.Users
            .IgnoreQueryFilters()
            .AnyAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken))
        {
            throw new CompanyManagementException(
                "A user with this email already exists.");
        }

        var professionalPlan = await _dbContext.SubscriptionPlans
            .SingleOrDefaultAsync(
                x => x.Code == "PROFESSIONAL" && x.IsActive,
                cancellationToken)
            ?? throw new CompanyManagementException(
                "The active Professional subscription plan is not configured.");

        var companyAdminRole = await _dbContext.Roles
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                x => x.NormalizedName == AppRoles.CompanyAdmin.ToUpperInvariant() &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new CompanyManagementException(
                "The CompanyAdmin role is not configured.");

        var company = new Company
        {
            Code = companyCode,
            Name = request.Name.Trim(),
            LegalName = Clean(request.LegalName),
            TaxIdentificationNumber = Clean(request.TaxIdentificationNumber),
            RegistrationNumber = Clean(request.RegistrationNumber),
            PhoneNumber = Clean(request.PhoneNumber),
            Email = Clean(request.Email),
            Address = Clean(request.Address),
            City = Clean(request.City),
            Country = Clean(request.Country),
            BaseCurrencyCode = "ETB",
            Currency = "ETB",
            IsActive = true
        };

        var trialStartedAtUtc = DateTime.UtcNow;
        var trialEndsAtUtc = trialStartedAtUtc.AddDays(30);

        var companySubscription = new CompanySubscription
        {
            CompanyId = company.Id,
            Company = company,
            SubscriptionPlanId = professionalPlan.Id,
            SubscriptionPlan = professionalPlan,
            Status = SubscriptionStatus.Trialing,
            BillingCycle = SubscriptionBillingCycle.Monthly,
            PaymentMethod = null,
            CurrencyCode = company.BaseCurrencyCode,
            PriceAmount = 0m,
            StartedAtUtc = trialStartedAtUtc,
            CurrentPeriodStartUtc = trialStartedAtUtc,
            CurrentPeriodEndUtc = trialEndsAtUtc,
            TrialStartedAtUtc = trialStartedAtUtc,
            TrialEndsAtUtc = trialEndsAtUtc,
            AutoRenew = false,
            CancelAtPeriodEnd = false,
            CreatedAtUtc = trialStartedAtUtc,
            UpdatedAtUtc = trialStartedAtUtc
        };

        var administrator = new User
        {
            CompanyId = company.Id,
            Email = request.AdministratorEmail.Trim(),
            NormalizedEmail = normalizedEmail,
            FirstName = request.AdministratorFirstName.Trim(),
            LastName = request.AdministratorLastName.Trim(),
            PhoneNumber = Clean(request.AdministratorPhoneNumber) ?? string.Empty,
            JobTitle = "Company Administrator",
            PasswordHash = _passwordHasher.Hash(request.TemporaryPassword),
            IsActive = true,
            MustChangePassword = true
        };

        administrator.UserRoles.Add(new UserRole
        {
            RoleId = companyAdminRole.Id,
            Role = companyAdminRole
        });

        _dbContext.Companies.Add(company);
        _dbContext.Users.Add(administrator);
        _dbContext.CompanySubscriptions.Add(companySubscription);
        _dbContext.SubscriptionEvents.Add(new SubscriptionEvent
        {
            CompanyId = company.Id,
            CompanySubscriptionId = companySubscription.Id,
            EventType = SubscriptionEventType.TrialStarted,
            ActorUserId = actor.Id,
            Description = "Started a 30-day Professional subscription trial.",
            DetailsJson = """{"planCode":"PROFESSIONAL","trialDays":30}""",
            OccurredAtUtc = trialStartedAtUtc
        });
        _dbContext.UserAudits.Add(new UserAudit
        {
            ActorUserId = actor.Id,
            TargetUserId = administrator.Id,
            Action = "Provision Customer Company",
            Details = $"Provisioned company {company.Code} ({company.Name}) and its initial CompanyAdmin."
        });

        // One SaveChanges call keeps company, administrator, role link, audit, trial and event atomic.
        await _dbContext.SaveChangesAsync(cancellationToken);

        var companyResponse = new CompanyResponse(
            company.Id,
            company.Code,
            company.Name,
            company.LegalName,
            company.TaxIdentificationNumber,
            company.RegistrationNumber,
            company.PhoneNumber,
            company.Email,
            company.Address,
            company.City,
            company.Country,
            company.BaseCurrencyCode,
            company.IsActive,
            company.CreatedAtUtc);

        var administratorResponse = new UserResponse(
            administrator.Id,
            administrator.CompanyId,
            administrator.EmployeeId,
            administrator.Email,
            administrator.FirstName,
            administrator.LastName,
            $"{administrator.FirstName} {administrator.LastName}".Trim(),
            administrator.PhoneNumber,
            administrator.JobTitle,
            administrator.IsActive,
            administrator.MustChangePassword,
            administrator.DefaultSiteId,
            administrator.LastLoginAtUtc,
            new[] { companyAdminRole.Name },
            Array.Empty<Guid>(),
            Array.Empty<string>(),
            administrator.CreatedAtUtc);

        return new ProvisionCustomerResponse(companyResponse, administratorResponse);
    }

    private static void Validate(ProvisionCustomerRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
            throw new CompanyManagementException("Company code is required.");

        if (string.IsNullOrWhiteSpace(request.Name))
            throw new CompanyManagementException("Company name is required.");

        if (!string.Equals(
            request.BaseCurrencyCode?.Trim(),
            "ETB",
            StringComparison.OrdinalIgnoreCase))
            throw new CompanyManagementException(
                "Only ETB is supported as the company base currency.");

        if (string.IsNullOrWhiteSpace(request.AdministratorEmail))
            throw new CompanyManagementException("Administrator email is required.");

        ValidateEmail(request.AdministratorEmail, "Administrator email", 256);
        ValidateEmail(request.Email, "Company email", 200);

        ValidateLength(request.Code, "Company code", 30);
        ValidateLength(request.Name, "Company name", 200);
        ValidateLength(request.LegalName, "Legal name", 250);
        ValidateLength(request.TaxIdentificationNumber, "Tax identification number", 100);
        ValidateLength(request.RegistrationNumber, "Registration number", 100);
        ValidateLength(request.PhoneNumber, "Company phone number", 50);

        if (string.IsNullOrWhiteSpace(request.AdministratorFirstName))
            throw new CompanyManagementException("Administrator first name is required.");

        if (string.IsNullOrWhiteSpace(request.AdministratorLastName))
            throw new CompanyManagementException("Administrator last name is required.");

        ValidateLength(request.AdministratorFirstName, "Administrator first name", 100);
        ValidateLength(request.AdministratorLastName, "Administrator last name", 100);

        if (string.IsNullOrEmpty(request.TemporaryPassword) ||
            request.TemporaryPassword.Length != 6 ||
            request.TemporaryPassword.Any(ch => ch < '0' || ch > '9'))
            throw new CompanyManagementException(
                "Temporary password must be exactly 6 digits.");
    }

    private static void ValidateEmail(string? email, string fieldName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(email))
            return;

        var value = email.Trim();

        ValidateLength(value, fieldName, maxLength);

        if (!new EmailAddressAttribute().IsValid(value))
            throw new CompanyManagementException(
                $"{fieldName} must be a valid email address.");
    }

    private static void ValidateLength(string? value, string fieldName, int maxLength)
    {
        if (value is not null && value.Trim().Length > maxLength)
            throw new CompanyManagementException(
                $"{fieldName} cannot exceed {maxLength} characters.");
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
