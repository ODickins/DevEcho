using System.Text.Json.Nodes;
using DevEcho.Server.Identity.Templates;

namespace DevEcho.Server.Identity;

/// <summary>
/// The providers' public endpoints at {AdminPath}/idp/{slug}/... Apps and browsers call these, so they skip the admin
/// host check (a container calls us by its service name) and allow cross-origin calls (SPAs redeem codes with fetch).
/// </summary>
public static class IdentityEndpoints
{
    public const string AnswerSegment = "_answer/";

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app, string adminPath)
    {
        app.MapMethods(adminPath + "/idp/{slug}/{**rest}", ["GET", "POST", "OPTIONS", "HEAD"], HandleAsync);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http, string slug, string? rest, IdentityStore store, OidcProtocol oidc, SamlProtocol saml, IdentityRuntime runtime)
    {
        AllowCrossOrigin(http);
        if (HttpMethods.IsOptions(http.Request.Method))
        {
            return Results.NoContent();
        }

        var found = await store.FindBySlugAsync(slug, http.RequestAborted);
        if (found is not { } loaded || !loaded.Entity.Enabled)
        {
            return Results.Json(new { error = "not_found", error_description = found is null
                ? $"There's no identity provider called '{slug}'. Create it on the Identity page."
                : $"The identity provider '{slug}' is switched off." }, statusCode: 404);
        }

        var p = store.Context(loaded.Entity, loaded.Config, http.Request);

        // The sign-in page hands the browser here to deliver the answer (a redirect, or a form posted to the app).
        if (rest?.StartsWith(AnswerSegment, StringComparison.Ordinal) == true)
        {
            return Guid.TryParse(rest[AnswerSegment.Length..], out var answerId) && runtime.TakeAnswer(answerId) is { } answer
                ? answer.ToResult()
                : Results.Content(OidcProtocol.SimplePage("This sign-in has finished", "<p>This sign-in was already used or took too long. Start it again from your app.</p>"),
                    "text/html; charset=utf-8", statusCode: 410);
        }

        var match = p.Template.Match(rest ?? string.Empty);
        if (match is null)
        {
            var known = Enum.GetValues<IdentityEndpoint>()
                .Select(e => { try { return p.Template.PathOf(e, p); } catch (ArgumentOutOfRangeException) { return null; } })
                .Where(path => path is not null)
                .Distinct();
            return Results.Json(new
            {
                error = "not_found",
                error_description = $"{p.Template.Name} has no endpoint at '{rest}'. Endpoints: {string.Join(", ", known)}.",
            }, statusCode: 404);
        }

        if (!p.Template.AcceptsTenant(p, match.Tenant))
        {
            return p.Template is EntraIdTemplate
                ? OidcProtocol.TokenError(p, "invalid_tenant", $"AADSTS90002: Tenant '{match.Tenant}' not found. Use the tenant ID {p.Tenant}, the domain, or common.", 90002, 400)
                : Results.Json(new { error = "not_found", error_description = $"Unknown {p.Template.TenantLabel?.ToLowerInvariant() ?? "tenant"} '{match.Tenant}'. Use '{p.Tenant}'." }, statusCode: 404);
        }

        try
        {
            switch (match.Endpoint)
            {
                case IdentityEndpoint.Discovery:
                    return Results.Json(p.Template.Discovery(p, match));
                case IdentityEndpoint.Jwks:
                    return Results.Json(new JsonObject
                    {
                        ["keys"] = new JsonArray(p.Keys.Jwk(p.Template is EntraIdTemplate ? p.Template.Issuer(p, match.V1) : null)),
                    });
                case IdentityEndpoint.InstanceDiscovery:
                    return Results.Json(EntraIdTemplate.InstanceDiscovery(p, http.Request));
                case IdentityEndpoint.Authorize when p.Template.SupportsOidc:
                    return await oidc.AuthorizeAsync(p, match, http);
                case IdentityEndpoint.Token when p.Template.SupportsOidc:
                    return await oidc.TokenAsync(p, match, http);
                case IdentityEndpoint.UserInfo:
                    return await oidc.UserInfoAsync(p, http);
                case IdentityEndpoint.Introspect:
                    return await oidc.IntrospectAsync(p, http);
                case IdentityEndpoint.Revoke:
                    return Results.Ok();
                case IdentityEndpoint.Logout:
                    return oidc.Logout(p, http, await OidcProtocol.ReadParametersAsync(http.Request));
                case IdentityEndpoint.SamlMetadata when p.Template.SupportsSaml:
                    return Results.Content(SamlProtocol.MetadataXml(p), "application/samlmetadata+xml; charset=utf-8");
                case IdentityEndpoint.SamlSso when p.Template.SupportsSaml:
                    return await saml.SsoAsync(p, http);
                default:
                    return Results.Json(new { error = "not_found", error_description = $"This provider doesn't offer {match.Endpoint}." }, statusCode: 404);
            }
        }
        catch (IdentityProtocolException e)
        {
            runtime.Record(p.Entity.Id, "Refused", null, null, e.Message, failed: true);
            return OidcProtocol.TokenError(p, e.Error, e.Message, e.EntraCode, e.Status);
        }
    }

    private static void AllowCrossOrigin(HttpContext http)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (origin.Length == 0)
        {
            return;
        }

        var headers = http.Response.Headers;
        headers.AccessControlAllowOrigin = origin;
        headers.Vary = "Origin";
        headers.AccessControlAllowMethods = "GET, POST, OPTIONS";
        headers.AccessControlAllowHeaders = http.Request.Headers.AccessControlRequestHeaders.ToString() is { Length: > 0 } asked ? asked : "*";
        headers.AccessControlMaxAge = "600";
    }
}
