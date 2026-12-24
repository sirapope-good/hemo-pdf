using System.Data.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>
/// Applies additive schema migrations in one transaction under a lock. Safe to run on every start:
/// applied versions are recorded in <c>hprp_schema_migrations</c>, DDL uses IF NOT EXISTS, and no
/// migration drops or rewrites data. File templates are never copied in, so there is nothing to seed.
/// </summary>
public sealed class HprpTemplateDbMigrator
{
    private readonly HprpTemplateDbOptions _options;
    private readonly ILogger<HprpTemplateDbMigrator>? _logger;

    public HprpTemplateDbMigrator(IOptions<HprpTemplateDbOptions> options, ILogger<HprpTemplateDbMigrator>? logger = null)
    {
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Returns the versions applied by this call (empty when already up to date).</summary>
    public IReadOnlyList<int> Migrate()
    {
        if (!_options.Enabled)
            return [];

        var dialect = HprpSqlDialect.For(_options.Provider);
        using var connection = dialect.CreateConnection(_options.ConnectionString);
        connection.Open();
        using var transaction = dialect.BeginWriteTransaction(connection);
        dialect.LockMigrations(connection, transaction);
        Run(connection, transaction, dialect.CreateMigrationsTableSql);

        var applied = new HashSet<int>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT version FROM hprp_schema_migrations";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                applied.Add(Convert.ToInt32(reader.GetValue(0)));
        }

        var newlyApplied = new List<int>();
        foreach (var migration in dialect.Migrations.OrderBy(m => m.Version))
        {
            if (applied.Contains(migration.Version))
                continue;

            foreach (var statement in migration.Statements)
                Run(connection, transaction, statement);

            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO hprp_schema_migrations (version, name, applied_at) VALUES (@v, @n, @t)";
            AddParameter(insert, "@v", migration.Version);
            AddParameter(insert, "@n", migration.Name);
            AddParameter(insert, "@t", dialect.ToDbTime(DateTimeOffset.UtcNow));
            insert.ExecuteNonQuery();
            newlyApplied.Add(migration.Version);
        }

        transaction.Commit();
        if (newlyApplied.Count > 0)
            _logger?.LogInformation("HPRP template DB ({Provider}) migrated: {Versions}", dialect.Name, newlyApplied);

        return newlyApplied;
    }

    private static void Run(DbConnection connection, DbTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }
}
