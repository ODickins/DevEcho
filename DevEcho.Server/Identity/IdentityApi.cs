using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Identity;

public sealed record IdentityTemplateDto(
    string Id, string Name, string Description, bool Oidc, bool Saml, string? TenantLabel, string DefaultSlug);

public sealed record IdentityProviderSummaryDto(
    Guid Id, string Name, string Slug, string Template, string TemplateName, bool Enabled, int Users, int Groups, int Apps,
    string Authority, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record IdentityEndpointsDto(string? Authorize, string? Token, string? UserInfo, string? Logout, string? Discovery, string? SamlMetadata, string? SamlSso);

public sealed record IdentityCertificateDto(string Subject, string Thumbprint, DateTime NotAfter, string Pem);

public sealed record IdentityProviderDto(
    Guid Id, string Name, string Slug, string Template, string TemplateName, bool Enabled, DateTime CreatedAt, DateTime UpdatedAt,
    bool Oidc, bool Saml, string? TenantLabel, string Tenant, string BaseUrl, string Authority, IdentityConfig Config,
    IReadOnlyList<ConnectionValue> Connection, IReadOnlyList<ConnectionGuide> Guides, IReadOnlyList<ConnectionSnippet> Snippets, IdentityEndpointsDto Endpoints, IdentityCertificateDto Certificate);

public sealed record IdentityProviderInput(string? Name, string? Slug, bool Enabled, IdentityConfig? Config);

/// <param name="Empty">Start without the template's sample people, groups and apps.</param>
public sealed record CreateIdentityProviderInput(string? Template, string? Name, string? Slug, bool Empty);

/// <param name="Ids">Which providers to export; empty for all of them.</param>
public sealed record IdentityExportInput(IReadOnlyList<Guid>? Ids);

/// <summary>Export and seed format: one provider, without ids or keys.</summary>
/// <param name="SampleUsers">Seeds only: add the template's sample people and groups to the ones in Config.</param>
public sealed record IdentityProviderExport(
    string Name, string? Slug, string Template, bool Enabled = true, IdentityConfig? Config = null, bool SampleUsers = false);

public sealed record SignInUserDto(
    string Id, string DisplayName, string Username, string? Email, string? JobTitle, bool Disabled, IReadOnlyList<string> Groups, IReadOnlyList<string> Roles);

public sealed record SignInRequestDto(
    Guid Id, Guid ProviderId, string ProviderName, string Template, string TemplateName, string Protocol,
    string ClientId, string? AppName, bool KnownApp, string ReturnTo, IReadOnlyList<string> Scopes, string? ResponseType,
    IReadOnlyList<SignInUserDto> Users, string? SelectedUserId, bool RememberLastUser, bool IsTest);

public sealed record SignInPreviewDto(JsonNode? IdToken, JsonNode? AccessToken, JsonNode? UserInfo, SamlPreviewDto? Saml, string? Problem);

public sealed record SamlPreviewDto(string NameId, string NameIdFormat, string Audience, string Recipient, IReadOnlyList<SamlAttribute> Attributes);

public sealed record SignInChoice(string? UserId, bool Remember = true);

/// <summary>Where the browser goes next: a URL that delivers the answer to the app.</summary>
public sealed record SignInNext(string Url);

public sealed record TrySamlInput(string? ClientId);

/// <summary>The Identity page's API, under {AdminPath}/api/identity, and the sign-in picker's API.</summary>
public static partial class IdentityApi
{
    private static readonly ConcurrentDictionary<Guid, (SamlTestResult Result, DateTimeOffset At)> SamlTestResults = new();
    private static readonly JsonSerializerOptions ExportJson = new(IdentityStore.Json) { WriteIndented = true };

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,62})$")]
    private static partial Regex SlugPattern();

    public static IEndpointRouteBuilder MapIdentityApi(this IEndpointRouteBuilder app, string adminPath)
    {
        var api = app.MapGroup(adminPath + "/api/identity");

        api.MapGet("/templates", () => IdentityTemplates.All.Select(t =>
            new IdentityTemplateDto(t.Id, t.Name, t.Description, t.SupportsOidc, t.SupportsSaml, t.TenantLabel, t.DefaultSlug)));

        api.MapGet("/providers", async (IdentityDbContext db, IdentityStore store, HttpRequest request, CancellationToken ct) =>
        {
            var rows = await db.Providers.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            return rows.Select(entity =>
            {
                var config = store.ReadConfig(entity);
                var p = store.Context(entity, config, request);
                return new IdentityProviderSummaryDto(entity.Id, entity.Name, entity.Slug, entity.Template, p.Template.Name, entity.Enabled,
                    config.Users.Count, config.Groups.Count, config.Apps.Count,
                    p.Template.SupportsOidc ? p.Template.Authority(p) : p.Template.SamlIssuer(p), entity.CreatedAt, entity.UpdatedAt);
            }).ToList();
        });

        api.MapPost("/providers", async (CreateIdentityProviderInput input, IdentityDbContext db, IdentityStore store, HttpRequest request, CancellationToken ct) =>
        {
            var template = IdentityTemplates.Find(input.Template);
            if (template is null)
            {
                return Error($"Pick a template: {string.Join(", ", IdentityTemplates.All.Select(t => t.Id))}.");
            }

            var config = template.Sample();
            if (input.Empty)
            {
                config.Users.Clear();
                config.Groups.Clear();
                config.Apps.Clear();
            }

            var name = string.IsNullOrWhiteSpace(input.Name) ? template.Name : input.Name.Trim();
            var slug = await UniqueSlugAsync(db, string.IsNullOrWhiteSpace(input.Slug) ? template.DefaultSlug : input.Slug.Trim().ToLowerInvariant(), null, ct);
            if (!SlugPattern().IsMatch(slug))
            {
                return Error("The address name can only have lower-case letters, digits and dashes.");
            }

            var entity = store.NewEntity(name, slug, template, config);
            db.Providers.Add(entity);
            await db.SaveChangesAsync(ct);
            store.Invalidate();
            return Results.Created($"{adminPath}/api/identity/providers/{entity.Id}", ToDto(store, entity, request));
        });

        api.MapPost("/providers/import", async (JsonElement body, IdentityDbContext db, IdentityStore store, HttpRequest request, CancellationToken ct) =>
        {
            List<IdentityProviderExport>? items;
            try
            {
                items = body.ValueKind == JsonValueKind.Array
                    ? body.Deserialize<List<IdentityProviderExport>>(IdentityStore.Json)
                    : [body.Deserialize<IdentityProviderExport>(IdentityStore.Json)!];
            }
            catch (JsonException e)
            {
                return Error($"That isn't an exported identity provider: {e.Message}");
            }

            var created = new List<IdentityProviderSummaryDto>();
            foreach (var item in items ?? [])
            {
                var (entity, problems) = await IdentitySeeder.CreateAsync(db, store, item, keepSlug: false, ct);
                if (problems is not null)
                {
                    return Results.ValidationProblem(problems);
                }

                var dto = ToDto(store, entity!, request);
                created.Add(new IdentityProviderSummaryDto(dto.Id, dto.Name, dto.Slug, dto.Template, dto.TemplateName, dto.Enabled,
                    dto.Config.Users.Count, dto.Config.Groups.Count, dto.Config.Apps.Count, dto.BaseUrl, dto.CreatedAt, dto.UpdatedAt));
            }

            await db.SaveChangesAsync(ct);
            store.Invalidate();
            return Results.Ok(created);
        });

        api.MapGet("/providers/{id:guid}", async (Guid id, IdentityDbContext db, IdentityStore store, HttpRequest request, CancellationToken ct) =>
            await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } entity
                ? Results.Ok(ToDto(store, entity, request))
                : NotFound());

        api.MapPut("/providers/{id:guid}", async (Guid id, IdentityProviderInput input, IdentityDbContext db, IdentityStore store, TimeProvider time, HttpRequest request, CancellationToken ct) =>
        {
            var entity = await db.Providers.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (entity is null)
            {
                return NotFound();
            }

            var config = input.Config ?? new IdentityConfig();
            var problems = Validate(input.Name, input.Slug, config);
            var slug = input.Slug?.Trim().ToLowerInvariant() ?? string.Empty;
            if (problems.Count == 0 && await db.Providers.AnyAsync(p => p.Slug == slug && p.Id != id, ct))
            {
                problems["slug"] = [$"Another provider already uses the address name '{slug}'."];
            }

            if (problems.Count > 0)
            {
                return Results.ValidationProblem(problems);
            }

            FillIds(config);
            entity.Name = input.Name!.Trim();
            entity.Slug = slug;
            entity.Enabled = input.Enabled;
            entity.Config = store.WriteConfig(config);
            entity.UpdatedAt = time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            store.Invalidate();
            return Results.Ok(ToDto(store, entity, request));
        });

        api.MapDelete("/providers/{id:guid}", async (Guid id, IdentityDbContext db, IdentityStore store, CancellationToken ct) =>
        {
            var deleted = await db.Providers.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
            store.Invalidate();
            return deleted == 0 ? NotFound() : Results.NoContent();
        });

        api.MapGet("/providers/{id:guid}/export", async (Guid id, IdentityDbContext db, IdentityStore store, CancellationToken ct) =>
            await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } entity
                ? ExportFile(store, [entity])
                : NotFound());

        // The picked providers, or all of them without ids, in one file.
        api.MapPost("/providers/export", async (IdentityExportInput? input, IdentityDbContext db, IdentityStore store, CancellationToken ct) =>
        {
            var query = db.Providers.AsNoTracking();
            if (input?.Ids is { Count: > 0 } ids)
            {
                query = query.Where(p => ids.Contains(p.Id));
            }

            var picked = await query.OrderBy(p => p.Name).ThenBy(p => p.Slug).ToListAsync(ct);
            return picked.Count == 0 && input?.Ids is { Count: > 0 }
                ? NotFound("We can't find those identity providers. They may have been deleted.")
                : ExportFile(store, picked);
        });

        api.MapGet("/providers/{id:guid}/certificate", async (Guid id, IdentityDbContext db, IdentityKeys keys, CancellationToken ct) =>
            await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } entity
                ? Results.File(System.Text.Encoding.ASCII.GetBytes(keys.Load(entity.SigningCertificate).Pem), "application/x-pem-file", $"{entity.Slug}-signing.pem")
                : NotFound());

        api.MapGet("/providers/{id:guid}/activity", (Guid id, IdentityRuntime runtime) => runtime.Activity(id));

        // ---- the sign-in picker ----

        api.MapGet("/sign-in/{requestId:guid}", async (Guid requestId, HttpContext http, IdentityRuntime runtime, IdentityStore store) =>
        {
            if (await Resolve(requestId, http, runtime, store) is not var (pending, p))
            {
                return Gone();
            }

            var app = pending.Protocol == IdentityProtocols.Saml ? p.FindSamlApp(pending.SamlSpEntityId) : p.FindApp(pending.ClientId);
            var remembered = p.Settings.RememberLastUser ? p.FindUser(OidcProtocol.RememberedUserId(http, p, runtime)) : null;
            var selected = p.FindUser(pending.LoginHint) ?? remembered ?? p.Config.Users.FirstOrDefault(u => !u.Disabled) ?? p.Config.Users.FirstOrDefault();
            var users = p.Config.Users.Select(u => new SignInUserDto(u.Id, u.DisplayName, u.Username, u.Email, u.JobTitle, u.Disabled,
                p.GroupsOf(u).Select(g => g.Name).ToList(), u.Roles)).ToList();
            return Results.Ok(new SignInRequestDto(pending.Id, p.Entity.Id, p.Entity.Name, p.Entity.Template, p.Template.Name, pending.Protocol,
                pending.Protocol == IdentityProtocols.Saml ? pending.SamlSpEntityId ?? pending.ClientId : pending.ClientId,
                app?.Name, app is not null, pending.Protocol == IdentityProtocols.Saml ? pending.SamlAcsUrl! : pending.RedirectUri,
                pending.Scopes, pending.Protocol == IdentityProtocols.Oidc ? pending.ResponseType : null,
                users, selected?.Id, p.Settings.RememberLastUser, pending.IsTest));
        });

        api.MapGet("/sign-in/{requestId:guid}/preview", async (Guid requestId, string? userId, HttpContext http, IdentityRuntime runtime, IdentityStore store, OidcProtocol oidc) =>
        {
            if (await Resolve(requestId, http, runtime, store) is not var (pending, p))
            {
                return Gone();
            }

            if (p.FindUser(userId) is not { } user)
            {
                return NotFound("We don't have that user any more. Reload the page.");
            }

            if (pending.Protocol == IdentityProtocols.Saml)
            {
                var (nameId, format, attributes) = SamlProtocol.Preview(p, pending, user);
                return Results.Ok(new SignInPreviewDto(null, null, null,
                    new SamlPreviewDto(nameId, format, pending.SamlSpEntityId ?? pending.ClientId, pending.SamlAcsUrl!, attributes),
                    user.Disabled ? "This account is disabled, so signing in sends the app an error." : null));
            }

            var request = oidc.ClaimsFor(p, pending, user, runtime.Now, Guid.NewGuid().ToString(), clientAuthenticated: p.FindApp(pending.ClientId)?.ClientSecret is { Length: > 0 });
            JsonNode? idToken = null, accessToken = null, userInfo = null;
            string? problem = user.Disabled ? "This account is disabled, so signing in sends the app an error." : null;
            try
            {
                if (pending.Scopes.Contains("openid"))
                {
                    idToken = Claims(p.Template.IdToken(request));
                }

                accessToken = Claims(p.Template.AccessToken(request).Claims);
                if (pending.Scopes.Contains("openid"))
                {
                    userInfo = Claims(p.Template.UserInfo(request));
                }
            }
            catch (IdentityProtocolException e)
            {
                problem = e.Message;
            }

            return Results.Ok(new SignInPreviewDto(idToken, accessToken, userInfo, null, problem));
        });

        api.MapPost("/sign-in/{requestId:guid}", async (Guid requestId, SignInChoice choice, HttpContext http, IdentityRuntime runtime, IdentityStore store, OidcProtocol oidc, SamlProtocol saml) =>
        {
            if (await Resolve(requestId, http, runtime, store) is not var (pending, p))
            {
                return Gone();
            }

            if (p.FindUser(choice.UserId) is not { } user)
            {
                return Error("Pick a user to sign in as.");
            }

            runtime.Remove(pending.Id);
            var cookie = OidcProtocol.RememberCookiePrefix + p.Entity.Slug;
            var cookiePath = OidcProtocol.AdminPathOf(p);
            if (choice.Remember && p.Settings.RememberLastUser && !user.Disabled)
            {
                http.Response.Cookies.Append(cookie, runtime.ProtectRemembered(user.Id), new CookieOptions
                {
                    Path = cookiePath, HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, MaxAge = TimeSpan.FromDays(30),
                });
            }
            else if (!choice.Remember)
            {
                http.Response.Cookies.Delete(cookie, new CookieOptions { Path = cookiePath });
            }

            var answer = pending.Protocol == IdentityProtocols.Saml ? saml.Complete(p, pending, user) : oidc.Complete(p, pending, user);
            return Results.Ok(Next(p, runtime, answer));
        });

        api.MapPost("/sign-in/{requestId:guid}/cancel", async (Guid requestId, HttpContext http, IdentityRuntime runtime, IdentityStore store, OidcProtocol oidc, SamlProtocol saml) =>
        {
            if (await Resolve(requestId, http, runtime, store) is not var (pending, p))
            {
                return Gone();
            }

            runtime.Remove(pending.Id);
            var answer = pending.Protocol == IdentityProtocols.Saml ? saml.Cancel(p, pending) : oidc.Cancel(p, pending);
            return Results.Ok(Next(p, runtime, answer));
        });

        // ---- "Try sign-in" from the provider page ----

        // SAML: start an IdP-initiated sign-in whose response comes back to us.
        api.MapPost("/providers/{id:guid}/try/saml", async (Guid id, TrySamlInput input, HttpContext http, IdentityDbContext db, IdentityStore store, IdentityRuntime runtime, CancellationToken ct) =>
        {
            if (await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } entity)
            {
                return NotFound();
            }

            var p = store.Context(entity, store.ReadConfig(entity), http.Request);
            var app = p.FindApp(input.ClientId);
            var request = http.Request;
            var pending = runtime.Add(new PendingSignIn
            {
                ProviderId = entity.Id,
                Slug = entity.Slug,
                Protocol = IdentityProtocols.Saml,
                CreatedAt = runtime.Now,
                ClientId = app?.ClientId ?? "devecho-try",
                SamlSpEntityId = app?.SamlEntityId ?? app?.ClientId ?? "urn:devecho:try",
                SamlAcsUrl = $"{request.Scheme}://{request.Host}{request.PathBase}{adminPath}/api/identity/providers/{id}/try/saml/acs",
                IsTest = true,
            });
            return Results.Ok(new SignInNext($"{request.PathBase}{adminPath}/sign-in/{pending.Id}"));
        });

        api.MapPost("/providers/{id:guid}/try/saml/acs", async (Guid id, HttpContext http, IdentityDbContext db, IdentityKeys keys, CancellationToken ct) =>
        {
            if (await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } entity || !http.Request.HasFormContentType)
            {
                return NotFound();
            }

            var form = await http.Request.ReadFormAsync(ct);
            SamlTestResult result;
            try
            {
                result = SamlProtocol.ReadResponse(form["SAMLResponse"].ToString(), keys.Load(entity.SigningCertificate));
            }
            catch (Exception e) when (e is FormatException or System.Xml.XmlException)
            {
                return Error($"That isn't a SAML response: {e.Message}");
            }

            var resultId = Guid.CreateVersion7();
            SamlTestResults[resultId] = (result, DateTimeOffset.UtcNow);
            foreach (var (key, value) in SamlTestResults)
            {
                if (value.At < DateTimeOffset.UtcNow.AddMinutes(-30))
                {
                    SamlTestResults.TryRemove(key, out _);
                }
            }

            return Results.Redirect($"{http.Request.PathBase}{adminPath}/identity/{id}/try?saml={resultId}");
        });

        api.MapGet("/try/saml/{resultId:guid}", (Guid resultId) =>
            SamlTestResults.TryGetValue(resultId, out var found) ? Results.Ok(found.Result) : NotFound("That test result has expired."));

        return app;
    }

    private static IResult ExportFile(IdentityStore store, IReadOnlyList<IdentityProviderEntity> entities)
    {
        var exports = entities.Select(e => new IdentityProviderExport(e.Name, e.Slug, e.Template, e.Enabled, store.ReadConfig(e)));
        return Results.File(JsonSerializer.SerializeToUtf8Bytes(exports, ExportJson), "application/json",
            entities.Count == 1 ? $"identity-{entities[0].Slug}.json" : "devecho-identity.json");
    }

    private static SignInNext Next(ProviderContext p, IdentityRuntime runtime, SignInAnswer answer)
    {
        var id = runtime.StoreAnswer(answer);
        return new SignInNext($"{new Uri(p.RequestBase).AbsolutePath}/{IdentityEndpoints.AnswerSegment}{id}");
    }

    private static async Task<(PendingSignIn, ProviderContext)?> Resolve(Guid requestId, HttpContext http, IdentityRuntime runtime, IdentityStore store)
    {
        if (runtime.Find(requestId) is not { } pending || await store.FindBySlugAsync(pending.Slug, http.RequestAborted) is not { } loaded || loaded.Entity.Id != pending.ProviderId)
        {
            return null;
        }

        return (pending, store.Context(loaded.Entity, loaded.Config, http.Request));
    }

    private static JsonNode? Claims(Dictionary<string, object> claims) => JsonSerializer.SerializeToNode(claims);

    public static IdentityProviderDto ToDto(IdentityStore store, IdentityProviderEntity entity, HttpRequest request)
    {
        var config = store.ReadConfig(entity);
        var p = store.Context(entity, config, request);
        var t = p.Template;
        string? Path(IdentityEndpoint e, bool front = true)
        {
            try
            {
                return front ? p.FrontChannel(t.PathOf(e, p)) : p.BackChannel(t.PathOf(e, p));
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        var endpoints = new IdentityEndpointsDto(
            t.SupportsOidc ? Path(IdentityEndpoint.Authorize) : null,
            t.SupportsOidc ? Path(IdentityEndpoint.Token) : null,
            t.SupportsOidc ? Path(IdentityEndpoint.UserInfo) : null,
            t.SupportsOidc ? Path(IdentityEndpoint.Logout) : null,
            t.SupportsOidc ? t.DiscoveryUrl(p) : null,
            t.SupportsSaml ? Path(IdentityEndpoint.SamlMetadata) : null,
            t.SupportsSaml ? Path(IdentityEndpoint.SamlSso) : null);
        var cert = p.Keys.Certificate;
        return new IdentityProviderDto(entity.Id, entity.Name, entity.Slug, entity.Template, t.Name, entity.Enabled, entity.CreatedAt, entity.UpdatedAt,
            t.SupportsOidc, t.SupportsSaml, t.TenantLabel, p.Tenant, p.PublicBase, t.SupportsOidc ? t.Authority(p) : t.SamlIssuer(p), config, t.Connection(p), t.Guides(p), t.Snippets(p), endpoints,
            new IdentityCertificateDto(cert.Subject, cert.Thumbprint, cert.NotAfter.ToUniversalTime(), p.Keys.Pem));
    }

    public static Dictionary<string, string[]> Validate(string? name, string? slug, IdentityConfig config)
    {
        var problems = new Dictionary<string, string[]>();
        void Add(string key, string message) => problems[key] = [message];

        if (string.IsNullOrWhiteSpace(name))
        {
            Add("name", "Give the provider a name.");
        }
        else if (name.Trim().Length > 200)
        {
            Add("name", "Keep the name under 200 characters.");
        }

        if (string.IsNullOrWhiteSpace(slug) || !SlugPattern().IsMatch(slug.Trim().ToLowerInvariant()))
        {
            Add("slug", "The address name needs lower-case letters, digits and dashes, starting with a letter or digit (up to 63).");
        }

        var s = config.Settings;
        if (s.TokenLifetimeMinutes is < 1 or > 1440)
        {
            Add("settings.tokenLifetimeMinutes", "Token lifetime must be between 1 and 1440 minutes.");
        }

        if (!GroupClaimKinds.All.Contains(s.GroupClaim))
        {
            Add("settings.groupClaim", $"Groups claim must be one of: {string.Join(", ", GroupClaimKinds.All)}.");
        }

        if (!SamlNameIdFormats.All.Contains(s.SamlNameIdFormat))
        {
            Add("settings.samlNameIdFormat", $"NameID format must be one of: {string.Join(", ", SamlNameIdFormats.All)}.");
        }

        if (!string.IsNullOrWhiteSpace(s.PublicBaseUrl)
            && (!Uri.TryCreate(s.PublicBaseUrl.Trim(), UriKind.Absolute, out var publicUri) || publicUri.Scheme is not ("http" or "https") || publicUri.AbsolutePath.Trim('/').Length > 0))
        {
            Add("settings.publicBaseUrl", "Use an address like http://localhost:5080, without a path.");
        }

        if (s.Tenant is { Length: > 0 } tenant && (tenant.Trim().Length > 128 || tenant.Contains('/', StringComparison.Ordinal)))
        {
            Add("settings.tenant", "The tenant value can't contain '/' and must be under 128 characters.");
        }

        for (var i = 0; i < config.Users.Count; i++)
        {
            var u = config.Users[i];
            if (string.IsNullOrWhiteSpace(u.Username))
            {
                Add($"users[{i}].username", "Every user needs a sign-in name.");
            }
            else if (config.Users.Take(i).Any(o => string.Equals(o.Username.Trim(), u.Username.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                Add($"users[{i}].username", $"Two users have the sign-in name '{u.Username}'.");
            }

            if (string.IsNullOrWhiteSpace(u.DisplayName))
            {
                Add($"users[{i}].displayName", "Every user needs a display name.");
            }

            if (!string.IsNullOrWhiteSpace(u.Id) && config.Users.Take(i).Any(o => string.Equals(o.Id, u.Id, StringComparison.OrdinalIgnoreCase)))
            {
                Add($"users[{i}].id", $"Two users have the id '{u.Id}'.");
            }

            var reserved = new[] { "iss", "aud", "exp", "nbf", "iat" };
            if (u.Claims.FirstOrDefault(c => reserved.Contains(c.Name.Trim())) is { } bad)
            {
                Add($"users[{i}].claims", $"'{bad.Name}' is set by the token itself; pick another claim name.");
            }
        }

        for (var i = 0; i < config.Groups.Count; i++)
        {
            var g = config.Groups[i];
            if (string.IsNullOrWhiteSpace(g.Name))
            {
                Add($"groups[{i}].name", "Every group needs a name.");
            }

            if (!string.IsNullOrWhiteSpace(g.Id) && config.Groups.Take(i).Any(o => string.Equals(o.Id, g.Id, StringComparison.OrdinalIgnoreCase)))
            {
                Add($"groups[{i}].id", $"Two groups have the id '{g.Id}'.");
            }
        }

        for (var i = 0; i < config.Apps.Count; i++)
        {
            var a = config.Apps[i];
            if (string.IsNullOrWhiteSpace(a.ClientId))
            {
                Add($"apps[{i}].clientId", "Every app needs a client ID.");
            }
            else if (config.Apps.Take(i).Any(o => string.Equals(o.ClientId.Trim(), a.ClientId.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                Add($"apps[{i}].clientId", $"Two apps have the client ID '{a.ClientId}'.");
            }

            if (string.IsNullOrWhiteSpace(a.Name))
            {
                Add($"apps[{i}].name", "Every app needs a name.");
            }

            if (a.RedirectUris.FirstOrDefault(u => !Uri.TryCreate(u.Trim(), UriKind.Absolute, out _)) is { } badUri)
            {
                Add($"apps[{i}].redirectUris", $"'{badUri}' isn't a full address (like https://localhost:5001/signin-oidc).");
            }

            if (a.AccessTokenVersion is not (1 or 2))
            {
                Add($"apps[{i}].accessTokenVersion", "Access token version is 1 or 2.");
            }

            if (!string.IsNullOrWhiteSpace(a.SamlAcsUrl) && !Uri.TryCreate(a.SamlAcsUrl.Trim(), UriKind.Absolute, out _))
            {
                Add($"apps[{i}].samlAcsUrl", "The reply (ACS) URL must be a full address.");
            }
        }

        return problems;
    }

    /// <summary>New users and groups get ids; group memberships given by name are turned into ids.</summary>
    public static void FillIds(IdentityConfig config)
    {
        foreach (var group in config.Groups.Where(g => string.IsNullOrWhiteSpace(g.Id)))
        {
            group.Id = Guid.NewGuid().ToString();
        }

        foreach (var user in config.Users)
        {
            if (string.IsNullOrWhiteSpace(user.Id))
            {
                user.Id = Guid.CreateVersion7().ToString();
            }

            user.Username = user.Username.Trim();
            user.Groups = user.Groups
                .Select(g => config.Groups.FirstOrDefault(x => string.Equals(x.Id, g, StringComparison.OrdinalIgnoreCase))?.Id
                             ?? config.Groups.FirstOrDefault(x => string.Equals(x.Name, g, StringComparison.OrdinalIgnoreCase))?.Id)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            user.Roles = user.Roles.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        }

        foreach (var app in config.Apps)
        {
            app.ClientId = app.ClientId.Trim();
            app.RedirectUris = app.RedirectUris.Select(u => u.Trim()).Where(u => u.Length > 0).ToList();
        }
    }

    public static async Task<string> UniqueSlugAsync(IdentityDbContext db, string wanted, Guid? except, CancellationToken ct)
    {
        var slug = wanted;
        // Local holds providers added but not saved yet: the earlier ones in the same import.
        for (var n = 2; db.Providers.Local.Any(p => p.Slug == slug && p.Id != except) || await db.Providers.AnyAsync(p => p.Slug == slug && p.Id != except, ct); n++)
        {
            slug = $"{wanted}-{n}";
        }

        return slug;
    }

    private static IResult Error(string message) => Results.BadRequest(new { errorMessage = message });

    private static IResult NotFound(string message = "We couldn't find that identity provider.") => Results.NotFound(new { errorMessage = message });

    private static IResult Gone() => Results.Json(new { errorMessage = "This sign-in has expired or was already used. Start it again from your app." }, statusCode: 410);
}
