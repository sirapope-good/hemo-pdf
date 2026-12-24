using System.Security.Claims;
using System.Text;
using Hemo.Pdf.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Hemo.Pdf.Api.Auth;

/// <summary>
/// Second JwtBearer scheme for HemoAdmin (control-plane) access tokens, issued by
/// HemoAdmin.Api <c>AdminTokenService</c>: HS256, iss = aud = <c>Authentication:Issuer</c>, claims
/// <c>ClaimTypes.Name</c> (username), <c>ClaimTypes.NameIdentifier</c> (admin user id),
/// <c>ClaimTypes.Role</c> (staff role) and <c>Permission</c>; no tenant claim.
/// Registered only when <see cref="HemoAdminJwtOptions.Enabled"/>.
/// </summary>
public static class HemoAdminJwt
{
    public const string SchemeName = "HemoAdmin";

    /// <summary>HemoAdmin staff roles that count as the HEM-1074 "system admin" (same pair as HemoAdmin's <c>backend-admin-platform</c> policy).</summary>
    public const string PlatformAdmin = "PlatformAdmin";

    public const string SuperPlatformAdmin = "SuperPlatformAdmin";

    public static readonly IReadOnlySet<string> SystemAdminRoles =
        new HashSet<string>([PlatformAdmin, SuperPlatformAdmin], StringComparer.Ordinal);

    public static TokenValidationParameters CreateParameters(HemoAdminJwtOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
            throw new InvalidOperationException("HemoPdf:HemoAdminJwt:Issuer and Key are required to enable the HemoAdmin scheme.");

        if (options.Key.Length < JwtTokenValidation.MinimumKeyLength)
        {
            throw new InvalidOperationException(
                $"HemoPdf:HemoAdminJwt:Key must be at least {JwtTokenValidation.MinimumKeyLength} characters.");
        }

        var audience = string.IsNullOrWhiteSpace(options.Audience) ? options.Issuer : options.Audience;
        return new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = options.Issuer.Trim(),
            ValidateAudience = true,
            ValidAudience = audience.Trim(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role,
            // The admin policy keys off this, so a Hemopro token can never pass as HemoAdmin.
            AuthenticationType = SchemeName,
        };
    }

    public static AuthenticationBuilder AddHemoAdminJwt(this AuthenticationBuilder builder, HemoAdminJwtOptions options)
    {
        if (!options.Enabled)
            return builder;

        var parameters = CreateParameters(options);
        return builder.AddJwtBearer(SchemeName, jwt =>
        {
            jwt.TokenValidationParameters = parameters;
            jwt.MapInboundClaims = false;
        });
    }

    /// <summary>True when the principal carries an identity authenticated by the HemoAdmin scheme.</summary>
    public static bool IsHemoAdminIdentity(ClaimsPrincipal? user) =>
        user?.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == SchemeName) == true;

    /// <summary>Unvalidated peek at <c>iss</c>, used only to route a token to the right handler.</summary>
    public static bool HasIssuer(string? token, HemoAdminJwtOptions options)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(token))
            return false;
        var handler = new JsonWebTokenHandler();
        if (!handler.CanReadToken(token))
            return false;
        try
        {
            return string.Equals(handler.ReadJsonWebToken(token).Issuer, options.Issuer.Trim(), StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
