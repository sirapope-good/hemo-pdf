using System.Text.Json;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Application.Hprp;

/// <summary>
/// Phase 4.5 save-guard: rules that <see cref="HprpValidator"/> cannot see plus a server-side dry-render of
/// designer layouts with the template's sample data, so a Save cannot store a layout that fails at print time.
/// </summary>
public sealed class HprpSaveGuard
{
    private readonly HprpStudioPreviewService _preview;
    private readonly HprpTablePresetStore _presets;

    public HprpSaveGuard(HprpStudioPreviewService preview, HprpTablePresetStore presets)
    {
        _preview = preview;
        _presets = presets;
    }

    public IReadOnlyList<HprpLayoutIssue> CheckRules(HprpPackage package) =>
        HprpLayoutModes.IsDesigner(package.Manifest)
            ? HprpLayoutRules.Check(package.Layout, id => _presets.TryGet(id))
            : [];

    /// <summary>Rules first; when they pass, dry-render designer layouts. Empty list = safe to save.</summary>
    public async Task<IReadOnlyList<HprpLayoutIssue>> CheckAsync(
        HprpStudioPackageDto body,
        string templateId,
        string? variant,
        CancellationToken cancellationToken)
    {
        var package = body.ToPackage();
        var issues = CheckRules(package);
        if (issues.Count > 0 || !HprpLayoutModes.IsDesigner(package.Manifest))
            return issues;

        var failure = await DryRenderAsync(body, templateId, variant, cancellationToken);
        return failure is null ? [] : [failure];
    }

    private async Task<HprpLayoutIssue?> DryRenderAsync(
        HprpStudioPackageDto body,
        string templateId,
        string? variant,
        CancellationToken cancellationToken)
    {
        try
        {
            await _preview.PreviewAsync(new HprpStudioPreviewRequest
            {
                TemplateId = templateId,
                Variant = variant,
                Package = body,
                Data = body.Sample is { ValueKind: JsonValueKind.Object } sample ? sample : default,
            }, cancellationToken);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PdfGenerationBadRequestException ex) when (ex.Message.StartsWith("No sample payload", StringComparison.Ordinal))
        {
            return null; // nothing to render with; structural validation already ran.
        }
        catch (Exception ex)
        {
            return FromException(ex);
        }
    }

    public static HprpLayoutIssue FromException(Exception ex)
    {
        var element = Find<HprpElementRenderException>(ex);
        var root = element?.InnerException ?? ex;
        while (root.InnerException is not null && root is not ArgumentException and not InvalidOperationException and not FormatException)
            root = root.InnerException;
        var reason = $"{root.GetType().Name}: {root.Message}";
        return new HprpLayoutIssue
        {
            Code = HprpLayoutIssueCodes.RenderFailed,
            ElementId = element?.ElementId,
            Message = element is null
                ? $"Test render with sample data failed: {reason}"
                : $"Element '{element.ElementId}' ({element.ElementType}) failed to render with sample data: {reason}",
            MessageTh = element is null
                ? $"ลองพิมพ์ด้วยข้อมูลตัวอย่างไม่ผ่าน — ยังไม่ได้บันทึก ({reason})"
                : $"ส่วน '{element.ElementId}' พิมพ์ไม่ได้เมื่อลองกับข้อมูลตัวอย่าง — ยังไม่ได้บันทึก ({reason})",
        };
    }

    private static T? Find<T>(Exception? ex) where T : Exception
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is T match)
                return match;
        return null;
    }
}
