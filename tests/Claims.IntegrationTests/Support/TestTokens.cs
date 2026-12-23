using System.Security.Cryptography;
using Claims.API.Security;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Claims.IntegrationTests.Support;

/// <summary>Mints real signed tokens, so the tests exercise the production JWT validation path.</summary>
public static class TestTokens
{
    /// <summary>Random for each run. No key is stored in the repository.</summary>
    public static string SigningKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static string Create(
        string user,
        string? role,
        string? branch,
        string audience = "claims-api",
        string issuer = AuthenticationSetup.DevelopmentIssuer,
        string? signingKey = null,
        TimeSpan? lifetime = null)
    {
        var claims = new Dictionary<string, object> { ["sub"] = user };
        if (role is not null)
        {
            claims["roles"] = new[] { role };
        }

        if (branch is not null)
        {
            claims["branches"] = new[] { branch };
        }

        var expires = DateTime.UtcNow + (lifetime ?? TimeSpan.FromMinutes(10));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = expires.AddHours(-1),
            IssuedAt = expires.AddHours(-1),
            Expires = expires,
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(signingKey ?? SigningKey)), SecurityAlgorithms.HmacSha256),
        });
    }
}
