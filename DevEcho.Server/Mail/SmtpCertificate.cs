using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DevEcho.Server.Mail;

/// <summary>The DevEcho development CA, for the Inbox page and its Download button.</summary>
public sealed record SmtpCaInfo(string Subject, DateTime NotAfter, string Thumbprint);

/// <summary>What the Inbox page shows about the STARTTLS certificate.</summary>
/// <param name="SelfSigned">True for a certificate no public CA vouches for: ours, or a mounted self-signed one.</param>
/// <param name="Source">"devecho-ca" when our CA issued it, otherwise the mounted file's path.</param>
/// <param name="Names">Host names and IP addresses the certificate is valid for.</param>
/// <param name="Ca">Our CA, when it issued the certificate. Clients that trust it accept the certificate.</param>
public sealed record SmtpCertificateInfo(
    string Subject, DateTime NotAfter, string Thumbprint, bool SelfSigned, string Source, IReadOnlyList<string> Names, SmtpCaInfo? Ca);

/// <summary>The STARTTLS certificate and, when we made it, the CA that issued it (PEM, for download).</summary>
public sealed record SmtpCertificateSet(X509Certificate2 Certificate, SmtpCertificateInfo Info, string? CaPem);

/// <summary>
/// Finds the certificate for STARTTLS. A mounted one (DevEcho:Smtp:CertificatePath) is used as it is. Otherwise we keep
/// our own development CA next to the database (devecho-ca.pfx, made once, valid 2 years) and use it to issue the SMTP
/// certificate (smtp-certificate.pfx). Trust the CA once on a developer machine and every certificate it issues is
/// accepted. The SMTP certificate is issued again, by the same CA, when the names it needs change (PublicHost), when
/// it nears expiry, or when it wasn't issued by the CA (such as the plain self-signed one earlier versions made).
/// </summary>
public static class SmtpCertificate
{
    public const string GeneratedFileName = "smtp-certificate.pfx";
    public const string CaFileName = "devecho-ca.pfx";
    public const string CaPemFileName = "devecho-ca.crt";
    public const string CaSource = "devecho-ca";
    public const string CaCommonName = "DevEcho Development CA";

    public static SmtpCertificateSet Load(MailOptions options, string contentRoot, string databasePath)
    {
        if (!string.IsNullOrWhiteSpace(options.CertificatePath))
        {
            var path = Path.GetFullPath(options.CertificatePath, contentRoot);
            var certificate = LoadConfigured(path, options, contentRoot);
            return new SmtpCertificateSet(certificate, Describe(certificate, path, null), null);
        }

        var folder = Path.GetDirectoryName(databasePath)!;
        Directory.CreateDirectory(folder);
        var ca = LoadOrCreateCa(folder);
        var caPem = ca.ExportCertificatePem();
        File.WriteAllText(Path.Combine(folder, CaPemFileName), caPem);

        var names = RequiredNames(options);
        var leafPath = Path.Combine(folder, GeneratedFileName);
        X509Certificate2? leaf = null;
        if (File.Exists(leafPath))
        {
            Restrict(leafPath);
            var existing = X509CertificateLoader.LoadPkcs12FromFile(leafPath, password: null, X509KeyStorageFlags.Exportable);
            if (IssuedBy(existing, ca) && existing.NotAfter > DateTime.UtcNow.AddDays(30) && Covers(existing, names))
            {
                leaf = existing;
            }
            else
            {
                existing.Dispose();
            }
        }

        if (leaf is null)
        {
            leaf = Issue(ca, options.ServerName, names);
            WritePrivate(leafPath, leaf.Export(X509ContentType.Pkcs12));
        }

        var caInfo = new SmtpCaInfo(ca.Subject, ca.NotAfter.ToUniversalTime(), ca.Thumbprint);
        return new SmtpCertificateSet(leaf, Describe(leaf, CaSource, caInfo), caPem);
    }

    /// <summary>Names the SMTP certificate must cover: the public host, our server name, localhost and loopback.</summary>
    public static IReadOnlyList<string> RequiredNames(MailOptions options)
    {
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.PublicHost))
        {
            names.Add(options.PublicHost.Trim());
        }

        names.AddRange([options.ServerName, "devecho", "localhost", "127.0.0.1", "::1"]);
        return names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly Lock CaLock = new();

    /// <summary>How long a new CA is valid.</summary>
    public const int CaLifetimeYears = 10;

    /// <summary>
    /// Throws the CA (and the SMTP certificate it issued) away and makes a new one. Developers must trust the new CA
    /// again; the old one stops working for anything we issue from now on.
    /// </summary>
    public static X509Certificate2 RegenerateCa(string folder)
    {
        lock (CaLock)
        {
            foreach (var name in new[] { CaFileName, CaPemFileName, GeneratedFileName })
            {
                var file = Path.Combine(folder, name);
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            var ca = LoadOrCreateCaUnlocked(folder);
            File.WriteAllText(Path.Combine(folder, CaPemFileName), ca.ExportCertificatePem());
            return ca;
        }
    }

    /// <summary>Writes a file holding a private key so only our own user can read it (0600 on Linux and macOS).</summary>
    private static void WritePrivate(string path, byte[] bytes)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(path, bytes);
            return;
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using (var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        }))
        {
            stream.Write(bytes);
        }
    }

    private static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read-only mount: nothing we can do, and the key still loads.
            }
        }
    }

    /// <summary>
    /// Our development CA (devecho-ca.pfx in <paramref name="folder"/>), made on first use. Shared by the SMTP
    /// certificate and the Traffic proxy, which issues per-host certificates from it. Locked, because it writes the file.
    /// </summary>
    public static X509Certificate2 LoadOrCreateCa(string folder)
    {
        lock (CaLock)
        {
            return LoadOrCreateCaUnlocked(folder);
        }
    }

    private static X509Certificate2 LoadOrCreateCaUnlocked(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, CaFileName);
        if (File.Exists(path))
        {
            Restrict(path); // files written by earlier versions were readable by everyone
            var existing = X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.Exportable);
            if (existing.HasPrivateKey && existing.NotAfter > DateTime.UtcNow.AddDays(30))
            {
                return existing;
            }

            existing.Dispose();
        }

        using var key = RSA.Create(3072);
        var request = new CertificateRequest($"CN={CaCommonName}, O=DevEcho", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        // Two years: developers trust this CA for every host name, so a copied key shouldn't stay useful for long.
        using var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(CaLifetimeYears));
        var bytes = created.Export(X509ContentType.Pkcs12);
        WritePrivate(path, bytes);
        return X509CertificateLoader.LoadPkcs12(bytes, password: null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>
    /// A server certificate for the given names, signed by the CA. 397 days, the longest that macOS and browsers accept;
    /// we issue a new one 30 days before it runs out.
    /// </summary>
    private static X509Certificate2 Issue(X509Certificate2 ca, string serverName, IReadOnlyList<string> names)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={names[0]}, O=DevEcho", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            if (IPAddress.TryParse(name, out var ip))
            {
                san.AddIpAddress(ip);
            }
            else
            {
                san.AddDnsName(name);
            }
        }

        request.CertificateExtensions.Add(san.Build());

        var now = DateTimeOffset.UtcNow;
        var notAfter = now.AddDays(397) < ca.NotAfter ? now.AddDays(397) : new DateTimeOffset(ca.NotAfter.ToUniversalTime()).AddDays(-1);
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var signed = request.Create(ca, now.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        return Reload(withKey);
    }

    private static bool IssuedBy(X509Certificate2 leaf, X509Certificate2 ca)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(leaf) && chain.ChainElements.Count == 2 && chain.ChainElements[1].Certificate.Thumbprint == ca.Thumbprint;
    }

    private static bool Covers(X509Certificate2 certificate, IReadOnlyList<string> names)
    {
        var have = Names(certificate).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.All(n => have.Contains(IPAddress.TryParse(n, out var ip) ? ip.ToString() : n));
    }

    public static IReadOnlyList<string> Names(X509Certificate2 certificate)
    {
        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        return san is null
            ? []
            : san.EnumerateDnsNames().Concat(san.EnumerateIPAddresses().Select(ip => ip.ToString())).ToList();
    }

    private static X509Certificate2 LoadConfigured(string path, MailOptions options, string contentRoot)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"DevEcho:Smtp:CertificatePath '{path}' doesn't exist.", path);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".pfx" or ".p12")
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, options.CertificatePassword, X509KeyStorageFlags.Exportable);
        }

        if (string.IsNullOrWhiteSpace(options.CertificateKeyPath))
        {
            throw new InvalidOperationException("A PEM DevEcho:Smtp:CertificatePath needs DevEcho:Smtp:CertificateKeyPath too.");
        }

        var keyPath = Path.GetFullPath(options.CertificateKeyPath, contentRoot);
        var pem = string.IsNullOrEmpty(options.CertificatePassword)
            ? X509Certificate2.CreateFromPemFile(path, keyPath)
            : X509Certificate2.CreateFromEncryptedPemFile(path, options.CertificatePassword, keyPath);
        return Reload(pem);
    }

    /// <summary>A plain self-signed certificate (no CA). Used by tests that mount their own certificate.</summary>
    public static X509Certificate2 CreateSelfSigned(string serverName)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={serverName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(serverName);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        return Reload(certificate);
    }

    /// <summary>Round-trips through PKCS#12 so the key is usable by SslStream on every platform (Windows needs this).</summary>
    private static X509Certificate2 Reload(X509Certificate2 certificate) =>
        X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), password: null, X509KeyStorageFlags.Exportable);

    private static SmtpCertificateInfo Describe(X509Certificate2 certificate, string source, SmtpCaInfo? ca) => new(
        certificate.Subject,
        certificate.NotAfter.ToUniversalTime(),
        certificate.Thumbprint,
        ca is not null || certificate.Subject == certificate.Issuer,
        source,
        Names(certificate),
        ca);
}
