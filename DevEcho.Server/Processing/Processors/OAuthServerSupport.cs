using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DevEcho.Server.Processing.Processors;

/// <summary>
/// The RSA key the OAuth server step signs tokens with. Made once and kept next to the database, encrypted with the
/// server's data-protection keys, so tokens stay valid across restarts.
/// </summary>
public sealed class OAuthSigningKey(IDataProtectionProvider protection, IOptions<DevEchoOptions> options, IHostEnvironment environment)
{
    private readonly Lock _lock = new();
    private RsaSecurityKey? _key;

    public RsaSecurityKey Key
    {
        get
        {
            if (_key is not null)
            {
                return _key;
            }

            lock (_lock)
            {
                return _key ??= LoadOrCreate();
            }
        }
    }

    public string PublicKeyPem => Key.Rsa.ExportSubjectPublicKeyInfoPem();

    /// <summary>The key as a JSON Web Key (public part only), for the JWKS endpoint.</summary>
    public Dictionary<string, object> Jwk()
    {
        var parameters = Key.Rsa.ExportParameters(false);
        return new Dictionary<string, object>
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["alg"] = "RS256",
            ["kid"] = Key.KeyId,
            ["n"] = Base64UrlEncoder.Encode(parameters.Modulus),
            ["e"] = Base64UrlEncoder.Encode(parameters.Exponent),
        };
    }

    private RsaSecurityKey LoadOrCreate()
    {
        var protector = protection.CreateProtector("DevEcho.OAuthSigningKey");
        var folder = Path.Combine(Path.GetDirectoryName(options.Value.ResolveDatabasePath(environment.ContentRootPath))!, "keys");
        var file = Path.Combine(folder, "oauth-signing-key.txt");
        var rsa = RSA.Create();
        var loaded = false;
        if (File.Exists(file))
        {
            try
            {
                rsa.ImportFromPem(protector.Unprotect(File.ReadAllText(file)));
                loaded = true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
            {
                // The data-protection keys changed: make a new signing key.
            }
        }

        if (!loaded)
        {
            rsa = RSA.Create(2048);
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, protector.Protect(rsa.ExportPkcs8PrivateKeyPem()));
        }

        var modulus = rsa.ExportParameters(false).Modulus!;
        return new RsaSecurityKey(rsa) { KeyId = Base64UrlEncoder.Encode(SHA256.HashData(modulus))[..16] };
    }
}

/// <summary>Authorization codes and refresh tokens handed out by OAuth server steps, in memory.</summary>
public sealed class OAuthGrants(TimeProvider time)
{
    private const int MaxEntries = 20_000;
    private readonly ConcurrentDictionary<string, OAuthGrant> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OAuthGrant> _refreshTokens = new(StringComparer.Ordinal);

    public string AddCode(OAuthGrant grant) => Add(_codes, grant with { ExpiresAt = time.GetUtcNow().AddMinutes(5) });

    public string AddRefreshToken(OAuthGrant grant) => Add(_refreshTokens, grant with { ExpiresAt = time.GetUtcNow().AddDays(14) });

    /// <summary>Takes a code; each works once.</summary>
    public OAuthGrant? TakeCode(string code) => Take(_codes, code);

    /// <summary>Takes a refresh token; a new one is issued with each use (rotation).</summary>
    public OAuthGrant? TakeRefreshToken(string token) => Take(_refreshTokens, token);

    private string Add(ConcurrentDictionary<string, OAuthGrant> into, OAuthGrant grant)
    {
        if (into.Count >= MaxEntries)
        {
            var now = time.GetUtcNow();
            foreach (var (k, v) in into)
            {
                if (v.ExpiresAt <= now)
                {
                    into.TryRemove(k, out _);
                }
            }
        }

        var key = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        into[key] = grant;
        return key;
    }

    private OAuthGrant? Take(ConcurrentDictionary<string, OAuthGrant> from, string key) =>
        from.TryRemove(key, out var grant) && grant.ExpiresAt > time.GetUtcNow() ? grant : null;
}

/// <summary>What a code or refresh token stands for.</summary>
public sealed record OAuthGrant(
    Guid FlowId,
    string ClientId,
    string Subject,
    string Scope,
    string? RedirectUri = null,
    string? Nonce = null,
    string? CodeChallenge = null,
    string? CodeChallengeMethod = null,
    DateTimeOffset ExpiresAt = default)
{
    public static string S256(string verifier) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}
