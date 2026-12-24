namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Compatibility window for <c>.hprp</c> packages.
/// Packages with <see cref="HprpManifest.EngineVersion"/> higher than
/// <see cref="CurrentVersion"/> are rejected; older versions stay readable.
/// </summary>
public static class HprpEngine
{
    /// <summary>
    /// 2 = portable packages (HEM-1074 Phase 4): <c>library/</c> embedded presets, <c>sample.json</c> and
    /// <c>libraryRef</c> on designer elements. Packages without those features still declare 1.
    /// </summary>
    public const int CurrentVersion = 2;

    /// <summary>Engine version stamped on exports that embed library items (older engines refuse them).</summary>
    public const int EmbeddedLibraryVersion = 2;

    /// <summary>Default for manifests without <c>engineVersion</c> (kept at 1 so ordinary packs stay readable by older engines).</summary>
    public const int DefaultManifestVersion = 1;
    public const int MinSupportedVersion = 1;
    public const string FileExtension = ".hprp";

    /// <summary>Packed ZIP packages at repo root (<c>packages/*.hprp</c>).</summary>
    public const long MaxPackageBytes = 2 * 1024 * 1024;
}
