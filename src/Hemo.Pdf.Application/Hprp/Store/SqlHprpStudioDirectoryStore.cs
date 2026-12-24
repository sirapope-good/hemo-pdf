using System.Data.Common;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>One enablement decision: template × tenant ('' = default for every tenant). Append-only.</summary>
public sealed class HprpEnablementEntry
{
    public long Id { get; init; }

    public required string TemplateId { get; init; }

    /// <summary>'' = default for all tenants.</summary>
    public string TenantCode { get; init; } = "";

    public bool Enabled { get; init; }

    public string? Note { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Manually registered tenant (add/remove is append-only so the registry has an audit trail).</summary>
public sealed class HprpTenantRegistryEntry
{
    public long Id { get; init; }

    public required string TenantCode { get; init; }

    public string? DisplayName { get; init; }

    /// <summary>add | remove.</summary>
    public required string Action { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

public static class HprpTenantRegistryActions
{
    public const string Add = "add";
    public const string Remove = "remove";
}

/// <summary>Studio directory data kept in the report-pdf DB (migration 2): enablement matrix and tenant registry.</summary>
public interface IHprpStudioDirectoryStore
{
    HprpEnablementEntry AppendEnablement(string templateId, string tenantCode, bool enabled, string user, string? note);

    /// <summary>Latest entry per (template, tenant).</summary>
    IReadOnlyList<HprpEnablementEntry> ListEnablementState();

    IReadOnlyList<HprpEnablementEntry> ListEnablementLog(string? templateId, string? tenantCode, int take);

    HprpTenantRegistryEntry AppendTenant(string tenantCode, string? displayName, string action, string user);

    /// <summary>Latest entry per tenant code (callers keep action = add).</summary>
    IReadOnlyList<HprpTenantRegistryEntry> ListTenantRegistry();
}

public sealed class SqlHprpStudioDirectoryStore : IHprpStudioDirectoryStore
{
    private readonly HprpTemplateDbOptions _options;
    private readonly HprpSqlDialect _dialect;

    public SqlHprpStudioDirectoryStore(IOptions<HprpTemplateDbOptions> options)
    {
        _options = options.Value;
        if (!_options.Enabled)
            throw new InvalidOperationException("Template DB is disabled (HemoPdf:TemplateDb:Provider = None).");
        _dialect = HprpSqlDialect.For(_options.Provider);
    }

    public HprpEnablementEntry AppendEnablement(string templateId, string tenantCode, bool enabled, string user, string? note)
    {
        var now = DateTimeOffset.UtcNow;
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO hprp_template_enablement (template_id, tenant_code, enabled, note, created_by, created_at) "
            + "VALUES (@t, @c, @e, @n, @by, @at) RETURNING id";
        Add(command, "@t", templateId);
        Add(command, "@c", tenantCode);
        Add(command, "@e", enabled ? 1 : 0);
        Add(command, "@n", trimmedNote);
        Add(command, "@by", user);
        Add(command, "@at", _dialect.ToDbTime(now));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new HprpEnablementEntry
        {
            Id = id,
            TemplateId = templateId,
            TenantCode = tenantCode,
            Enabled = enabled,
            Note = trimmedNote,
            CreatedBy = user,
            CreatedAt = now,
        };
    }

    public IReadOnlyList<HprpEnablementEntry> ListEnablementState()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT e.id, e.template_id, e.tenant_code, e.enabled, e.note, e.created_by, e.created_at "
            + "FROM hprp_template_enablement e "
            + "JOIN (SELECT MAX(id) AS id FROM hprp_template_enablement GROUP BY template_id, tenant_code) h ON e.id = h.id "
            + "ORDER BY e.template_id, e.tenant_code";
        return ReadEnablement(command);
    }

    public IReadOnlyList<HprpEnablementEntry> ListEnablementLog(string? templateId, string? tenantCode, int take)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(templateId))
        {
            clauses.Add("template_id = @t");
            Add(command, "@t", templateId.Trim());
        }

        if (tenantCode is not null)
        {
            clauses.Add("tenant_code = @c");
            Add(command, "@c", tenantCode);
        }

        command.CommandText =
            "SELECT id, template_id, tenant_code, enabled, note, created_by, created_at FROM hprp_template_enablement"
            + (clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses))
            + " ORDER BY id DESC LIMIT @take";
        Add(command, "@take", Math.Clamp(take <= 0 ? 100 : take, 1, 500));
        return ReadEnablement(command);
    }

    public HprpTenantRegistryEntry AppendTenant(string tenantCode, string? displayName, string action, string user)
    {
        var now = DateTimeOffset.UtcNow;
        var name = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO hprp_tenant_registry (tenant_code, display_name, action, created_by, created_at) "
            + "VALUES (@c, @n, @a, @by, @at) RETURNING id";
        Add(command, "@c", tenantCode);
        Add(command, "@n", name);
        Add(command, "@a", action);
        Add(command, "@by", user);
        Add(command, "@at", _dialect.ToDbTime(now));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new HprpTenantRegistryEntry
        {
            Id = id,
            TenantCode = tenantCode,
            DisplayName = name,
            Action = action,
            CreatedBy = user,
            CreatedAt = now,
        };
    }

    public IReadOnlyList<HprpTenantRegistryEntry> ListTenantRegistry()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.id, r.tenant_code, r.display_name, r.action, r.created_by, r.created_at "
            + "FROM hprp_tenant_registry r "
            + "JOIN (SELECT MAX(id) AS id FROM hprp_tenant_registry GROUP BY tenant_code) h ON r.id = h.id "
            + "ORDER BY r.tenant_code";
        var list = new List<HprpTenantRegistryEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpTenantRegistryEntry
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                TenantCode = reader.GetString(1),
                DisplayName = reader.IsDBNull(2) ? null : reader.GetString(2),
                Action = reader.GetString(3),
                CreatedBy = reader.GetString(4),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(5)),
            });
        }

        return list;
    }

    private static List<HprpEnablementEntry> ReadEnablement(DbCommand command)
    {
        var list = new List<HprpEnablementEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpEnablementEntry
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                TemplateId = reader.GetString(1),
                TenantCode = reader.GetString(2),
                Enabled = Convert.ToInt32(reader.GetValue(3)) != 0,
                Note = reader.IsDBNull(4) ? null : reader.GetString(4),
                CreatedBy = reader.GetString(5),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(6)),
            });
        }

        return list;
    }

    private DbConnection Open()
    {
        var connection = _dialect.CreateConnection(_options.ConnectionString);
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }
}
