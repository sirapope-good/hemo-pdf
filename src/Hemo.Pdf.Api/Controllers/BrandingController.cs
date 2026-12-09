using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Branding;
using Hemo.Pdf.Branding.Models;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Hemo.Pdf.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/branding")]
public sealed class BrandingController : ControllerBase
{
    private readonly IBrandingStore _store;
    private readonly ITenantContextAccessor _tenant;

    public BrandingController(IBrandingStore store, ITenantContextAccessor tenant)
    {
        _store = store;
        _tenant = tenant;
    }

    [HttpGet]
    public async Task<ActionResult<BrandingProfileDto>> Get(CancellationToken cancellationToken)
    {
        var tenantCode = RequireTenantCode();
        var profile = await _store.GetByTenantCodeAsync(tenantCode, cancellationToken);
        return Ok(MapDto(profile, tenantCode));
    }

    /// <summary>
    /// HEM-1074: Studio admin only (same <see cref="HprpStudioAuthorization.AdminPolicy"/> as
    /// <c>PUT api/hprp/branding/style</c>); the tenant is the request's tenant (<c>X-Tenant-Code</c>).
    /// </summary>
    [HttpPut("style")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<ActionResult<BrandingProfileDto>> PutStyle(
        [FromBody] BrandingStyleUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var tenantCode = RequireTenantCode();
        var existing = await _store.GetByTenantCodeAsync(tenantCode, cancellationToken);

        var updated = BrandingStyleUpdates.Apply(existing, request, tenantCode, out var error);
        if (updated is null)
            return BadRequest(new { message = error });

        await _store.SaveAsync(updated, cancellationToken);
        return Ok(MapDto(updated, tenantCode));
    }

    private string RequireTenantCode()
    {
        if (string.IsNullOrWhiteSpace(_tenant.TenantCode))
            throw new InvalidOperationException("Tenant code is required.");
        return _tenant.TenantCode.Trim();
    }

    internal static BrandingProfileDto MapDto(CustomerBrandingProfile profile, string tenantCode) =>
        new()
        {
            TenantCode = string.IsNullOrWhiteSpace(profile.TenantCode) ? tenantCode : profile.TenantCode,
            CustomerId = profile.CustomerId,
            DisplayName = profile.DisplayName,
            Style = new BrandingStyleDto
            {
                PrimaryFontFamily = profile.Style?.PrimaryFontFamily ?? "Sarabun",
                AccentColor = profile.Style?.AccentColor,
                SectionHeaderBackground = profile.Style?.SectionHeaderBackground,
            },
        };
}

/// <summary>Shared style merge for <c>PUT api/branding/style</c> and the Studio <c>PUT api/hprp/branding/style</c>.</summary>
internal static class BrandingStyleUpdates
{
    /// <summary>
    /// Returns the profile to save (null + <paramref name="error"/> when a color is invalid). <c>null</c> request
    /// fields keep the existing value; an empty string clears the override (layout defaults apply).
    /// </summary>
    public static CustomerBrandingProfile? Apply(
        CustomerBrandingProfile existing,
        BrandingStyleUpdateRequest request,
        string tenantCode,
        out string? error)
    {
        error = null;
        var sectionHeader = ReportSectionHeaderChrome.Normalize(request.SectionHeaderBackground);
        if (request.SectionHeaderBackground is not null
            && request.SectionHeaderBackground.Trim().Length > 0
            && sectionHeader is null)
        {
            error = "sectionHeaderBackground must be a hex color like #C0C0FF.";
            return null;
        }

        var accent = ReportSectionHeaderChrome.Normalize(request.AccentColor);
        if (request.AccentColor is not null
            && request.AccentColor.Trim().Length > 0
            && accent is null)
        {
            error = "accentColor must be a hex color like #1A5276.";
            return null;
        }

        return new CustomerBrandingProfile
        {
            TenantCode = tenantCode,
            CustomerId = string.IsNullOrWhiteSpace(existing.CustomerId) ? tenantCode : existing.CustomerId,
            DisplayName = string.IsNullOrWhiteSpace(existing.DisplayName) ? tenantCode : existing.DisplayName,
            Header = existing.Header,
            Footer = existing.Footer,
            HeaderSectionOverride = existing.HeaderSectionOverride,
            Style = new BrandingStyle
            {
                PrimaryFontFamily = string.IsNullOrWhiteSpace(request.PrimaryFontFamily)
                    ? existing.Style?.PrimaryFontFamily ?? "Sarabun"
                    : request.PrimaryFontFamily.Trim(),
                AccentColor = request.AccentColor is null
                    ? existing.Style?.AccentColor
                    : accent,
                SectionHeaderBackground = request.SectionHeaderBackground is null
                    ? existing.Style?.SectionHeaderBackground
                    : sectionHeader,
            },
        };
    }
}

public sealed class BrandingProfileDto
{
    public string TenantCode { get; init; } = "";
    public string CustomerId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public BrandingStyleDto Style { get; init; } = new();
}

public sealed class BrandingStyleDto
{
    public string PrimaryFontFamily { get; init; } = "Sarabun";
    public string? AccentColor { get; init; }
    public string? SectionHeaderBackground { get; init; }
}

public sealed class BrandingStyleUpdateRequest
{
    public string? PrimaryFontFamily { get; init; }
    public string? AccentColor { get; init; }

    /// <summary>Pass empty string to clear the override (layout defaults apply).</summary>
    public string? SectionHeaderBackground { get; init; }
}
