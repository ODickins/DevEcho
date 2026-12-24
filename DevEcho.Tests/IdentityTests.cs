using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using DevEcho.Server.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

public sealed partial class IdentityTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public IdentityTests() => _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost") });

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<JsonObject> CreateProviderAsync(string template, string? slug = null)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/identity/providers", new { template, slug }, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    private static JsonObject UserNamed(JsonObject provider, string displayName) =>
        provider["config"]!["users"]!.AsArray().Select(u => u!.AsObject()).First(u => (string?)u["displayName"] == displayName);

    private static string AppId(JsonObject provider, string name) =>
        (string)provider["config"]!["apps"]!.AsArray().First(a => (string?)a!["name"] == name)!["clientId"]!;

    private static string PathOf(string url) => new Uri(url).PathAndQuery;

    /// <summary>Follows the authorize redirect to the picker, signs in as the user, and returns where the app is sent.</summary>
    private async Task<Uri> SignInAsync(string authorizeUrl, string userId, bool expectProblem = false)
    {
        var authorize = await _client.GetAsync(authorizeUrl, Ct);
        Assert.True(authorize.StatusCode == HttpStatusCode.Redirect, await authorize.Content.ReadAsStringAsync(Ct));
        var picker = authorize.Headers.Location!.OriginalString;
        Assert.StartsWith("/admin/sign-in/", picker);
        var requestId = picker["/admin/sign-in/".Length..];

        var page = await _client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/sign-in/{requestId}", Ct);
        Assert.NotNull(page);
        Assert.Contains(page["users"]!.AsArray(), u => (string?)u!["id"] == userId);

        var preview = await _client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/sign-in/{requestId}/preview?userId={userId}", Ct);
        Assert.Equal(expectProblem, preview!["problem"] is not null);

        var chosen = await _client.PostAsJsonAsync($"/admin/api/identity/sign-in/{requestId}", new { userId, remember = true }, Ct);
        Assert.True(chosen.IsSuccessStatusCode, await chosen.Content.ReadAsStringAsync(Ct));
        var next = (string)(await chosen.Content.ReadFromJsonAsync<JsonObject>(Ct))!["url"]!;
        var answer = await _client.GetAsync(next, Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        return answer.Headers.Location!;
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private async Task<JsonObject> TokenAsync(string tokenUrl, Dictionary<string, string> form, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await _client.PostAsync(tokenUrl, new FormUrlEncodedContent(form), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    /// <summary>Reads the provider's discovery document and keys the way JwtBearer and the OIDC handler do.</summary>
    private async Task<OpenIdConnectConfiguration> MetadataAsync(string discoveryUrl)
    {
        var manager = new ConfigurationManager<OpenIdConnectConfiguration>(discoveryUrl, new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(_factory.CreateClient()) { RequireHttps = false });
        return await manager.GetConfigurationAsync(Ct);
    }

    private static async Task<JsonWebToken> ValidateAsync(string token, OpenIdConnectConfiguration metadata, string audience)
    {
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = metadata.Issuer,
            ValidAudience = audience,
            IssuerSigningKeys = metadata.SigningKeys,
        });
        Assert.True(result.IsValid, result.Exception?.ToString());
        return (JsonWebToken)result.SecurityToken;
    }

    [Fact]
    public async Task Entra_code_flow_with_pkce_gives_tokens_shaped_like_entra()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var webApp = AppId(provider, "Web app");
        var api = AppId(provider, "API");
        var alex = UserNamed(provider, "Alex Admin");
        var discovery = (string)provider["endpoints"]!["discovery"]!;
        Assert.EndsWith($"/admin/idp/entra/{tenant}/v2.0/.well-known/openid-configuration", discovery);

        var metadata = await MetadataAsync(discovery);
        Assert.Equal($"http://localhost/admin/idp/entra/{tenant}/v2.0", metadata.Issuer);
        Assert.NotEmpty(metadata.SigningKeys);

        var (verifier, challenge) = Pkce();
        var redirect = "https://localhost:5001/signin-oidc";
        var authorize = QueryHelpers.AddQueryString(PathOf(metadata.AuthorizationEndpoint), new Dictionary<string, string?>
        {
            ["client_id"] = webApp, ["response_type"] = "code", ["redirect_uri"] = redirect, ["scope"] = $"openid profile email offline_access api://{api}/access_as_user",
            ["state"] = "s1", ["nonce"] = "n1", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
        });
        var back = await SignInAsync(authorize, (string)alex["id"]!);
        Assert.StartsWith(redirect, back.ToString());
        var query = QueryHelpers.ParseQuery(back.Query);
        Assert.Equal("s1", query["state"].ToString());
        Assert.True(query.ContainsKey("session_state"));

        var tokens = await TokenAsync(PathOf(metadata.TokenEndpoint), new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = webApp, ["code"] = query["code"].ToString(), ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
            ["scope"] = $"api://{api}/access_as_user",
        });
        Assert.Equal("Bearer", (string?)tokens["token_type"]);
        Assert.NotNull(tokens["refresh_token"]);
        Assert.NotNull(tokens["ext_expires_in"]);

        var id = await ValidateAsync((string)tokens["id_token"]!, metadata, webApp);
        Assert.Equal("2.0", id.GetClaim("ver").Value);
        Assert.Equal(tenant, id.GetClaim("tid").Value);
        Assert.Equal((string)alex["id"]!, id.GetClaim("oid").Value);
        Assert.Equal((string)alex["username"]!, id.GetClaim("preferred_username").Value);
        Assert.Equal("n1", id.GetClaim("nonce").Value);
        Assert.NotEqual((string)alex["id"]!, id.Subject); // pairwise
        Assert.Equal(43, id.Subject.Length);
        var groups = id.GetPayloadValue<List<string>>("groups");
        Assert.All(groups, g => Assert.True(Guid.TryParse(g, out _)));
        Assert.Equal(2, groups.Count);
        Assert.Contains("Admin", id.GetPayloadValue<List<string>>("roles"));

        var access = await ValidateAsync((string)tokens["access_token"]!, metadata, api);
        Assert.Equal("access_as_user", access.GetClaim("scp").Value);
        Assert.Equal(webApp, access.GetClaim("azp").Value);
        Assert.Equal("0", access.GetClaim("azpacr").Value);

        // The code works once.
        var again = await TokenAsync(PathOf(metadata.TokenEndpoint), new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = webApp, ["code"] = query["code"].ToString(), ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        }, HttpStatusCode.BadRequest);
        Assert.Equal("invalid_grant", (string?)again["error"]);
        Assert.Equal(70008, (int)again["error_codes"]![0]!);
        Assert.StartsWith("AADSTS70008:", (string?)again["error_description"]);

        // Refresh for another API scope (Graph), as MSAL does.
        var refreshed = await TokenAsync(PathOf(metadata.TokenEndpoint), new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = webApp, ["refresh_token"] = (string)tokens["refresh_token"]!, ["scope"] = "User.Read offline_access openid",
        });
        var graph = new JsonWebToken((string)refreshed["access_token"]!);
        Assert.Equal(DevEcho.Server.Identity.Templates.EntraIdTemplate.GraphAppId, graph.Audiences.Single());
        Assert.Equal("1.0", graph.GetClaim("ver").Value);
    }

    [Fact]
    public async Task Entra_tokens_pass_the_issuer_validator_microsoft_identity_web_uses()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var worker = AppId(provider, "Background worker");
        var api = AppId(provider, "API");
        var authority = $"http://localhost/admin/idp/entra/{tenant}/v2.0";
        var tokens = await TokenAsync($"/admin/idp/entra/{tenant}/oauth2/v2.0/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = worker, ["client_secret"] = "anything", ["scope"] = $"api://{api}/.default",
        });
        var token = new JsonWebToken((string)tokens["access_token"]!);
        Assert.Equal("app", token.GetClaim("idtyp").Value);
        Assert.Contains("Data.Read.All", token.GetPayloadValue<List<string>>("roles"));
        Assert.Equal(api, token.Audiences.Single());

        // JwtBearer and the OIDC handler put the metadata's issuer into ValidIssuers before Microsoft.Identity.Web's
        // AadIssuerValidator runs, so it never fetches metadata itself (which it would only do over https).
        var metadata = await MetadataAsync(authority + "/.well-known/openid-configuration");
        var validator = AadIssuerValidator.GetAadIssuerValidator(authority, _factory.CreateClient());
        Assert.Equal(token.Issuer, validator.Validate(token.Issuer, token, new TokenValidationParameters { ValidIssuers = [metadata.Issuer] }));

        // Multi-tenant apps validate against the common endpoint's {tenantid} template.
        var commonMetadata = await MetadataAsync("http://localhost/admin/idp/entra/common/v2.0/.well-known/openid-configuration");
        Assert.Equal(token.Issuer, validator.Validate(token.Issuer, token, new TokenValidationParameters { ValidIssuers = [commonMetadata.Issuer] }));
        Assert.Equal("http://localhost/admin/idp/entra/{tenantid}/v2.0", commonMetadata.Issuer);
    }

    [Fact]
    public async Task Entra_client_credentials_without_default_scope_fails_like_entra()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var error = await TokenAsync($"/admin/idp/entra/{tenant}/oauth2/v2.0/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = AppId(provider, "Background worker"), ["scope"] = "api://whatever/read",
        }, HttpStatusCode.BadRequest);
        Assert.Equal("invalid_scope", (string?)error["error"]);
        Assert.Equal(1002012, (int)error["error_codes"]![0]!);
        Assert.NotNull(error["trace_id"]);
    }

    [Fact]
    public async Task Entra_v1_endpoint_issues_v1_tokens_for_v1_apis()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var tokens = await TokenAsync($"/admin/idp/entra/{tenant}/oauth2/token", new()
        {
            ["grant_type"] = "password", ["client_id"] = AppId(provider, "Web app"), ["username"] = (string)UserNamed(provider, "Sam Developer")["username"]!,
            ["password"] = "not checked", ["resource"] = "https://graph.microsoft.com",
        });
        var access = new JsonWebToken((string)tokens["access_token"]!);
        Assert.Equal($"http://localhost/admin/idp/entra/{tenant}/", access.Issuer);
        Assert.Equal("1.0", access.GetClaim("ver").Value);
        Assert.NotNull(tokens["expires_on"]);
        var metadata = await MetadataAsync($"http://localhost/admin/idp/entra/{tenant}/.well-known/openid-configuration");
        Assert.Equal(access.Issuer, metadata.Issuer);
    }

    [Fact]
    public async Task Prompt_none_needs_a_remembered_user()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var webApp = AppId(provider, "Web app");
        string Authorize(string? prompt) => QueryHelpers.AddQueryString($"/admin/idp/entra/{tenant}/oauth2/v2.0/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = webApp, ["response_type"] = "code", ["redirect_uri"] = "http://localhost:3000/cb", ["scope"] = "openid", ["prompt"] = prompt, ["state"] = "x",
        }.Where(p => p.Value is not null));

        var silent = await _client.GetAsync(Authorize("none"), Ct);
        Assert.Equal(HttpStatusCode.Redirect, silent.StatusCode);
        Assert.Equal("login_required", QueryHelpers.ParseQuery(silent.Headers.Location!.Query)["error"].ToString());

        await SignInAsync(Authorize(null), (string)UserNamed(provider, "Riley Reader")["id"]!);
        silent = await _client.GetAsync(Authorize("none"), Ct);
        Assert.Equal(HttpStatusCode.Redirect, silent.StatusCode);
        Assert.True(QueryHelpers.ParseQuery(silent.Headers.Location!.Query).ContainsKey("code"));
    }

    [Fact]
    public async Task Disabled_user_gets_an_error_and_unknown_redirect_is_refused_when_listed()
    {
        var provider = await CreateProviderAsync("entra-id");
        var tenant = (string)provider["tenant"]!;
        var webApp = AppId(provider, "Web app");
        var back = await SignInAsync(QueryHelpers.AddQueryString($"/admin/idp/entra/{tenant}/oauth2/v2.0/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = webApp, ["response_type"] = "code", ["redirect_uri"] = "http://localhost:3000/cb", ["scope"] = "openid",
        }), (string)UserNamed(provider, "Casey Blocked")["id"]!, expectProblem: true);
        Assert.Equal("access_denied", QueryHelpers.ParseQuery(back.Query)["error"].ToString());
        Assert.StartsWith("AADSTS50057", QueryHelpers.ParseQuery(back.Query)["error_description"].ToString());

        // Give the app a redirect list: other addresses now get an error page instead of a redirect.
        var config = provider["config"]!.AsObject();
        config["apps"]![0]!["redirectUris"] = new JsonArray("https://localhost:5001/signin-oidc");
        var saved = await _client.PutAsJsonAsync($"/admin/api/identity/providers/{provider["id"]}", new { name = "Entra", slug = "entra", enabled = true, config }, Ct);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Ct));
        var refused = await _client.GetAsync(QueryHelpers.AddQueryString($"/admin/idp/entra/{tenant}/oauth2/v2.0/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = webApp, ["response_type"] = "code", ["redirect_uri"] = "http://localhost:3000/cb", ["scope"] = "openid",
        }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("AADSTS50011", await refused.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("auth0")]
    [InlineData("okta")]
    [InlineData("keycloak")]
    [InlineData("google")]
    [InlineData("cognito")]
    [InlineData("generic-oidc")]
    public async Task Every_oidc_template_signs_in_and_its_tokens_validate_against_its_discovery(string template)
    {
        var provider = await CreateProviderAsync(template);
        var metadata = await MetadataAsync((string)provider["endpoints"]!["discovery"]!);
        var clientId = (string)provider["config"]!["apps"]![0]!["clientId"]!;
        var user = UserNamed(provider, "Alex Admin");
        var redirect = "http://localhost:3000/callback";
        var (verifier, challenge) = Pkce();
        var back = await SignInAsync(QueryHelpers.AddQueryString(PathOf(metadata.AuthorizationEndpoint), new Dictionary<string, string?>
        {
            ["client_id"] = clientId, ["response_type"] = "code", ["redirect_uri"] = redirect, ["scope"] = "openid profile email offline_access",
            ["nonce"] = "abc", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
        }), (string)user["id"]!);
        var code = QueryHelpers.ParseQuery(back.Query)["code"].ToString();
        var tokens = await TokenAsync(PathOf(metadata.TokenEndpoint), new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        });
        var id = await ValidateAsync((string)tokens["id_token"]!, metadata, clientId);
        Assert.Equal("abc", id.GetClaim("nonce").Value);
        Assert.Equal(id.GetClaim("at_hash").Value, IdentityTokens.HalfHash((string)tokens["access_token"]!));

        using var userInfo = new HttpRequestMessage(HttpMethod.Get, PathOf(metadata.UserInfoEndpoint));
        userInfo.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (string)tokens["access_token"]!);
        var info = await _client.SendAsync(userInfo, Ct);
        var infoBody = await info.Content.ReadAsStringAsync(Ct);
        Assert.True(info.IsSuccessStatusCode, infoBody);
        Assert.Equal(id.Subject, (string?)JsonNode.Parse(infoBody)!["sub"]);
    }

    [Theory]
    [InlineData("entra-id")]
    [InlineData("keycloak")]
    [InlineData("generic-saml")]
    public async Task Saml_sign_in_posts_a_signed_assertion_to_the_service_provider(string template)
    {
        var provider = await CreateProviderAsync(template);
        var metadataUrl = (string)provider["endpoints"]!["samlMetadata"]!;
        var metadataXml = await _client.GetStringAsync(PathOf(metadataUrl), Ct);
        var metadata = new XmlDocument();
        metadata.LoadXml(metadataXml);
        var ns = new XmlNamespaceManager(metadata.NameTable);
        ns.AddNamespace("md", "urn:oasis:names:tc:SAML:2.0:metadata");
        ns.AddNamespace("ds", "http://www.w3.org/2000/09/xmldsig#");
        var sso = metadata.SelectSingleNode("//md:SingleSignOnService[@Binding='urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect']/@Location", ns)!.Value!;
        var entityId = metadata.DocumentElement!.GetAttribute("entityID");
        var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(metadata.SelectSingleNode("//ds:X509Certificate", ns)!.InnerText));

        var acs = "https://localhost:5001/Saml2/Acs";
        var authnRequest = $"""<samlp:AuthnRequest xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_req1" Version="2.0" IssueInstant="2026-01-01T00:00:00Z" AssertionConsumerServiceURL="{acs}"><saml:Issuer>urn:example:saml-app</saml:Issuer></samlp:AuthnRequest>""";
        using var buffer = new MemoryStream();
        await using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            await deflate.WriteAsync(Encoding.UTF8.GetBytes(authnRequest), Ct);
        }

        var start = QueryHelpers.AddQueryString(PathOf(sso), new Dictionary<string, string?> { ["SAMLRequest"] = Convert.ToBase64String(buffer.ToArray()), ["RelayState"] = "rs" });
        var redirect = await _client.GetAsync(start, Ct);
        Assert.True(redirect.StatusCode == HttpStatusCode.Redirect, await redirect.Content.ReadAsStringAsync(Ct));
        var requestId = redirect.Headers.Location!.OriginalString["/admin/sign-in/".Length..];
        var user = UserNamed(provider, "Alex Admin");

        var preview = await _client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/sign-in/{requestId}/preview?userId={user["id"]}", Ct);
        Assert.Equal(acs, (string?)preview!["saml"]!["recipient"]);

        var chosen = await _client.PostAsJsonAsync($"/admin/api/identity/sign-in/{requestId}", new { userId = (string)user["id"]! }, Ct);
        var next = (string)(await chosen.Content.ReadFromJsonAsync<JsonObject>(Ct))!["url"]!;
        var page = await _client.GetStringAsync(next, Ct);
        Assert.Contains($"action=\"{acs}\"", page);
        var samlResponse = WebUtility.HtmlDecode(SamlResponseField().Match(page).Groups[1].Value);
        Assert.Contains("name=\"RelayState\" value=\"rs\"", page);

        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(Encoding.UTF8.GetString(Convert.FromBase64String(samlResponse)));
        Assert.Equal("_req1", doc.DocumentElement!.GetAttribute("InResponseTo"));
        var assertion = (XmlElement)doc.GetElementsByTagName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!;
        var signature = (XmlElement)assertion.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
        var signedXml = new SignedXml(assertion);
        signedXml.LoadXml(signature);
        Assert.True(signedXml.CheckSignature(certificate, verifySignatureOnly: true));
        Assert.Equal(entityId, assertion.GetElementsByTagName("Issuer", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!.InnerText);
        Assert.Equal("urn:example:saml-app", doc.GetElementsByTagName("Audience", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!.InnerText);
        Assert.Contains((string)user["username"]!, doc.GetElementsByTagName("NameID", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!.InnerText);

        var result = SamlProtocol.ReadResponse(samlResponse, new SigningMaterialStub(certificate).Material);
        Assert.True(result.SignaturesValid);
        Assert.Equal(2, result.Signatures);
    }

    /// <summary>Wraps a public certificate so ReadResponse can check signatures with it.</summary>
    [Fact]
    public async Task Identity_check_step_accepts_only_this_providers_tokens_and_checks_groups_roles_and_claims()
    {
        var entra = await CreateProviderAsync("entra-id");
        var keycloak = await CreateProviderAsync("keycloak");
        var tenant = (string)entra["tenant"]!;
        var apiId = AppId(entra, "API");

        await _client.CreateFlowAsync(Flow("Admins only", "GET", "/secure/admin", CatchAll(Status(),
            Step("identity-check", new
            {
                provider = "entra", audience = apiId, groups = "App Admins", roles = "Admin", scopes = "access_as_user", match = "all",
                claims = new[] { new { name = "tid", value = tenant } }, onFailure = "stop",
            }),
            Body("{{ vars.identity.name }}|{{ vars.identity.groups | array.join ',' }}|{{ vars.identity.roles | array.join ',' }}"))));
        await _client.CreateFlowAsync(Flow("Report", "GET", "/secure/report", CatchAll(Status(),
            Step("identity-check", new { provider = "entra", roles = "Admin, Writer", match = "any", onFailure = "continue" }),
            Body("{{ vars.identity.ok }}|{{ vars.identity.status }}|{{ vars.identity.username }}"))));

        async Task<string> EntraToken(string user) => (string)(await TokenAsync($"/admin/idp/entra/{tenant}/oauth2/v2.0/token", new()
        {
            ["grant_type"] = "password", ["client_id"] = apiId, ["username"] = user, ["scope"] = $"api://{apiId}/access_as_user",
        }))["access_token"]!;

        async Task<HttpResponseMessage> Call(string path, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await _client.SendAsync(request, Ct);
        }

        var alex = (string)UserNamed(entra, "Alex Admin")["username"]!;
        var sam = (string)UserNamed(entra, "Sam Developer")["username"]!;
        var riley = (string)UserNamed(entra, "Riley Reader")["username"]!;

        var ok = await Call("/secure/admin", await EntraToken(alex));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Alex Admin|App Admins,Developers|Admin", await ok.Content.ReadAsStringAsync(Ct));

        var forbidden = await Call("/secure/admin", await EntraToken(sam));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains("Missing group: App Admins", await forbidden.Content.ReadAsStringAsync(Ct));

        var missing = await Call("/secure/admin", null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Contains("Missing Bearer token", await missing.Content.ReadAsStringAsync(Ct));

        // A token from another provider (even a real-looking one) is refused: only this provider's key is trusted.
        var keycloakToken = (string)(await TokenAsync("/admin/idp/keycloak/realms/dev/protocol/openid-connect/token", new()
        {
            ["grant_type"] = "password", ["client_id"] = AppId(keycloak, "Web app"), ["username"] = (string)UserNamed(keycloak, "Alex Admin")["username"]!, ["scope"] = "openid",
        }))["access_token"]!;
        var foreign = await Call("/secure/admin", keycloakToken);
        Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
        Assert.Contains("wasn't issued by", await foreign.Content.ReadAsStringAsync(Ct));

        // A token from this provider but for another app is refused too.
        var webToken = (string)(await TokenAsync($"/admin/idp/entra/{tenant}/oauth2/v2.0/token", new()
        {
            ["grant_type"] = "password", ["client_id"] = AppId(entra, "Web app"), ["username"] = alex, ["scope"] = "openid profile",
        }))["id_token"]!;
        var otherApp = await Call("/secure/admin", webToken);
        Assert.Equal(HttpStatusCode.Unauthorized, otherApp.StatusCode);
        Assert.Contains($"not {apiId}", await otherApp.Content.ReadAsStringAsync(Ct));

        // Any one role of the list will do, and "continue" leaves the decision to later steps.
        Assert.Equal($"true|200|{sam}", await (await Call("/secure/report", await EntraToken(sam))).Content.ReadAsStringAsync(Ct));
        Assert.Equal($"false|403|{riley}", await (await Call("/secure/report", await EntraToken(riley))).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Identity_check_step_settings_are_validated()
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/validate", Flow("Bad", "GET", "/bad", CatchAll(Status(),
            Step("identity-check", new { provider = "Not A Slug", claims = new[] { new { name = "", value = "x" } } }), Body("x"))), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("slug", body);
        Assert.Contains("claim name", body);
    }

    private sealed class SigningMaterialStub(X509Certificate2 certificate)
    {
        public SigningMaterial Material { get; } = new()
        {
            Certificate = certificate,
            KeyId = "test",
            Credentials = new SigningCredentials(new X509SecurityKey(certificate), SecurityAlgorithms.RsaSha256),
            ValidationKey = new X509SecurityKey(certificate),
        };
    }

    [GeneratedRegex("name=\"SAMLResponse\" value=\"([^\"]+)\"")]
    private static partial Regex SamlResponseField();

    [Fact]
    public async Task Provider_endpoints_answer_any_host_name_but_the_admin_api_does_not()
    {
        await CreateProviderAsync("generic-oidc");
        using var idp = new HttpRequestMessage(HttpMethod.Get, "/admin/idp/oidc/.well-known/openid-configuration");
        idp.Headers.Host = "devecho";
        var discovery = await _client.SendAsync(idp, Ct);
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        Assert.StartsWith("http://devecho/admin/idp/oidc", (string?)(await discovery.Content.ReadFromJsonAsync<JsonObject>(Ct))!["token_endpoint"]);

        using var admin = new HttpRequestMessage(HttpMethod.Get, "/admin/api/identity/providers");
        admin.Headers.Host = "devecho";
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task Public_base_url_moves_issuer_and_browser_endpoints_but_not_back_channel()
    {
        var provider = await CreateProviderAsync("generic-oidc");
        var config = provider["config"]!.AsObject();
        config["settings"]!["publicBaseUrl"] = "http://localhost:5080";
        var saved = await _client.PutAsJsonAsync($"/admin/api/identity/providers/{provider["id"]}", new { name = "OIDC", slug = "oidc", enabled = true, config }, Ct);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Ct));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/idp/oidc/.well-known/openid-configuration");
        request.Headers.Host = "devecho:8080";
        var doc = (await (await _client.SendAsync(request, Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("http://localhost:5080/admin/idp/oidc", (string?)doc["issuer"]);
        Assert.Equal("http://localhost:5080/admin/idp/oidc/authorize", (string?)doc["authorization_endpoint"]);
        Assert.Equal("http://devecho:8080/admin/idp/oidc/token", (string?)doc["token_endpoint"]);
    }

    [Fact]
    public async Task Saving_checks_the_provider_and_reports_fields()
    {
        var provider = await CreateProviderAsync("generic-oidc");
        var config = provider["config"]!.AsObject();
        config["users"]![1]!["username"] = (string)config["users"]![0]!["username"]!;
        config["apps"]![0]!["redirectUris"] = new JsonArray("not a url");
        config["settings"]!["tokenLifetimeMinutes"] = 0;
        var saved = await _client.PutAsJsonAsync($"/admin/api/identity/providers/{provider["id"]}", new { name = "", slug = "Bad Slug", enabled = true, config }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        var errors = (await saved.Content.ReadFromJsonAsync<JsonObject>(Ct))!["errors"]!.AsObject();
        Assert.True(errors.ContainsKey("name"));
        Assert.True(errors.ContainsKey("slug"));
        Assert.True(errors.ContainsKey("users[1].username"));
        Assert.True(errors.ContainsKey("apps[0].redirectUris"));
        Assert.True(errors.ContainsKey("settings.tokenLifetimeMinutes"));
    }

    [Fact]
    public async Task Export_then_import_makes_a_copy_with_a_new_address()
    {
        var provider = await CreateProviderAsync("keycloak");
        var exported = await _client.GetStringAsync($"/admin/api/identity/providers/{provider["id"]}/export", Ct);
        var imported = await _client.PostAsync("/admin/api/identity/providers/import", new StringContent(exported, Encoding.UTF8, "application/json"), Ct);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(Ct));
        var created = (await imported.Content.ReadFromJsonAsync<JsonArray>(Ct))!.Single()!;
        Assert.Equal("keycloak-2", (string?)created["slug"]);
        Assert.Equal(4, (int)created["users"]!);
    }

    private async Task<JsonArray> ExportAsync(params string[] ids)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/identity/providers/export", new { ids }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonArray>(Ct))!;
    }

    [Fact]
    public async Task Export_takes_the_picked_providers_or_all_of_them()
    {
        var entra = await CreateProviderAsync("entra-id");
        var okta = await CreateProviderAsync("okta");
        await CreateProviderAsync("auth0");

        var picked = await ExportAsync((string)entra["id"]!, (string)okta["id"]!);
        Assert.Equal(["entra", "okta"], picked.Select(p => (string)p!["slug"]!).Order());
        Assert.Equal(3, (await ExportAsync()).Count);

        var gone = await _client.PostAsJsonAsync("/admin/api/identity/providers/export", new { ids = new[] { Guid.NewGuid() } }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task Exported_providers_come_back_the_same_after_an_import()
    {
        var entra = await CreateProviderAsync("entra-id");
        entra["config"]!["apps"]![0]!["clientSecret"] = "made-up-secret";
        var saved = await _client.PutAsJsonAsync($"/admin/api/identity/providers/{entra["id"]}",
            new { name = "Staff", slug = "entra", enabled = false, config = entra["config"] }, Ct);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Ct));
        var saml = await CreateProviderAsync("generic-saml");

        var before = await ExportAsync();
        Assert.Contains("made-up-secret", before.ToJsonString());
        foreach (var id in new[] { entra["id"], saml["id"] })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/admin/api/identity/providers/{id}", Ct)).StatusCode);
        }

        var imported = await _client.PostAsJsonAsync("/admin/api/identity/providers/import", before, Ct);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(Ct));
        Assert.True(JsonNode.DeepEquals(before, await ExportAsync()));
    }

    [Fact]
    public async Task Import_gives_every_provider_in_the_file_its_own_address()
    {
        await CreateProviderAsync("entra-id");
        await CreateProviderAsync("entra-id");
        var file = await ExportAsync();
        var second = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/identity/providers", Ct))!.Single(p => (string?)p!["slug"] == "entra-2")!;
        await _client.DeleteAsync($"/admin/api/identity/providers/{second["id"]}", Ct);

        // "entra" is taken and becomes "entra-2", which the file's own "entra-2" must not get as well.
        var imported = await _client.PostAsJsonAsync("/admin/api/identity/providers/import", file, Ct);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(Ct));
        var slugs = (await imported.Content.ReadFromJsonAsync<JsonArray>(Ct))!.Select(p => (string)p!["slug"]!).ToList();
        Assert.Equal(["entra-2", "entra-2-2"], slugs.Order());
    }
}

public sealed class IdentitySeedTests : IDisposable
{
    private readonly string _seedFile = Path.Combine(Path.GetTempPath(), $"identity-seed-{Guid.NewGuid():N}.json");
    private readonly DevEchoFactory _factory;

    public IdentitySeedTests()
    {
        File.WriteAllText(_seedFile, """
            [
              {
                "name": "Corporate Entra",
                "slug": "corp",
                "template": "entra-id",
                "enabled": true,
                "config": {
                  "settings": { "tenant": "11111111-2222-3333-4444-555555555555", "domain": "corp.example" },
                  "groups": [ { "id": "aaaaaaaa-0000-0000-0000-000000000001", "name": "Admins" } ],
                  "users": [ { "username": "pat@corp.example", "displayName": "Pat", "groups": [ "Admins" ], "roles": [ "Admin" ] } ],
                  "apps": [ { "clientId": "22222222-0000-0000-0000-000000000001", "name": "Web" } ]
                }
              }
            ]
            """);
        _factory = new DevEchoFactory { ExtraSettings = { ["DevEcho:IdentitySeedFile"] = _seedFile, ["DevEcho:SeedMode"] = "replace" } };
    }

    public void Dispose()
    {
        _factory.Dispose();
        File.Delete(_seedFile);
    }

    [Fact]
    public async Task Seed_file_creates_providers_and_turns_group_names_into_ids()
    {
        var client = _factory.CreateClient();
        var list = await client.GetFromJsonAsync<JsonArray>("/admin/api/identity/providers", TestContext.Current.CancellationToken);
        var corp = list!.Single()!;
        Assert.Equal("corp", (string?)corp["slug"]);
        var provider = await client.GetFromJsonAsync<JsonObject>($"/admin/api/identity/providers/{corp["id"]}", TestContext.Current.CancellationToken);
        Assert.Equal("aaaaaaaa-0000-0000-0000-000000000001", (string?)provider!["config"]!["users"]![0]!["groups"]![0]);
        Assert.Equal("11111111-2222-3333-4444-555555555555", (string?)provider["tenant"]);

        var tokens = await client.PostAsync("/admin/idp/corp/corp.example/oauth2/v2.0/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password", ["client_id"] = "22222222-0000-0000-0000-000000000001", ["username"] = "pat@corp.example", ["scope"] = "openid",
        }), TestContext.Current.CancellationToken);
        Assert.True(tokens.IsSuccessStatusCode, await tokens.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
