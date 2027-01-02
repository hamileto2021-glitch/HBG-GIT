using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace CSM.Infrastructure.Persistence;

public sealed class ApplicationDbContextFactory
: IDesignTimeDbContextFactory<ApplicationDbContext>
{
public ApplicationDbContext CreateDbContext(string[] args)
{
var basePath = Directory.GetCurrentDirectory();

    var configuration = new ConfigurationBuilder()
        .SetBasePath(basePath)
        .AddJsonFile("appsettings.json", optional: true)
        .AddJsonFile(
            Path.Combine("src", "CSM.Api", "appsettings.json"),
            optional: true)
        .AddEnvironmentVariables()
        .Build();

    // Match the WebApplication environment precedence. If no environment
    // is supplied, fail closed as Production for direct migration commands.
    var environment = configuration["DOTNET_ENVIRONMENT"] ??
        configuration["ASPNETCORE_ENVIRONMENT"] ?? "Production";
    var connection = PostgreSqlConnectionConfiguration.Resolve(configuration,
        requireVerifiedTls: !string.Equals(environment, "Development",
            StringComparison.OrdinalIgnoreCase));

    var optionsBuilder =
        new DbContextOptionsBuilder<ApplicationDbContext>();

    optionsBuilder.UseNpgsql(
        connection.ConnectionString,
        postgresOptions =>
        {
            postgresOptions.MigrationsAssembly(
                "CSM.Infrastructure.PostgreSqlMigrations");

            postgresOptions.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorCodesToAdd: null);
        });

    return new ApplicationDbContext(optionsBuilder.Options);
}

}
