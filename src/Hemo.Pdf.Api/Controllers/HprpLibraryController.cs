using System.Text.Json;
using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Library;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// Shared global library (HEM-1074 Phase 4): table presets, headers and fragments (text blocks, footers, element
/// groups) stored as append-only revisions in the template DB over the repo file seeds. Reads use
/// <see cref="HprpStudioAuthorization.ReadPolicy"/>; writes are system admin only. 501 without the template DB,
/// except <c>sample-data</c>, which falls back to the seed / clinical-01 sample.
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp/library")]
public sealed class HprpLibraryController : ControllerBase
{
    private const string FallbackSampleTemplate = "clinical-01-hct-epo";

    private readonly HprpTemplateOptions _options;
    private readonly HprpPackService _pack;
    private readonly HprpLibraryService? _library;
    private readonly HprpPortablePackageService? _portable;

    public HprpLibraryController(
        IOptions<HprpTemplateOptions> options,
        HprpPackService pack,
        HprpLibraryService? library = null,
        HprpPortablePackageService? portable = null)
    {
        _options = options.Value;
        _pack = pack;
        _library = library;
        _portable = portable;
    }

    [HttpGet("")]
    public IActionResult List(
        [FromQuery] string? kind,
        [FromQuery] string? category,
        [FromQuery] string? search,
        [FromQuery] bool includeArchived = false)
    {
        if (_library is null)
            return Disabled();
        return Ok(_library.List(kind, includeArchived, category, search));
    }

    [HttpGet("categories")]
    public IActionResult Categories()
    {
        if (_library is null)
            return Disabled();
        return Ok(_library.Categories());
    }

    [HttpPost("categories")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult AddCategory([FromBody] HprpLibraryCategoryRequest body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Ok(_library.AddCategory(body.Code, body.DisplayName, Actor()));
    }

    [HttpDelete("categories/{code}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult RemoveCategory(string code)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(_library.RemoveCategory(code, Actor())));
    }

    /// <summary>Copies the repo file seeds (presets/{kind}) into the DB library; existing DB items are skipped.</summary>
    [HttpPost("import-seeds")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult ImportSeeds([FromQuery] string? kind)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Ok(_library.ImportFileSeeds(Actor(), kind));
    }

    /// <summary>Library edit log (all items, or filter by kind / id / user / date).</summary>
    [HttpGet("revisions")]
    public IActionResult AllRevisions(
        [FromQuery] string? kind,
        [FromQuery] string? id,
        [FromQuery] string? user,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        if (_library is null)
            return Disabled();
        var query = new HprpLibraryRevisionQuery
        {
            Kind = string.IsNullOrWhiteSpace(kind) ? null : HprpLibraryService.Kind(kind),
            ItemId = string.IsNullOrWhiteSpace(id) ? null : id.Trim(),
            CreatedBy = string.IsNullOrWhiteSpace(user) ? null : user.Trim(),
            From = from,
            To = to,
            Skip = Math.Max(0, skip),
            Take = Math.Clamp(take, 1, 500),
        };
        return Ok(new
        {
            total = _library.CountRevisions(query),
            skip = query.Skip,
            take = query.Take,
            items = _library.Revisions(query).Select(RevisionDto),
        });
    }

    [HttpGet("revisions/{revisionId:long}")]
    public IActionResult GetRevision(long revisionId)
    {
        if (_library is null)
            return Disabled();
        var revision = _library.Revision(revisionId);
        if (revision is null)
            return NotFound();
        return Ok(new
        {
            revision = RevisionDto(revision),
            content = revision.Content is null ? (JsonElement?)null : JsonDocument.Parse(revision.Content).RootElement.Clone(),
            sample = revision.Sample is null ? (JsonElement?)null : JsonDocument.Parse(revision.Sample).RootElement.Clone(),
        });
    }

    [HttpPost("revisions/{revisionId:long}/revert")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Revert(long revisionId, [FromBody] HprpLibraryNoteRequest? body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Revert(revisionId, Actor(), body?.Note))));
    }

    [HttpGet("revisions/{revisionId:long}/seed-export")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult SeedExportRevision(long revisionId)
    {
        if (_library is null || _portable is null)
            return Disabled();
        var revision = _library.Revision(revisionId);
        if (revision is null)
            return NotFound();
        return Guard(() => SeedZip(_portable.ExportLibrarySeed(revision.Kind, revision.ItemId, revisionId)));
    }

    [HttpPost("")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Create([FromBody] HprpLibraryCreateRequest body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Create(body, Actor()))));
    }

    [HttpGet("{kind}/{id}")]
    public IActionResult Get(string kind, string id)
    {
        if (_library is null)
            return Disabled();
        var detail = _library.Get(kind, id);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpPut("{kind}/{id}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Save(string kind, string id, [FromBody] HprpLibrarySaveRequest body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Save(kind, id, body, Actor()))));
    }

    [HttpPost("{kind}/{id}/duplicate")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Duplicate(string kind, string id, [FromBody] HprpLibraryDuplicateRequest body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Duplicate(kind, id, body, Actor()))));
    }

    /// <summary>Soft delete: hidden from pickers and the library list; templates that use it keep rendering.</summary>
    [HttpPost("{kind}/{id}/archive")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Archive(string kind, string id, [FromBody] HprpLibraryNoteRequest? body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Archive(kind, id, Actor(), body?.Note))));
    }

    [HttpPost("{kind}/{id}/restore")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Restore(string kind, string id, [FromBody] HprpLibraryNoteRequest? body)
    {
        EnsureWritesEnabled();
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(RevisionDto(_library.Restore(kind, id, Actor(), body?.Note))));
    }

    [HttpGet("{kind}/{id}/revisions")]
    public IActionResult Revisions(string kind, string id, [FromQuery] int skip = 0, [FromQuery] int take = 50) =>
        AllRevisions(kind, id, null, null, null, skip, take);

    /// <summary>Templates (file seeds and DB heads, global and tenant) that reference the item.</summary>
    [HttpGet("{kind}/{id}/usage")]
    public IActionResult Usage(string kind, string id)
    {
        if (_library is null)
            return Disabled();
        return Guard(() => Ok(_library.Usage(kind, id)));
    }

    /// <summary>
    /// The item's own sample; falls back to the clinical-01 sample when it has none (<c>fallback=none</c> → 404
    /// instead, so the editor can pick its own fallback).
    /// </summary>
    [HttpGet("{kind}/{id}/sample-data")]
    public IActionResult SampleData(string kind, string id, [FromQuery] string? fallback = null)
    {
        JsonElement? sample = null;
        var source = "item";
        if (_library is not null)
        {
            sample = OrDefault(() => _library.Sample(kind, id));
        }
        else
        {
            var k = HprpLibraryKinds.Normalize(kind);
            if (k is not null && HprpLibraryReferenceIds.IsSafe(id))
            {
                var path = Path.Combine(_pack.TemplatesRoot, "presets", "samples", k, id.Trim() + ".json");
                if (System.IO.File.Exists(path))
                    sample = JsonDocument.Parse(System.IO.File.ReadAllText(path)).RootElement.Clone();
            }
        }

        if (sample is null && string.Equals(fallback, "none", StringComparison.OrdinalIgnoreCase))
            return NotFound(new { error = "The library item has no sample of its own." });
        if (sample is null)
        {
            source = FallbackSampleTemplate;
            sample = HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, FallbackSampleTemplate, null);
        }

        if (sample is null)
            return NotFound();
        Response.Headers["X-Hprp-Sample-Source"] = source;
        return Ok(sample.Value);
    }

    [HttpGet("{kind}/{id}/seed-export")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult SeedExport(string kind, string id)
    {
        if (_portable is null)
            return Disabled();
        return Guard(() => SeedZip(_portable.ExportLibrarySeed(kind, id)));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private IActionResult SeedZip(HprpSeedExportResult result)
    {
        Response.Headers["X-Hprp-Seed-Files"] = result.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return File(result.Bytes, "application/zip", result.FileName);
    }

    internal static object RevisionDto(HprpLibraryRevision r) => new
    {
        revisionId = r.Id,
        r.Kind,
        id = r.ItemId,
        r.Revision,
        r.Action,
        r.Status,
        r.DisplayName,
        r.Category,
        r.ContentSha256,
        r.SourceRevision,
        r.ChangeSummary,
        r.Note,
        r.CreatedBy,
        r.CreatedAt,
        hasSample = r.Sample is not null,
    };

    private IActionResult Guard(Func<IActionResult> action)
    {
        try
        {
            return action();
        }
        catch (HprpLibraryConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    private static T OrDefault<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (KeyNotFoundException)
        {
            return default!;
        }
    }

    private string Actor() => HprpStudioAuthorization.UserName(User);

    private ObjectResult Disabled() =>
        StatusCode(StatusCodes.Status501NotImplemented, new
        {
            error = "Template DB is disabled. Set HemoPdf:TemplateDb:Provider (Postgres | Sqlite).",
        });

    private void EnsureWritesEnabled()
    {
        if (!_options.EnableHprpStudioWrite)
        {
            throw new PdfGenerationForbiddenException(
                "HPRP Studio writes are disabled. Set HemoPdf:EnableHprpStudioWrite=true (Development).");
        }
    }
}

public sealed class HprpLibraryCategoryRequest
{
    public string Code { get; set; } = "";

    public string? DisplayName { get; set; }
}

public sealed class HprpLibraryNoteRequest
{
    public string? Note { get; set; }
}

internal static class HprpLibraryReferenceIds
{
    public static bool IsSafe(string? id) =>
        !string.IsNullOrWhiteSpace(id) && System.Text.RegularExpressions.Regex.IsMatch(id.Trim(), "^[A-Za-z0-9][A-Za-z0-9_.-]*$") && !id.Contains("..");
}
