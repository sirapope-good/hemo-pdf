using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

/// <summary>
/// HEM-1074 report assignment: which designer template each tenant prints for clinical-03, assigned in HPRP Studio
/// (no HemoAdmin change or deploy). Resolution at print time: assignment → HemoAdmin pdfLayoutVariant → profile
/// baseline. Plus "save as new template" (clone a designer template under a new key, keeping role/data contract).
/// Reads use the Studio read policy; writes are Studio admin + <c>HemoPdf:EnableHprpStudioWrite</c>. Needs the
/// template DB (501 otherwise).
/// </summary>
[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp")]
public sealed class HprpReportAssignmentController : ControllerBase
{
    private readonly HprpTemplateOptions _options;
    private readonly HprpReportAssignmentService? _assignments;

    public HprpReportAssignmentController(
        IOptions<HprpTemplateOptions> options,
        HprpReportAssignmentService? assignments = null)
    {
        _options = options.Value;
        _assignments = assignments;
    }

    /// <summary>Active assignments for every tenant, each with what prints (and why a broken one falls back).</summary>
    [HttpGet("report-assignments")]
    public IActionResult List()
    {
        if (_assignments is null)
            return Disabled();
        return Ok(_assignments.List());
    }

    /// <summary>Templates a tenant's report can be assigned to (built-in designer seeds, Studio-created, tenant-only).</summary>
    [HttpGet("report-assignments/{reportId}/templates")]
    public IActionResult Templates(string reportId, [FromQuery] string? tenant = null)
    {
        if (_assignments is null)
            return Disabled();
        return Ok(_assignments.Assignable(reportId, tenant));
    }

    /// <summary>
    /// What prints for (tenant, report). <paramref name="layoutProfile"/> / <paramref name="pdfLayoutVariant"/> are the
    /// tenant's HemoAdmin values used for the fallback when there is no usable assignment (hemo-pdf does not store them).
    /// </summary>
    [HttpGet("report-assignments/{tenantCode}/{reportId}")]
    public IActionResult Get(
        string tenantCode,
        string reportId,
        [FromQuery] string? layoutProfile = null,
        [FromQuery] string? pdfLayoutVariant = null)
    {
        if (_assignments is null)
            return Disabled();
        return Ok(_assignments.Effective(tenantCode, reportId, layoutProfile, pdfLayoutVariant));
    }

    [HttpPut("report-assignments/{tenantCode}/{reportId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult Assign(string tenantCode, string reportId, [FromBody] HprpAssignReportRequest body)
    {
        EnsureWritesEnabled();
        if (_assignments is null)
            return Disabled();
        return Ok(_assignments.Assign(tenantCode, reportId, body, HprpStudioAuthorization.UserName(User)));
    }

    [HttpDelete("report-assignments/{tenantCode}/{reportId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult Clear(string tenantCode, string reportId, [FromQuery] string? note = null)
    {
        EnsureWritesEnabled();
        if (_assignments is null)
            return Disabled();
        try
        {
            return Ok(_assignments.Clear(tenantCode, reportId, HprpStudioAuthorization.UserName(User), note));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpGet("report-assignments/log")]
    public IActionResult Log([FromQuery] string? tenant = null, [FromQuery] string? reportId = null, [FromQuery] int take = 100)
    {
        if (_assignments is null)
            return Disabled();
        return Ok(_assignments.Log(tenant, reportId, take));
    }

    /// <summary>
    /// "Save as new template": copy a clinical-03 designer template (stored source, or the editor's content in
    /// <c>package</c>) to a new key. The copy keeps layoutKind / layoutProfile / dataAdapter and gets the
    /// designer-variant role, so it prints through the same engine and can be assigned right away (<c>assignToTenant</c>).
    /// </summary>
    [HttpPost("templates/{reportId}/save-as-new")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult SaveAsNew(string reportId, [FromBody] HprpSaveAsNewTemplateRequest body)
    {
        EnsureWritesEnabled();
        if (_assignments is null)
            return Disabled();
        try
        {
            return Ok(_assignments.SaveAsNew(reportId, body, HprpStudioAuthorization.UserName(User)));
        }
        catch (HprpTemplateConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (HprpLayoutRulesException ex)
        {
            var problem = new ProblemDetails
            {
                Type = "https://hemo-pdf/problems/layout-invalid",
                Title = "แม่แบบนี้ยังพิมพ์ไม่ได้ จึงยังไม่บันทึก",
                Status = StatusCodes.Status422UnprocessableEntity,
                Detail = string.Join(" ", ex.Issues.Select(i => i.MessageTh)),
            };
            problem.Extensions["code"] = "layout-invalid";
            problem.Extensions["errors"] = ex.Issues;
            return new ObjectResult(problem)
            {
                StatusCode = StatusCodes.Status422UnprocessableEntity,
                ContentTypes = { "application/problem+json" },
            };
        }
    }

    private ObjectResult Disabled() =>
        StatusCode(StatusCodes.Status501NotImplemented, new { error = "Report assignment needs the template DB (HemoPdf:TemplateDb:Provider)." });

    private void EnsureWritesEnabled()
    {
        if (!_options.EnableHprpStudioWrite)
            throw new PdfGenerationForbiddenException(
                "HPRP Studio writes are disabled. Set HemoPdf:EnableHprpStudioWrite=true.");
    }
}
