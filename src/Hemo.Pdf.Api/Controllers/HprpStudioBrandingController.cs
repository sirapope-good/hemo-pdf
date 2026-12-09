using System.Text.RegularExpressions;
using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Branding;
using Hemo.Pdf.Branding.Models;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// HEM-1074 Phase 8: tenant report styling (section / column header fill) edited in Report Studio for any
/// tenant (<c>?tenant=</c>), instead of HemoAdmin. Same store and validation as <c>api/branding/style</c>;
/// reads use the Studio read policy, writes are Studio admin + <c>EnableHprpStudioWrite</c>.
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp/branding")]
public sealed class HprpStudioBrandingController : ControllerBase
{
    private static readonly Regex SafeTenant = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    private readonly IBrandingStore _store;
    private readonly HprpTemplateOptions _options;

    public HprpStudioBrandingController(IBrandingStore store, IOptions<HprpTemplateOptions> options)
    {
        _store = store;
        _options = options.Value;
    }

    [HttpGet]
    public async Task<ActionResult<HprpStudioBrandingDto>> Get([FromQuery] string? tenant, CancellationToken cancellationToken)
    {
        var code = RequireTenant(tenant);
        var profile = await _store.GetByTenantCodeAsync(code, cancellationToken);
        return Ok(ToDto(profile, code));
    }

    [HttpPut("style")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<ActionResult<HprpStudioBrandingDto>> PutStyle(
        [FromQuery] string? tenant,
        [FromBody] BrandingStyleUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (!_options.EnableHprpStudioWrite)
        {
            throw new PdfGenerationForbiddenException(
                "HPRP Studio writes are disabled. Set HemoPdf:EnableHprpStudioWrite=true (Development).");
        }

        var code = RequireTenant(tenant);
        var existing = await _store.GetByTenantCodeAsync(code, cancellationToken);
        if (!OwnProfile(existing, code))
        {
            // No {tenant}.json yet: start from default.json's header/footer but under this tenant's own name.
            existing = new CustomerBrandingProfile
            {
                TenantCode = code,
                CustomerId = code,
                DisplayName = code,
                Header = existing.Header,
                Footer = existing.Footer,
                Style = existing.Style,
                HeaderSectionOverride = existing.HeaderSectionOverride,
            };
        }

        var updated = BrandingStyleUpdates.Apply(existing, request, code, out var error);
        if (updated is null)
            return BadRequest(new { message = error });

        await _store.SaveAsync(updated, cancellationToken);
        return Ok(ToDto(updated, code));
    }

    private static HprpStudioBrandingDto ToDto(CustomerBrandingProfile profile, string code)
    {
        var dto = BrandingController.MapDto(profile, code);
        return new HprpStudioBrandingDto
        {
            TenantCode = code,
            DisplayName = OwnProfile(profile, code) ? dto.DisplayName : code,
            OwnProfile = OwnProfile(profile, code),
            Style = dto.Style,
        };
    }

    /// <summary>False when the store fell back to <c>default.json</c> for this tenant.</summary>
    private static bool OwnProfile(CustomerBrandingProfile profile, string code) =>
        TenantCodeNormalizer.EqualsNormalized(profile.TenantCode, code);

    private static string RequireTenant(string? tenant)
    {
        var code = TenantCodeNormalizer.Normalize(tenant);
        if (code.Length == 0 || code == "default" || !SafeTenant.IsMatch(code))
            throw new PdfGenerationBadRequestException("tenant is required (e.g. ?tenant=hosp-a; not 'default').");
        return code;
    }
}

public sealed class HprpStudioBrandingDto
{
    public string TenantCode { get; init; } = "";
    public string DisplayName { get; init; } = "";

    /// <summary>False = the tenant has no branding file yet (default.json applies); saving creates one.</summary>
    public bool OwnProfile { get; init; }

    public BrandingStyleDto Style { get; init; } = new();
}