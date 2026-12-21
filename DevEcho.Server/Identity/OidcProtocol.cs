using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Identity.Templates;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;

namespace DevEcho.Server.Identity;

/// <summary>How a finished sign-in goes back to the app: a redirect, or a form the browser posts.</summary>
public sealed record SignInAnswer(string Method, string Url, Dictionary<string, string> Fields)
{
    public const string Redirect = "redirect";
    public const string Post = "post";

    public static SignInAnswer RedirectTo(string url) => new(Redirect, url, []);

    /// <summary>Sends the answer from the server: a 302, or a page that posts the form straight away.</summary>
    public IResult ToResult() => Method == Redirect
        ? Results.Redirect(Url)
        : Results.Content(AutoPostPage(Url, Fields), "text/html; charset=utf-8");

    public static string AutoPostPage(string action, IReadOnlyDictionary<string, string> fields)
    {
        var html = new StringBuilder();
        html.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Signing you in…</title></head>")
            .Append("<body onload=\"document.forms[0].submit()\"><form method=\"post\" action=\"")
            .Append(WebUtility.HtmlEncode(action)).Append("\">");
        foreach (var (name, value) in fields)
        {
            html.Append("<input type=\"hidden\" name=\"").Append(WebUtility.HtmlEncode(name))
                .Append("\" value=\"").Append(WebUtility.HtmlEncode(value)).Append("\">");
        }

        html.Append("<noscript><p>Script is off, so press Continue.</p><button type=\"submit\">Continue</button></noscript></form></body></html>");
        return html.ToString();
    }
}

/// <summary>OpenID Connect and OAuth 2.0: authorize, token, userinfo, logout, revoke, introspect.</summary>
public sealed class OidcProtocol(IdentityRuntime runtime, IdentityTokens tokens)
{
    private static readonly string[] BlockedSchemes = ["javascript", "data", "vbscript", "file"];

    public const string RememberCookiePrefix = "devecho_idp_";

    /// <summary>Client id the admin UI's "Try sign-in" uses when the provider has no apps.</summary>
    public const string TestClientId = "devecho-try";

    // ---------- authorize ----------

    public async Task<IResult> AuthorizeAsync(ProviderContext p, EndpointMatch match, HttpContext http)
    {
        var form = await ReadParametersAsync(http.Request);
        string? Get(string name) => form.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var clientId = Get("client_id");
        if (clientId is null)
        {
            return ErrorPage(p, "The request has no client_id.", 900144, "AADSTS900144: The request body must contain the following parameter: 'client_id'.");
        }

        var app = p.FindApp(clientId);
        var rawRedirect = Get("redirect_uri");
        var isTest = rawRedirect is not null && IsTestRedirect(p, rawRedirect);
        if (app is null && !p.Settings.AcceptUnknownApps && !isTest)
        {
            return ErrorPage(p, $"We don't know an app with client ID '{clientId}'. Add it under Apps, or switch on \"Accept unknown apps\".", 700016,
                $"AADSTS700016: Application with identifier '{clientId}' was not found in the directory '{p.Tenant}'.");
        }

        var redirectUri = Get("redirect_uri");
        if (redirectUri is null && app is { RedirectUris.Count: 1 })
        {
            redirectUri = app.RedirectUris[0];
        }

        if (redirectUri is null || !Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect) || BlockedSchemes.Contains(redirect.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            return ErrorPage(p, "The request has no usable redirect_uri.", 900144, "AADSTS900144: The request body must contain the following parameter: 'redirect_uri'.");
        }

        if (!isTest && app is { RedirectUris.Count: > 0 } && !app.RedirectUris.Any(u => string.Equals(u.Trim(), redirectUri, StringComparison.OrdinalIgnoreCase)))
        {
            return ErrorPage(p, $"The redirect URI '{redirectUri}' isn't one of the app's redirect URIs. Add it to the app, or clear the app's list to allow any address.", 50011,
                $"AADSTS50011: The redirect URI '{redirectUri}' specified in the request does not match the redirect URIs configured for the application '{clientId}'.");
        }

        var responseType = NormalizeResponseType(Get("response_type") ?? "code");
        var state = Get("state");
        var hybridOrImplicit = responseType.Contains("token", StringComparison.Ordinal);
        var responseMode = Get("response_mode") ?? (hybridOrImplicit ? "fragment" : "query");
        if (responseMode is not ("query" or "fragment" or "form_post"))
        {
            responseMode = hybridOrImplicit ? "fragment" : "query";
        }

        var scopes = SplitScopes(Get("scope"));
        if (responseType.Split(' ').Any(t => t is not ("code" or "id_token" or "token")))
        {
            return Deliver(redirectUri, responseMode, ErrorFields(p, "unsupported_response_type", $"The response type '{responseType}' isn't supported.", 70021, state)).ToResult();
        }

        if (responseType.Contains("id_token", StringComparison.Ordinal) && !scopes.Contains("openid"))
        {
            return Deliver(redirectUri, responseMode, ErrorFields(p, "invalid_request", "An id_token needs the openid scope.", 70011, state)).ToResult();
        }

        var pending = runtime.Add(new PendingSignIn
        {
            ProviderId = p.Entity.Id,
            Slug = p.Entity.Slug,
            Protocol = IdentityProtocols.Oidc,
            CreatedAt = runtime.Now,
            ClientId = clientId,
            RedirectUri = redirectUri,
            ResponseType = responseType,
            ResponseMode = responseMode,
            State = state,
            Nonce = Get("nonce"),
            Scopes = scopes,
            CodeChallenge = Get("code_challenge"),
            CodeChallengeMethod = Get("code_challenge_method"),
            V1 = match.V1,
            Resource = Get("resource") ?? Get("audience"),
            TenantSegment = match.Tenant,
            LoginHint = Get("login_hint"),
            IsTest = isTest,
        });

        var prompt = Get("prompt");
        if (prompt == "none")
        {
            // Silent sign-in (MSAL's hidden iframe, oidc-client's silent renew): only if we remember someone.
            var remembered = p.Settings.RememberLastUser ? p.FindUser(RememberedUserId(http, p)) : null;
            runtime.Remove(pending.Id);
            if (remembered is null || remembered.Disabled)
            {
                return Deliver(redirectUri, responseMode, ErrorFields(p, "login_required",
                    "We don't remember anyone for silent sign-in (prompt=none). Sign in once with the picker first.", 50058, state)).ToResult();
            }

            return Complete(p, pending, remembered).ToResult();
        }

        return Results.Redirect($"{AdminPathOf(p)}/sign-in/{pending.Id}");
    }

    public static string AdminPathOf(ProviderContext p)
    {
        var path = new Uri(p.RequestBase).AbsolutePath;
        return path[..path.LastIndexOf("/idp/", StringComparison.Ordinal)];
    }

    /// <summary>Our own test page is the redirect address ("Try sign-in" in the admin UI).</summary>
    private static bool IsTestRedirect(ProviderContext p, string redirectUri) =>
        redirectUri.Contains(AdminPathOf(p) + "/identity/", StringComparison.OrdinalIgnoreCase) && redirectUri.EndsWith("/try", StringComparison.OrdinalIgnoreCase);

    public static string? RememberedUserId(HttpContext http, ProviderContext p, IdentityRuntime runtime) =>
        runtime.UnprotectRemembered(http.Request.Cookies[RememberCookiePrefix + p.Entity.Slug]);

    private string? RememberedUserId(HttpContext http, ProviderContext p) => RememberedUserId(http, p, runtime);

    /// <summary>Finishes a sign-in for the chosen user and builds the answer for the app.</summary>
    public SignInAnswer Complete(ProviderContext p, PendingSignIn pending, MockUser user)
    {
        if (user.Disabled)
        {
            runtime.Record(p.Entity.Id, "Sign-in refused", user.DisplayName, AppName(p, pending.ClientId), "Account disabled", failed: true);
            return Deliver(pending.RedirectUri, pending.ResponseMode, ErrorFields(p, "access_denied",
                "The user account is disabled.", 50057, pending.State));
        }

        var authTime = runtime.Now;
        var sessionId = Guid.NewGuid().ToString();
        var fields = new Dictionary<string, string>();
        var types = pending.ResponseType.Split(' ');
        var request = ClaimsFor(p, pending, user, authTime, sessionId, clientAuthenticated: false);

        string? code = null;
        if (types.Contains("code"))
        {
            code = runtime.IssueCode(new AuthorizationCode
            {
                ProviderId = p.Entity.Id,
                ClientId = pending.ClientId,
                RedirectUri = pending.RedirectUri,
                UserId = user.Id,
                Scopes = pending.Scopes,
                Nonce = pending.Nonce,
                CodeChallenge = pending.CodeChallenge,
                CodeChallengeMethod = pending.CodeChallengeMethod,
                V1 = pending.V1,
                Resource = pending.Resource,
                AuthTime = authTime,
                SessionId = sessionId,
                ExpiresAt = runtime.CodeExpiry,
            });
            fields["code"] = code;
        }

        string? accessToken = null;
        try
        {
            if (types.Contains("token"))
            {
                var plan = p.Template.AccessToken(request);
                accessToken = tokens.Create(p, plan.Claims, Lifetime(p));
                fields["access_token"] = accessToken;
                fields["token_type"] = "Bearer";
                fields["expires_in"] = ((int)Lifetime(p).TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                fields["scope"] = plan.Scope;
            }

            if (types.Contains("id_token"))
            {
                var claims = p.Template.IdToken(request);
                if (code is not null)
                {
                    claims["c_hash"] = IdentityTokens.HalfHash(code);
                }

                if (accessToken is not null)
                {
                    claims["at_hash"] = IdentityTokens.HalfHash(accessToken);
                }

                fields["id_token"] = tokens.Create(p, claims, Lifetime(p));
            }
        }
        catch (IdentityProtocolException e)
        {
            runtime.Record(p.Entity.Id, "Sign-in refused", user.DisplayName, AppName(p, pending.ClientId), e.Message, failed: true);
            return Deliver(pending.RedirectUri, pending.ResponseMode, ErrorFields(p, e.Error, e.Message, e.EntraCode, pending.State));
        }

        if (pending.State is not null)
        {
            fields["state"] = pending.State;
        }

        if (p.Template is EntraIdTemplate)
        {
            fields["session_state"] = sessionId;
        }

        runtime.Record(p.Entity.Id, "Signed in", user.DisplayName, AppName(p, pending.ClientId), string.Join(" ", pending.Scopes));
        return Deliver(pending.RedirectUri, pending.ResponseMode, fields);
    }

    public SignInAnswer Cancel(ProviderContext p, PendingSignIn pending)
    {
        runtime.Record(p.Entity.Id, "Sign-in cancelled", null, AppName(p, pending.ClientId), failed: true);
        return Deliver(pending.RedirectUri, pending.ResponseMode,
            ErrorFields(p, "access_denied", "The user cancelled the sign-in.", 65004, pending.State));
    }

    /// <summary>Claims a sign-in would produce, for the picker's preview.</summary>
    public ClaimsRequest ClaimsFor(ProviderContext p, PendingSignIn pending, MockUser user, DateTimeOffset authTime, string sessionId, bool clientAuthenticated) => new()
    {
        Provider = p,
        User = user,
        ClientId = pending.ClientId,
        Client = p.FindApp(pending.ClientId),
        Scopes = pending.Scopes,
        Nonce = pending.Nonce,
        AuthTime = authTime,
        SessionId = sessionId,
        V1 = pending.V1,
        Resource = pending.Resource,
        TenantSegment = pending.TenantSegment,
        ClientAuthenticated = clientAuthenticated,
    };

    private static SignInAnswer Deliver(string redirectUri, string responseMode, Dictionary<string, string> fields)
    {
        if (responseMode == "form_post")
        {
            return new SignInAnswer(SignInAnswer.Post, redirectUri, fields);
        }

        if (responseMode == "fragment")
        {
            var withoutFragment = redirectUri.Split('#')[0];
            var fragment = string.Join("&", fields.Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));
            return SignInAnswer.RedirectTo(withoutFragment + "#" + fragment);
        }

        return SignInAnswer.RedirectTo(QueryHelpers.AddQueryString(redirectUri, fields!));
    }

    // ---------- token ----------

    public async Task<IResult> TokenAsync(ProviderContext p, EndpointMatch match, HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method) || !http.Request.HasFormContentType)
        {
            return TokenError(p, "invalid_request", "The token endpoint takes a form POST (application/x-www-form-urlencoded).", 900561, 400);
        }

        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        string? Get(string name) => form.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v.ToString()) ? v.ToString().Trim() : null;

        // Client authentication: Basic header, form fields, or a client assertion (accepted without checking).
        var (clientId, secret) = BasicCredentials(http.Request);
        clientId ??= Get("client_id");
        secret ??= Get("client_secret");
        var assertion = Get("client_assertion");
        if (clientId is null)
        {
            return TokenError(p, "invalid_request", "The request body must contain the following parameter: 'client_id'.", 900144, 400);
        }

        var app = p.FindApp(clientId);
        if (app is null && !p.Settings.AcceptUnknownApps && clientId != TestClientId)
        {
            return TokenError(p, "unauthorized_client", $"Application with identifier '{clientId}' was not found in the directory '{p.Tenant}'.", 700016, 400);
        }

        if (app is { ClientSecret.Length: > 0 } && assertion is null)
        {
            if (secret is null)
            {
                return TokenError(p, "invalid_client", "The request body must contain the following parameter: 'client_assertion' or 'client_secret'.", 7000218, 401);
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(app.ClientSecret)))
            {
                runtime.Record(p.Entity.Id, "Token refused", null, AppName(p, clientId), "Wrong client secret", failed: true);
                return TokenError(p, "invalid_client", $"Invalid client secret provided. Ensure the secret being sent in the request is the client secret value, not the client secret ID, for a secret added to app '{clientId}'.", 7000215, 401);
            }
        }

        var clientAuthenticated = secret is not null || assertion is not null;
        var grant = Get("grant_type");
        try
        {
            return grant switch
            {
                "authorization_code" => CodeGrant(p, clientId, clientAuthenticated, Get("code"), Get("redirect_uri"), Get("code_verifier"), Get("scope")),
                "refresh_token" => RefreshGrant(p, match, clientId, clientAuthenticated, Get("refresh_token"), Get("scope"), Get("resource")),
                "client_credentials" => ClientCredentialsGrant(p, match, clientId, app, clientAuthenticated, Get("scope"), Get("resource") ?? Get("audience")),
                "password" => PasswordGrant(p, match, clientId, clientAuthenticated, Get("username"), Get("scope"), Get("resource") ?? Get("audience")),
                "urn:ietf:params:oauth:grant-type:jwt-bearer" => await OnBehalfOfAsync(p, match, clientId, clientAuthenticated, Get("assertion"), Get("scope"), Get("resource")),
                null => TokenError(p, "invalid_request", "The request body must contain the following parameter: 'grant_type'.", 900144, 400),
                _ => TokenError(p, "unsupported_grant_type", $"The grant type '{grant}' isn't supported by this mock.", 70003, 400),
            };
        }
        catch (IdentityProtocolException e)
        {
            runtime.Record(p.Entity.Id, "Token refused", null, AppName(p, clientId), e.Message, failed: true);
            return TokenError(p, e.Error, e.Message, e.EntraCode, e.Status);
        }
    }

    private IResult CodeGrant(ProviderContext p, string clientId, bool clientAuthenticated, string? code, string? redirectUri, string? verifier, string? scope)
    {
        var grant = runtime.RedeemCode(code);
        if (grant is null || grant.ProviderId != p.Entity.Id)
        {
            return TokenError(p, "invalid_grant", "The provided authorization code or refresh token has expired, was already used, or is from another provider. Send a new interactive authorization request for this user and resource.", 70008, 400);
        }

        if (!string.Equals(grant.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
        {
            return TokenError(p, "invalid_grant", "The authorization code was issued to another client.", 70002, 400);
        }

        if (redirectUri is not null && !string.Equals(redirectUri, grant.RedirectUri, StringComparison.OrdinalIgnoreCase))
        {
            return TokenError(p, "invalid_grant", "The reply URL doesn't match the one used to get the authorization code.", 500112, 400);
        }

        if (grant.CodeChallenge is not null)
        {
            var expected = grant.CodeChallengeMethod?.Equals("S256", StringComparison.OrdinalIgnoreCase) == true
                ? Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier ?? string.Empty)))
                : verifier;
            if (verifier is null || !string.Equals(expected, grant.CodeChallenge, StringComparison.Ordinal))
            {
                return TokenError(p, "invalid_grant", "The code_verifier does not match the code_challenge supplied in the authorization request (PKCE).", 501481, 400);
            }
        }

        var user = p.FindUser(grant.UserId);
        if (user is null)
        {
            return TokenError(p, "invalid_grant", "The user was removed from the provider after signing in.", 50034, 400);
        }

        // Entra lets the token request narrow or change the API scopes; everyone else uses the authorize scopes.
        var scopes = scope is not null && p.Template is EntraIdTemplate
            ? SplitScopes(scope).Union(grant.Scopes.Where(s => IdentityTemplate.OidcScopes.Contains(s)), StringComparer.Ordinal).ToList()
            : grant.Scopes.ToList();
        var request = new ClaimsRequest
        {
            Provider = p, User = user, ClientId = clientId, Client = p.FindApp(clientId), Scopes = scopes, Nonce = grant.Nonce,
            AuthTime = grant.AuthTime, SessionId = grant.SessionId, V1 = grant.V1, Resource = grant.Resource, ClientAuthenticated = clientAuthenticated,
        };
        runtime.Record(p.Entity.Id, "Code redeemed", user.DisplayName, AppName(p, clientId), string.Join(" ", scopes));
        return Tokens(p, request, includeIdToken: grant.Scopes.Contains("openid"));
    }

    private IResult RefreshGrant(ProviderContext p, EndpointMatch match, string clientId, bool clientAuthenticated, string? refreshToken, string? scope, string? resource)
    {
        var payload = runtime.UnprotectRefresh(refreshToken);
        if (payload is null || payload.P != p.Entity.Id)
        {
            return TokenError(p, "invalid_grant", "The refresh token has expired, is malformed or is from another provider.", 9002313, 400);
        }

        if (!string.Equals(payload.C, clientId, StringComparison.OrdinalIgnoreCase))
        {
            return TokenError(p, "invalid_grant", "The refresh token was issued to another client.", 700005, 400);
        }

        var user = p.FindUser(payload.U);
        if (user is null || user.Disabled)
        {
            return TokenError(p, "invalid_grant", user is null ? "The user no longer exists." : "The user account is disabled.", user is null ? 50034 : 50057, 400);
        }

        var scopes = scope is not null ? SplitScopes(scope) : payload.S;
        var request = new ClaimsRequest
        {
            Provider = p, User = user, ClientId = clientId, Client = p.FindApp(clientId), Scopes = scopes,
            AuthTime = DateTimeOffset.FromUnixTimeSeconds(payload.At), SessionId = payload.Sid, V1 = payload.V1 || match.V1,
            Resource = resource ?? payload.R, ClientAuthenticated = clientAuthenticated,
        };
        runtime.Record(p.Entity.Id, "Refreshed", user.DisplayName, AppName(p, clientId), string.Join(" ", scopes));
        return Tokens(p, request, includeIdToken: scopes.Contains("openid"));
    }

    private IResult ClientCredentialsGrant(ProviderContext p, EndpointMatch match, string clientId, MockApp? app, bool clientAuthenticated, string? scope, string? resource)
    {
        var request = new ClaimsRequest
        {
            Provider = p, ClientId = clientId, Client = app, Scopes = SplitScopes(scope), AuthTime = runtime.Now,
            V1 = match.V1, Resource = resource, ClientAuthenticated = clientAuthenticated,
        };
        runtime.Record(p.Entity.Id, "Client credentials", null, AppName(p, clientId), scope ?? resource);
        return Tokens(p, request, includeIdToken: false);
    }

    /// <summary>Resource owner password: the password is ignored, because nobody has one here.</summary>
    private IResult PasswordGrant(ProviderContext p, EndpointMatch match, string clientId, bool clientAuthenticated, string? username, string? scope, string? resource)
    {
        var user = p.FindUser(username);
        if (user is null)
        {
            return TokenError(p, "invalid_grant", $"We don't have a user called '{username}'. Any password works, but the user must exist.", 50034, 400);
        }

        if (user.Disabled)
        {
            return TokenError(p, "invalid_grant", "The user account is disabled.", 50057, 400);
        }

        var scopes = SplitScopes(scope);
        var request = new ClaimsRequest
        {
            Provider = p, User = user, ClientId = clientId, Client = p.FindApp(clientId), Scopes = scopes, AuthTime = runtime.Now,
            V1 = match.V1, Resource = resource, ClientAuthenticated = clientAuthenticated,
        };
        runtime.Record(p.Entity.Id, "Password grant", user.DisplayName, AppName(p, clientId), scope);
        return Tokens(p, request, includeIdToken: scopes.Contains("openid"));
    }

    /// <summary>Entra on-behalf-of: an API swaps the token it received for one to call another API as the same user.</summary>
    private async Task<IResult> OnBehalfOfAsync(ProviderContext p, EndpointMatch match, string clientId, bool clientAuthenticated, string? assertion, string? scope, string? resource)
    {
        var incoming = await tokens.ValidateAsync(p, assertion);
        if (incoming is null)
        {
            return TokenError(p, "invalid_grant", "The assertion isn't a valid, unexpired token from this provider.", 50013, 400);
        }

        var user = FindUserForToken(p, incoming);
        if (user is null)
        {
            return TokenError(p, "invalid_grant", "The assertion is for a user we no longer have.", 50034, 400);
        }

        var request = new ClaimsRequest
        {
            Provider = p, User = user, ClientId = clientId, Client = p.FindApp(clientId), Scopes = SplitScopes(scope), AuthTime = runtime.Now,
            V1 = match.V1, Resource = resource, ClientAuthenticated = clientAuthenticated,
        };
        runtime.Record(p.Entity.Id, "On-behalf-of", user.DisplayName, AppName(p, clientId), scope ?? resource);
        return Tokens(p, request, includeIdToken: false);
    }

    private IResult Tokens(ProviderContext p, ClaimsRequest request, bool includeIdToken)
    {
        var lifetime = Lifetime(p);
        var plan = p.Template.AccessToken(request);
        var accessToken = tokens.Create(p, plan.Claims, lifetime);
        var body = new JsonObject
        {
            ["token_type"] = "Bearer",
            ["scope"] = plan.Scope,
            ["expires_in"] = (int)lifetime.TotalSeconds,
        };
        if (p.Template is EntraIdTemplate)
        {
            body["ext_expires_in"] = (int)lifetime.TotalSeconds;
            if (request.V1)
            {
                var now = runtime.Now;
                body["expires_on"] = (now + lifetime).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                body["not_before"] = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                body["resource"] = plan.Audience;
            }
        }

        body["access_token"] = accessToken;
        if (request.User is { } user)
        {
            if (request.Scopes.Contains("offline_access") || request.V1)
            {
                body["refresh_token"] = runtime.ProtectRefresh(
                    new RefreshPayload(p.Entity.Id, user.Id, request.ClientId, request.Scopes.ToList(), request.V1, request.Resource, request.AuthTime.ToUnixTimeSeconds(), request.SessionId),
                    TimeSpan.FromDays(14));
            }

            if (includeIdToken)
            {
                var idClaims = p.Template.IdToken(request);
                idClaims["at_hash"] = IdentityTokens.HalfHash(accessToken);
                body["id_token"] = tokens.Create(p, idClaims, lifetime);
            }
        }

        return Results.Json(body, statusCode: 200);
    }

    // ---------- userinfo, revoke, introspect, logout ----------

    public async Task<IResult> UserInfoAsync(ProviderContext p, HttpContext http)
    {
        var token = BearerToken(http.Request);
        if (token is null && http.Request.HasFormContentType)
        {
            token = (await http.Request.ReadFormAsync()).TryGetValue("access_token", out var v) ? v.ToString() : null;
        }

        var jwt = await tokens.ValidateAsync(p, token);
        if (jwt is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\", error_description=\"The access token is missing, expired or not from this provider.\"";
            return Results.Json(new { error = "invalid_token", error_description = "The access token is missing, expired or not from this provider." }, statusCode: 401);
        }

        var user = FindUserForToken(p, jwt);
        if (user is null)
        {
            return Results.Json(new { error = "invalid_token", error_description = "The token isn't for a user (or the user was removed)." }, statusCode: 401);
        }

        var clientId = ClientOf(jwt);
        var scopes = jwt.TryGetPayloadValue<string>("scope", out var scope) ? SplitScopes(scope)
            : jwt.TryGetPayloadValue<string>("scp", out var scp) ? SplitScopes(scp) : [];
        return Results.Json(p.Template.UserInfo(new ClaimsRequest { Provider = p, User = user, ClientId = clientId, Scopes = scopes }));
    }

    public async Task<IResult> IntrospectAsync(ProviderContext p, HttpContext http)
    {
        var form = http.Request.HasFormContentType ? await http.Request.ReadFormAsync() : null;
        var jwt = await tokens.ValidateAsync(p, form?["token"].ToString());
        if (jwt is null)
        {
            return Results.Json(new { active = false });
        }

        var body = JsonSerializer.Deserialize<JsonObject>(Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Decode(jwt.EncodedPayload))!;
        body["active"] = true;
        body["token_type"] = "Bearer";
        return Results.Json(body);
    }

    public IResult Logout(ProviderContext p, HttpContext http, IReadOnlyDictionary<string, string> parameters)
    {
        http.Response.Cookies.Delete(RememberCookiePrefix + p.Entity.Slug, new CookieOptions { Path = AdminPathOf(p) });
        runtime.Record(p.Entity.Id, "Signed out", null, parameters.GetValueOrDefault("client_id"));
        var target = parameters.GetValueOrDefault("post_logout_redirect_uri") ?? parameters.GetValueOrDefault("returnTo") ?? parameters.GetValueOrDefault("logout_uri");
        if (target is not null && Uri.TryCreate(target, UriKind.Absolute, out var uri) && !BlockedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            var state = parameters.GetValueOrDefault("state");
            return Results.Redirect(state is null ? target : QueryHelpers.AddQueryString(target, "state", state));
        }

        return Results.Content(SimplePage("You're signed out", $"You've signed out of {WebUtility.HtmlEncode(p.Entity.Name)}. You can close this tab."), "text/html; charset=utf-8");
    }

    // ---------- helpers ----------

    public static MockUser? FindUserForToken(ProviderContext p, JsonWebToken jwt)
    {
        foreach (var claim in new[] { "oid", "uid", "sub" })
        {
            if (jwt.TryGetPayloadValue<string>(claim, out var value) && p.FindUser(value) is { } byId)
            {
                return byId;
            }
        }

        if (!jwt.TryGetPayloadValue<string>("sub", out var sub))
        {
            return null;
        }

        var clientId = ClientOf(jwt);
        return p.Config.Users.FirstOrDefault(u =>
            p.Template.Subject(new ClaimsRequest { Provider = p, User = u, ClientId = clientId }) == sub);
    }

    private static string ClientOf(JsonWebToken jwt)
    {
        foreach (var claim in new[] { "azp", "appid", "cid", "client_id" })
        {
            if (jwt.TryGetPayloadValue<string>(claim, out var value))
            {
                return value;
            }
        }

        return jwt.Audiences.FirstOrDefault() ?? string.Empty;
    }

    public static TimeSpan Lifetime(ProviderContext p) => TimeSpan.FromMinutes(Math.Clamp(p.Settings.TokenLifetimeMinutes, 1, 24 * 60));

    public static string? AppName(ProviderContext p, string? clientId) => p.FindApp(clientId)?.Name ?? clientId;

    public static List<string> SplitScopes(string? scope) =>
        (scope ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();

    private static string NormalizeResponseType(string value) =>
        string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderBy(t => t switch { "code" => 0, "id_token" => 1, _ => 2 }));

    public static async Task<Dictionary<string, string>> ReadParametersAsync(HttpRequest request)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in request.Query)
        {
            values[key] = value.ToString();
        }

        if (HttpMethods.IsPost(request.Method) && request.HasFormContentType)
        {
            foreach (var (key, value) in await request.ReadFormAsync())
            {
                values[key] = value.ToString();
            }
        }

        return values;
    }

    private static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
    }

    private static (string? Id, string? Secret) BasicCredentials(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            return colon < 0
                ? (Uri.UnescapeDataString(decoded), null)
                : (Uri.UnescapeDataString(decoded[..colon]), Uri.UnescapeDataString(decoded[(colon + 1)..]));
        }
        catch (FormatException)
        {
            return (null, null);
        }
    }

    private static Dictionary<string, string> ErrorFields(ProviderContext p, string error, string description, int? entraCode, string? state)
    {
        var fields = new Dictionary<string, string>
        {
            ["error"] = error,
            ["error_description"] = p.Template is EntraIdTemplate && entraCode is not null ? $"AADSTS{entraCode}: {description}" : description,
        };
        if (p.Template is EntraIdTemplate)
        {
            fields["error_uri"] = $"https://login.microsoftonline.com/error?code={entraCode}";
        }

        if (state is not null)
        {
            fields["state"] = state;
        }

        return fields;
    }

    /// <summary>An OAuth error from the token endpoint; Entra's shape (error_codes, trace_id...) for Entra providers.</summary>
    public static IResult TokenError(ProviderContext p, string error, string description, int? entraCode, int status)
    {
        if (p.Template is not EntraIdTemplate)
        {
            return Results.Json(new JsonObject { ["error"] = error, ["error_description"] = description }, statusCode: status);
        }

        var trace = Guid.NewGuid().ToString();
        var correlation = Guid.NewGuid().ToString();
        var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var text = description.StartsWith("AADSTS", StringComparison.Ordinal) ? description : $"AADSTS{entraCode}: {description}";
        return Results.Json(new JsonObject
        {
            ["error"] = error,
            ["error_description"] = $"{text} Trace ID: {trace} Correlation ID: {correlation} Timestamp: {timestamp}",
            ["error_codes"] = new JsonArray(entraCode ?? 0),
            ["timestamp"] = timestamp,
            ["trace_id"] = trace,
            ["correlation_id"] = correlation,
            ["error_uri"] = $"https://login.microsoftonline.com/error?code={entraCode}",
        }, statusCode: status);
    }

    /// <summary>A problem we can't send back to the app (bad client or redirect): shown to the person in the browser.</summary>
    public static IResult ErrorPage(ProviderContext p, string message, int entraCode, string entraMessage)
    {
        var detail = p.Template is EntraIdTemplate ? $"<p><code>{WebUtility.HtmlEncode(entraMessage)}</code></p>" : string.Empty;
        return Results.Content(
            SimplePage("We couldn't sign you in", $"<p>{WebUtility.HtmlEncode(message)}</p>{detail}<p>Provider: {WebUtility.HtmlEncode(p.Entity.Name)}</p>"),
            "text/html; charset=utf-8", statusCode: 400);
    }

    public static string SimplePage(string title, string bodyHtml) =>
        $$$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{{WebUtility.HtmlEncode(title)}}}</title>
        <style>body{font-family:system-ui,sans-serif;background:#f8f9fa;color:#1c2024;display:flex;justify-content:center;padding:48px 16px;margin:0}
        main{background:#fff;border:1px solid #e0e1e6;border-radius:12px;padding:32px;max-width:560px;width:100%;line-height:1.6}
        h1{font-size:20px;margin:0 0 12px}code{font-size:13px;word-break:break-word}
        @media (prefers-color-scheme: dark){body{background:#111113;color:#edeef0}main{background:#18191b;border-color:#2e3135}}</style></head>
        <body><main><h1>{{{WebUtility.HtmlEncode(title)}}}</h1>{{{bodyHtml}}}</main></body></html>
        """;
}
