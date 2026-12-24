namespace Hemo.Pdf.Application;

public sealed class HemoPdfOptions
{
    public const string SectionName = "HemoPdf";

    public bool UseMockServices { get; set; } = true;

    /// <summary>
    /// When true, Hemo-PDF fetches report-data from Web.Api (JWT delegation) and ignores client Data/Signatures.
    /// </summary>
    public bool UseServerFetch { get; set; }

    public string BrandingRootPath { get; set; } = "assets/branding";

    /// <summary>Root of unpacked HPRP templates (<c>reports/{id}/</c> and <c>reports/{id}/variants/</c>).</summary>
    public string TemplatesRootPath { get; set; } = "assets/templates";

    /// <summary>
    /// Packed <c>.hprp</c> files (<c>{id}.hprp</c> / <c>{id}.{variant}.hprp</c>). Scanned first; an unpacked
    /// folder with the same id/variant overrides the packed copy.
    /// </summary>
    public string PackagesRootPath { get; set; } = "packages";

    /// <summary>
    /// When true, HPRP Studio Save writes the unpacked template folder under <see cref="TemplatesRootPath"/>
    /// and regenerates the packed copy under packages/. Defaults on in Development.
    /// </summary>
    public bool EnableHprpStudioWrite { get; set; }

    /// <summary>
    /// Server-side template store (<c>HemoPdf:TemplateDb</c>). Provider <c>None</c> keeps the file-only
    /// behaviour (Studio Save writes assets/templates); <c>Postgres</c> / <c>Sqlite</c> store edits as revisions.
    /// </summary>
    public Hprp.Store.HprpTemplateDbOptions TemplateDb { get; set; } = new();

    /// <summary>
    /// Second JWT scheme for HemoAdmin (control-plane) access tokens. A HemoAdmin platform admin is the
    /// "system admin" who may write templates and read the edit log. Empty Issuer/Key = scheme disabled
    /// (nobody can write outside Development mock auth).
    /// </summary>
    public HemoAdminJwtOptions HemoAdminJwt { get; set; } = new();

    public JwtOptions Jwt { get; set; } = new();

    public WebApiOptions WebApi { get; set; } = new();

    /// <summary>
    /// HEM-1074 Phase 7: HemoAdmin.Api (control plane, master DB). Studio reads the authoritative
    /// tenant list from it with the caller's own HemoAdmin token. Empty BaseUrl = off.
    /// </summary>
    public HemoAdminApiOptions HemoAdmin { get; set; } = new();

    public string[] CorsOrigins { get; set; } = [];
}

public sealed class JwtOptions
{
    /// <summary>Must match Web.Api Authentication:Issuer. Audience defaults to Issuer when blank.</summary>
    public string Issuer { get; set; } = "";

    /// <summary>Must match Web.Api Authentication:Key (symmetric HS256).</summary>
    public string Key { get; set; } = "";

    /// <summary>Optional. When empty, ValidAudience = Issuer (Hemopro token shape).</summary>
    public string Audience { get; set; } = "";

    /// <summary>Legacy OIDC authority — unused for Hemopro symmetric JWT validation.</summary>
    public string Authority { get; set; } = "";
}

public sealed class HemoAdminJwtOptions
{
    /// <summary>Must match HemoAdmin.Api <c>Authentication:Issuer</c> (e.g. <c>hemo-admin-local</c>).</summary>
    public string Issuer { get; set; } = "";

    /// <summary>Optional. When empty, ValidAudience = Issuer (HemoAdmin issues aud = iss).</summary>
    public string Audience { get; set; } = "";

    /// <summary>Must match HemoAdmin.Api <c>Authentication:Key</c> (symmetric HS256). Supply via env/secret, never commit.</summary>
    public string Key { get; set; } = "";

    public bool Enabled => !string.IsNullOrWhiteSpace(Issuer) && !string.IsNullOrWhiteSpace(Key);
}

public sealed class HemoAdminApiOptions
{
    /// <summary>Base URL of HemoAdmin.Api (e.g. http://localhost:8600). Empty = master tenant list off.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Tenant list path relative to <see cref="BaseUrl"/> (HemoAdmin <c>GET api/tenants</c>).</summary>
    public string TenantsPath { get; set; } = "api/tenants";

    public int TimeoutSeconds { get; set; } = 5;

    /// <summary>Per-caller cache of the master list (0 = no cache).</summary>
    public int CacheSeconds { get; set; } = 60;

    public bool Enabled => !string.IsNullOrWhiteSpace(BaseUrl);
}

public sealed class WebApiOptions
{
    /// <summary>Base URL of Hemopro Web.Api (e.g. http://localhost:8200).</summary>
    public string BaseUrl { get; set; } = "http://localhost:8200";
}
