using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>ADO.NET revision store for Postgres and SQLite (shared DML, dialect-specific DDL/locks).</summary>
public sealed class SqlHprpTemplateRevisionStore : IHprpTemplateRevisionStore
{
    private static readonly string[] ColumnNames =
    [
        "id", "template_id", "variant", "tenant_code", "revision", "action", "content",
        "content_sha256", "source_revision", "change_summary", "note", "created_by", "created_at",
    ];

    private readonly HprpTemplateDbOptions _options;
    private readonly HprpSqlDialect _dialect;

    public SqlHprpTemplateRevisionStore(IOptions<HprpTemplateDbOptions> options)
    {
        _options = options.Value;
        if (!_options.Enabled)
            throw new InvalidOperationException("Template DB is disabled (HemoPdf:TemplateDb:Provider = None).");
        _dialect = HprpSqlDialect.For(_options.Provider);
    }

    public HprpTemplateRevision? GetHead(HprpLayerKey key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {Select("", includeContent: true)} FROM hprp_template_revisions "
            + "WHERE template_id = @t AND variant = @v AND tenant_code = @c ORDER BY revision DESC LIMIT 1";
        Add(command, "@t", key.TemplateId);
        Add(command, "@v", key.Variant);
        Add(command, "@c", key.TenantCode);
        return ReadAll(command, includeContent: true).FirstOrDefault();
    }

    public HprpTemplateRevision? GetById(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Select("", includeContent: true)} FROM hprp_template_revisions WHERE id = @id";
        Add(command, "@id", id);
        return ReadAll(command, includeContent: true).FirstOrDefault();
    }

    public IReadOnlyList<HprpTemplateRevision> List(HprpRevisionQuery query, bool includeContent = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = BuildWhere(command, query);
        var take = Math.Clamp(query.Take <= 0 ? 50 : query.Take, 1, 500);
        var skip = Math.Max(0, query.Skip);
        command.CommandText =
            $"SELECT {Select("", includeContent)} FROM hprp_template_revisions"
            + where
            + " ORDER BY created_at DESC, id DESC LIMIT @take OFFSET @skip";
        Add(command, "@take", take);
        Add(command, "@skip", skip);
        return ReadAll(command, includeContent);
    }

    public int Count(HprpRevisionQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM hprp_template_revisions" + BuildWhere(command, query);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public HprpTemplateRevision Append(HprpNewRevision revision)
    {
        var key = revision.Key;
        using var connection = Open();
        using var transaction = _dialect.BeginWriteTransaction(connection);
        _dialect.LockLayer(connection, transaction, key);
        if (revision.CloseDraft is { } close)
            EnsureDraftStillPending(connection, transaction, key, close.ExpectedDraftId);

        int next;
        using (var max = connection.CreateCommand())
        {
            max.Transaction = transaction;
            max.CommandText =
                "SELECT COALESCE(MAX(revision), 0) FROM hprp_template_revisions "
                + "WHERE template_id = @t AND variant = @v AND tenant_code = @c";
            Add(max, "@t", key.TemplateId);
            Add(max, "@v", key.Variant);
            Add(max, "@c", key.TenantCode);
            next = Convert.ToInt32(max.ExecuteScalar()) + 1;
        }

        var now = DateTimeOffset.UtcNow;
        var sha = revision.Content is null ? null : Sha256(revision.Content);
        long id;
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO hprp_template_revisions "
                + "(template_id, variant, tenant_code, revision, action, content, content_sha256, source_revision, change_summary, note, created_by, created_at) "
                + "VALUES (@t, @v, @c, @r, @a, @content, @sha, @src, @summary, @note, @by, @at) RETURNING id";
            Add(insert, "@t", key.TemplateId);
            Add(insert, "@v", key.Variant);
            Add(insert, "@c", key.TenantCode);
            Add(insert, "@r", next);
            Add(insert, "@a", revision.Action);
            Add(insert, "@content", revision.Content);
            Add(insert, "@sha", sha);
            Add(insert, "@src", revision.SourceRevision);
            Add(insert, "@summary", revision.ChangeSummary ?? "");
            Add(insert, "@note", string.IsNullOrWhiteSpace(revision.Note) ? null : revision.Note.Trim());
            Add(insert, "@by", revision.CreatedBy);
            Add(insert, "@at", _dialect.ToDbTime(now));
            id = Convert.ToInt64(insert.ExecuteScalar());
        }

        if (revision.CloseDraft is { } closeDraft)
        {
            // Same transaction as the revision: both rows commit together or neither does.
            using var marker = connection.CreateCommand();
            marker.Transaction = transaction;
            marker.CommandText =
                "INSERT INTO hprp_template_drafts (template_id, variant, tenant_code, action, content, note, created_by, created_at) "
                + "VALUES (@t, @v, @c, @a, NULL, @n, @by, @at)";
            Add(marker, "@t", key.TemplateId);
            Add(marker, "@v", key.Variant);
            Add(marker, "@c", key.TenantCode);
            Add(marker, "@a", HprpDraftActions.Publish);
            Add(marker, "@n", $"published as r{next}");
            Add(marker, "@by", closeDraft.CreatedBy);
            Add(marker, "@at", _dialect.ToDbTime(now));
            marker.ExecuteNonQuery();
        }

        transaction.Commit();
        return new HprpTemplateRevision
        {
            Id = id,
            TemplateId = key.TemplateId,
            Variant = key.Variant,
            TenantCode = key.TenantCode,
            Revision = next,
            Action = revision.Action,
            Content = revision.Content,
            ContentSha256 = sha,
            SourceRevision = revision.SourceRevision,
            ChangeSummary = revision.ChangeSummary ?? "",
            Note = string.IsNullOrWhiteSpace(revision.Note) ? null : revision.Note.Trim(),
            CreatedBy = revision.CreatedBy,
            CreatedAt = now,
        };
    }

    /// <summary>
    /// HEM-1074: under the layer lock, the draft being published must still be the layer's latest entry and pending.
    /// Otherwise a concurrent/retried publish (or a discard / newer draft) won the race; nothing is written.
    /// </summary>
    private static void EnsureDraftStillPending(DbConnection connection, DbTransaction transaction, HprpLayerKey key, long expectedDraftId)
    {
        using var latest = connection.CreateCommand();
        latest.Transaction = transaction;
        latest.CommandText =
            "SELECT id, action FROM hprp_template_drafts "
            + "WHERE template_id = @t AND variant = @v AND tenant_code = @c ORDER BY id DESC LIMIT 1";
        Add(latest, "@t", key.TemplateId);
        Add(latest, "@v", key.Variant);
        Add(latest, "@c", key.TenantCode);
        using var reader = latest.ExecuteReader();
        if (!reader.Read())
            throw new KeyNotFoundException($"Layer {key} has no draft to publish.");
        var id = Convert.ToInt64(reader.GetValue(0));
        var action = reader.GetString(1);
        if (action != HprpDraftActions.Draft)
            throw new KeyNotFoundException($"Layer {key} has no draft to publish (latest draft entry is '{action}').");
        if (id != expectedDraftId)
            throw new Hemo.Pdf.Application.Hprp.Studio.HprpTemplateConflictException(
                $"The draft of {key} changed while publishing (expected #{expectedDraftId}, latest #{id}). Reload and publish again.");
    }

    public IReadOnlyList<HprpTemplateRevision> ListActiveHeads()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {Select("r.", includeContent: true)} "
            + "FROM hprp_template_revisions r "
            + "JOIN (SELECT template_id, variant, tenant_code, MAX(revision) AS revision FROM hprp_template_revisions "
            + "GROUP BY template_id, variant, tenant_code) h "
            + "ON r.template_id = h.template_id AND r.variant = h.variant AND r.tenant_code = h.tenant_code AND r.revision = h.revision "
            + "WHERE r.action <> 'reset' ORDER BY r.template_id, r.variant, r.tenant_code";
        return ReadAll(command, includeContent: true);
    }

    public IReadOnlyList<HprpTemplateRevision> ListLayerHeads()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {Select("r.", includeContent: false)} "
            + "FROM hprp_template_revisions r "
            + "JOIN (SELECT template_id, variant, tenant_code, MAX(revision) AS revision FROM hprp_template_revisions "
            + "GROUP BY template_id, variant, tenant_code) h "
            + "ON r.template_id = h.template_id AND r.variant = h.variant AND r.tenant_code = h.tenant_code AND r.revision = h.revision "
            + "ORDER BY r.template_id, r.variant, r.tenant_code";
        return ReadAll(command, includeContent: false);
    }

    private static string Select(string prefix, bool includeContent) =>
        string.Join(", ", ColumnNames.Select(c =>
            c == "content" && !includeContent ? "NULL AS content" : prefix + c));

    private DbConnection Open()
    {
        var connection = _dialect.CreateConnection(_options.ConnectionString);
        connection.Open();
        return connection;
    }

    private string BuildWhere(DbCommand command, HprpRevisionQuery query)
    {
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.TemplateId))
        {
            clauses.Add("template_id = @qt");
            Add(command, "@qt", query.TemplateId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(query.Variant))
        {
            clauses.Add("variant = @qv");
            Add(command, "@qv", HprpTemplatePathsNormalize(query.Variant));
        }

        if (!string.IsNullOrWhiteSpace(query.TenantCode))
        {
            clauses.Add("tenant_code = @qc");
            Add(command, "@qc", TenantCodeNormalizer.Normalize(query.TenantCode));
        }

        if (string.Equals(query.Scope, HprpLayerScopes.Global, StringComparison.OrdinalIgnoreCase))
            clauses.Add("tenant_code = ''");
        else if (string.Equals(query.Scope, HprpLayerScopes.Tenant, StringComparison.OrdinalIgnoreCase))
            clauses.Add("tenant_code <> ''");

        if (!string.IsNullOrWhiteSpace(query.CreatedBy))
        {
            clauses.Add("LOWER(created_by) = @qu");
            Add(command, "@qu", query.CreatedBy.Trim().ToLowerInvariant());
        }

        if (query.From is { } from)
        {
            clauses.Add("created_at >= @qfrom");
            Add(command, "@qfrom", _dialect.ToDbTime(from));
        }

        if (query.To is { } to)
        {
            clauses.Add("created_at <= @qto");
            Add(command, "@qto", _dialect.ToDbTime(to));
        }

        return clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
    }

    private static string HprpTemplatePathsNormalize(string variant) =>
        Hemo.Pdf.Core.Hprp.HprpTemplatePaths.NormalizeVariant(variant);

    private static List<HprpTemplateRevision> ReadAll(DbCommand command, bool includeContent)
    {
        var list = new List<HprpTemplateRevision>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpTemplateRevision
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                TemplateId = reader.GetString(1),
                Variant = reader.GetString(2),
                TenantCode = reader.GetString(3),
                Revision = Convert.ToInt32(reader.GetValue(4)),
                Action = reader.GetString(5),
                Content = includeContent && !reader.IsDBNull(6) ? reader.GetString(6) : null,
                ContentSha256 = reader.IsDBNull(7) ? null : reader.GetString(7).Trim(),
                SourceRevision = reader.IsDBNull(8) ? null : Convert.ToInt32(reader.GetValue(8)),
                ChangeSummary = reader.IsDBNull(9) ? "" : reader.GetString(9),
                Note = reader.IsDBNull(10) ? null : reader.GetString(10),
                CreatedBy = reader.GetString(11),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(12)),
            });
        }

        return list;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    private static string Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
}
