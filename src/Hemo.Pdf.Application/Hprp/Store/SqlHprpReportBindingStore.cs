using System.Data.Common;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>
/// HEM-1074 report assignment: which designer template (clinical-03 variant key) a tenant prints for a report.
/// Append-only (migration 4); the latest entry per (tenant, report) wins, <see cref="Variant"/> null = cleared.
/// </summary>
public sealed class HprpReportBinding
{
    public long Id { get; init; }

    public required string TenantCode { get; init; }

    /// <summary>Engine report id, e.g. <c>clinical-03-hemodialysis-record</c>.</summary>
    public required string ReportId { get; init; }

    /// <summary>Template id that holds the assigned variant (same as <see cref="ReportId"/> for clinical-03). Null when cleared.</summary>
    public string? TemplateId { get; init; }

    /// <summary>Assigned template key (variant). Null = assignment cleared.</summary>
    public string? Variant { get; init; }

    public string? Note { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsCleared => string.IsNullOrEmpty(Variant);
}

public interface IHprpReportBindingStore
{
    HprpReportBinding Append(string tenantCode, string reportId, string? templateId, string? variant, string user, string? note);

    /// <summary>Latest entry per (tenant, report), cleared ones included (callers filter).</summary>
    IReadOnlyList<HprpReportBinding> ListState();

    IReadOnlyList<HprpReportBinding> ListLog(string? tenantCode, string? reportId, int take);
}

public sealed class SqlHprpReportBindingStore : IHprpReportBindingStore
{
    private const string Columns = "id, tenant_code, report_id, template_id, variant, note, created_by, created_at";

    private readonly HprpTemplateDbOptions _options;
    private readonly HprpSqlDialect _dialect;

    public SqlHprpReportBindingStore(IOptions<HprpTemplateDbOptions> options)
    {
        _options = options.Value;
        if (!_options.Enabled)
            throw new InvalidOperationException("Template DB is disabled (HemoPdf:TemplateDb:Provider = None).");
        _dialect = HprpSqlDialect.For(_options.Provider);
    }

    public HprpReportBinding Append(string tenantCode, string reportId, string? templateId, string? variant, string user, string? note)
    {
        var now = DateTimeOffset.UtcNow;
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var cleared = string.IsNullOrWhiteSpace(variant);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO hprp_report_bindings (tenant_code, report_id, template_id, variant, note, created_by, created_at) "
            + "VALUES (@c, @r, @t, @v, @n, @by, @at) RETURNING id";
        Add(command, "@c", tenantCode);
        Add(command, "@r", reportId);
        Add(command, "@t", cleared ? null : templateId);
        Add(command, "@v", cleared ? null : variant);
        Add(command, "@n", trimmedNote);
        Add(command, "@by", user);
        Add(command, "@at", _dialect.ToDbTime(now));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new HprpReportBinding
        {
            Id = id,
            TenantCode = tenantCode,
            ReportId = reportId,
            TemplateId = cleared ? null : templateId,
            Variant = cleared ? null : variant,
            Note = trimmedNote,
            CreatedBy = user,
            CreatedAt = now,
        };
    }

    public IReadOnlyList<HprpReportBinding> ListState()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT b.id, b.tenant_code, b.report_id, b.template_id, b.variant, b.note, b.created_by, b.created_at "
            + "FROM hprp_report_bindings b "
            + "JOIN (SELECT MAX(id) AS id FROM hprp_report_bindings GROUP BY tenant_code, report_id) h ON b.id = h.id "
            + "ORDER BY b.tenant_code, b.report_id";
        return Read(command);
    }

    public IReadOnlyList<HprpReportBinding> ListLog(string? tenantCode, string? reportId, int take)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(tenantCode))
        {
            clauses.Add("tenant_code = @c");
            Add(command, "@c", tenantCode.Trim());
        }

        if (!string.IsNullOrWhiteSpace(reportId))
        {
            clauses.Add("report_id = @r");
            Add(command, "@r", reportId.Trim());
        }

        command.CommandText =
            $"SELECT {Columns} FROM hprp_report_bindings"
            + (clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses))
            + " ORDER BY id DESC LIMIT @take";
        Add(command, "@take", Math.Clamp(take <= 0 ? 100 : take, 1, 500));
        return Read(command);
    }

    private static List<HprpReportBinding> Read(DbCommand command)
    {
        var list = new List<HprpReportBinding>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpReportBinding
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                TenantCode = reader.GetString(1),
                ReportId = reader.GetString(2),
                TemplateId = reader.IsDBNull(3) ? null : reader.GetString(3),
                Variant = reader.IsDBNull(4) ? null : reader.GetString(4),
                Note = reader.IsDBNull(5) ? null : reader.GetString(5),
                CreatedBy = reader.GetString(6),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(7)),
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
