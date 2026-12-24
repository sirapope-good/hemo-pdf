using System.Data.Common;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

public static class HprpDraftActions
{
    public const string Draft = "draft";
    public const string Discard = "discard";
    public const string Publish = "publish";
}

/// <summary>
/// HEM-1074 draft / publish: unpublished Studio edits per layer (template, variant, tenant). Printing never reads
/// drafts — it renders the revision head (= published). Append-only; the latest entry per layer is the state and a
/// pending draft exists only when that entry's action is <see cref="HprpDraftActions.Draft"/>.
/// </summary>
public sealed class HprpTemplateDraft
{
    public long Id { get; init; }

    public required string TemplateId { get; init; }

    public required string Variant { get; init; }

    public string TenantCode { get; init; } = "";

    public required string Action { get; init; }

    /// <summary>Package JSON (same shape as revisions). Null for discard / publish markers.</summary>
    public string? Content { get; init; }

    public string? Note { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public HprpLayerKey Key => new(TemplateId, Variant, TenantCode);

    public bool IsPending => Action == HprpDraftActions.Draft && Content is not null;
}

public interface IHprpTemplateDraftStore
{
    HprpTemplateDraft Append(HprpLayerKey key, string action, string? content, string user, string? note);

    /// <summary>Latest entry for the layer (any action), or null when the layer never had a draft.</summary>
    HprpTemplateDraft? GetLatest(HprpLayerKey key);

    /// <summary>Layers whose latest entry is a pending draft (no content).</summary>
    IReadOnlyList<HprpTemplateDraft> ListPending();
}

public sealed class SqlHprpTemplateDraftStore : IHprpTemplateDraftStore
{
    private readonly HprpTemplateDbOptions _options;
    private readonly HprpSqlDialect _dialect;

    public SqlHprpTemplateDraftStore(IOptions<HprpTemplateDbOptions> options)
    {
        _options = options.Value;
        if (!_options.Enabled)
            throw new InvalidOperationException("Template DB is disabled (HemoPdf:TemplateDb:Provider = None).");
        _dialect = HprpSqlDialect.For(_options.Provider);
    }

    public HprpTemplateDraft Append(HprpLayerKey key, string action, string? content, string user, string? note)
    {
        if (action is not (HprpDraftActions.Draft or HprpDraftActions.Discard or HprpDraftActions.Publish))
            throw new ArgumentOutOfRangeException(nameof(action), action, "draft | discard | publish");
        var now = DateTimeOffset.UtcNow;
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var stored = action == HprpDraftActions.Draft ? content : null;
        using var connection = Open();
        // Same layer lock as revision appends / publish, so a draft saved while a publish runs is ordered after the
        // publish marker (never hidden by it).
        using var transaction = _dialect.BeginWriteTransaction(connection);
        _dialect.LockLayer(connection, transaction, key);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO hprp_template_drafts (template_id, variant, tenant_code, action, content, note, created_by, created_at) "
            + "VALUES (@t, @v, @c, @a, @content, @n, @by, @at) RETURNING id";
        Add(command, "@t", key.TemplateId);
        Add(command, "@v", key.Variant);
        Add(command, "@c", key.TenantCode);
        Add(command, "@a", action);
        Add(command, "@content", stored);
        Add(command, "@n", trimmedNote);
        Add(command, "@by", user);
        Add(command, "@at", _dialect.ToDbTime(now));
        var id = Convert.ToInt64(command.ExecuteScalar());
        transaction.Commit();
        return new HprpTemplateDraft
        {
            Id = id,
            TemplateId = key.TemplateId,
            Variant = key.Variant,
            TenantCode = key.TenantCode,
            Action = action,
            Content = stored,
            Note = trimmedNote,
            CreatedBy = user,
            CreatedAt = now,
        };
    }

    public HprpTemplateDraft? GetLatest(HprpLayerKey key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, template_id, variant, tenant_code, action, content, note, created_by, created_at FROM hprp_template_drafts "
            + "WHERE template_id = @t AND variant = @v AND tenant_code = @c ORDER BY id DESC LIMIT 1";
        Add(command, "@t", key.TemplateId);
        Add(command, "@v", key.Variant);
        Add(command, "@c", key.TenantCode);
        return Read(command, includeContent: true).FirstOrDefault();
    }

    public IReadOnlyList<HprpTemplateDraft> ListPending()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT d.id, d.template_id, d.variant, d.tenant_code, d.action, NULL AS content, d.note, d.created_by, d.created_at "
            + "FROM hprp_template_drafts d "
            + "JOIN (SELECT MAX(id) AS id FROM hprp_template_drafts GROUP BY template_id, variant, tenant_code) h ON d.id = h.id "
            + "WHERE d.action = 'draft' ORDER BY d.template_id, d.variant, d.tenant_code";
        return Read(command, includeContent: false);
    }

    private static List<HprpTemplateDraft> Read(DbCommand command, bool includeContent)
    {
        var list = new List<HprpTemplateDraft>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpTemplateDraft
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                TemplateId = reader.GetString(1),
                Variant = reader.GetString(2),
                TenantCode = reader.GetString(3),
                Action = reader.GetString(4),
                Content = includeContent && !reader.IsDBNull(5) ? reader.GetString(5) : null,
                Note = reader.IsDBNull(6) ? null : reader.GetString(6),
                CreatedBy = reader.GetString(7),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(8)),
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
