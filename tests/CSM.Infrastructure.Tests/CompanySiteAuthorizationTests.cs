using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class CompanySiteAuthorizationTests
{
    private static ApplicationDbContext CreateContext()
    {
        var options =
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

        return new ApplicationDbContext(options);
    }

    private static User CreateActor(
        Guid? companyId,
        string roleName)
    {
        var actor = new User
        {
            CompanyId = companyId,
            IsActive = true
        };

        actor.UserRoles.Add(new UserRole
        {
            Role = new Role { Name = roleName }
        });

        return actor;
    }

    [Theory]
    [InlineData("CompanyAdmin", true)]
    [InlineData("Administrator", true)]
    [InlineData("SiteManager", true)]
    [InlineData("Accountant", true)]
    [InlineData("HrOfficer", true)]
    [InlineData("HROfficer", true)]
    [InlineData("Storekeeper", false)]
    [InlineData("Employee", false)]
    [InlineData("CustomRole", false)]
    public async Task UnassignedRoleCompanyAccess(
        string roleName,
        bool expected)
    {
        await using var db = CreateContext();

        var companyId = Guid.NewGuid();
        var actor = CreateActor(companyId, roleName);

        Assert.Equal(
            expected,
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, null, default));
    }

    [Theory]
    [InlineData("CompanyAdmin")]
    [InlineData("SiteManager")]
    [InlineData("Accountant")]
    [InlineData("Storekeeper")]
    public async Task AssignedUserRestrictedToOwnSite(
        string roleName)
    {
        await using var db = CreateContext();

        var companyId = Guid.NewGuid();
        var actor = CreateActor(companyId, roleName);

        var site = new ConstructionSite
        {
            CompanyId = companyId,
            Name = "Assigned site",
            SiteCode = "S001",
            IsActive = true
        };

        db.Users.Add(actor);
        db.ConstructionSites.Add(site);

        db.UserSiteAccesses.Add(new UserSiteAccess
        {
            CompanyId = companyId,
            User = actor,
            UserId = actor.Id,
            Site = site,
            SiteId = site.Id,
            IsActive = true
        });

        await db.SaveChangesAsync();

        Assert.True(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, site.Id, default));

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, Guid.NewGuid(), default));

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, null, default));
    }

    [Theory]
    [InlineData("CompanyAdmin")]
    [InlineData("Administrator")]
    [InlineData("SiteManager")]
    [InlineData("Accountant")]
    public async Task CrossCompanyAccessDenied(string roleName)
    {
        await using var db = CreateContext();

        var actor = CreateActor(Guid.NewGuid(), roleName);
        var otherCompanyId = Guid.NewGuid();

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, otherCompanyId, null, default));

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, otherCompanyId,
                Guid.NewGuid(), default));
    }

    [Fact]
    public async Task SuperAdminHasGlobalAccess()
    {
        await using var db = CreateContext();

        var actor = CreateActor(null, "SuperAdmin");
        var companyId = Guid.NewGuid();

        Assert.True(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, null, default));

        Assert.True(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId,
                Guid.NewGuid(), default));
    }

    [Fact]
    public async Task MissingCompanyDenied()
    {
        await using var db = CreateContext();

        var actor = CreateActor(null, "CompanyAdmin");

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, Guid.NewGuid(), null, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedRoleCannotGrantCompanyAccess(
        bool deleteAssignment)
    {
        await using var db = CreateContext();

        var companyId = Guid.NewGuid();
        var actor = CreateActor(companyId, "CompanyAdmin");

        var userRole = actor.UserRoles.Single();

        if (deleteAssignment)
            userRole.IsDeleted = true;
        else
            userRole.Role.IsDeleted = true;

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, null, default));
    }

    [Fact]
    public async Task InactiveAssignmentExcluded()
    {
        await using var db = CreateContext();

        var companyId = Guid.NewGuid();
        var actor = CreateActor(companyId, "Storekeeper");

        var site = new ConstructionSite
        {
            CompanyId = companyId,
            Name = "Site",
            SiteCode = "S001",
            IsActive = true
        };

        db.Users.Add(actor);
        db.ConstructionSites.Add(site);

        db.UserSiteAccesses.Add(new UserSiteAccess
        {
            CompanyId = companyId,
            User = actor,
            UserId = actor.Id,
            Site = site,
            SiteId = site.Id,
            IsActive = false
        });

        await db.SaveChangesAsync();

        Assert.Empty(
            await UserSiteScope.GetActiveSiteIdsAsync(
                db, actor, companyId, default));

        Assert.False(
            await UserSiteScope.HasAccessToSiteAsync(
                db, actor, companyId, site.Id, default));
    }

    [Fact]
    public async Task GranularPermissionIsEnforced()
    {
        await using var db = CreateContext();

        var actor = CreateActor(
            Guid.NewGuid(), "CustomRole");

        var role = actor.UserRoles.Single().Role;

        role.GranularPermissions.Add(
            new RoleGranularPermission
            {
                Permission = GranularPermission.Sites_View
            });

        db.Users.Add(actor);
        await db.SaveChangesAsync();

        var evaluator = new PermissionEvaluator(db);

        Assert.True(await evaluator.HasPermissionAsync(
            actor.Id, "Sites_View"));

        Assert.False(await evaluator.HasPermissionAsync(
            actor.Id, "Sites_Manage"));
    }

    [Fact]
    public async Task InvalidPermissionIsRejected()
    {
        await using var db = CreateContext();

        var evaluator = new PermissionEvaluator(db);

        Assert.False(await evaluator.HasPermissionAsync(
            Guid.NewGuid(), "UnknownPermission"));
    }

    [Fact]
    public async Task UnknownUserHasNoPermissions()
    {
        await using var db = CreateContext();

        var evaluator = new PermissionEvaluator(db);

        Assert.Empty(await evaluator.GetPermissionsAsync(
            Guid.NewGuid()));
    }
}
