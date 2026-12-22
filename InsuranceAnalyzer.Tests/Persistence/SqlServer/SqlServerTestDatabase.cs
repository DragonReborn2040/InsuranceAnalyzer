using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using InsuranceAnalyzer.Infrastructure.Persistence;

namespace InsuranceAnalyzer.Tests.Persistence.SqlServer;

// Discover as skipped unless explicitly enabled. No appsettings or user secrets
// are loaded. When opted in, a bad connection/permission is a failure, not a skip.
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestDatabase.EnvironmentVariable)))
            Skip = "Opt in with INSURANCEANALYZER_SQL_TEST_CONNECTION (local SQL Server, master catalog).";
    }
}

internal sealed class SqlServerTestDatabase : IDbContextFactory<InsuranceAnalyzerDbContext>, IAsyncDisposable
{
    internal const string EnvironmentVariable = "INSURANCEANALYZER_SQL_TEST_CONNECTION";
    private const string Prefix = "InsuranceAnalyzer_3E4_Test_";
    private readonly string master;
    private readonly string name;
    private readonly DbContextOptions<InsuranceAnalyzerDbContext> options;

    private SqlServerTestDatabase(SqlConnectionStringBuilder connection)
    {
        name = Prefix + Guid.NewGuid().ToString("N");
        master = connection.ConnectionString;
        connection.InitialCatalog = name;
        options = new DbContextOptionsBuilder<InsuranceAnalyzerDbContext>()
            .UseSqlServer(connection.ConnectionString, sql => sql.CommandTimeout(30)).Options;
    }

    internal static SqlConnectionStringBuilder Validate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("SQL integration tests require explicit opt-in.");
        SqlConnectionStringBuilder builder;
        try { builder = new SqlConnectionStringBuilder(value); }
        catch (ArgumentException)
        {
            // Never include the original connection string or its password.
            throw new InvalidOperationException("Invalid SQL integration test connection settings.");
        }
        // Refuse existing application catalogs, remote hosts, attached files,
        // failover partners, alternate aliases and ambient transactions.
        var source = builder.DataSource;
        var host = source.Split('\\')[0];
        var local = new[] { ".", "(local)", "localhost", "127.0.0.1", Environment.MachineName }
            .Contains(host, StringComparer.OrdinalIgnoreCase);
        if (!local || source.Split('\\').Length > 2 ||
            !string.Equals(builder.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(builder.AttachDBFilename) ||
            !string.IsNullOrEmpty(builder.FailoverPartner) || builder.ShouldSerialize("User Instance"))
            throw new InvalidOperationException("Use a local SQL Server instance, Database=master, without attach/failover.");
        builder.Pooling = false;
        builder.Enlist = false;
        builder.ConnectTimeout = 15;
        builder.ConnectRetryCount = 0;
        builder.PersistSecurityInfo = false;
        return builder;
    }

    internal static async Task<SqlServerTestDatabase> CreateAsync()
    {
        var fixture = new SqlServerTestDatabase(Validate(Environment.GetEnvironmentVariable(EnvironmentVariable)));
        // Separate CREATE from migrations: only drop names successfully created
        // by THIS instance. No EnsureDeleted on a caller-supplied database.
        await using (var connection = new SqlConnection(fixture.master))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('MachineName'))";
            var machine = await command.ExecuteScalarAsync() as string;
            if (!string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQL Server is not running on the local machine.");
            command.CommandText = "SELECT CONVERT(int, SERVERPROPERTY('ProductMajorVersion'))";
            if (await command.ExecuteScalarAsync() is not int major || major < 16)
                throw new InvalidOperationException("SQL Server 2022 or newer is required.");
            command.CommandText = $"CREATE DATABASE [{fixture.name}]";
            await command.ExecuteNonQueryAsync();
        }

        try
        {
            await using var db = fixture.CreateDbContext();
            await db.Database.MigrateAsync();
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    public InsuranceAnalyzerDbContext CreateDbContext() => new(options);

    public async ValueTask DisposeAsync()
    {
        // Generated name contains only a fixed prefix and a random hex GUID.
        // No connection pool remains open and no other existing catalog is targeted.
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE [{name}]";
        await command.ExecuteNonQueryAsync();
    }
}
