using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Claims.IntegrationTests.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Claims.IntegrationTests;

/// <summary>Runs the production token path (OIDC discovery and published signing keys) against a fake identity provider.</summary>
[Collection(IntegrationTestGroup.Name)]
public sealed class OidcTests(InfrastructureFixture infrastructure) : IDisposable
{
    private const string Issuer = "https://login.example/realms/bank";
    private readonly RSA _rsa = RSA.Create(2048);

    [Fact]
    public async Task Tokens_signed_by_the_identity_provider_are_accepted_and_others_are_not()
    {
        await using var api = new ClaimsApiFactory(
            infrastructure,
            configureServices: s => s.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.BackchannelHttpHandler = new FakeIdentityProvider(_rsa)),
            settings: new() { ["Auth:Authority"] = Issuer });

        Assert.Equal(HttpStatusCode.OK, await SearchAsync(api, Sign(_rsa)));

        using var attacker = RSA.Create(2048);
        Assert.Equal(HttpStatusCode.Unauthorized, await SearchAsync(api, Sign(attacker)));

        // The development key must not work once an authority is configured.
        Assert.Equal(HttpStatusCode.Unauthorized, await SearchAsync(api, TestTokens.Create("u", "AUDITOR", "LDN01")));
    }

    public void Dispose() => _rsa.Dispose();

    private static async Task<HttpStatusCode> SearchAsync(ClaimsApiFactory api, string token)
    {
        using var response = await new ApiClient(api.CreateClient(), token).Http.GetAsync(new Uri("/api/v1/claims", UriKind.Relative));
        return response.StatusCode;
    }

    private static string Sign(RSA key) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = "claims-api",
        Expires = DateTime.UtcNow.AddMinutes(5),
        Claims = new Dictionary<string, object> { ["sub"] = "auditor-1", ["roles"] = "AUDITOR" },
        SigningCredentials = new SigningCredentials(new RsaSecurityKey(key) { KeyId = "k1", CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } }, SecurityAlgorithms.RsaSha256),
    });

    private sealed class FakeIdentityProvider(RSA rsa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = rsa.ExportParameters(false);
            object body = request.RequestUri!.AbsolutePath.EndsWith("openid-configuration", StringComparison.Ordinal)
                ? new { issuer = Issuer, jwks_uri = $"{Issuer}/keys" }
                : new { keys = new[] { new { kty = "RSA", use = "sig", kid = "k1", alg = "RS256", n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }
}
