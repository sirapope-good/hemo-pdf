using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Models;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application;

/// <summary>
/// Shared validate → resolve-data → re-validate steps for preview and generate.
/// </summary>
public sealed class ReportRequestPipeline
{
    private readonly ReportDataResolver _reportDataResolver;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly HemoPdfOptions _options;
    private readonly Hprp.Studio.HprpTemplateEnablementService? _enablement;

    public ReportRequestPipeline(
        ReportDataResolver reportDataResolver,
        ITenantContextAccessor tenantContext,
        IOptions<HemoPdfOptions> options,
        Hprp.Studio.HprpTemplateEnablementService? enablement = null)
    {
        _reportDataResolver = reportDataResolver;
        _tenantContext = tenantContext;
        _options = options.Value;
        _enablement = enablement;
    }

    /// <param name="enforceEnablement">
    /// false only for Studio preview, so admins can try a template on real data before enabling it.
    /// </param>
    public async Task<GeneratePdfRequest> PrepareAsync(
        GeneratePdfRequest request,
        CancellationToken cancellationToken,
        bool enforceEnablement = true)
    {
        GeneratePdfRequestValidator.Validate(
            request,
            _tenantContext,
            allowMissingData: _options.UseServerFetch);

        // Studio template × tenant matrix (template DB only): disabled = not offered to this tenant.
        if (enforceEnablement && _enablement is not null && !_enablement.IsEnabled(request.TenantCode, request.ReportTemplateId))
        {
            throw new PdfGenerationForbiddenException(
                $"Report template '{request.ReportTemplateId}' is disabled for this tenant.");
        }

        request = await _reportDataResolver.ResolveAsync(request, cancellationToken);

        GeneratePdfRequestValidator.Validate(
            request,
            _tenantContext,
            allowMissingData: false);

        return request;
    }
}
