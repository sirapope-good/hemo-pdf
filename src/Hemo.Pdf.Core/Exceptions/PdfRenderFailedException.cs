namespace Hemo.Pdf.Core.Exceptions;

/// <summary>Which template the server was printing when it failed (no stack, safe to return to clients).</summary>
public sealed record PdfPrintTarget(string TemplateId, string Variant, string Tenant, long? Revision, string Source);

/// <summary>
/// A render/print failure tagged with the template that was being printed, so the API can answer with a
/// problem detail (templateId/variant/tenant/revision + correlation id) and log one structured line.
/// </summary>
public sealed class PdfRenderFailedException : Exception
{
    public PdfRenderFailedException(PdfPrintTarget target, string? elementId, Exception innerException)
        : base($"Printing {target.TemplateId}/{target.Variant} for tenant {target.Tenant} failed.", innerException)
    {
        Target = target;
        ElementId = elementId;
    }

    public PdfPrintTarget Target { get; }

    public string? ElementId { get; }
}
