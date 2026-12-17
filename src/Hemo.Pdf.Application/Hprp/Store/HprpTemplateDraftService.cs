using System.Text.Json;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>
/// HEM-1074 draft / publish for Studio templates. A draft is stored per layer outside the revision log, so it never
/// prints; preview renders the editor content (draft) directly. Publish appends a normal revision (what prints) via
/// <see cref="HprpTemplateEditService.Save"/>, so revisions, revert and reset keep working unchanged. Existing
/// revisions are therefore all "published"; a direct Save still publishes immediately (backward compatible).
/// </summary>
public sealed class HprpTemplateDraftService
{
    private readonly IHprpTemplateDraftStore _drafts;
    private readonly HprpTemplateEditService _edits;

    public HprpTemplateDraftService(IHprpTemplateDraftStore drafts, HprpTemplateEditService edits)
    {
        _drafts = drafts;
        _edits = edits;
    }

    public HprpTemplateDraft SaveDraft(HprpLayerKey key, HprpPackage package, JsonElement? sample, string user, string? note)
    {
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new PdfGenerationBadRequestException("Invalid .hprp package: " + string.Join(" ", validation.Errors));
        if (!string.Equals(
                ClinicalReportCatalog.ResolveEngineTemplateId(package.Manifest.Id ?? ""),
                key.TemplateId,
                StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("manifest.id must match the templateId.");

        return _drafts.Append(key, HprpDraftActions.Draft, HprpPackageJson.Serialize(package, sample), User(user), note);
    }

    /// <summary>The pending (unpublished) draft of the layer, or null.</summary>
    public HprpTemplateDraft? GetPending(HprpLayerKey key)
    {
        var latest = _drafts.GetLatest(key);
        return latest is { IsPending: true } ? latest : null;
    }

    public IReadOnlyList<HprpTemplateDraft> ListPending() => _drafts.ListPending();

    public HprpTemplateDraft Discard(HprpLayerKey key, string user, string? note)
    {
        if (GetPending(key) is null)
            throw new KeyNotFoundException($"Layer {key} has no draft.");
        return _drafts.Append(key, HprpDraftActions.Discard, null, User(user), note);
    }

    /// <summary>Package and sample of the pending draft (for the save-guard before publishing).</summary>
    public (HprpTemplateDraft Draft, HprpStudioPackageDto Body) ReadPending(HprpLayerKey key)
    {
        var draft = GetPending(key) ?? throw new KeyNotFoundException($"Layer {key} has no draft to publish.");
        var package = HprpPackageJson.Deserialize(draft.Content!, $"draft:{key}#{draft.Id}");
        var body = HprpStudioPackageDto.FromPackage(package);
        body.Sample = HprpPackageJson.ReadSample(draft.Content);
        return (draft, body);
    }

    /// <summary>
    /// Publishes the pending draft as a new revision (it prints from now on) and closes the draft. The revision insert
    /// and the draft's publish marker are written in ONE database transaction (see <see cref="HprpNewRevision.CloseDraft"/>):
    /// a failure leaves neither a stray revision nor an orphan pending draft, and a retried / concurrent publish of the
    /// same draft is rejected instead of appending a duplicate revision.
    /// </summary>
    public HprpTemplateRevision Publish(HprpLayerKey key, string user, string? note)
    {
        var (draft, body) = ReadPending(key);
        return _edits.Save(
            key,
            body.ToPackage(),
            user,
            string.IsNullOrWhiteSpace(note) ? (draft.Note ?? "publish draft") : note,
            body.Sample,
            new HprpDraftClose { ExpectedDraftId = draft.Id, CreatedBy = User(user) });
    }

    private static string User(string? user)
    {
        var value = string.IsNullOrWhiteSpace(user) ? "unknown" : user.Trim();
        return value.Length > 256 ? value[..256] : value;
    }
}
