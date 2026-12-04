using System.Text.RegularExpressions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Application;

/// <summary>Phase 4.5 (M4): tag unexpected print failures with the template that was being printed.</summary>
public static partial class PdfPrintFailures
{
    public static async Task<T> GuardAsync<T>(GeneratePdfRequest request, IHprpTemplateStore? templates, Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (IsUnexpected(ex))
        {
            throw new PdfRenderFailedException(Describe(request, templates), FindElement(ex), ex);
        }
    }

    public static bool IsUnexpected(Exception ex) =>
        ex is not OperationCanceledException
            and not PdfGenerationForbiddenException
            and not PdfGenerationBadRequestException
            and not PdfRenderFailedException;

    public static PdfPrintTarget Describe(GeneratePdfRequest request, IHprpTemplateStore? templates)
    {
        var tenant = request.TenantCode ?? "";
        var templateId = request.ReportTemplateId ?? "";
        string? variant = null;
        HprpPackage? package = null;
        try
        {
            if (ClinicalReportCatalog.IsHemodialysisRecord(templateId)
                && Enum.TryParse(HemosheetLayoutProfileReader.ReadLayoutProfile(request.Data), ignoreCase: true, out HemosheetLayoutProfile profile))
            {
                variant = HemosheetVariantResolver.Resolve(
                    templates,
                    tenant,
                    ClinicalReportCatalog.ResolveEngineTemplateId(templateId),
                    profile,
                    HemosheetLayoutProfileReader.ReadPdfLayoutVariant(request.Data));
            }

            package = templates?.TryGetCached(tenant, ClinicalReportCatalog.ResolveEngineTemplateId(templateId), variant);
        }
        catch (Exception)
        {
            // Describing the failure must never hide the original error.
        }

        return Describe(templateId, tenant, package?.Manifest.Variant ?? variant, package?.SourcePath);
    }

    /// <summary>Source paths look like <c>db:{id}/{variant}/tenant:{code}#r{n}</c> (DB) or a file path.</summary>
    public static PdfPrintTarget Describe(string templateId, string tenant, string? variant, string? sourcePath)
    {
        long? revision = null;
        var source = string.IsNullOrEmpty(sourcePath) ? "unknown" : "file";
        if (!string.IsNullOrEmpty(sourcePath) && sourcePath.StartsWith("db:", StringComparison.Ordinal))
        {
            var match = DbSource().Match(sourcePath);
            if (match.Success)
            {
                source = match.Groups["scope"].Value;
                variant ??= match.Groups["variant"].Value;
                if (match.Groups["rev"].Success && long.TryParse(match.Groups["rev"].Value, out var rev))
                    revision = rev;
            }
            else
            {
                source = "db";
            }
        }

        return new PdfPrintTarget(
            templateId,
            string.IsNullOrWhiteSpace(variant) ? HprpTemplatePaths.DefaultVariant : variant,
            tenant,
            revision,
            source);
    }

    private static string? FindElement(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is HprpElementRenderException element)
                return element.ElementId;
        }

        return null;
    }

    [GeneratedRegex(@"^db:[^/]+/(?<variant>[^/]+)/(?<scope>[^#]+)(#r(?<rev>\d+))?$")]
    private static partial Regex DbSource();
}
