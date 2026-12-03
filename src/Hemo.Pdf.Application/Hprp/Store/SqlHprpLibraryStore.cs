using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

public static class HprpLibraryActions
{
    public const string Create = "create";
    public const string Save = "save";
    public const string Revert = "revert";

    /// <summary>Soft delete: content is carried forward, the item is hidden from pickers but still renders.</summary>
    public const string Archive = "archive";

    public const string Restore = "restore";

    /// <summary>Seeded from a file preset or from a .hprp embedded item.</summary>
    public const string Import = "import";
}

public static class HprpLibraryStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";
}

/// <summary>One revision of a shared library item (migration 3). Append-only; head = highest revision.</summary>
public sealed class HprpLibraryRevision
{
    public long Id { get; init; }
    public required string Kind { get; init; }
    public required string ItemId { get; init; }
    public int Revision { get; init; }
    public required string Action { get; init; }
    public required string Status { get; init; }
    public string DisplayName { get; init; } = "";
    public string Category { get; init; } = "";

    /// <summary>Preset JSON. Null when listed without content.</summary>
    public string? Content { get; init; }

    /// <summary>Optional sample payload used to preview the item in Studio.</summary>
    public string? Sample { get; init; }

    public string ContentSha256 { get; init; } = "";
    public int? SourceRevision { get; init; }
    public string ChangeSummary { get; init; } = "";
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    public bool IsArchived => Status == HprpLibraryStatuses.Archived;
}

public sealed class HprpNewLibraryRevision
{
    public required string Kind { get; init; }
    public required string ItemId { get; init; }
    public required string Action { get; init; }
    public string Status { get; init; } = HprpLibraryStatuses.Active;
    public string DisplayName { get; init; } = "";
    public string Category { get; init; } = "";
    public required string Content { get; init; }
    public string? Sample { get; init; }
    public int? SourceRevision { get; init; }
    public string ChangeSummary { get; init; } = "";
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }
}

public sealed class HprpLibraryRevisionQuery
{
    public string? Kind { get; init; }
    public string? ItemId { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public int Skip { get; init; }
    public int Take { get; init; } = 50;
}

public sealed class HprpLibraryCategoryEntry
{
    public long Id { get; init; }
    public required string Code { get; init; }
    public string? DisplayName { get; init; }

    /// <summary>add | remove.</summary>
    public required string Action { get; init; }

    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public interface IHprpLibraryStore
{
    HprpLibraryRevision? GetHead(string kind, string itemId);

    HprpLibraryRevision? GetById(long id);

    IReadOnlyList<HprpLibraryRevision> List(HprpLibraryRevisionQuery query, bool includeContent = false);

    int Count(HprpLibraryRevisionQuery query);

    HprpLibraryRevision Append(HprpNewLibraryRevision revision);

    /// <summary>Head revision of every item (archived included).</summary>
    IReadOnlyList<HprpLibraryRevision> ListHeads(bool includeContent);

    HprpLibraryCategoryEntry AppendCategory(string code, string? displayName, string action, string user);

    /// <summary>Latest entry per category code.</summary>
    IReadOnlyList<HprpLibraryCategoryEntry> ListCategoryState();
}

public sealed class SqlHprpLibraryStore : IHprpLibraryStore
{
    private static readonly string[] ColumnNames =
    [
        "id", "item_kind", "item_id", "revision", "action", "status", "display_name", "category", "content",
        "sample", "content_sha256", "source_revision", "change_summary", "note", "created_by", "created_at",
    ];

    private readonly HprpTemplateDbOptions _options;
    private readonly HprpSqlDialect _dialect;

    public SqlHprpLibraryStore(IOptions<HprpTemplateDbOptions> options)
    {
        _options = options.Value;
        if (!_options.Enabled)
            throw new InvalidOperationException("Template DB is disabled (HemoPdf:TemplateDb:Provider = None).");
        _dialect = HprpSqlDialect.For(_options.Provider);
    }

    public HprpLibraryRevision? GetHead(string kind, string itemId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {Select("", true)} FROM hprp_library_revisions WHERE item_kind = @k AND item_id = @i ORDER BY revision DESC LIMIT 1";
        Add(command, "@k", kind);
        Add(command, "@i", itemId);
        return ReadAll(command, true).FirstOrDefault();
    }

    public HprpLibraryRevision? GetById(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Select("", true)} FROM hprp_library_revisions WHERE id = @id";
        Add(command, "@id", id);
        return ReadAll(command, true).FirstOrDefault();
    }

    public IReadOnlyList<HprpLibraryRevision> List(HprpLibraryRevisionQuery query, bool includeContent = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var take = Math.Clamp(query.Take <= 0 ? 50 : query.Take, 1, 500);
        command.CommandText =
            $"SELECT {Select("", includeContent)} FROM hprp_library_revisions"
            + Where(command, query)
            + " ORDER BY created_at DESC, id DESC LIMIT @take OFFSET @skip";
        Add(command, "@take", take);
        Add(command, "@skip", Math.Max(0, query.Skip));
        return ReadAll(command, includeContent);
    }

    public int Count(HprpLibraryRevisionQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM hprp_library_revisions" + Where(command, query);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public HprpLibraryRevision Append(HprpNewLibraryRevision revision)
    {
        using var connection = Open();
        using var transaction = _dialect.BeginWriteTransaction(connection);
        _dialect.LockKey(connection, transaction, $"hprp-library:{revision.Kind}/{revision.ItemId}");

        int next;
        using (var max = connection.CreateCommand())
        {
            max.Transaction = transaction;
            max.CommandText = "SELECT COALESCE(MAX(revision), 0) FROM hprp_library_revisions WHERE item_kind = @k AND item_id = @i";
            Add(max, "@k", revision.Kind);
            Add(max, "@i", revision.ItemId);
            next = Convert.ToInt32(max.ExecuteScalar()) + 1;
        }

        var now = DateTimeOffset.UtcNow;
        var sha = Sha256(revision.Content);
        var note = string.IsNullOrWhiteSpace(revision.Note) ? null : revision.Note.Trim();
        long id;
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO hprp_library_revisions "
                + "(item_kind, item_id, revision, action, status, display_name, category, content, sample, content_sha256, source_revision, change_summary, note, created_by, created_at) "
                + "VALUES (@k, @i, @r, @a, @s, @dn, @cat, @content, @sample, @sha, @src, @summary, @note, @by, @at) RETURNING id";
            Add(insert, "@k", revision.Kind);
            Add(insert, "@i", revision.ItemId);
            Add(insert, "@r", next);
            Add(insert, "@a", revision.Action);
            Add(insert, "@s", revision.Status);
            Add(insert, "@dn", revision.DisplayName ?? "");
            Add(insert, "@cat", revision.Category ?? "");
            Add(insert, "@content", revision.Content);
            Add(insert, "@sample", revision.Sample);
            Add(insert, "@sha", sha);
            Add(insert, "@src", revision.SourceRevision);
            Add(insert, "@summary", revision.ChangeSummary ?? "");
            Add(insert, "@note", note);
            Add(insert, "@by", revision.CreatedBy);
            Add(insert, "@at", _dialect.ToDbTime(now));
            id = Convert.ToInt64(insert.ExecuteScalar());
        }

        transaction.Commit();
        return new HprpLibraryRevision
        {
            Id = id,
            Kind = revision.Kind,
            ItemId = revision.ItemId,
            Revision = next,
            Action = revision.Action,
            Status = revision.Status,
            DisplayName = revision.DisplayName ?? "",
            Category = revision.Category ?? "",
            Content = revision.Content,
            Sample = revision.Sample,
            ContentSha256 = sha,
            SourceRevision = revision.SourceRevision,
            ChangeSummary = revision.ChangeSummary ?? "",
            Note = note,
            CreatedBy = revision.CreatedBy,
            CreatedAt = now,
        };
    }

    public IReadOnlyList<HprpLibraryRevision> ListHeads(bool includeContent)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {Select("r.", includeContent)} FROM hprp_library_revisions r "
            + "JOIN (SELECT item_kind, item_id, MAX(revision) AS revision FROM hprp_library_revisions GROUP BY item_kind, item_id) h "
            + "ON r.item_kind = h.item_kind AND r.item_id = h.item_id AND r.revision = h.revision "
            + "ORDER BY r.item_kind, r.item_id";
        return ReadAll(command, includeContent);
    }

    public HprpLibraryCategoryEntry AppendCategory(string code, string? displayName, string action, string user)
    {
        var now = DateTimeOffset.UtcNow;
        var name = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO hprp_library_categories (category_code, display_name, action, created_by, created_at) "
            + "VALUES (@c, @n, @a, @by, @at) RETURNING id";
        Add(command, "@c", code);
        Add(command, "@n", name);
        Add(command, "@a", action);
        Add(command, "@by", user);
        Add(command, "@at", _dialect.ToDbTime(now));
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new HprpLibraryCategoryEntry
        {
            Id = id,
            Code = code,
            DisplayName = name,
            Action = action,
            CreatedBy = user,
            CreatedAt = now,
        };
    }

    public IReadOnlyList<HprpLibraryCategoryEntry> ListCategoryState()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT c.id, c.category_code, c.display_name, c.action, c.created_by, c.created_at FROM hprp_library_categories c "
            + "JOIN (SELECT MAX(id) AS id FROM hprp_library_categories GROUP BY category_code) h ON c.id = h.id "
            + "ORDER BY c.category_code";
        var list = new List<HprpLibraryCategoryEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpLibraryCategoryEntry
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                Code = reader.GetString(1),
                DisplayName = reader.IsDBNull(2) ? null : reader.GetString(2),
                Action = reader.GetString(3),
                CreatedBy = reader.GetString(4),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(5)),
            });
        }

        return list;
    }

    private string Where(DbCommand command, HprpLibraryRevisionQuery query)
    {
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.Kind))
        {
            clauses.Add("item_kind = @qk");
            Add(command, "@qk", query.Kind.Trim());
        }

        if (!string.IsNullOrWhiteSpace(query.ItemId))
        {
            clauses.Add("item_id = @qi");
            Add(command, "@qi", query.ItemId.Trim());
        }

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

    private static string Select(string prefix, bool includeContent) =>
        string.Join(", ", ColumnNames.Select(c =>
            (c is "content" or "sample") && !includeContent ? "NULL AS " + c : prefix + c));

    private DbConnection Open()
    {
        var connection = _dialect.CreateConnection(_options.ConnectionString);
        connection.Open();
        return connection;
    }

    private static List<HprpLibraryRevision> ReadAll(DbCommand command, bool includeContent)
    {
        var list = new List<HprpLibraryRevision>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new HprpLibraryRevision
            {
                Id = Convert.ToInt64(reader.GetValue(0)),
                Kind = reader.GetString(1),
                ItemId = reader.GetString(2),
                Revision = Convert.ToInt32(reader.GetValue(3)),
                Action = reader.GetString(4),
                Status = reader.GetString(5),
                DisplayName = reader.IsDBNull(6) ? "" : reader.GetString(6),
                Category = reader.IsDBNull(7) ? "" : reader.GetString(7),
                Content = includeContent && !reader.IsDBNull(8) ? reader.GetString(8) : null,
                Sample = includeContent && !reader.IsDBNull(9) ? reader.GetString(9) : null,
                ContentSha256 = reader.IsDBNull(10) ? "" : reader.GetString(10).Trim(),
                SourceRevision = reader.IsDBNull(11) ? null : Convert.ToInt32(reader.GetValue(11)),
                ChangeSummary = reader.IsDBNull(12) ? "" : reader.GetString(12),
                Note = reader.IsDBNull(13) ? null : reader.GetString(13),
                CreatedBy = reader.GetString(14),
                CreatedAt = HprpSqlDialect.FromDbTime(reader.GetValue(15)),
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

    internal static string Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
}
