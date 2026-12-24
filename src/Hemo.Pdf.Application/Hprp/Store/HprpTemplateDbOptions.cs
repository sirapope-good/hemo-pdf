namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>Database providers supported by the template revision store.</summary>
public static class HprpTemplateDbProviders
{
    /// <summary>No database: Studio Save writes the unpacked template folder (Phase 1 behaviour).</summary>
    public const string None = "None";

    /// <summary>PostgreSQL (same engine as the Hemopro stack). Used by docker-compose.</summary>
    public const string Postgres = "Postgres";

    /// <summary>SQLite file. Local runs and tests without a database server.</summary>
    public const string Sqlite = "Sqlite";

    public static string Normalize(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return None;

        var value = provider.Trim();
        if (value.Equals(Postgres, StringComparison.OrdinalIgnoreCase)
            || value.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Npgsql", StringComparison.OrdinalIgnoreCase))
            return Postgres;
        if (value.Equals(Sqlite, StringComparison.OrdinalIgnoreCase))
            return Sqlite;
        if (value.Equals(None, StringComparison.OrdinalIgnoreCase))
            return None;

        throw new InvalidOperationException(
            $"HemoPdf:TemplateDb:Provider '{provider}' is not supported (None, Postgres, Sqlite).");
    }
}

/// <summary><c>HemoPdf:TemplateDb</c> — server-side template store owned by Hemo-PDF.</summary>
public sealed class HprpTemplateDbOptions
{
    public string Provider { get; set; } = HprpTemplateDbProviders.None;

    public string ConnectionString { get; set; } = "";

    /// <summary>Apply pending schema migrations at startup (idempotent, additive only).</summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>
    /// How long a resolved DB layer stays cached per instance. Writes on this instance invalidate
    /// immediately; other instances pick changes up after this many seconds.
    /// </summary>
    public int CacheSeconds { get; set; } = 15;

    public bool Enabled => HprpTemplateDbProviders.Normalize(Provider) != HprpTemplateDbProviders.None;
}
