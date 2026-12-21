using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DevEcho.Server.Identity;

/// <summary>Signs and reads the JWTs our providers issue.</summary>
public sealed class IdentityTokens(TimeProvider time)
{
    private static readonly JsonWebTokenHandler Handler = new() { SetDefaultTimesOnTokenCreation = false };

    public string Create(ProviderContext provider, Dictionary<string, object> claims, TimeSpan lifetime)
    {
        var now = time.GetUtcNow();
        var payload = new Dictionary<string, object>(claims)
        {
            [JwtRegisteredClaimNames.Iat] = now.ToUnixTimeSeconds(),
            [JwtRegisteredClaimNames.Nbf] = now.ToUnixTimeSeconds(),
            [JwtRegisteredClaimNames.Exp] = (now + lifetime).ToUnixTimeSeconds(),
        };
        var descriptor = new SecurityTokenDescriptor
        {
            Claims = payload,
            SigningCredentials = provider.Keys.Credentials,
            TokenType = "JWT",
        };
        return Handler.CreateToken(descriptor);
    }

    /// <summary>Reads one of this provider's tokens: signature and lifetime checked, issuer and audience not.</summary>
    public async Task<JsonWebToken?> ValidateAsync(ProviderContext provider, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var result = await Handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            IssuerSigningKey = provider.Keys.ValidationKey,
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                var now = time.GetUtcNow().UtcDateTime;
                return (notBefore is null || notBefore <= now.AddMinutes(1)) && (expires is null || expires > now.AddMinutes(-1));
            },
        });
        return result.IsValid ? result.SecurityToken as JsonWebToken : null;
    }

    /// <summary>at_hash / c_hash: base64url of the left half of the SHA-256 of the value.</summary>
    public static string HalfHash(string value)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(value));
        return Base64UrlEncoder.Encode(hash.AsSpan(0, hash.Length / 2).ToArray());
    }

    /// <summary>Decodes a JWT's header and payload without checking it, for showing in the UI.</summary>
    public static (JsonElement Header, JsonElement Payload)? Decode(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            return (JsonSerializer.Deserialize<JsonElement>(Base64UrlEncoder.Decode(parts[0])),
                JsonSerializer.Deserialize<JsonElement>(Base64UrlEncoder.Decode(parts[1])));
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
