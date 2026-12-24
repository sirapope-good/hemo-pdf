using System.Security.Claims;
using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Unit tests (no server) for the Phase 2b system-admin rule and HemoAdmin scheme config.</summary>
public class HprpStudioAuthorizationTests
{
    private static ClaimsPrincipal Principal(string? authenticationType, string roleClaimType, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, "someone") };
        claims.AddRange(roles.Select(r => new Claim(roleClaimType, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    [Theory]
    [InlineData("PlatformAdmin", true)]
    [InlineData("SuperPlatformAdmin", true)]
    [InlineData("SupportStaff", false)]
    [InlineData("ReadOnly", false)]
    [InlineData("platformadmin", false)]
    public void HemoAdminIdentity_NeedsPlatformAdminRole(string role, bool expected)
    {
        Assert.Equal(expected, HprpStudioAuthorization.IsStudioAdmin(Principal(HemoAdminJwt.SchemeName, ClaimTypes.Role, role)));
    }

    [Theory]
    [InlineData("AuthenticationTypes.Federation")] // what JwtBearer gives Hemopro tokens
    [InlineData("Bearer")]
    [InlineData(null)] // unauthenticated
    public void NonHemoAdminIdentity_IsNeverAdmin_EvenWithPlatformAdminRole(string? authenticationType)
    {
        Assert.False(HprpStudioAuthorization.IsStudioAdmin(
            Principal(authenticationType, ClaimTypes.Role, "PlatformAdmin", "SuperPlatformAdmin", "SuperAdministrator")));
    }

    [Fact]
    public void ShortRoleClaimType_IsAccepted()
    {
        Assert.True(HprpStudioAuthorization.IsStudioAdmin(Principal(HemoAdminJwt.SchemeName, "role", "PlatformAdmin")));
    }

    [Fact]
    public void UserName_PrefersHemoAdminIdentity()
    {
        var principal = new ClaimsPrincipal();
        principal.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Name, "mock-user")], "Bearer"));
        principal.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Name, "platform.alice")], HemoAdminJwt.SchemeName));
        Assert.Equal("platform.alice", HprpStudioAuthorization.UserName(principal));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("hemo-admin-local", "")]
    [InlineData("", "some-long-enough-key-123")]
    public void SchemeDisabled_WhenIssuerOrKeyMissing(string issuer, string key)
    {
        var options = new HemoAdminJwtOptions { Issuer = issuer, Key = key };
        Assert.False(options.Enabled);
        Assert.Throws<InvalidOperationException>(() => HemoAdminJwt.CreateParameters(options));
        Assert.False(HemoAdminJwt.HasIssuer(TestTokens.HemoAdmin("x", "PlatformAdmin"), options));
    }

    [Fact]
    public void ShortKey_FailsFast()
    {
        Assert.Throws<InvalidOperationException>(() =>
            HemoAdminJwt.CreateParameters(new HemoAdminJwtOptions { Issuer = "hemo-admin-local", Key = "short" }));
    }

    [Fact]
    public void Parameters_BindIssuerAudienceAndAuthenticationType()
    {
        var p = HemoAdminJwt.CreateParameters(new HemoAdminJwtOptions { Issuer = "hemo-admin-local", Key = "0123456789abcdef0123456789abcdef" });
        Assert.Equal("hemo-admin-local", p.ValidIssuer);
        Assert.Equal("hemo-admin-local", p.ValidAudience);
        Assert.Equal(HemoAdminJwt.SchemeName, p.AuthenticationType);
        Assert.True(p.ValidateLifetime);
    }

    [Fact]
    public void HasIssuer_RoutesOnlyMatchingJwts()
    {
        var options = new HemoAdminJwtOptions
        {
            Issuer = TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminIssuer,
            Key = TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminKey,
        };
        Assert.True(HemoAdminJwt.HasIssuer(TestTokens.HemoAdmin("x", "PlatformAdmin"), options));
        Assert.False(HemoAdminJwt.HasIssuer(TestTokens.HemoPro("t", "Nurse"), options));
        Assert.False(HemoAdminJwt.HasIssuer("dev", options));
        Assert.False(HemoAdminJwt.HasIssuer("dev:alice", options));
    }
}
