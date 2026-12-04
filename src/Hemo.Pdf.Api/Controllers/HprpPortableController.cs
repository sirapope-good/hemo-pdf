using System.Text.Json;
using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Library;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// Portable .hprp export/import with the shared library embedded, and repo seed export (HEM-1074 Phase 4).
/// Nothing is written into the repo: seed exports are zips to download and review.
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp/packages")]
public sealed class HprpPortableController : ControllerBase
{
    private const long MaxUploadBytes = 10 * 1024 * 1024;

    private readonly HprpTemplateOptions _options;
    private readonly HprpPortablePackageService? _portable;

    public HprpPortableController(IOptions<HprpTemplateOptions> options, HprpPortablePackageService? portable = null)
    {
        _options = options.Value;
        _portable = portable;
    }

    /// <summary>
    /// Download what renders for the template (optionally a tenant override or one revision) as .hprp with
    /// referenced library items under <c>library/</c> and <c>sample.json</c>.
    /// </summary>
    [HttpGet("{templateId}/export")]
    public async Task<IActionResult> Export(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] string? tenant,
        [FromQuery] long? revisionId,
        CancellationToken cancellationToken,
        [FromQuery] bool embed = true)
    {
        if (_portable is null)
            return Disabled();
        try
        {
            var result = await _portable.ExportAsync(templateId, variant, tenant, embed, revisionId, cancellationToken);
            WriteExportHeaders(result);
            return File(result.Bytes, "application/octet-stream", result.FileName);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Phase 4.5 (S14): export the editor's current draft (body = studio package, may be unsaved) through the
    /// same packer as GET export: library items embedded, sample included. Nothing is stored.
    /// </summary>
    [HttpPost("{templateId}/export")]
    [RequestSizeLimit(MaxUploadBytes)]
    public async Task<IActionResult> ExportDraft(
        string templateId,
        [FromBody] HprpStudioPackageDto body,
        [FromQuery] string? tenant,
        CancellationToken cancellationToken,
        [FromQuery] bool embed = true)
    {
        if (_portable is null)
            return Disabled();
        var draft = body.ToPackage();
        if (!string.Equals(draft.Manifest.Id, templateId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException($"manifest.id '{draft.Manifest.Id}' does not match '{templateId}'.");
        var result = await _portable.ExportDraftAsync(draft, body.Sample, tenant, embed, cancellationToken);
        WriteExportHeaders(result);
        return File(result.Bytes, "application/octet-stream", result.FileName);
    }

    private void WriteExportHeaders(HprpExportResult result)
    {
        Response.Headers["X-Hprp-Embedded"] = string.Join(",", result.Embedded);
        Response.Headers["X-Hprp-Missing"] = string.Join(",", result.Missing);
        Response.Headers["X-Hprp-Version"] = result.Version ?? "";
        Response.Headers["X-Hprp-Engine-Version"] = result.EngineVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers["X-Hprp-Layer"] = result.Layer;
        Response.Headers["X-Hprp-Tenant"] = result.TenantCode;
    }

    /// <summary>
    /// Import a .hprp (multipart field <c>file</c>). <c>dryRun=true</c> returns the plan (library items new / same /
    /// conflict, missing references, validation). Otherwise <c>options</c> (JSON <see cref="HprpImportRequest"/>)
    /// picks a resolution per conflicting item; unresolved conflicts return 409 with the plan.
    /// </summary>
    [HttpPost("import")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    [RequestSizeLimit(MaxUploadBytes)]
    public async Task<IActionResult> Import(
        IFormFile? file,
        [FromForm] string? options,
        [FromQuery] bool dryRun = false)
    {
        EnsureWritesEnabled();
        if (_portable is null)
            return Disabled();
        if (file is null || file.Length == 0)
            throw new PdfGenerationBadRequestException("Upload the .hprp as multipart field 'file'.");

        HprpImportRequest request;
        try
        {
            request = string.IsNullOrWhiteSpace(options)
                ? new HprpImportRequest()
                : JsonSerializer.Deserialize<HprpImportRequest>(options, HprpJson.Options) ?? new HprpImportRequest();
        }
        catch (JsonException ex)
        {
            throw new PdfGenerationBadRequestException("options is not valid JSON: " + ex.Message);
        }

        request.Resolutions = new Dictionary<string, string>(request.Resolutions ?? new(), StringComparer.OrdinalIgnoreCase);
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);
        buffer.Position = 0;
        var name = Path.GetFileName(file.FileName);
        var package = _portable.Read(buffer, name);
        if (dryRun)
            return Ok(_portable.Plan(package, request.TargetTemplateId));

        try
        {
            var result = _portable.Import(package, request, HprpStudioAuthorization.UserName(User), name);
            return Ok(new
            {
                result.TemplateId,
                result.Variant,
                result.CreatedTemplate,
                result.StartsDisabled,
                result.Library,
                result.Warnings,
                revision = HprpRevisionDto.From(result.Revision),
            });
        }
        catch (HprpImportConflictException ex)
        {
            return Conflict(new { error = ex.Message, plan = ex.Plan });
        }
    }

    /// <summary>
    /// Global layer (or one global revision) → zip in the repo layout <c>assets/templates/reports/{id}/…</c> plus the
    /// DB library items it references that differ from the repo seeds. Tenant overrides → 400.
    /// </summary>
    [HttpGet("{templateId}/seed-export")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult SeedExport(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] long? revisionId,
        [FromQuery] bool includeLibrary = true)
    {
        if (_portable is null)
            return Disabled();
        try
        {
            var result = _portable.ExportTemplateSeed(templateId, variant, revisionId, includeLibrary);
            Response.Headers["X-Hprp-Seed-Files"] = result.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return File(result.Bytes, "application/zip", result.FileName);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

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
