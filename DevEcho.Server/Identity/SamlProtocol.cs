using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DevEcho.Server.Identity;

/// <summary>A SAML request read from the SP: an AuthnRequest or a LogoutRequest.</summary>
public sealed record SamlRequestInfo(string Kind, string? Id, string? Issuer, string? AssertionConsumerServiceUrl, string? NameIdFormat);

/// <summary>SAML 2.0 identity provider: metadata, single sign-on (HTTP-Redirect and HTTP-POST in, HTTP-POST out) and logout.</summary>
public sealed class SamlProtocol(IdentityRuntime runtime)
{
    public static readonly XNamespace Protocol = "urn:oasis:names:tc:SAML:2.0:protocol";
    public static readonly XNamespace Assertion = "urn:oasis:names:tc:SAML:2.0:assertion";
    public static readonly XNamespace Metadata = "urn:oasis:names:tc:SAML:2.0:metadata";
    public static readonly XNamespace Dsig = "http://www.w3.org/2000/09/xmldsig#";

    private const string RedirectBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect";
    private const string PostBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST";

    public static string MetadataXml(ProviderContext p)
    {
        var sso = p.FrontChannel(p.Template.PathOf(IdentityEndpoint.SamlSso, p, true));
        var doc = new XElement(Metadata + "EntityDescriptor",
            new XAttribute(XNamespace.Xmlns + "md", Metadata.NamespaceName),
            new XAttribute("ID", "_" + Guid.NewGuid().ToString("N")),
            new XAttribute("entityID", p.Template.SamlIssuer(p)),
            new XElement(Metadata + "IDPSSODescriptor",
                new XAttribute("WantAuthnRequestsSigned", "false"),
                new XAttribute("protocolSupportEnumeration", Protocol.NamespaceName),
                new XElement(Metadata + "KeyDescriptor", new XAttribute("use", "signing"),
                    new XElement(Dsig + "KeyInfo", new XAttribute(XNamespace.Xmlns + "ds", Dsig.NamespaceName),
                        new XElement(Dsig + "X509Data", new XElement(Dsig + "X509Certificate", p.Keys.CertificateBase64)))),
                new XElement(Metadata + "SingleLogoutService", new XAttribute("Binding", RedirectBinding), new XAttribute("Location", sso)),
                new XElement(Metadata + "SingleLogoutService", new XAttribute("Binding", PostBinding), new XAttribute("Location", sso)),
                SamlNameIdFormats.All.Select(f => new XElement(Metadata + "NameIDFormat", SamlNameIdFormats.Urn(f))),
                new XElement(Metadata + "SingleSignOnService", new XAttribute("Binding", RedirectBinding), new XAttribute("Location", sso)),
                new XElement(Metadata + "SingleSignOnService", new XAttribute("Binding", PostBinding), new XAttribute("Location", sso))));
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + doc.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>The single sign-on / logout endpoint.</summary>
    public async Task<IResult> SsoAsync(ProviderContext p, HttpContext http)
    {
        var parameters = await OidcProtocol.ReadParametersAsync(http.Request);
        var encoded = parameters.GetValueOrDefault("SAMLRequest");
        var relayState = parameters.GetValueOrDefault("RelayState");
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return OidcProtocol.ErrorPage(p, "This is the SAML sign-in address. Your app sends a SAMLRequest here; there isn't one in this request.",
                900236, "AADSTS900236: The SAML authentication request property 'SAMLRequest' is missing.");
        }

        SamlRequestInfo info;
        try
        {
            info = Parse(encoded, deflated: HttpMethods.IsGet(http.Request.Method));
        }
        catch (Exception e) when (e is FormatException or XmlException or InvalidDataException)
        {
            return OidcProtocol.ErrorPage(p, $"We couldn't read the SAMLRequest: {e.Message}", 7500529, "AADSTS7500529: The value of SAMLRequest is not a valid SAML request.");
        }

        if (info.Kind == "LogoutRequest")
        {
            http.Response.Cookies.Delete(OidcProtocol.RememberCookiePrefix + p.Entity.Slug, new CookieOptions { Path = OidcProtocol.AdminPathOf(p) });
            runtime.Record(p.Entity.Id, "Signed out (SAML)", null, info.Issuer);
            return Results.Content(OidcProtocol.SimplePage("You're signed out", "<p>You've signed out. You can close this tab.</p>"), "text/html; charset=utf-8");
        }

        if (info.Kind != "AuthnRequest")
        {
            return OidcProtocol.ErrorPage(p, $"We only take AuthnRequest and LogoutRequest here, not {info.Kind}.", 7500529, "AADSTS7500529: Unsupported SAML request.");
        }

        var app = p.FindSamlApp(info.Issuer);
        if (app is null && !p.Settings.AcceptUnknownApps)
        {
            return OidcProtocol.ErrorPage(p, $"We don't know a SAML app with entity ID '{info.Issuer}'. Add it under Apps, or switch on \"Accept unknown apps\".",
                700016, $"AADSTS700016: Application with identifier '{info.Issuer}' was not found in the directory '{p.Tenant}'.");
        }

        var acs = info.AssertionConsumerServiceUrl ?? app?.SamlAcsUrl;
        if (string.IsNullOrWhiteSpace(acs) || !Uri.TryCreate(acs, UriKind.Absolute, out var acsUri) || acsUri.Scheme is not ("http" or "https"))
        {
            return OidcProtocol.ErrorPage(p, "The SAML request has no AssertionConsumerServiceURL, and the app has no reply URL set. Set one on the app.",
                50011, "AADSTS50011: The reply URL specified in the request does not match the reply URLs configured for the application.");
        }

        var pending = runtime.Add(new PendingSignIn
        {
            ProviderId = p.Entity.Id,
            Slug = p.Entity.Slug,
            Protocol = IdentityProtocols.Saml,
            CreatedAt = runtime.Now,
            ClientId = app?.ClientId ?? info.Issuer ?? string.Empty,
            SamlRequestId = info.Id,
            SamlAcsUrl = acs,
            SamlSpEntityId = info.Issuer ?? app?.SamlEntityId,
            RelayState = relayState,
        });
        return Results.Redirect($"{OidcProtocol.AdminPathOf(p)}/sign-in/{pending.Id}");
    }

    public static SamlRequestInfo Parse(string encoded, bool deflated)
    {
        var bytes = Convert.FromBase64String(encoded);
        string xml;
        if (deflated)
        {
            try
            {
                using var input = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var reader = new StreamReader(input, Encoding.UTF8);
                xml = reader.ReadToEnd();
            }
            catch (InvalidDataException)
            {
                xml = Encoding.UTF8.GetString(bytes);
            }
        }
        else
        {
            xml = Encoding.UTF8.GetString(bytes);
        }

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_000_000 };
        using var xmlReader = XmlReader.Create(new StringReader(xml), settings);
        var root = XDocument.Load(xmlReader).Root ?? throw new XmlException("The request is empty.");
        return new SamlRequestInfo(
            root.Name.LocalName,
            root.Attribute("ID")?.Value,
            root.Element(Assertion + "Issuer")?.Value.Trim(),
            root.Attribute("AssertionConsumerServiceURL")?.Value,
            root.Element(Protocol + "NameIDPolicy")?.Attribute("Format")?.Value);
    }

    /// <summary>NameID and attributes the assertion will carry, for the picker's preview.</summary>
    public static (string NameId, string Format, IReadOnlyList<SamlAttribute> Attributes) Preview(ProviderContext p, PendingSignIn pending, MockUser user)
    {
        var request = ClaimsFor(p, pending, user);
        return (p.Template.SamlNameId(request), SamlNameIdFormats.Urn(p.Settings.SamlNameIdFormat), p.Template.SamlAttributes(request));
    }

    private static ClaimsRequest ClaimsFor(ProviderContext p, PendingSignIn pending, MockUser user) => new()
    {
        Provider = p,
        User = user,
        ClientId = pending.SamlSpEntityId ?? pending.ClientId,
        Client = p.FindSamlApp(pending.SamlSpEntityId),
    };

    public SignInAnswer Complete(ProviderContext p, PendingSignIn pending, MockUser user)
    {
        if (user.Disabled)
        {
            runtime.Record(p.Entity.Id, "Sign-in refused (SAML)", user.DisplayName, pending.SamlSpEntityId, "Account disabled", failed: true);
            return Failure(p, pending, "urn:oasis:names:tc:SAML:2.0:status:AuthnFailed", "The user account is disabled.");
        }

        var request = ClaimsFor(p, pending, user);
        var now = runtime.Now.UtcDateTime;
        var issuer = p.Template.SamlIssuer(p);
        var responseId = "_" + Guid.NewGuid().ToString("N");
        var assertionId = "_" + Guid.NewGuid().ToString("N");
        var lifetime = OidcProtocol.Lifetime(p);
        var audience = pending.SamlSpEntityId ?? pending.ClientId;

        var assertion = new XElement(Assertion + "Assertion",
            new XAttribute("ID", assertionId),
            new XAttribute("Version", "2.0"),
            new XAttribute("IssueInstant", Instant(now)),
            new XElement(Assertion + "Issuer", issuer),
            new XElement(Assertion + "Subject",
                new XElement(Assertion + "NameID", new XAttribute("Format", SamlNameIdFormats.Urn(p.Settings.SamlNameIdFormat)), p.Template.SamlNameId(request)),
                new XElement(Assertion + "SubjectConfirmation", new XAttribute("Method", "urn:oasis:names:tc:SAML:2.0:cm:bearer"),
                    new XElement(Assertion + "SubjectConfirmationData",
                        pending.SamlRequestId is null ? null : new XAttribute("InResponseTo", pending.SamlRequestId),
                        new XAttribute("NotOnOrAfter", Instant(now.AddMinutes(5))),
                        new XAttribute("Recipient", pending.SamlAcsUrl!)))),
            new XElement(Assertion + "Conditions",
                new XAttribute("NotBefore", Instant(now.AddMinutes(-5))),
                new XAttribute("NotOnOrAfter", Instant(now.Add(lifetime))),
                new XElement(Assertion + "AudienceRestriction", new XElement(Assertion + "Audience", audience))),
            new XElement(Assertion + "AttributeStatement",
                p.Template.SamlAttributes(request).Select(a => new XElement(Assertion + "Attribute",
                    new XAttribute("Name", a.Name),
                    a.FriendlyName is null ? null : new XAttribute("FriendlyName", a.FriendlyName),
                    a.Values.Select(v => new XElement(Assertion + "AttributeValue", v))))),
            new XElement(Assertion + "AuthnStatement",
                new XAttribute("AuthnInstant", Instant(now)),
                new XAttribute("SessionIndex", assertionId),
                new XElement(Assertion + "AuthnContext",
                    new XElement(Assertion + "AuthnContextClassRef", "urn:oasis:names:tc:SAML:2.0:ac:classes:Password"))));

        var response = ResponseElement(p, pending, responseId, now, "urn:oasis:names:tc:SAML:2.0:status:Success", null);
        response.Add(assertion);

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(response.ToString(SaveOptions.DisableFormatting));
        var assertionElement = (XmlElement)doc.GetElementsByTagName("Assertion", Assertion.NamespaceName)[0]!;
        Sign(doc, assertionElement, assertionId, p.Keys);
        if (p.Settings.SignSamlResponse)
        {
            Sign(doc, doc.DocumentElement!, responseId, p.Keys);
        }

        runtime.Record(p.Entity.Id, "Signed in (SAML)", user.DisplayName, OidcProtocol.AppName(p, p.FindSamlApp(audience)?.ClientId) ?? audience);
        return Post(pending, doc.OuterXml);
    }

    public SignInAnswer Cancel(ProviderContext p, PendingSignIn pending)
    {
        runtime.Record(p.Entity.Id, "Sign-in cancelled (SAML)", null, pending.SamlSpEntityId, failed: true);
        return Failure(p, pending, "urn:oasis:names:tc:SAML:2.0:status:AuthnFailed", "The user cancelled the sign-in.");
    }

    private static SignInAnswer Failure(ProviderContext p, PendingSignIn pending, string secondLevelStatus, string message)
    {
        var response = ResponseElement(p, pending, "_" + Guid.NewGuid().ToString("N"), DateTime.UtcNow, "urn:oasis:names:tc:SAML:2.0:status:Responder", secondLevelStatus, message);
        return Post(pending, response.ToString(SaveOptions.DisableFormatting));
    }

    private static XElement ResponseElement(ProviderContext p, PendingSignIn pending, string id, DateTime now, string status, string? subStatus, string? message = null) =>
        new(Protocol + "Response",
            new XAttribute(XNamespace.Xmlns + "samlp", Protocol.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "saml", Assertion.NamespaceName),
            new XAttribute("ID", id),
            new XAttribute("Version", "2.0"),
            new XAttribute("IssueInstant", Instant(now)),
            new XAttribute("Destination", pending.SamlAcsUrl!),
            pending.SamlRequestId is null ? null : new XAttribute("InResponseTo", pending.SamlRequestId),
            new XElement(Assertion + "Issuer", p.Template.SamlIssuer(p)),
            new XElement(Protocol + "Status",
                new XElement(Protocol + "StatusCode", new XAttribute("Value", status),
                    subStatus is null ? null : new XElement(Protocol + "StatusCode", new XAttribute("Value", subStatus))),
                message is null ? null : new XElement(Protocol + "StatusMessage", message)));

    private static SignInAnswer Post(PendingSignIn pending, string xml)
    {
        var fields = new Dictionary<string, string> { ["SAMLResponse"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml)) };
        if (pending.RelayState is not null)
        {
            fields["RelayState"] = pending.RelayState;
        }

        return new SignInAnswer(SignInAnswer.Post, pending.SamlAcsUrl!, fields);
    }

    /// <summary>Enveloped RSA-SHA256 signature with exclusive canonicalisation, placed right after the element's Issuer.</summary>
    private static void Sign(XmlDocument doc, XmlElement element, string id, SigningMaterial keys)
    {
        var signed = new SignedXml(element) { SigningKey = keys.Certificate.GetRSAPrivateKey() };
        signed.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        signed.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var reference = new Reference("#" + id) { DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signed.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(keys.Certificate));
        signed.KeyInfo = keyInfo;
        signed.ComputeSignature();
        var signature = doc.ImportNode(signed.GetXml(), deep: true);
        var issuer = element.GetElementsByTagName("Issuer", Assertion.NamespaceName).Cast<XmlNode>().FirstOrDefault(n => n.ParentNode == element);
        element.InsertAfter(signature, issuer);
    }

    private static string Instant(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    /// <summary>Reads a posted SAMLResponse for the admin UI's test page: the XML, whether the signatures check out, and the attributes.</summary>
    public static SamlTestResult ReadResponse(string base64, SigningMaterial keys)
    {
        var xml = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            doc.Load(reader);
        }

        var signatures = doc.GetElementsByTagName("Signature", Dsig.NamespaceName).Cast<XmlElement>().ToList();
        var valid = signatures.Count > 0 && signatures.All(sig =>
        {
            var parent = (XmlElement)sig.ParentNode!;
            var check = new SignedXml(parent);
            check.LoadXml(sig);
            return check.CheckSignature(keys.Certificate, verifySignatureOnly: true);
        });
        var x = XDocument.Parse(xml);
        var status = x.Root?.Element(Protocol + "Status")?.Descendants(Protocol + "StatusCode").LastOrDefault()?.Attribute("Value")?.Value;
        var nameId = x.Descendants(Assertion + "NameID").FirstOrDefault()?.Value;
        var attributes = x.Descendants(Assertion + "Attribute")
            .Select(a => new SamlAttribute(a.Attribute("Name")?.Value ?? string.Empty, a.Elements(Assertion + "AttributeValue").Select(v => v.Value).ToList()))
            .ToList();
        return new SamlTestResult(status, nameId, attributes, signatures.Count, valid, PrettyXml(x));
    }

    private static string PrettyXml(XDocument doc) => doc.ToString(SaveOptions.None);
}

public sealed record SamlTestResult(string? Status, string? NameId, IReadOnlyList<SamlAttribute> Attributes, int Signatures, bool SignaturesValid, string Xml);
