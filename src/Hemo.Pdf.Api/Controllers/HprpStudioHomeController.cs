using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// Studio home (Phase 3): who am I, template overview, blank/duplicate, template × tenant enablement matrix and
/// tenant registry. Reads use <see cref="HprpStudioAuthorization.ReadPolicy"/>; writes are system admin only.
/// Everything except <c>me</c> needs the template DB (501 otherwise).
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp")]
public sealed class HprpStudioHomeController : ControllerBase
{
    private readonly HprpTemplateOptions _options;
    private readonly HprpStudioTemplateService? _templates;
    private readonly HprpTemplateEnablementService? _enablement;
    private readonly HprpTenantDirectory? _tenants;
    private readonly LayeredHprpTemplateStore? _layers;
    private readonly HprpPackService _pack;

    public HprpStudioHomeController(
        IOptions<HprpTemplateOptions> options,
        HprpPackService pack,
        HprpStudioTemplateService? templates = null,
        HprpTemplateEnablementService? enablement = null,
        HprpTenantDirectory? tenants = null,
        LayeredHprpTemplateStore? layers = null)
    {
        _options = options.Value;
        _pack = pack;
        _templates = templates;
        _enablement = enablement;
        _tenants = tenants;
        _layers = layers;
    }

    /// <summary>Current Studio user and what the UI may offer (admin actions are still enforced server-side).</summary>
    [HttpGet("me")]
    public IActionResult Me() => Ok(new
    {
        user = HprpStudioAuthorization.UserName(User),
        isAdmin = HprpStudioAuthorization.IsStudioAdmin(User),
        writeEnabled = _options.EnableHprpStudioWrite,
        templateDb = _layers is not null,
        tenant = HttpContext.Items.TryGetValue(TenantContextAccessor.HttpContextItemKey, out var value) ? value as string : null,
    });

    /// <summary>All templates (default, variants, Studio-created) with layer, last revision and tenant overrides.</summary>
    [HttpGet("overview")]
    public IActionResult Overview()
    {
        if (_templates is null)
            return Disabled();
        return Ok(_templates.Overview());
    }

    [HttpGet("templates/data-sources")]
    public IActionResult DataSources()
    {
        if (_templates is null)
            return Disabled();
        return Ok(_templates.DataSources());
    }

    /// <summary>Field tree for a template: adapter schema file when it exists, else derived from its sample data.</summary>
    [HttpGet("packages/{templateId}/schema")]
    public IActionResult Schema(string templateId, [FromQuery] string? variant)
    {
        var sample = HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, templateId, variant)
            ?? _layers?.TryGetSample(RequestTenant(), templateId, variant);
        if (sample is null)
            return NotFound();
        return Ok(HprpStudioTemplateService.DeriveSchema(
            templateId,
            sample.Value,
            HprpFieldDescriptions.Load(_pack.TemplatesRoot)));
    }

    [HttpPost("templates/blank")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult CreateBlank([FromBody] HprpBlankTemplateRequest body)
    {
        EnsureWritesEnabled();
        if (_templates is null)
            return Disabled();
        try
        {
            var result = _templates.CreateBlank(body, HprpStudioAuthorization.UserName(User));
            return Ok(ToDto(result));
        }
        catch (HprpTemplateConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    [HttpPost("templates/{templateId}/duplicate")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult Duplicate(string templateId, [FromBody] HprpDuplicateTemplateRequest body)
    {
        EnsureWritesEnabled();
        if (_templates is null)
            return Disabled();
        try
        {
            var result = _templates.Duplicate(templateId, body, HprpStudioAuthorization.UserName(User));
            return Ok(ToDto(result));
        }
        catch (HprpTemplateConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    /// <summary>Template × tenant matrix. Column "default" applies to every tenant without its own value.</summary>
    [HttpGet("enablement")]
    public IActionResult Matrix()
    {
        if (_templates is null || _enablement is null || _tenants is null)
            return Disabled();

        var tenants = _tenants.List();
        var rows = _templates.Overview()
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.FirstOrDefault(r => r.Kind != "variant") ?? g.First();
                var defaultDecision = _enablement.Evaluate(null, first.Id);
                return new
                {
                    id = first.Id,
                    displayName = first.DisplayName,
                    kind = first.Kind,
                    variants = g.Count(r => r.Kind == "variant"),
                    @default = Cell(defaultDecision),
                    tenants = tenants.ToDictionary(
                        t => t.TenantCode,
                        t => Cell(_enablement.Evaluate(t.TenantCode, first.Id))),
                };
            })
            .ToList();
        return Ok(new { tenants, templates = rows });
    }

    /// <param name="tenant">Tenant code, or empty / "default" for the all-tenants default.</param>
    [HttpPut("enablement/{templateId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult SetEnablement(string templateId, [FromQuery] string? tenant, [FromBody] HprpEnablementRequest body)
    {
        EnsureWritesEnabled();
        if (_enablement is null || _templates is null)
            return Disabled();
        if (!_templates.Exists(templateId) && !string.Equals(templateId, ReportDataFetchRegistry.MedicinePreparationRound, StringComparison.OrdinalIgnoreCase))
            return NotFound(new { error = $"Template '{templateId}' not found." });

        var code = string.IsNullOrWhiteSpace(tenant) || string.Equals(tenant.Trim(), "default", StringComparison.OrdinalIgnoreCase)
            ? null
            : tenant;
        var entry = _enablement.Set(templateId, code, body.Enabled, HprpStudioAuthorization.UserName(User), body.Note);
        return Ok(EntryDto(entry));
    }

    [HttpGet("enablement/log")]
    public IActionResult EnablementLog([FromQuery] string? templateId, [FromQuery] string? tenant, [FromQuery] int take = 100)
    {
        if (_enablement is null)
            return Disabled();
        return Ok(_enablement.Log(templateId, tenant, take).Select(EntryDto));
    }

    [HttpGet("tenants")]
    public IActionResult Tenants()
    {
        if (_tenants is null)
            return Disabled();
        return Ok(_tenants.List());
    }

    [HttpPost("tenants")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult AddTenant([FromBody] HprpTenantRequest body)
    {
        EnsureWritesEnabled();
        if (_tenants is null)
            return Disabled();
        var entry = _tenants.Add(body.TenantCode, body.DisplayName, HprpStudioAuthorization.UserName(User));
        return Ok(entry);
    }

    [HttpDelete("tenants/{tenantCode}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult RemoveTenant(string tenantCode)
    {
        EnsureWritesEnabled();
        if (_tenants is null)
            return Disabled();
        var entry = _tenants.Remove(tenantCode, HprpStudioAuthorization.UserName(User));
        return entry is null ? NotFound(new { error = "Tenant is not in the manual registry." }) : Ok(entry);
    }

    private static object Cell(HprpEnablementDecision decision) => new
    {
        enabled = decision.Enabled,
        source = decision.Source,
        updatedBy = decision.Entry?.CreatedBy,
        updatedAt = decision.Entry?.CreatedAt,
    };

    private static object EntryDto(HprpEnablementEntry e) => new
    {
        e.Id,
        e.TemplateId,
        tenantCode = e.TenantCode.Length == 0 ? null : e.TenantCode,
        scope = e.TenantCode.Length == 0 ? "default" : "tenant",
        e.Enabled,
        e.Note,
        e.CreatedBy,
        e.CreatedAt,
    };

    private static object ToDto(HprpTemplateCreateResult result) => new
    {
        templateId = result.TemplateId,
        dataSource = result.DataSource,
        enabledByDefault = result.EnabledByDefault,
        warnings = result.Warnings,
        revision = HprpRevisionDto.From(result.Revision),
    };

    private string? RequestTenant() =>
        HttpContext.Items.TryGetValue(TenantContextAccessor.HttpContextItemKey, out var value) ? value as string : null;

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

public sealed class HprpEnablementRequest
{
    public bool Enabled { get; set; }

    public string? Note { get; set; }
}

public sealed class HprpTenantRequest
{
    public string TenantCode { get; set; } = "";

    public string? DisplayName { get; set; }
}
