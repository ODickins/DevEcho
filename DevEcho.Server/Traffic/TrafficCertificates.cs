using System.Security.Authentication;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DevEcho.Server.Mail;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Traffic;

/// <summary>
/// Certificates for decrypted HTTPS. We use DevEcho's development CA (devecho-ca.pfx next to the database, shared with
/// the SMTP inbox) to issue a certificate for each host an app connects to, and keep them in memory. An app that
/// trusts the CA accepts them without complaint.
/// </summary>
public sealed class TrafficCertificates(IOptions<DevEchoOptions> devEchoOptions, IHostEnvironment environment, TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<string, Lazy<SslStreamCertificateContext>> _leaves = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _caLock = new();
    private X509Certificate2? _ca;
    private string? _caError;

    /// <summary>The CA, or null when it couldn't be loaded (see <see cref="CaError"/>).</summary>
    public X509Certificate2? Ca
    {
        get
        {
            EnsureCa();
            return _ca;
        }
    }

    public string? CaError
    {
        get
        {
            EnsureCa();
            return _caError;
        }
    }

    public string? CaPem => Ca?.ExportCertificatePem();

    /// <summary>Makes a new CA (see <see cref="SmtpCertificate.RegenerateCa"/>) and forgets every host certificate the old one issued.</summary>
    public void RegenerateCa()
    {
        lock (_caLock)
        {
            var folder = Path.GetDirectoryName(devEchoOptions.Value.ResolveDatabasePath(environment.ContentRootPath))!;
            _ca = SmtpCertificate.RegenerateCa(folder);
            _caError = null;
            _leaves.Clear();
        }
    }

    private void EnsureCa()
    {
        if (_ca is not null || _caError is not null)
        {
            return;
        }

        lock (_caLock)
        {
            if (_ca is not null || _caError is not null)
            {
                return;
            }

            try
            {
                var folder = Path.GetDirectoryName(devEchoOptions.Value.ResolveDatabasePath(environment.ContentRootPath))!;
                _ca = SmtpCertificate.LoadOrCreateCa(folder);
            }
            catch (Exception ex)
            {
                _caError = $"We couldn't load or create our development CA, so we can't decrypt HTTPS: {ex.Message}";
            }
        }
    }

    /// <summary>The certificate (with the CA in its chain) to show an app that asked for <paramref name="host"/>.</summary>
    public SslStreamCertificateContext For(string host)
    {
        var ca = Ca ?? throw new InvalidOperationException(_caError);
        var key = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (key.Length is 0 or > 253 || Uri.CheckHostName(key.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            throw new AuthenticationException($"'{host}' isn't a host name we can issue a certificate for.");
        }

        var now = timeProvider.GetUtcNow();
        if (_leaves.Count >= MaxCachedLeaves)
        {
            _leaves.Clear(); // one per host name an app asked for; a flood of made-up names starts the cache again
        }

        if (_leaves.TryGetValue(key, out var cached) && cached.IsValueCreated && cached.Value.TargetCertificate.NotAfter.ToUniversalTime() < now.AddDays(1).UtcDateTime)
        {
            _leaves.TryRemove(key, out _);
        }

        // PublicationOnly: a failure isn't cached, so the next try issues again.
        return _leaves.GetOrAdd(key, name => new Lazy<SslStreamCertificateContext>(() =>
        {
            var leaf = Issue(ca, name, now);
            return SslStreamCertificateContext.Create(leaf, new X509Certificate2Collection(ca), offline: true);
        }, LazyThreadSafetyMode.PublicationOnly)).Value;
    }

    public int CachedCount => _leaves.Count;

    /// <summary>Most host certificates kept in memory.</summary>
    public const int MaxCachedLeaves = 1000;

    /// <summary>A 30-day server certificate for one host (or IP address), signed by the CA. ECDSA keys, so issuing is quick.</summary>
    public static X509Certificate2 Issue(X509Certificate2 ca, string host, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName($"CN={Escape(host)}, O=DevEcho"), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            san.AddIpAddress(ip);
        }
        else
        {
            san.AddDnsName(host);
        }

        request.CertificateExtensions.Add(san.Build());

        var caNotAfter = new DateTimeOffset(ca.NotAfter.ToUniversalTime());
        var notAfter = now.AddDays(30) < caNotAfter ? now.AddDays(30) : caNotAfter.AddMinutes(-1);
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var caKey = ca.GetRSAPrivateKey() ?? throw new InvalidOperationException("Our CA has no RSA private key.");
        var generator = X509SignatureGenerator.CreateForRSA(caKey, RSASignaturePadding.Pkcs1);
        using var signed = request.Create(ca.SubjectName, generator, now.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);

        // Round-trip through PKCS#12 so SslStream can use the key on every platform (Windows needs this).
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), password: null);
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace(",", "\\,").Replace("\"", "\\\"").Replace("=", "\\=");
}
