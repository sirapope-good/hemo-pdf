using System.Security.Claims;
using Hemo.Pdf.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace Hemo.Pdf.Api.Auth;

/// <summary>
/// HEM-1074 "system admin" gate for template writes and the edit log: a HemoAdmin platform admin
/// (identity from the <see cref="HemoAdminJwt.SchemeName"/> scheme with role PlatformAdmin or
/// SuperPlatformAdmin). Hemopro user roles never qualify. With the HemoAdmin scheme disabled nobody
/// qualifies, except the Development mock <c>Bearer dev</c> token, which simulates a HemoAdmin platform admin.
/// </summary>
public static class HprpStudioAuthorization
{
    public const string AdminPolicy = "HprpStudioAdmin";

    /// <summary>Studio/template reads: any Hemopro user, or a HemoAdmin token when that scheme is enabled.</summary>
    public const string ReadPolicy = "HprpStudioRead";

    public static readonly string[] RoleClaimTypes = [ClaimTypes.Role, "role", "roles"];

    private static readonly string[] UserClaimTypes =
    [
        ClaimTypes.Name, "name", "unique_name", "preferred_username", ClaimTypes.NameIdentifier, "nameid", "sub",
    ];

    public static bool IsStudioAdmin(ClaimsPrincipal? user) =>
        user?.Identities.Any(identity =>
            identity.IsAuthenticated
            && identity.AuthenticationType == HemoAdminJwt.SchemeName
            && identity.Claims.Any(c =>
                RoleClaimTypes.Contains(c.Type) && HemoAdminJwt.SystemAdminRoles.Contains(c.Value.Trim()))) == true;

    /// <summary>Who to record in the revision log (HemoAdmin username first when present).</summary>
    public static string UserName(ClaimsPrincipal? user)
    {
        if (user is null)
            return "unknown";

        var identities = user.Identities
            .Where(i => i.IsAuthenticated)
            .OrderByDescending(i => i.AuthenticationType == HemoAdminJwt.SchemeName);
        foreach (var identity in identities)
        {
            foreach (var type in UserClaimTypes)
            {
                var value = identity.FindFirst(type)?.Value;
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
        }

        return "unknown";
    }

    public static IServiceCollection AddHprpStudioAuthorization(this IServiceCollection services, HemoPdfOptions options)
    {
        var schemes = new List<string> { JwtBearerDefaults.AuthenticationScheme };
        if (options.HemoAdminJwt.Enabled)
            schemes.Add(HemoAdminJwt.SchemeName);

        services.AddAuthorization(auth =>
        {
            auth.AddPolicy(ReadPolicy, policy => policy
                .AddAuthenticationSchemes([.. schemes])
                .RequireAuthenticatedUser());
            auth.AddPolicy(AdminPolicy, policy => policy
                .AddAuthenticationSchemes([.. schemes])
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsStudioAdmin(context.User)));
        });
        return services;
    }
}
