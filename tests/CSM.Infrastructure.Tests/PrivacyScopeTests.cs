using System.Security.Claims;
using System.Text.Json;
using CSM.Api.Controllers;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class PrivacyScopeTests
{
    [Theory]
    [InlineData("global", true)]
    [InlineData("company", true)]
    [InlineData("no-role", false)]
    [InlineData("revoked", false)]
    [InlineData("missing-company", false)]
    [InlineData("wrong-company", false)]
    [InlineData("invalid-company", false)]
    [InlineData("inactive", false)]
    public async Task PersonalHistoryRequiresMatchingScope(string scenario, bool allowed)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var company = Guid.NewGuid();
        var user = new User
        {
            IsActive = scenario != "inactive",
            CompanyId = scenario is "company" or "missing-company" or "wrong-company" ? company : null
        };
        if (scenario is not ("company" or "revoked" or "no-role"))
            user.UserRoles.Add(new UserRole { Role = new Role { Name = "SuperAdmin" } });
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()));
        if (scenario is not ("company" or "no-role"))
            identity.AddClaim(new Claim(ClaimTypes.Role, "SuperAdmin"));
        if (scenario is "company" or "wrong-company" or "invalid-company")
            identity.AddClaim(new Claim("company_id", scenario switch
            {
                "company" => company.ToString(),
                "wrong-company" => Guid.NewGuid().ToString(),
                _ => "invalid"
            }));
        var api = new PrivacyDataRequestsController(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
        var result = await api.Create(new() { RequestType = "DataAccess" }, default);
        if (!allowed)
        {
            Assert.IsType<ForbidResult>(result);
            Assert.IsType<ForbidResult>(await api.GetMine(default));
            Assert.Empty(db.PrivacyDataRequests);
            return;
        }

        Assert.IsType<CreatedAtActionResult>(result);
        var own = Assert.Single(db.PrivacyDataRequests);
        Assert.Equal(user.Id, own.UserId);
        Assert.Equal(user.CompanyId, own.CompanyId);
        db.PrivacyDataRequests.AddRange(
            new PrivacyDataRequest { UserId = Guid.NewGuid(), CompanyId = user.CompanyId },
            new PrivacyDataRequest { UserId = user.Id, CompanyId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var history = Assert.IsType<OkObjectResult>(await api.GetMine(default));
        var row = Assert.Single(JsonSerializer.SerializeToElement(history.Value).EnumerateArray());
        Assert.Equal(own.Id, row.GetProperty("Id").GetGuid());
    }
}
