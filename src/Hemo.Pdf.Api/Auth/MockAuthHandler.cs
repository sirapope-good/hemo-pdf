using System.Security.Claims;
using System.Text.Encodings.Web;
using Hemo.Pdf.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Auth;

public sealed class MockAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly HemoPdfOptions _hemoPdfOptions;

    public MockAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IHostEnvironment environment,
        IOptions<HemoPdfOptions> hemoPdfOptions)
        : base(options, logger, encoder)
    {
        _environment = environment;
        _hemoPdfOptions = hemoPdfOptions.Value;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!(_environment.IsDevelopment() && _hemoPdfOptions.UseMockServices))
        {
            return Task.FromResult(AuthenticateResult.Fail("Mock authentication is only available in Development."));
        }

        var authorization = Request.Headers.Authorization.ToString();
        var hasBearer = !string.IsNullOrWhiteSpace(authorization)
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        // Dev mock still requires a Bearer token (any value) — never allow missing Authorization.
        if (!hasBearer)
        {
            return Task.FromResult(AuthenticateResult.Fail("Missing or invalid Bearer token."));
        }

        var token = authorization["Bearer ".Length..].Trim();
        return Task.FromResult(AuthenticateResult.Success(CreateMockTicket(token)));
    }

    /// <summary>Mock role for the Studio admin policy (Development config lists it in StudioAdminRoles).</summary>
    public const string MockAdminRole = "SuperAdministrator";

    /// <summary>
    /// <c>Bearer dev</c> = mock-user with the admin role; <c>Bearer dev:alice</c> = admin named alice;
    /// <c>Bearer dev-viewer</c> = authenticated without the admin role (to exercise 403s).
    /// </summary>
    private AuthenticationTicket CreateMockTicket(string token)
    {
        var viewer = token.StartsWith("dev-viewer", StringComparison.OrdinalIgnoreCase);
        var name = viewer ? "mock-viewer" : "mock-user";
        var colon = token.IndexOf(':');
        if (colon > 0 && colon < token.Length - 1)
            name = token[(colon + 1)..].Trim();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, name),
            new(ClaimTypes.Name, name),
        };
        if (!viewer)
            claims.Add(new Claim(ClaimTypes.Role, MockAdminRole));

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        return new AuthenticationTicket(principal, Scheme.Name);
    }
}
