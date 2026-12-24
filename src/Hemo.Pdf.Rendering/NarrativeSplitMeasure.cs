using System.Runtime.CompilerServices;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Rendering;

/// <summary>
/// Plugs the Sarabun advance-width estimator into Core's page-flowing narrative split
/// (<see cref="HprpNarrativeSplit"/>), so flow and the narrative composer measure alike.
/// </summary>
public static class NarrativeSplitMeasure
{
    public static void Register() => HprpNarrativeSplit.LineCounter ??= TextWidthEstimator.EstimateLines;

#pragma warning disable CA2255 // library module initializer is intended: Core cannot reference Rendering
    [ModuleInitializer]
    internal static void Init() => Register();
#pragma warning restore CA2255
}
