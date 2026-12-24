using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceStack.Auth;
using ServiceStack.Configuration;
using ServiceStack.Testing;
using ServiceStack.Text;
using ServiceStack.Web;

namespace ServiceStack.WebHost.Endpoints.Tests.UseCases;

/// <summary>
/// Regression tests for GHSA-65rq-r5mm-rf75: a 5-part JWE minted with only the server's
/// (non-secret) RSA PublicKey must never authenticate. Legitimate signed tokens must still pass.
/// </summary>
[TestFixture]
public class JwtAuthProviderJweForgeryTests
{
    private ServiceStackHost appHost;
    private RSAParameters privateKey;
    private RSAParameters publicKey;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        appHost = new BasicAppHost().Init();
        privateKey = RsaUtils.CreatePrivateKeyParams(RsaKeyLengths.Bit2048);
        publicKey = privateKey.ToPublicRsaParameters();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => appHost.Dispose();

    private static async Task<IAuthSession> AuthenticateAsync(JwtAuthProviderReader provider, string bearerToken)
    {
        var req = new MockHttpRequest();
        req.Headers[HttpHeaders.Authorization] = "Bearer " + bearerToken;
        try
        {
            await provider.PreAuthenticateAsync(req, new MockHttpResponse(req));
        }
        catch
        {
            return null; // token rejected
        }
        return req.GetItem(Keywords.Session) as IAuthSession;
    }

    // Attacker only has the server's public key: forge an unsigned JWE carrying Admin claims.
    private string ForgeUnsignedJwe()
    {
        var payload = JwtAuthProvider.CreateJwtPayload(
            new AuthUserSession { UserAuthId = "999", UserName = "forged-admin", IsAuthenticated = true },
            issuer: "attacker", expireIn: TimeSpan.FromHours(1), roles: new[] { RoleNames.Admin });
#pragma warning disable CS0618 // intentionally exercising the obsolete unsigned-JWE path an attacker would use
        return JwtAuthProvider.CreateEncryptedJweToken(payload, publicKey);
#pragma warning restore CS0618
    }

    [Test]
    public async Task Forged_public_key_only_JWE_is_rejected_for_RS256_without_EncryptPayload()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, HashAlgorithm = "RS256", PrivateKey = privateKey,
        };
        var session = await AuthenticateAsync(provider, ForgeUnsignedJwe());
        Assert.That(session?.IsAuthenticated ?? false, Is.False);
    }

    [Test]
    public async Task Forged_public_key_only_JWE_is_rejected_for_RS256_with_EncryptPayload()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, HashAlgorithm = "RS256", PrivateKey = privateKey, EncryptPayload = true,
        };
        var session = await AuthenticateAsync(provider, ForgeUnsignedJwe());
        Assert.That(session?.IsAuthenticated ?? false, Is.False);
    }

    [Test]
    public async Task Forged_public_key_only_JWE_is_rejected_for_HS256_with_PrivateKey()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, AuthKey = AesUtils.CreateKey(), PrivateKey = privateKey, EncryptPayload = true,
        };
        var session = await AuthenticateAsync(provider, ForgeUnsignedJwe());
        Assert.That(session?.IsAuthenticated ?? false, Is.False);
    }

    [Test]
    public async Task Nested_alg_none_JWE_is_rejected()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, HashAlgorithm = "RS256", PrivateKey = privateKey, EncryptPayload = true,
        };
        var payload = JwtAuthProvider.CreateJwtPayload(
            new AuthUserSession { UserAuthId = "999", IsAuthenticated = true },
            issuer: "attacker", expireIn: TimeSpan.FromHours(1), roles: new[] { RoleNames.Admin });

        var unsignedInner = new JsonObject { { "typ", "JWT" }, { "alg", "none" } }.ToJson().ToUtf8Bytes().ToBase64UrlSafe()
            + "." + payload.ToJson().ToUtf8Bytes().ToBase64UrlSafe() + ".";
        var jwe = JwtAuthProvider.CreateEncryptedJweToken(unsignedInner, publicKey);

        var session = await AuthenticateAsync(provider, jwe);
        Assert.That(session?.IsAuthenticated ?? false, Is.False);
    }

    [Test]
    public async Task Legitimate_RS256_token_authenticates()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, HashAlgorithm = "RS256", PrivateKey = privateKey,
        };
        var token = provider.CreateJwtBearerToken(
            new AuthUserSession { UserAuthId = "42", UserName = "user", IsAuthenticated = true });

        var session = await AuthenticateAsync(provider, token);
        Assert.That(session?.IsAuthenticated ?? false, Is.True);
        Assert.That(session.UserAuthId, Is.EqualTo("42"));
    }

    [Test]
    public async Task Legitimate_RS256_EncryptPayload_token_authenticates()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, HashAlgorithm = "RS256", PrivateKey = privateKey, EncryptPayload = true,
        };
        var token = provider.CreateJwtBearerToken(
            new AuthUserSession { UserAuthId = "42", UserName = "user", IsAuthenticated = true });

        var session = await AuthenticateAsync(provider, token);
        Assert.That(session?.IsAuthenticated ?? false, Is.True);
        Assert.That(session.UserAuthId, Is.EqualTo("42"));
    }

    [Test]
    public async Task Legitimate_HS256_token_authenticates()
    {
        var provider = new JwtAuthProvider {
            RequireSecureConnection = false, AuthKey = AesUtils.CreateKey(),
        };
        var token = provider.CreateJwtBearerToken(
            new AuthUserSession { UserAuthId = "42", UserName = "user", IsAuthenticated = true });

        var session = await AuthenticateAsync(provider, token);
        Assert.That(session?.IsAuthenticated ?? false, Is.True);
        Assert.That(session.UserAuthId, Is.EqualTo("42"));
    }
}
