using CSM.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CSM.Infrastructure.Tests;

public sealed class DatabaseStartupPolicyTests
{
    private static IConfiguration Config(string? maintenance = null,
        string? migrate = null, string? initialize = null, string? password = null)
    {
        var values = new Dictionary<string, string?>();
        if (maintenance is not null) values["Database:MaintenanceMode"] = maintenance;
        if (migrate is not null) values["Database:ApplyMigrationsOnStartup"] = migrate;
        if (initialize is not null) values["Database:InitializeOnStartup"] = initialize;
        if (password is not null) values["CSM_BOOTSTRAP_ADMIN_PASSWORD"] = password;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Theory]
    [InlineData(true, null, null, null, false, true, false)]
    [InlineData(true, null, "true", null, true, true, false)]
    [InlineData(true, null, null, "false", false, false, false)]
    [InlineData(false, null, null, null, false, false, true)]
    [InlineData(false, "true", "true", null, true, false, true)]
    [InlineData(false, "true", null, "true", false, true, true)]
    [InlineData(false, "true", "true", "true", true, true, true)]
    [InlineData(true, "true", "true", null, true, false, true)]
    public void ResolvesExpectedPolicy(bool development, string? maintenance,
        string? migrate, string? initialize, bool expectedMigrate,
        bool expectedInitialize, bool expectedVerify)
    {
        var policy = DatabaseStartupPolicy.Resolve(Config(maintenance, migrate, initialize), development);
        Assert.Equal(maintenance == "true", policy.MaintenanceMode);
        Assert.Equal(expectedMigrate, policy.ApplyMigrations);
        Assert.Equal(expectedInitialize, policy.Initialize);
        Assert.Equal(expectedVerify, policy.VerifySchema);
    }

    [Theory]
    [InlineData(false, null, "true", null, null)]
    [InlineData(false, null, null, "true", null)]
    [InlineData(false, "true", null, null, null)]
    [InlineData(true, "true", null, null, null)]
    [InlineData(false, "invalid", null, null, null)]
    [InlineData(true, null, "invalid", null, null)]
    [InlineData(true, null, null, "invalid", null)]
    [InlineData(false, null, null, null, "sensitive-test-value")]
    [InlineData(false, "true", "true", null, "sensitive-test-value")]
    public void RejectsUnsafeOrInvalidConfiguration(bool development, string? maintenance,
        string? migrate, string? initialize, string? password)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            DatabaseStartupPolicy.Resolve(Config(maintenance, migrate, initialize, password), development));
        Assert.DoesNotContain("sensitive-test-value", error.Message);
    }

    [Fact]
    public void ExplicitInitializationAllowsBootstrapPassword()
    {
        Assert.True(DatabaseStartupPolicy.Resolve(
            Config("true", initialize: "true", password: "test-only"), false).Initialize);
    }

    [Theory]
    [InlineData(false, false, false, true, "verify", true)]
    [InlineData(true, true, true, true, "migrate,verify,initialize", false)]
    [InlineData(true, false, true, true, "verify,initialize", false)]
    [InlineData(true, true, false, true, "migrate,verify", false)]
    [InlineData(false, false, true, false, "initialize", true)]
    public async Task ExecutesOnlyAuthorizedActionsInOrder(bool maintenance, bool migrate,
        bool initialize, bool verify, string expected, bool serve)
    {
        var calls = new List<string>();
        Task Record(string action) { calls.Add(action); return Task.CompletedTask; }
        var policy = new DatabaseStartupPolicy(maintenance, migrate, initialize, verify);
        Assert.Equal(serve, await policy.ExecuteAsync(_ => Record("migrate"),
            _ => Record("verify"), _ => Record("initialize")));
        Assert.Equal(expected, string.Join(",", calls));
    }

    [Theory]
    [InlineData("migrate", "migrate")]
    [InlineData("verify", "migrate,verify")]
    [InlineData("initialize", "migrate,verify,initialize")]
    public async Task FailedMaintenanceDoesNotContinue(string failAt, string expected)
    {
        var calls = new List<string>();
        Task Record(string action)
        {
            calls.Add(action);
            if (action == failAt) throw new InvalidOperationException("test failure");
            return Task.CompletedTask;
        }
        var policy = new DatabaseStartupPolicy(true, true, true, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => policy.ExecuteAsync(
            _ => Record("migrate"), _ => Record("verify"), _ => Record("initialize")));
        Assert.Equal(expected, string.Join(",", calls));
    }

    [Fact]
    public async Task CancellationBeforeMaintenancePerformsNoWrites()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var calls = 0;
        Task Record(CancellationToken _) { calls++; return Task.CompletedTask; }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DatabaseStartupPolicy(true, true, true, true)
                .ExecuteAsync(Record, Record, Record, source.Token));
        Assert.Equal(0, calls);
    }
}
