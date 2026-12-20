using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;

namespace DevEcho.Server.Identity;

public static class IdentityProtocols
{
    public const string Oidc = "oidc";
    public const string Saml = "saml";
}

/// <summary>A sign-in waiting on the picker page: what the app asked for and where the answer goes.</summary>
public sealed class PendingSignIn
{
    public Guid Id { get; } = Guid.CreateVersion7();
    public required Guid ProviderId { get; init; }
    public required string Slug { get; init; }
    public required string Protocol { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Started from the admin UI's "Try sign-in" button: the result comes back to us.</summary>
    public bool IsTest { get; init; }

    public string? LoginHint { get; init; }

    // OpenID Connect
    public string ClientId { get; init; } = string.Empty;
    public string RedirectUri { get; init; } = string.Empty;
    public string ResponseType { get; init; } = "code";
    public string ResponseMode { get; init; } = "query";
    public string? State { get; init; }
    public string? Nonce { get; init; }
    public IReadOnlyList<string> Scopes { get; init; } = [];
    public string? CodeChallenge { get; init; }
    public string? CodeChallengeMethod { get; init; }
    public bool V1 { get; init; }
    public string? Resource { get; init; }
    public string? TenantSegment { get; init; }

    // SAML
    public string? SamlRequestId { get; init; }
    public string? SamlAcsUrl { get; init; }
    public string? SamlSpEntityId { get; init; }
    public string? RelayState { get; init; }
}

public sealed class AuthorizationCode
{
    public required Guid ProviderId { get; init; }
    public required string ClientId { get; init; }
    public required string RedirectUri { get; init; }
    public required string UserId { get; init; }
    public required IReadOnlyList<string> Scopes { get; init; }
    public string? Nonce { get; init; }
    public string? CodeChallenge { get; init; }
    public string? CodeChallengeMethod { get; init; }
    public bool V1 { get; init; }
    public string? Resource { get; init; }
    public required DateTimeOffset AuthTime { get; init; }
    public required string SessionId { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>What a refresh token carries. Refresh tokens are encrypted, so they survive restarts.</summary>
public sealed record RefreshPayload(Guid P, string U, string C, List<string> S, bool V1, string? R, long At, string Sid);

/// <summary>One line in a provider's recent activity list.</summary>
public sealed record IdentityActivity(DateTimeOffset At, Guid ProviderId, string Kind, string? User, string? App, string? Detail, bool Failed);

/// <summary>In-memory state for sign-ins in progress: pending pages, one-time codes, the activity log.</summary>
public sealed class IdentityRuntime(TimeProvider time, IDataProtectionProvider dataProtection)
{
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    private const int ActivityKept = 300;

    private readonly ConcurrentDictionary<Guid, PendingSignIn> _pending = new();
    private readonly ConcurrentDictionary<string, AuthorizationCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<IdentityActivity> _activity = new();
    private readonly ITimeLimitedDataProtector _refresh = dataProtection.CreateProtector("DevEcho.IdentityRefreshTokens").ToTimeLimitedDataProtector();
    private readonly IDataProtector _remember = dataProtection.CreateProtector("DevEcho.IdentityRememberedUser");

    public DateTimeOffset Now => time.GetUtcNow();

    public PendingSignIn Add(PendingSignIn pending)
    {
        Sweep();
        _pending[pending.Id] = pending;
        return pending;
    }

    public PendingSignIn? Find(Guid id) =>
        _pending.TryGetValue(id, out var pending) && pending.CreatedAt + PendingLifetime > Now ? pending : null;

    public void Remove(Guid id) => _pending.TryRemove(id, out _);

    private readonly ConcurrentDictionary<Guid, (SignInAnswer Answer, DateTimeOffset Expires)> _answers = new();

    /// <summary>Keeps a finished sign-in's answer for the browser to collect once, within two minutes.</summary>
    public Guid StoreAnswer(SignInAnswer answer)
    {
        var id = Guid.CreateVersion7();
        _answers[id] = (answer, Now + TimeSpan.FromMinutes(2));
        foreach (var (key, value) in _answers)
        {
            if (value.Expires < Now)
            {
                _answers.TryRemove(key, out _);
            }
        }

        return id;
    }

    public SignInAnswer? TakeAnswer(Guid id) =>
        _answers.TryRemove(id, out var found) && found.Expires > Now ? found.Answer : null;

    public string IssueCode(AuthorizationCode code)
    {
        Sweep();
        var value = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _codes[value] = code;
        return value;
    }

    public DateTimeOffset CodeExpiry => Now + CodeLifetime;

    /// <summary>Takes a code; each code works once.</summary>
    public AuthorizationCode? RedeemCode(string? code) =>
        code is not null && _codes.TryRemove(code, out var found) && found.ExpiresAt > Now ? found : null;

    public string ProtectRefresh(RefreshPayload payload, TimeSpan lifetime) =>
        _refresh.Protect(JsonSerializer.Serialize(payload), Now + lifetime);

    public RefreshPayload? UnprotectRefresh(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RefreshPayload>(_refresh.Unprotect(token));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public string ProtectRemembered(string userId) => _remember.Protect(userId);

    public string? UnprotectRemembered(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return _remember.Unprotect(value);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public void Record(Guid providerId, string kind, string? user, string? app, string? detail = null, bool failed = false)
    {
        _activity.Enqueue(new IdentityActivity(Now, providerId, kind, user, app, detail, failed));
        while (_activity.Count > ActivityKept && _activity.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<IdentityActivity> Activity(Guid providerId, int take = 50) =>
        _activity.Where(a => a.ProviderId == providerId).Reverse().Take(take).ToList();

    private void Sweep()
    {
        var now = Now;
        foreach (var (id, pending) in _pending)
        {
            if (pending.CreatedAt + PendingLifetime < now)
            {
                _pending.TryRemove(id, out _);
            }
        }

        foreach (var (key, code) in _codes)
        {
            if (code.ExpiresAt < now)
            {
                _codes.TryRemove(key, out _);
            }
        }
    }
}
