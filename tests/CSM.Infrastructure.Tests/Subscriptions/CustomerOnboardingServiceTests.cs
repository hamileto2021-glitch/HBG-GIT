using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Companies.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace CSM.Infrastructure.Tests.Subscriptions;

public sealed class CustomerOnboardingServiceTests
{
    private sealed class FakePasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => $"HASH:{password}";

        public bool Verify(string password, string passwordHash) =>
            passwordHash == Hash(password);
    }

    private sealed class FailSaveChangesInterceptor : SaveChangesInterceptor
    {
        public bool ShouldFail { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (ShouldFail)
                throw new InvalidOperationException("Simulated persistence failure.");

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        CustomerOnboardingService Service,
        Guid ActorId,
        Guid CompanyAdminRoleId,
        Guid PlanId,
        FailSaveChangesInterceptor SaveChangesInterceptor);

    private static ProvisionCustomerRequest ValidRequest() =>
        new(
            " test001 ",
            " Test Construction Company ",
            " Test Legal Name ",
            "TIN-123",
            "REG-123",
            "+251911000000",
            "company@test.local",
            " Addis Ababa ",
            " Addis Ababa ",
            " Ethiopia ",
            "ETB",
            " Admin@Test.Local ",
            " Test ",
            " Administrator ",
            "+251922000000",
            "123456");

    private static async Task<Fixture> CreateFixtureAsync(
        bool includePlan = true,
        bool includeCompanyAdminRole = true,
        bool actorIsSuperAdmin = true,
        bool actorIsActive = true)
    {
        var saveChangesInterceptor = new FailSaveChangesInterceptor();

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(saveChangesInterceptor)
            .Options;

        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var actorRole = new Role
        {
            Id = Guid.NewGuid(),
            Name = actorIsSuperAdmin ? AppRoles.SuperAdmin : AppRoles.Administrator,
            NormalizedName = (actorIsSuperAdmin
                ? AppRoles.SuperAdmin
                : AppRoles.Administrator).ToUpperInvariant()
        };

        var actor = new User
        {
            Id = Guid.NewGuid(),
            Email = "superadmin@test.local",
            NormalizedEmail = "SUPERADMIN@TEST.LOCAL",
            FirstName = "System",
            LastName = "Administrator",
            PasswordHash = "existing-hash",
            IsActive = actorIsActive
        };

        actor.UserRoles.Add(new UserRole
        {
            UserId = actor.Id,
            RoleId = actorRole.Id,
            Role = actorRole
        });

        db.Users.Add(actor);
        db.Roles.Add(actorRole);

        var companyAdminRole = new Role
        {
            Id = Guid.NewGuid(),
            Name = AppRoles.CompanyAdmin,
            NormalizedName = AppRoles.CompanyAdmin.ToUpperInvariant()
        };

        if (includeCompanyAdminRole)
            db.Roles.Add(companyAdminRole);

        var plan = new SubscriptionPlan
        {
            Id = Guid.NewGuid(),
            Code = "PROFESSIONAL",
            Name = "Professional",
            IsActive = true
        };

        if (includePlan)
            db.SubscriptionPlans.Add(plan);

        await db.SaveChangesAsync();

        return new Fixture(
            db,
            new CustomerOnboardingService(db, new FakePasswordHasher()),
            actor.Id,
            companyAdminRole.Id,
            plan.Id,
            saveChangesInterceptor);
    }

    [Fact]
    public async Task ProvisionAsync_CreatesCompanyAdministratorAndProfessionalTrial()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var result = await fixture.Service.ProvisionAsync(
            fixture.ActorId, ValidRequest());

        var company = await db.Companies.SingleAsync();
        var administrator = await db.Users.SingleAsync(
            x => x.Id != fixture.ActorId);

        var roleLink = await db.UserRoles
            .Include(x => x.Role)
            .SingleAsync(x => x.UserId == administrator.Id);

        var subscription = await db.CompanySubscriptions.SingleAsync();
        var trialEvent = await db.SubscriptionEvents.SingleAsync();
        var audit = await db.UserAudits
            .IgnoreQueryFilters()
            .SingleAsync();

        Assert.Equal(company.Id, result.Company.Id);
        Assert.Equal(administrator.Id, result.Administrator.Id);
        Assert.Equal("TEST001", company.Code);
        Assert.Equal("Test Construction Company", company.Name);
        Assert.Equal("ETB", company.BaseCurrencyCode);
        Assert.Equal("ETB", company.Currency);
        Assert.Equal("Test Legal Name", company.LegalName);
        Assert.Equal("TIN-123", company.TaxIdentificationNumber);
        Assert.Equal("REG-123", company.RegistrationNumber);
        Assert.Equal("+251911000000", company.PhoneNumber);
        Assert.Equal("company@test.local", company.Email);
        Assert.Equal("Addis Ababa", company.Address);
        Assert.Equal("Addis Ababa", company.City);
        Assert.Equal("Ethiopia", company.Country);

        Assert.Equal(company.Id, administrator.CompanyId);
        Assert.Equal("Admin@Test.Local", administrator.Email);
        Assert.Equal("ADMIN@TEST.LOCAL", administrator.NormalizedEmail);
        Assert.Equal("Test", administrator.FirstName);
        Assert.Equal("Administrator", administrator.LastName);
        Assert.Equal("+251922000000", administrator.PhoneNumber);
        Assert.Equal("Company Administrator", administrator.JobTitle);
        Assert.Equal("HASH:123456", administrator.PasswordHash);
        Assert.True(administrator.IsActive);
        Assert.True(administrator.MustChangePassword);

        Assert.Equal(fixture.CompanyAdminRoleId, roleLink.RoleId);
        Assert.Equal(AppRoles.CompanyAdmin, roleLink.Role.Name);

        Assert.Equal(company.Id, subscription.CompanyId);
        Assert.Equal(fixture.PlanId, subscription.SubscriptionPlanId);
        Assert.Equal(SubscriptionStatus.Trialing, subscription.Status);
        Assert.Equal(SubscriptionBillingCycle.Monthly, subscription.BillingCycle);
        Assert.Equal("ETB", subscription.CurrencyCode);
        Assert.Equal(0m, subscription.PriceAmount);
        Assert.False(subscription.AutoRenew);
        Assert.Equal(
            subscription.TrialStartedAtUtc!.Value.AddDays(30),
            subscription.TrialEndsAtUtc);

        Assert.Equal(SubscriptionEventType.TrialStarted, trialEvent.EventType);
        Assert.Equal(company.Id, trialEvent.CompanyId);
        Assert.Equal(fixture.ActorId, trialEvent.ActorUserId);
        Assert.Contains("30-day Professional", trialEvent.Description);

        Assert.Equal(fixture.ActorId, audit.ActorUserId);
        Assert.Equal(administrator.Id, audit.TargetUserId);
        Assert.Equal("Provision Customer Company", audit.Action);
    }

    [Fact]
    public async Task ProvisionAsync_WhenActorDoesNotExist_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var exception = await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(Guid.NewGuid(), ValidRequest()));

        Assert.Equal(ManagementErrorType.Forbidden, exception.ErrorType);
        Assert.Empty(await db.Companies.ToListAsync());
        Assert.Empty(await db.CompanySubscriptions.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenActorIsInactive_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync(actorIsActive: false);
        await using var db = fixture.Db;

        var exception = await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Equal(ManagementErrorType.Forbidden, exception.ErrorType);
        Assert.Empty(await db.Companies.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenActorIsNotSuperAdmin_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync(actorIsSuperAdmin: false);
        await using var db = fixture.Db;

        var exception = await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Equal(ManagementErrorType.Forbidden, exception.ErrorType);
        Assert.Empty(await db.Companies.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenCompanyCodeAlreadyExists_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        db.Companies.Add(new Company
        {
            Code = "TEST001",
            Name = "Existing Company"
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Single(await db.Companies.ToListAsync());
        Assert.Empty(await db.CompanySubscriptions.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenAdministratorEmailAlreadyExists_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        db.Users.Add(new User
        {
            Email = "admin@test.local",
            NormalizedEmail = "ADMIN@TEST.LOCAL",
            FirstName = "Existing",
            LastName = "User",
            PasswordHash = "existing-hash",
            IsActive = true
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Empty(await db.Companies.ToListAsync());
        Assert.Empty(await db.CompanySubscriptions.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenProfessionalPlanIsMissing_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync(includePlan: false);
        await using var db = fixture.Db;

        var exception = await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Contains("Professional", exception.Message);
        Assert.Empty(await db.Companies.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenCompanyAdminRoleIsMissing_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync(includeCompanyAdminRole: false);
        await using var db = fixture.Db;

        var exception = await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Contains("CompanyAdmin", exception.Message);
        Assert.Empty(await db.Companies.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenCurrencyIsNotEtb_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var request = ValidRequest() with { BaseCurrencyCode = "USD" };

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, request));

        Assert.Empty(await db.Companies.ToListAsync());
        Assert.Empty(await db.CompanySubscriptions.ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenTemporaryPasswordIsInvalid_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var request = ValidRequest() with { TemporaryPassword = "abc123" };

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, request));

        Assert.Empty(await db.Companies.ToListAsync());
        Assert.Empty(await db.Users.Where(x => x.Id != fixture.ActorId).ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenAdministratorEmailIsInvalid_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var request = ValidRequest() with
        {
            AdministratorEmail = "not-an-email"
        };

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, request));

        Assert.Empty(await db.Companies.ToListAsync());
    }


    [Fact]
    public async Task ProvisionAsync_WhenPersistenceFails_CreatesNoPersistedOnboardingRecords()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        fixture.SaveChangesInterceptor.ShouldFail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, ValidRequest()));

        Assert.Empty(await db.Companies.ToListAsync());
        Assert.Single(await db.Users.ToListAsync());
        Assert.Empty(await db.CompanySubscriptions.ToListAsync());
        Assert.Empty(await db.SubscriptionEvents.ToListAsync());
        Assert.Empty(await db.UserAudits.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task ProvisionAsync_WhenCompanyCodeIsBlank_RejectsRequest()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;

        var request = ValidRequest() with { Code = "   " };

        await Assert.ThrowsAsync<CompanyManagementException>(
            () => fixture.Service.ProvisionAsync(fixture.ActorId, request));

        Assert.Empty(await db.Companies.ToListAsync());
    }
}
