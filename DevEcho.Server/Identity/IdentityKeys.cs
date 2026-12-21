using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;

namespace DevEcho.Server.Identity;

/// <summary>A provider's signing certificate, ready to sign tokens and SAML assertions and to publish as a JWK.</summary>
public sealed class SigningMaterial
{
    public required X509Certificate2 Certificate { get; init; }

    /// <summary>Key id: base64url SHA-1 thumbprint, as Entra ID uses for both kid and x5t.</summary>
    public required string KeyId { get; init; }

    public required SigningCredentials Credentials { get; init; }
    public required SecurityKey ValidationKey { get; init; }

    /// <summary>The certificate (public part) as PEM.</summary>
    public string Pem => Certificate.ExportCertificatePem();

    public string CertificateBase64 => Convert.ToBase64String(Certificate.RawData);

    public JsonObject Jwk(string? issuer = null)
    {
        var rsa = Certificate.GetRSAPublicKey()!.ExportParameters(false);
        var key = new JsonObject
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["kid"] = KeyId,
            ["x5t"] = KeyId,
            ["n"] = Base64UrlEncoder.Encode(rsa.Modulus),
            ["e"] = Base64UrlEncoder.Encode(rsa.Exponent),
            ["x5c"] = new JsonArray(CertificateBase64),
            ["alg"] = SecurityAlgorithms.RsaSha256,
        };
        if (issuer is not null)
        {
            key["issuer"] = issuer;
        }

        return key;
    }
}

/// <summary>Creates and loads providers' signing certificates. Private keys are stored encrypted with the server's data protection keys.</summary>
public sealed class IdentityKeys(IDataProtectionProvider dataProtection, TimeProvider time)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector("DevEcho.IdentitySigningKeys");
    private readonly ConcurrentDictionary<string, SigningMaterial> _cache = new(StringComparer.Ordinal);

    /// <summary>A new self-signed RSA 2048 certificate, valid for ten years, stored as encrypted PKCS#12.</summary>
    public string CreateCertificate(string name)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            new X500DistinguishedName($"CN={SafeCommonName(name)}, O=DevEcho mock identity provider"),
            rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        var now = time.GetUtcNow();
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return _protector.Protect(Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12)));
    }

    public SigningMaterial Load(string stored) => _cache.GetOrAdd(stored, s =>
    {
        byte[] pfx;
        try
        {
            pfx = Convert.FromBase64String(_protector.Unprotect(s));
        }
        catch (CryptographicException e)
        {
            throw new InvalidOperationException(
                "This provider's signing key can't be decrypted (the server's data protection keys changed). Delete the provider and create it again.", e);
        }

        var certificate = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
        var keyId = Base64UrlEncoder.Encode(certificate.GetCertHash());
        var signingKey = new RsaSecurityKey(certificate.GetRSAPrivateKey()!) { KeyId = keyId };
        var validationKey = new RsaSecurityKey(certificate.GetRSAPublicKey()!) { KeyId = keyId };
        return new SigningMaterial
        {
            Certificate = certificate,
            KeyId = keyId,
            Credentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256),
            ValidationKey = validationKey,
        };
    });

    private static string SafeCommonName(string name)
    {
        var cleaned = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.').ToArray()).Trim();
        return cleaned.Length == 0 ? "DevEcho" : cleaned;
    }
}
