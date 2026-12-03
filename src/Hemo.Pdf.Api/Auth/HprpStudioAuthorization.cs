using System.Security.Claims;
using Hemo.Pdf.Application;
using Microsoft.AspNetCore.Authorization;

namespace Hemo.Pdf.Api.Auth;

/// <summary>
/// "System admin" gate for template writes and the edit log. Roles come from
/// <c>HemoPdf:StudioAdminRoles</c>; an empty list denies everyone.
/// </summary>
public static class HprpStudioAuthorization
{
    public const string AdminPolicy = "HprpStudioAdmin";

    /// <summary>Hemopro writes <c>ClaimTypes.Role</c>; on the wire (MapInboundClaims=false) it arrives as <c>role</c>.</summary>
    public static readonly string[] RoleClaimTypes = [ClaimTypes.Role, "role", "roles"];

    private static readonly string[] UserClaimTypes =
    [
        ClaimTypes.Name, "name", "unique_name", "preferred_username", ClaimTypes.NameIdentifier, "nameid", "sub",
    ];

    public static bool IsStudioAdmin(ClaimsPrincipal? user, IReadOnlyCollection<string> adminRoles)
    {
        if (user?.Identity?.IsAuthenticated != true || adminRoles.Count == 0)
            return false;

        var allowed = new HashSet<string>(
            adminRoles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()),
            StringComparer.OrdinalIgnoreCase);
        return user.Claims.Any(c => RoleClaimTypes.Contains(c.Type) && allowed.Contains(c.Value.Trim()));
    }

    /// <summary>Who to record in the revision log.</summary>
    public static string UserName(ClaimsPrincipal? user)
    {
        if (user is null)
            return "unknown";
        foreach (var type in UserClaimTypes)
        {
            var value = user.FindFirst(type)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return "unknown";
    }

    public static IServiceCollection AddHprpStudioAuthorization(this IServiceCollection services, HemoPdfOptions options)
    {
        var roles = (options.StudioAdminRoles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
        services.AddAuthorization(auth =>
        {
            auth.AddPolicy(AdminPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsStudioAdmin(context.User, roles)));
        });
        return services;
    }
}
