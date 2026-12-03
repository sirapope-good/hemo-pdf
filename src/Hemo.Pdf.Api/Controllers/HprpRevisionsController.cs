using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// Edit log and revert for templates stored in the template DB. System admin only
/// (<see cref="HprpStudioAuthorization.AdminPolicy"/>). Returns 501 when the DB is disabled.
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
[Route("api/hprp")]
public sealed class HprpRevisionsController : ControllerBase
{
    private readonly IHprpTemplateRevisionStore? _revisions;
    private readonly HprpTemplateEditService? _edits;
    private readonly HprpTemplateOptions _options;

    public HprpRevisionsController(
        IOptions<HprpTemplateOptions> options,
        IHprpTemplateRevisionStore? revisions = null,
        HprpTemplateEditService? edits = null)
    {
        _options = options.Value;
        _revisions = revisions;
        _edits = edits;
    }

    /// <summary>Edit log, newest first. Filters: templateId, variant, tenant, scope (global|tenant), user, from, to.</summary>
    [HttpGet("revisions")]
    public IActionResult List(
        [FromQuery] string? templateId,
        [FromQuery] string? variant,
        [FromQuery] string? tenant,
        [FromQuery] string? scope,
        [FromQuery] string? user,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        if (_revisions is null)
            return Disabled();
        if (!string.IsNullOrWhiteSpace(scope)
            && !string.Equals(scope, HprpLayerScopes.Global, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(scope, HprpLayerScopes.Tenant, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException($"Invalid scope: '{scope}' (global | tenant).");

        var query = new HprpRevisionQuery
        {
            TemplateId = templateId,
            Variant = variant,
            TenantCode = tenant,
            Scope = scope,
            CreatedBy = user,
            From = from,
            To = to,
            Skip = Math.Max(0, skip),
            Take = Math.Clamp(take, 1, 500),
        };
        return Ok(new
        {
            total = _revisions.Count(query),
            skip = query.Skip,
            take = query.Take,
            items = _revisions.List(query).Select(HprpRevisionDto.From),
        });
    }

    /// <summary>One revision including its package content (<c>{manifest, layout, labels}</c>).</summary>
    [HttpGet("revisions/{id:long}")]
    public IActionResult Get(long id)
    {
        if (_revisions is null)
            return Disabled();
        var revision = _revisions.GetById(id);
        if (revision is null)
            return NotFound();

        HprpStudioPackageDto? package = null;
        if (revision.Content is not null)
            package = HprpStudioPackageDto.FromPackage(
                HprpPackageJson.Deserialize(revision.Content, LayeredHprpTemplateStore.SourcePath(revision)));

        return Ok(new { revision = HprpRevisionDto.From(revision), package });
    }

    /// <summary>Restore revision <paramref name="id"/> as a new revision on the same layer.</summary>
    [HttpPost("revisions/{id:long}/revert")]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Revert(long id, [FromQuery] string? note = null)
    {
        EnsureWritesEnabled();
        if (_edits is null)
            return Disabled();
        try
        {
            var revision = _edits.Revert(id, HprpStudioAuthorization.UserName(User), note);
            return Ok(HprpRevisionDto.SaveResult(revision));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Remove a DB layer (global edit or tenant override) so rendering falls back to the next layer.</summary>
    [HttpPost("packages/{templateId}/reset")]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Reset(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] string? scope,
        [FromQuery] string? tenant,
        [FromQuery] string? note = null)
    {
        EnsureWritesEnabled();
        if (_edits is null)
            return Disabled();
        var tenantCode = string.IsNullOrWhiteSpace(tenant)
            ? HttpContext.Items.TryGetValue(TenantContextAccessor.HttpContextItemKey, out var value) ? value as string : null
            : tenant;
        var key = HprpTemplateEditService.CreateKey(templateId, variant, scope, tenantCode);
        var revision = _edits.Reset(key, HprpStudioAuthorization.UserName(User), note);
        return Ok(HprpRevisionDto.SaveResult(revision));
    }

    private ObjectResult Disabled() =>
        StatusCode(StatusCodes.Status501NotImplemented, new
        {
            error = "Template DB is disabled. Set HemoPdf:TemplateDb:Provider to Postgres or Sqlite.",
        });

    private void EnsureWritesEnabled()
    {
        if (!_options.EnableHprpStudioWrite)
            throw new PdfGenerationForbiddenException(
                "HPRP Studio writes are disabled. Set HemoPdf:EnableHprpStudioWrite=true.");
    }
}

public sealed class HprpRevisionDto
{
    public long Id { get; init; }
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public required string Scope { get; init; }
    public string? TenantCode { get; init; }
    public int Revision { get; init; }
    public required string Action { get; init; }
    public int? SourceRevision { get; init; }
    public string ChangeSummary { get; init; } = "";
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }

    /// <summary>UTC, ISO-8601.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    public string? ContentSha256 { get; init; }

    /// <summary>Package version written by this revision (manifest.version, Phase 4); null for older rows / resets.</summary>
    public string? Version { get; init; }

    public static HprpRevisionDto From(HprpTemplateRevision r) => new()
    {
        Version = HprpPackageVersion.FromChangeSummary(r.ChangeSummary),
        Id = r.Id,
        TemplateId = r.TemplateId,
        Variant = r.Variant,
        Scope = r.Scope,
        TenantCode = string.IsNullOrEmpty(r.TenantCode) ? null : r.TenantCode,
        Revision = r.Revision,
        Action = r.Action,
        SourceRevision = r.SourceRevision,
        ChangeSummary = r.ChangeSummary,
        Note = r.Note,
        CreatedBy = r.CreatedBy,
        CreatedAt = r.CreatedAt,
        ContentSha256 = r.ContentSha256,
    };

    /// <summary>Save/revert/reset response. <c>outputPath</c> keeps the Phase 1 Studio status line working.</summary>
    public static object SaveResult(HprpTemplateRevision r) => new
    {
        templateId = r.TemplateId,
        variant = r.Variant,
        scope = r.Scope,
        tenantCode = string.IsNullOrEmpty(r.TenantCode) ? null : r.TenantCode,
        revision = r.Revision,
        revisionId = r.Id,
        action = r.Action,
        changeSummary = r.ChangeSummary,
        version = HprpPackageVersion.FromChangeSummary(r.ChangeSummary),
        outputPath = LayeredHprpTemplateStore.SourcePath(r),
        packagePath = (string?)null,
    };
}
