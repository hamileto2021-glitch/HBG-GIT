using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CSM.Infrastructure.Services;

public sealed class DocumentNumberGenerator
{
    private readonly ApplicationDbContext _dbContext;

    public DocumentNumberGenerator(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<string> NextAsync(
        Guid companyId,
        string documentType,
        string prefix,
        int period,
        long existingMaximum,
        CancellationToken cancellationToken = default)
    {
        if (_dbContext.Database.ProviderName !=
            "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            throw new InvalidOperationException(
                "Automatic document numbering currently requires PostgreSQL.");
        }

        const string sql = """
            INSERT INTO "DocumentNumberSequences"
                ("Id", "CompanyId", "DocumentType", "Period",
                 "LastNumber", "CreatedAtUtc", "IsDeleted")
            VALUES
                (@id, @companyId, @documentType, @period,
                 @nextNumber, @createdAtUtc, FALSE)
            ON CONFLICT ("CompanyId", "DocumentType", "Period")
            DO UPDATE SET
                "LastNumber" = GREATEST(
                    "DocumentNumberSequences"."LastNumber",
                    @existingMaximum) + 1
            RETURNING "LastNumber" AS "Value";
            """;

        await _dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = _dbContext.Database.GetDbConnection();
            await using var command = connection.CreateCommand();

            if (_dbContext.Database.CurrentTransaction is not null)
            {
                command.Transaction =
                    _dbContext.Database.CurrentTransaction.GetDbTransaction();
            }

            command.CommandText = sql;

            AddParameter(command, "id", Guid.NewGuid());
            AddParameter(command, "companyId", companyId);
            AddParameter(command, "documentType", documentType);
            AddParameter(command, "period", period);
            AddParameter(command, "nextNumber", existingMaximum + 1);
            AddParameter(command, "existingMaximum", existingMaximum);
            AddParameter(command, "createdAtUtc", DateTime.UtcNow);

            var result = await command.ExecuteScalarAsync(cancellationToken);

            if (result is null || result is DBNull)
            {
                throw new InvalidOperationException(
                    "The document number sequence did not return a number.");
            }

            var number = Convert.ToInt64(
                result,
                System.Globalization.CultureInfo.InvariantCulture);

            return period == 0
                ? $"{prefix}{number:D6}"
                : $"{prefix}-{period}-{number:D6}";
        }
        finally
        {
            await _dbContext.Database.CloseConnectionAsync();
        }
    }

    private static void AddParameter(
        System.Data.Common.DbCommand command,
        string name,
        object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
