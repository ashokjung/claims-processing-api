using System.Security.Claims;
using Claims.Application.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Claims.API.Security;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>OIDC issuer. Signing keys come from its discovery document and rotate automatically.</summary>
    public string? Authority { get; set; }

    public string Audience { get; set; } = "claims-api";

    public string RoleClaim { get; set; } = "roles";

    /// <summary>Token claim that lists the branch codes the user works for.</summary>
    public string BranchClaim { get; set; } = "branches";

    /// <summary>Base64 HMAC key for locally minted tokens. Accepted only in the Development environment.</summary>
    public string? DevelopmentSigningKey { get; set; }

    /// <summary>Accepts every request without a token. Accepted only in the Development environment.</summary>
    public bool Disabled { get; set; }
}

public static class Policies
{
    public const string ReadClaims = nameof(ReadClaims);
    public const string ViewPersonalData = nameof(ViewPersonalData);
    public const string ManageIntake = nameof(ManageIntake);
    public const string StartInvestigation = nameof(StartInvestigation);
    public const string CompleteInvestigation = nameof(CompleteInvestigation);
    public const string Decide = nameof(Decide);
    public const string Settle = nameof(Settle);
}

public static class AuthenticationSetup
{
    public const string DevelopmentIssuer = "claims-dev";

    public static IServiceCollection AddClaimsSecurity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));
        EnsureConfigured(options, environment);
        services.AddHttpContextAccessor();
        services.AddScoped<IActorProvider, HttpActorProvider>();

        if (options.Disabled)
        {
            services.AddAuthentication(NoAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, NoAuthenticationHandler>(NoAuthenticationHandler.SchemeName, null);
        }
        else
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt => ConfigureJwt(jwt, options));
        }

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.ReadClaims, p => p.RequireRole(Roles.Admin, Roles.Processor, Roles.Investigator, Roles.Approver, Roles.Auditor))
            .AddPolicy(Policies.ViewPersonalData, p => p.RequireRole(Roles.Admin, Roles.Processor))
            .AddPolicy(Policies.ManageIntake, p => p.RequireRole(Roles.Admin, Roles.Processor))
            .AddPolicy(Policies.StartInvestigation, p => p.RequireRole(Roles.Admin, Roles.Investigator))
            .AddPolicy(Policies.CompleteInvestigation, p => p.RequireRole(Roles.Investigator))
            .AddPolicy(Policies.Decide, p => p.RequireRole(Roles.Approver))
            .AddPolicy(Policies.Settle, p => p.RequireRole(Roles.Admin, Roles.Processor));
        return services;
    }

    /// <summary>Fails at startup, not on the first request, when there is no safe way to validate tokens.</summary>
    private static void EnsureConfigured(AuthOptions options, IHostEnvironment environment)
    {
        if (options.Disabled)
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Auth:Disabled is accepted only in the Development environment.");
            }

            return;
        }

        var developmentKeyAllowed = environment.IsDevelopment() && !string.IsNullOrEmpty(options.DevelopmentSigningKey);
        if (string.IsNullOrEmpty(options.Authority) && !developmentKeyAllowed)
        {
            throw new InvalidOperationException("Auth:Authority is required. A development signing key is accepted only in the Development environment.");
        }
    }

    private static void ConfigureJwt(JwtBearerOptions jwt, AuthOptions options)
    {
        // Keep the token's own claim names instead of the legacy SOAP-style URIs.
        jwt.MapInboundClaims = false;
        jwt.TokenValidationParameters.NameClaimType = "sub";
        jwt.TokenValidationParameters.RoleClaimType = options.RoleClaim;
        jwt.TokenValidationParameters.ValidAudience = options.Audience;
        jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);

        if (!string.IsNullOrEmpty(options.Authority))
        {
            jwt.Authority = options.Authority;
            jwt.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.EcdsaSha256];
            return;
        }

        jwt.TokenValidationParameters.ValidIssuer = DevelopmentIssuer;
        jwt.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
        jwt.TokenValidationParameters.IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(options.DevelopmentSigningKey!));
    }
}

/// <summary>Builds the application's <see cref="Actor"/> from the validated token.</summary>
public sealed class HttpActorProvider(IHttpContextAccessor accessor, Microsoft.Extensions.Options.IOptions<AuthOptions> options) : IActorProvider
{
    public Actor Current
    {
        get
        {
            var user = accessor.HttpContext?.User;
            var id = user?.FindFirstValue("sub");
            if (string.IsNullOrEmpty(id))
            {
                throw new InvalidOperationException("There is no authenticated user with a 'sub' claim.");
            }

            return new Actor(
                id,
                user!.FindAll(options.Value.RoleClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal),
                user!.FindAll(options.Value.BranchClaim).Select(c => c.Value.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal));
        }
    }
}
