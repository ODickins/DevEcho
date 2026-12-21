namespace DevEcho.Server.Identity;

/// <summary>A provider loaded for one request: its stored settings, template, keys and the addresses to publish.</summary>
public sealed class ProviderContext
{
    public required IdentityProviderEntity Entity { get; init; }
    public required IdentityConfig Config { get; init; }
    public required IdentityTemplate Template { get; init; }
    public required SigningMaterial Keys { get; init; }

    /// <summary>Base address browsers use, e.g. http://localhost:5080/admin/idp/entra (PublicBaseUrl, else the request's).</summary>
    public required string PublicBase { get; init; }

    /// <summary>Base address of the current request; back-channel endpoints (token, keys, userinfo) use it.</summary>
    public required string RequestBase { get; init; }

    public IdentitySettings Settings => Config.Settings;

    /// <summary>The template's tenant value, or its default.</summary>
    public string Tenant => string.IsNullOrWhiteSpace(Settings.Tenant) ? Template.DefaultTenant : Settings.Tenant.Trim();

    public string FrontChannel(string relative) => PublicBase + "/" + relative;

    public string BackChannel(string relative) => RequestBase + "/" + relative;

    public MockApp? FindApp(string? clientId) =>
        string.IsNullOrEmpty(clientId) ? null : Config.Apps.FirstOrDefault(a => string.Equals(a.ClientId, clientId, StringComparison.OrdinalIgnoreCase));

    public MockApp? FindSamlApp(string? entityId) =>
        string.IsNullOrEmpty(entityId)
            ? null
            : Config.Apps.FirstOrDefault(a => string.Equals(a.SamlEntityId, entityId, StringComparison.Ordinal))
              ?? FindApp(entityId);

    public MockUser? FindUser(string? idOrName) =>
        string.IsNullOrEmpty(idOrName)
            ? null
            : Config.Users.FirstOrDefault(u => string.Equals(u.Id, idOrName, StringComparison.OrdinalIgnoreCase))
              ?? Config.Users.FirstOrDefault(u => string.Equals(u.Username, idOrName, StringComparison.OrdinalIgnoreCase))
              ?? Config.Users.FirstOrDefault(u => string.Equals(u.Email, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The user's groups, in the order the provider lists them.</summary>
    public IEnumerable<MockGroup> GroupsOf(MockUser user) =>
        Config.Groups.Where(g => user.Groups.Contains(g.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>Group values for the groups claim, per <see cref="IdentitySettings.GroupClaim"/>; null when switched off or empty.</summary>
    public List<string>? GroupClaimValues(MockUser user, Func<MockGroup, string>? nameFormat = null)
    {
        if (Settings.GroupClaim == GroupClaimKinds.None)
        {
            return null;
        }

        var values = GroupsOf(user)
            .Select(g => Settings.GroupClaim == GroupClaimKinds.Names ? (nameFormat ?? (x => x.Name))(g) : g.Id)
            .ToList();
        return values.Count == 0 ? null : values;
    }
}
