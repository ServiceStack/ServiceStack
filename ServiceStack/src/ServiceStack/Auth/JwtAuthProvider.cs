using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ServiceStack.Configuration;
using ServiceStack.Host;
using ServiceStack.Text;
using ServiceStack.Web;
using ServiceStack.Logging;

namespace ServiceStack.Auth;

/// <summary>
/// Used to Issue and process JWT Tokens and registers ConvertSessionToToken Service to convert Sessions to JWT Tokens
/// </summary>
public class JwtAuthProvider : JwtAuthProviderReader, IAuthResponseFilter
{
    /// <summary>
    /// Whether to populate the Bearer Token in the AuthenticateResponse
    /// </summary>
    public bool SetBearerTokenOnAuthenticateResponse { get; set; }

    // Max Cookie size ss-tok={Base64 JWT} < 4096
    public static int MaxProfileUrlSize { get; set; } = 2800; 

    public JwtAuthProvider() : this(null) {}

    public JwtAuthProvider(IAppSettings appSettings) : base(appSettings)
    {
    }

    public override void Init(IAppSettings appSettings = null)
    {
        this.SetBearerTokenOnAuthenticateResponse = appSettings == null 
                                                    || appSettings.Get("jwt.SetBearerTokenOnAuthenticateResponse", true);

        ServiceRoutes = new Dictionary<Type, string[]>
        {
            { typeof(ConvertSessionToTokenService), ["/session-to-token"] },
            { typeof(GetAccessTokenService), ["/access-token"] },
        };

        base.Init(appSettings);
    }

    public async Task ExecuteAsync(AuthFilterContext authContext)
    {
        var session = authContext.Session;
        var authService = authContext.AuthService;

        var shouldIgnore = authContext.Request.Dto is IMeta meta && meta.Meta?.TryGetValue(Keywords.Ignore, out var ignore) == true && ignore == "jwt";
        var shouldReturnTokens = authContext.DidAuthenticate && !shouldIgnore;
        if (shouldReturnTokens && SetBearerTokenOnAuthenticateResponse && authContext.AuthResponse.BearerToken == null && session.IsAuthenticated)
        {
            if (authService.Request.AllowConnection(RequireSecureConnection))
            {
                IEnumerable<string> roles = null, perms = null;
                var userRepo = HostContext.AppHost.GetAuthRepositoryAsync(authService.Request);
                await using (userRepo as IAsyncDisposable)
                {
                    if (userRepo is IManageRolesAsync manageRoles)
                    {
                        var tuple = await manageRoles.GetRolesAndPermissionsAsync(session.UserAuthId).ConfigAwait();
                        roles = tuple.Item1;
                        perms = tuple.Item2;
                    }
                }

                authContext.AuthResponse.BearerToken = CreateJwtBearerToken(authContext.AuthService.Request, session, roles, perms);
                authContext.AuthResponse.RefreshToken = EnableRefreshToken()
                    ? CreateJwtRefreshToken(authService.Request, session.UserAuthId, ExpireRefreshTokensIn)
                    : null;
                authContext.AuthResponse.RefreshTokenExpiry = authContext.AuthResponse.RefreshToken != null
                    ? DateTime.UtcNow.Add(ExpireRefreshTokensIn)
                    : null;
            }
        }
    }

    public async Task ResultFilterAsync(AuthResultContext authContext, CancellationToken token=default)
    {
        var shouldIgnore = authContext.Request.Dto is IMeta meta && meta.Meta?.TryGetValue(Keywords.Ignore, out var ignore) == true && ignore == "jwt";
        if (shouldIgnore) return;
        
        if (UseTokenCookie && authContext.Result.Cookies.All(x => x.Name != Keywords.TokenCookie))
        {
            IEnumerable<string> roles = null, perms = null;
            var userRepo = HostContext.AppHost.GetAuthRepositoryAsync(authContext.Request);
            await using (userRepo as IAsyncDisposable)
            {
                if (userRepo is IManageRolesAsync manageRoles)
                {
                    var tuple = await manageRoles.GetRolesAndPermissionsAsync(authContext.Session.UserAuthId, token).ConfigAwait();
                    roles = tuple.Item1;
                    perms = tuple.Item2;
                }
            }

            var accessToken = CreateJwtBearerToken(authContext.Request, authContext.Session, roles, perms);
            await authContext.Request.RemoveSessionAsync(authContext.Session.Id, token);
            authContext.Result.AddCookie(authContext.Request,
                new Cookie(Keywords.TokenCookie, accessToken, Cookies.RootPath) {
                    HttpOnly = true,
                    Secure = authContext.Request.IsSecureConnection,
                    Expires = DateTime.UtcNow.Add(ExpireTokensIn),
                });
        }
        if (UseTokenCookie && authContext.Result.Cookies.All(x => x.Name != Keywords.RefreshTokenCookie)
                           && EnableRefreshToken())
        {
            var refreshToken = CreateJwtRefreshToken(authContext.Request, authContext.Session.UserAuthId, ExpireRefreshTokensIn);
            authContext.Result.AddCookie(authContext.Request,
                new Cookie(Keywords.RefreshTokenCookie, refreshToken, Cookies.RootPath) {
                    HttpOnly = true,
                    Secure = authContext.Request.IsSecureConnection,
                    Expires = DateTime.UtcNow.Add(ExpireRefreshTokensIn),
                });
        }

        JwtUtils.NotifyJwtCookiesUsed(authContext.Result);
    }

    public Func<byte[], byte[]> GetHashAlgorithm() => GetHashAlgorithm(null);

    public Func<byte[], byte[]> GetHashAlgorithm(IRequest req)
    {
        Func<byte[], byte[]> hashAlgorithm = null;

        if (HmacAlgorithms.TryGetValue(HashAlgorithm, out var hmac))
        {
            var authKey = GetAuthKey(req);
            if (authKey == null)
                throw new NotSupportedException("AuthKey required to use: " + HashAlgorithm);

            hashAlgorithm = data => hmac(authKey, data);
        }

        if (RsaSignAlgorithms.TryGetValue(HashAlgorithm, out var rsa))
        {
            var privateKey = GetPrivateKey(req);
            if (privateKey == null)
                throw new NotSupportedException("PrivateKey required to use: " + HashAlgorithm);

            hashAlgorithm = data => rsa(privateKey.Value, data);
        }

        if (hashAlgorithm == null)
            throw new NotSupportedException("Invalid algorithm: " + HashAlgorithm);

        return hashAlgorithm;
    }

    public string CreateJwtBearerToken(IAuthSession session, IEnumerable<string> roles = null, IEnumerable<string> perms = null) =>
        CreateJwtBearerToken(null, session, roles, perms);

    public string CreateJwtBearerToken(IRequest req, IAuthSession session, IEnumerable<string> roles = null, IEnumerable<string> perms = null)
    {
        var jwtPayload = CreateJwtPayload(session, Issuer, ExpireTokensIn, Audiences, roles, perms);

        var jti = ResolveJwtId != null
            ? ResolveJwtId(req)
            : NextJwtId();
        if (jti != null)
            jwtPayload[nameof(jti)] = jti;

        CreatePayloadFilter?.Invoke(jwtPayload, session);

        var jwtHeader = CreateJwtHeader(HashAlgorithm, GetKeyId(req));
        CreateHeaderFilter?.Invoke(jwtHeader, session);

        var hashAlgorithm = GetHashAlgorithm(req);
        var bearerToken = CreateJwt(jwtHeader, jwtPayload, hashAlgorithm);

        if (EncryptPayload)
        {
            var publicKey = GetPublicKey(req);
            if (publicKey == null)
                throw new NotSupportedException("PublicKey is required to EncryptPayload");

            // Wrap the signed JWS as a Nested JWT (cty="JWT") so the inner issuer signature
            // can be cryptographically verified after the JWE is decrypted (GHSA-65rq-r5mm-rf75)
            return CreateEncryptedJweToken(bearerToken, publicKey.Value);
        }

        return bearerToken;
    }

    public string CreateJwtRefreshToken(string userId, TimeSpan expireRefreshTokenIn) => CreateJwtRefreshToken(null, userId, expireRefreshTokenIn);
    public string CreateJwtRefreshToken(IRequest req, string userId, TimeSpan expireRefreshTokenIn)
    {
        var jwtHeader = new JsonObject
        {
            {"typ", "JWTR"}, //RefreshToken
            {"alg", HashAlgorithm}
        };

        var keyId = GetKeyId(req);
        if (keyId != null)
            jwtHeader["kid"] = keyId;

        var now = DateTime.UtcNow;
        var jwtPayload = new JsonObject
        {
            {"sub", userId},
            {"iat", ResolveUnixTime(now).ToString()},
            {"exp", ResolveUnixTime(now.Add(expireRefreshTokenIn)).ToString()},
        };

        jwtPayload.SetAudience(Audiences);

        var jti = ResolveJwtId != null
            ? ResolveRefreshJwtId(req)
            : NextRefreshJwtId();
        if (jti != null)
            jwtPayload[nameof(jti)] = jti;

        var hashAlgorithm = GetHashAlgorithm(req);
        var refreshToken = CreateJwt(jwtHeader, jwtPayload, hashAlgorithm);
        return refreshToken;
    }

    protected virtual bool EnableRefreshToken()
    {
        var userSessionSource = AuthenticateService.GetUserSessionSourceAsync();
        if (userSessionSource != null)
            return true;

        var authRepo = HostContext.AppHost?.TryResolve<IAuthRepository>();
        if (authRepo == null)
            return false;

        using (authRepo as IDisposable)
        {
            return authRepo is IUserAuthRepository;
        }
    }

    /// <summary>
    /// Create an Encrypted JWE Token that wraps an already signed JWT as a Nested JWT (<c>cty</c>="JWT").
    /// The inner <paramref name="jwt"/> MUST be a signed JWS so its issuer can be cryptographically
    /// verified after the JWE is decrypted. Uses RSA-OAEP Key Encryption and AES/128/CBC HMAC SHA256
    /// Content Encryption.
    /// </summary>
    public static string CreateEncryptedJweToken(string jwt, RSAParameters publicKey) =>
        CreateEncryptedJweToken(jwt.ToUtf8Bytes(), publicKey, cty: "JWT");

    /// <summary>
    /// Obsolete: encrypts an unsigned JSON payload with no inner issuer signature.
    /// Tokens created this way are rejected by patched <see cref="JwtAuthProviderReader"/> instances
    /// (GHSA-65rq-r5mm-rf75) because possessing the public key is not proof of issuer identity.
    /// Sign a JWT first (e.g. with <see cref="CreateJwt"/>) and use the <c>string</c> overload.
    /// </summary>
    [Obsolete("Produces an unsigned JWE that patched JwtAuthProviderReader instances reject. " +
              "Create a signed JWT and call CreateEncryptedJweToken(string, RSAParameters).")]
    public static string CreateEncryptedJweToken(JsonObject jwtPayload, RSAParameters publicKey) =>
        CreateEncryptedJweToken(jwtPayload.ToJson().ToUtf8Bytes(), publicKey, cty: null);

    private static string CreateEncryptedJweToken(byte[] payloadBytes, RSAParameters publicKey, string cty)
    {
        //From: http://self-issued.info/docs/draft-ietf-jose-json-web-encryption-09.html#RSACBCExample
        var jweHeader = new JsonObject
        {
            { "alg", "RSA-OAEP" },
            { "enc", "A128CBC-HS256" },
        };
        if (cty != null)
            jweHeader["cty"] = cty;
        jweHeader["kid"] = Convert.ToBase64String(publicKey.Modulus).Substring(0,3);

        var jweHeaderBase64Url = jweHeader.ToJson().ToUtf8Bytes().ToBase64UrlSafe();

        var authKey = new byte[128 / 8];
        var cryptKey = new byte[128 / 8];
        var cryptAuthKeys256 = AesUtils.CreateKey();

        Buffer.BlockCopy(cryptAuthKeys256, 0, authKey, 0, authKey.Length);
        Buffer.BlockCopy(cryptAuthKeys256, authKey.Length, cryptKey, 0, cryptKey.Length);

        var aes = Aes.Create();
        aes.KeySize = 128;
        aes.BlockSize = 128;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using (aes)
        {
            aes.GenerateIV();
            var iv = aes.IV;
            aes.Key = cryptKey;

            var jweEncKey = RsaUtils.Encrypt(cryptAuthKeys256, publicKey, UseRsaKeyLength);
            var jweEncKeyBase64Url = jweEncKey.ToBase64UrlSafe();
            var ivBase64Url = iv.ToBase64UrlSafe();

            var aad = jweHeaderBase64Url + "." + jweEncKeyBase64Url;
            var aadBytes = aad.ToUtf8Bytes();

            using (var cipherStream = MemoryStreamFactory.GetStream())
            using (var encrypter = aes.CreateEncryptor(cryptKey, iv))
            using (var cryptoStream = new CryptoStream(cipherStream, encrypter, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(cryptoStream))
            {
                writer.Write(payloadBytes);
                cryptoStream.FlushFinalBlock();
                    
                using (var hmac = new HMACSHA256(authKey))
                using (var encryptedStream = MemoryStreamFactory.GetStream())
                using (var bw = new BinaryWriter(encryptedStream))
                {
                    bw.Write(aadBytes);
                    bw.Write(iv);
                    bw.Write(cipherStream.GetBuffer(), 0, (int)cipherStream.Length);
                    bw.Flush();
    
                    var  tag = hmac.ComputeHash(encryptedStream.GetBuffer(), 0, (int) encryptedStream.Length);

                    var cipherTextBase64Url = cipherStream.ToBase64UrlSafe();
                    var tagBase64Url = tag.ToBase64UrlSafe();
        
                    var jweToken = jweHeaderBase64Url + "."
                                                      + jweEncKeyBase64Url + "." 
                                                      + ivBase64Url + "."
                                                      + cipherTextBase64Url + "."
                                                      + tagBase64Url;
        
                    return jweToken;
                }
            }
        }
    }

    public static string CreateJwt(
        JsonObject jwtHeader,
        JsonObject jwtPayload,
        Func<byte[], byte[]> signData)
    {
        var headerBytes = jwtHeader.ToJson().ToUtf8Bytes();
        var payloadBytes = jwtPayload.ToJson().ToUtf8Bytes();

        var base64Header = headerBytes.ToBase64UrlSafe();
        var base64Payload = payloadBytes.ToBase64UrlSafe();

        var stringToSign = base64Header + "." + base64Payload;
        var signature = signData(stringToSign.ToUtf8Bytes());

        var bearerToken = base64Header + "." + base64Payload + "." + signature.ToBase64UrlSafe();
        return bearerToken;
    }

    public static JsonObject CreateJwtHeader(string algorithm, string keyId = null)
    {
        var header = new JsonObject
        {
            { JwtClaimTypes.Type, "JWT" },
            { JwtClaimTypes.Algorithm, algorithm }
        };

        if (keyId != null)
            header[JwtClaimTypes.KeyId] = keyId;

        return header;
    }

    public static JsonObject CreateJwtPayload(
        IAuthSession session, string issuer, TimeSpan expireIn, 
        IEnumerable<string> audiences=null,
        IEnumerable<string> roles=null,
        IEnumerable<string> permissions =null)
    {
        var now = DateTime.UtcNow;
        var jwtPayload = new JsonObject
        {
            [JwtClaimTypes.Issuer] = issuer,
            [JwtClaimTypes.Subject] = session.UserAuthId,
            [JwtClaimTypes.IssuedAt] = now.ToUnixTime().ToString(),
            [JwtClaimTypes.Expiration] = now.Add(expireIn).ToUnixTime().ToString(),
        };

        jwtPayload.SetAudience(audiences?.ToList());

        if (!string.IsNullOrEmpty(session.Email))
            jwtPayload[JwtClaimTypes.Email] = session.Email;
        if (!string.IsNullOrEmpty(session.FirstName))
            jwtPayload[JwtClaimTypes.GivenName] = session.FirstName;
        if (!string.IsNullOrEmpty(session.LastName))
            jwtPayload[JwtClaimTypes.FamilyName] = session.LastName;
        if (!string.IsNullOrEmpty(session.DisplayName))
            jwtPayload[JwtClaimTypes.Name] = session.DisplayName;

        if (!string.IsNullOrEmpty(session.UserName))
            jwtPayload[JwtClaimTypes.PreferredUserName] = session.UserName;
        else if (!string.IsNullOrEmpty(session.UserAuthName))
            jwtPayload[JwtClaimTypes.PreferredUserName] = session.UserAuthName;

        var profileUrl = session.GetProfileUrl();
        if (profileUrl != null && profileUrl != JwtClaimTypes.DefaultProfileUrl)
        {
            if (profileUrl.Length <= MaxProfileUrlSize)
            {
                jwtPayload[JwtClaimTypes.Picture] = profileUrl;
            }
            else
            {
                LogManager.GetLogger(typeof(JwtAuthProvider)).Warn($"User '{session.UserAuthId}' ProfileUrl exceeds max JWT Cookie size, using default profile");
                jwtPayload[JwtClaimTypes.Picture] = HostContext.GetPlugin<AuthFeature>()?.ProfileImages?.RewriteImageUri(profileUrl);
            }
        }

        var combinedRoles = new List<string>(session.Roles.Safe());
        var combinedPerms = new List<string>(session.Permissions.Safe());

        roles.Each(x => combinedRoles.AddIfNotExists(x));
        permissions.Each(x => combinedPerms.AddIfNotExists(x));

        if (combinedRoles.Count > 0)
            jwtPayload[JwtClaimTypes.Roles] = combinedRoles.ToJson();

        if (combinedPerms.Count > 0)
            jwtPayload[JwtClaimTypes.Permissions] = combinedPerms.ToJson();

        return jwtPayload;
    }

    /// <summary>
    /// Print Dump contents of JWT to Console
    /// </summary>
    public static void PrintDump(string jwt) => Console.WriteLine(Dump(jwt));

    public override async Task<string> CreateAccessTokenFromRefreshToken(string refreshToken, IRequest req)
    {
        if (string.IsNullOrEmpty(refreshToken))
            throw new ArgumentNullException(nameof(refreshToken));

        JsonObject jwtPayload;
        try
        {
            jwtPayload = GetVerifiedJwtPayload(req, refreshToken.Split('.'));
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ArgumentException(ex.Message);
        }

        if (jwtPayload == null)
            throw new ArgumentException(ErrorMessages.TokenInvalid.Localize(req));

        AssertRefreshJwtPayloadIsValid(jwtPayload);

        if (ValidateRefreshToken != null && !ValidateRefreshToken(jwtPayload, req))
            throw new ArgumentException(ErrorMessages.RefreshTokenInvalid.Localize(req), nameof(refreshToken));

        var userId = jwtPayload["sub"];

        var result = await req.GetSessionFromSourceAsync(userId, async (authRepo, userAuth) => {
            if (await IsAccountLockedAsync(authRepo, userAuth))
                throw new AuthenticationException(ErrorMessages.UserAccountLocked.Localize(req));
        }).ConfigAwait();

        if (result == null)
            throw new NotSupportedException(
                "JWT RefreshTokens requires a registered IUserAuthRepository or an AuthProvider implementing IUserSessionSource");

        var accessToken = CreateJwtBearerToken(req,
            session: result.Session, roles: result.Roles, perms: result.Permissions);
        return accessToken;
    }        
}

[Authenticate]
[DefaultRequest(typeof(ConvertSessionToToken))]
public class ConvertSessionToTokenService : Service
{
    public object Any(ConvertSessionToToken request)
    {
        var jwtAuthProvider = (JwtAuthProvider)AuthenticateService.GetRequiredJwtAuthProvider();

        if (!Request.AllowConnection(jwtAuthProvider.RequireSecureConnection))
            throw HttpError.Forbidden(ErrorMessages.JwtRequiresSecureConnection.Localize(Request));

        if (Request.ResponseContentType.MatchesContentType(MimeTypes.Html))
            Request.ResponseContentType = MimeTypes.Json;

        var token = Request.GetJwtToken();
        IAuthSession session = null;
        var includeTokensInResponse = jwtAuthProvider.IncludeJwtInConvertSessionToTokenResponse;
        var createFromSession = string.IsNullOrEmpty(token);
        if (createFromSession || includeTokensInResponse)
        {
            session = Request.GetSession();

            if (createFromSession)
                token = jwtAuthProvider.CreateJwtBearerToken(Request, session);

            if (!request.PreserveSession)
                Request.RemoveSession(session.Id);
        }

        return new HttpResult(new ConvertSessionToTokenResponse {
            AccessToken = includeTokensInResponse
                ? token
                : null,
            RefreshToken = createFromSession && includeTokensInResponse && !request.PreserveSession
                ? jwtAuthProvider.CreateJwtRefreshToken(Request, session.UserAuthId, jwtAuthProvider.ExpireRefreshTokensIn)
                : null
        }).AddCookie(Request,
            new Cookie(Keywords.TokenCookie, token, Cookies.RootPath) {
                HttpOnly = true,
                Secure = Request.IsSecureConnection,
                Expires = DateTime.UtcNow.Add(jwtAuthProvider.ExpireTokensIn),
            });
    }
}
    
[DefaultRequest(typeof(GetAccessToken))]
public class GetAccessTokenService : Service
{
    public async Task<object> Any(GetAccessToken request)
    {
        var jwtAuthProvider = (JwtAuthProvider)AuthenticateService.GetRequiredJwtAuthProvider();

        if (jwtAuthProvider.RequireSecureConnection && !Request.IsSecureConnection)
            throw HttpError.Forbidden(ErrorMessages.JwtRequiresSecureConnection.Localize(Request));

        var refreshTokenCookie = Request.Cookies.TryGetValue(Keywords.RefreshTokenCookie, out var refTok)
            ? refTok.Value
            : null; 

        var refreshToken = request.RefreshToken ?? refreshTokenCookie;
        if (string.IsNullOrEmpty(refreshToken))
            throw HttpError.Unauthorized(ErrorMessages.TokenInvalid.Localize(Request));

        var accessToken = await jwtAuthProvider.CreateAccessTokenFromRefreshToken(refreshToken, Request).ConfigAwait();

        var response = new GetAccessTokenResponse
        {
            AccessToken = accessToken
        };

        // Don't return JWT in Response Body if Refresh Token Cookie was used
        if (refreshTokenCookie == null && jwtAuthProvider.UseTokenCookie != true)
            return response;

        var httpResult = new HttpResult(new GetAccessTokenResponse())
            .AddCookie(Request,
                new Cookie(Keywords.TokenCookie, accessToken, Cookies.RootPath) {
                    HttpOnly = true,
                    Secure = Request.IsSecureConnection,
                    Expires = DateTime.UtcNow.Add(jwtAuthProvider.ExpireTokensIn),
                });
        return httpResult;
    }
}

internal static class JwtAuthProviderUtils
{
    internal static void SetAudience(this JsonObject jwtPayload, List<string> audiences)
    {
        if (audiences?.Count > 0)
        {
            jwtPayload["aud"] = audiences.Count == 1
                ? audiences[0]
                : audiences.ToJson();
        }
    }
}