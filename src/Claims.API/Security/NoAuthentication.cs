using System.Security.Claims;
using System.Text.Encodings.Web;
using Claims.API.Contracts.V1;
using Claims.Application.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Claims.API.Security;

/// <summary>
/// Used when Auth:Disabled is true, which only the Development environment accepts. Every request is signed in with
/// all roles and no token. The X-Dev-User header picks the user id, because segregation of duties needs different people.
/// </summary>
public sealed class NoAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> schemeOptions, ILoggerFactory logger, UrlEncoder encoder, IOptions<AuthOptions> auth)
    : AuthenticationHandler<AuthenticationSchemeOptions>(schemeOptions, logger, encoder)
{
    public const string SchemeName = "NoAuthentication";
    public const string UserHeader = "X-Dev-User";
    public const string DefaultUser = "dev-user";

    private static readonly string[] AllRoles = [Roles.Admin, Roles.Processor, Roles.Investigator, Roles.Approver, Roles.Auditor];

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[UserHeader].ToString().Trim();
        if (user.Length == 0)
        {
            user = DefaultUser;
        }

        if (user.Length > Rules.UserIdLength)
        {
            return Task.FromResult(AuthenticateResult.Fail($"{UserHeader} is too long."));
        }

        var roleClaim = auth.Value.RoleClaim;
        var claims = AllRoles.Select(role => new Claim(roleClaim, role)).Prepend(new Claim("sub", user));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName, "sub", roleClaim));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
