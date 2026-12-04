using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Phase 5.1: tenant opt-in to a designer variant (reportSettings.pdfLayoutVariant).</summary>
public class HemosheetVariantResolverTests
{
    private const string Id = "clinical-03-hemodialysis-record";

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("  ", true, null)]
    [InlineData("default", true, null)]
    [InlineData("DEFAULT", true, null)]
    [InlineData("default-designer", true, "default-designer")]
    [InlineData(" ThaiUr-Designer ", true, "thaiur-designer")]
    [InlineData("rama-designer", true, "rama-designer")]
    [InlineData("thaiur", false, null)]
    [InlineData("rama", false, null)]
    [InlineData("../evil", false, null)]
    [InlineData("default-designer2", false, null)]
    public void TryNormalize_AllowsBaselineAndDesignerVariantsOnly(string? raw, bool ok, string? expected)
    {
        Assert.Equal(ok, HemosheetVariantResolver.TryNormalize(raw, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("default")]
    public void Resolve_Baseline_KeepsProfileVariant(string? requested)
    {
        var store = new FakeStore("default-designer", "thaiur-designer");
        Assert.Equal("default", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Default, requested));
        Assert.Equal("thaiur", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.ThaiUr, requested));
        Assert.Equal("rama", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Rama, requested));
    }

    [Fact]
    public void Resolve_MatchingInstalledDesignerVariant_IsUsed()
    {
        var store = new FakeStore("default-designer", "thaiur-designer");
        Assert.Equal("default-designer", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Default, "default-designer"));
        Assert.Equal("thaiur-designer", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.ThaiUr, "THAIUR-DESIGNER"));
    }

    [Fact]
    public void Resolve_ProfileMismatch_FallsBackToBaseline()
    {
        var store = new FakeStore("default-designer", "thaiur-designer");
        Assert.Equal("thaiur", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.ThaiUr, "default-designer"));
        Assert.Equal("default", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Default, "thaiur-designer"));
    }

    [Fact]
    public void Resolve_MissingOrNonDesignerPackage_FallsBackToBaseline()
    {
        Assert.Equal("rama", HemosheetVariantResolver.Resolve(new FakeStore(), "t", Id, HemosheetLayoutProfile.Rama, "rama-designer"));
        Assert.Equal("rama", HemosheetVariantResolver.Resolve(null, "t", Id, HemosheetLayoutProfile.Rama, "rama-designer"));
        var notDesigner = new FakeStore(designerLayoutMode: false, "rama-designer");
        Assert.Equal("rama", HemosheetVariantResolver.Resolve(notDesigner, "t", Id, HemosheetLayoutProfile.Rama, "rama-designer"));
    }

    [Fact]
    public void Resolve_UnknownValue_FallsBackToBaseline()
    {
        var store = new FakeStore("default-designer");
        Assert.Equal("default", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Default, "bogus"));
    }

    [Fact]
    public void ProfileOf_MapsDesignerVariants()
    {
        Assert.Equal(HemosheetLayoutProfile.Default, HemosheetVariantResolver.ProfileOf("default-designer"));
        Assert.Equal(HemosheetLayoutProfile.ThaiUr, HemosheetVariantResolver.ProfileOf("thaiur-designer"));
        Assert.Equal(HemosheetLayoutProfile.Rama, HemosheetVariantResolver.ProfileOf("rama-designer"));
        Assert.Null(HemosheetVariantResolver.ProfileOf("thaiur"));
        Assert.Null(HemosheetVariantResolver.ProfileOf(null));
    }

    [Fact]
    public void DesignerManifestRole_IsSupportedByValidator()
    {
        Assert.Contains(HprpManifestUi.RoleHemosheetDesignerVariant, HprpManifestUi.Roles);
        Assert.Contains(HprpManifestUi.RoleHemosheetLayoutProfile, HprpManifestUi.Roles);
    }

    private sealed class FakeStore : IHprpTemplateStore
    {
        private readonly HashSet<string> _variants;
        private readonly bool _designer;

        public FakeStore(params string[] variants)
            : this(true, variants) { }

        public FakeStore(bool designerLayoutMode, params string[] variants)
        {
            _designer = designerLayoutMode;
            _variants = new HashSet<string>(variants, StringComparer.OrdinalIgnoreCase);
        }

        public Task<HprpPackage?> GetAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default) =>
            Task.FromResult<HprpPackage?>(null);

        public Task SaveTenantOverrideAsync(string tenantCode, string templateId, Stream zipStream, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteTenantOverrideAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public IReadOnlyList<HprpManifest> ListDefaultManifests() => [];

        public bool HasTenantOverride(string tenantCode, string templateId) => false;

        public HprpPackage? TryGetCached(string tenantCode, string templateId, string? variant = null)
        {
            if (variant is null || !_variants.Contains(variant))
                return null;
            return new HprpPackage
            {
                Manifest = new HprpManifest
                {
                    Id = templateId,
                    Variant = variant,
                    LayoutMode = _designer ? HprpLayoutModes.Designer : null,
                },
                Layout = new HprpLayout(),
            };
        }
    }
}
