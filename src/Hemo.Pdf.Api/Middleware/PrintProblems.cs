using System.Diagnostics;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace Hemo.Pdf.Api.Middleware;

/// <summary>
/// Phase 4.5 (M4): unexpected errors answer with a problem detail that names what was being printed
/// (templateId/variant/tenant/revision) and a correlation id; the same fields go to one structured log line.
/// No stack trace or exception message is returned to the client.
/// </summary>
public static class PrintProblems
{
    public const string CorrelationHeader = "X-Correlation-Id";

    public static async Task WriteAsync(HttpContext context, Exception? exception)
    {
        var correlationId = Activity.Current?.TraceId.ToString() is { Length: > 0 } trace && trace != default(ActivityTraceId).ToString()
            ? trace
            : context.TraceIdentifier;
        var preview = context.Request.Path.StartsWithSegments("/api/report");
        var problem = new ProblemDetails
        {
            Type = "https://hemo-pdf/problems/print-failed",
            Title = preview ? "แสดงตัวอย่างรายงานไม่สำเร็จ" : "พิมพ์รายงานไม่สำเร็จ",
            Status = StatusCodes.Status500InternalServerError,
            Detail = preview
                ? "An unexpected error occurred while building the report preview."
                : "An unexpected error occurred while generating the PDF.",
            Instance = context.Request.Path,
        };
        problem.Extensions["code"] = "print-failed";
        problem.Extensions["correlationId"] = correlationId;

        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Hemo.Pdf.Print");
        if (exception is PdfRenderFailedException failed)
        {
            var t = failed.Target;
            problem.Extensions["templateId"] = t.TemplateId;
            problem.Extensions["variant"] = t.Variant;
            problem.Extensions["tenant"] = t.Tenant;
            problem.Extensions["revision"] = t.Revision;
            problem.Extensions["source"] = t.Source;
            if (failed.ElementId is not null)
                problem.Extensions["elementId"] = failed.ElementId;
            logger.LogError(
                failed.InnerException ?? failed,
                "Print failed templateId={TemplateId} variant={Variant} tenant={Tenant} revision={Revision} source={Source} elementId={ElementId} correlationId={CorrelationId} path={Path}",
                t.TemplateId, t.Variant, t.Tenant, t.Revision, t.Source, failed.ElementId, correlationId, context.Request.Path.Value);
        }
        else
        {
            logger.LogError(
                exception,
                "Request failed correlationId={CorrelationId} path={Path}",
                correlationId, context.Request.Path.Value);
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.Headers[CorrelationHeader] = correlationId;
        await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }
}
