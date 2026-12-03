namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>Append-only revision log; the head (highest revision) of each layer is what renders.</summary>
public interface IHprpTemplateRevisionStore
{
    /// <summary>Latest revision for the layer, or null when the layer was never written.</summary>
    HprpTemplateRevision? GetHead(HprpLayerKey key);

    HprpTemplateRevision? GetById(long id);

    IReadOnlyList<HprpTemplateRevision> List(HprpRevisionQuery query, bool includeContent = false);

    int Count(HprpRevisionQuery query);

    /// <summary>Appends the next revision number for the layer (atomic per layer).</summary>
    HprpTemplateRevision Append(HprpNewRevision revision);

    /// <summary>Current non-reset heads (all layers). Used for listings.</summary>
    IReadOnlyList<HprpTemplateRevision> ListActiveHeads();

    /// <summary>Head of every layer ever written, resets included, without content (overview / last edit).</summary>
    IReadOnlyList<HprpTemplateRevision> ListLayerHeads();
}
