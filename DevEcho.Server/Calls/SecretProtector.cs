using System.Text.Json;
using DevEcho.Server.Processing;
using Microsoft.AspNetCore.DataProtection;

namespace DevEcho.Server.Calls;

/// <summary>
/// Encrypts secrets stored in processor settings. A password (SMTP, JWT) is encrypted as it is. A secret we send to another
/// system is encrypted together with where it goes (<see cref="ProtectFor"/>), so pointing the step somewhere else can't
/// carry a hidden value along.
/// </summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    public const string Prefix = "enc:";

    /// <summary>In front of a secret that is tied to a destination. Encrypted text itself never holds a colon.</summary>
    private const string SentPrefix = Prefix + "to:";

    private const string CantDecrypt = "A stored password can't be decrypted (the server's keys changed). Enter it again.";

    private readonly IDataProtector _protector = provider.CreateProtector("DevEcho.ProcessorSecrets");
    private readonly IDataProtector _sentProtector = provider.CreateProtector("DevEcho.SentSecrets");

    private sealed record SentSecret(string To, string Value);

    public static bool IsProtected(string? value) => value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>Encrypts a plain value. Empty values, already-encrypted values and environment references ({{ env.X }}) are left alone.</summary>
    public string? Protect(string? value) =>
        string.IsNullOrEmpty(value) || IsProtected(value) || IsEnvironmentReference(value)
            ? value
            : Prefix + _protector.Protect(value);

    /// <summary>Like <see cref="Protect"/>, for a secret that may only be sent to <paramref name="destination"/>.</summary>
    public string? ProtectFor(string? value, string destination) =>
        string.IsNullOrEmpty(value) || IsProtected(value) || IsEnvironmentReference(value)
            ? value
            : SentPrefix + _sentProtector.Protect(JsonSerializer.Serialize(new SentSecret(destination, value)));

    /// <summary>True for a whole value of the form {{ env.NAME }}.</summary>
    public static bool IsEnvironmentReference(string? value) => value is not null && EnvReference.IsMatch(value);

    /// <summary>A whole value of the form {{ env.NAME }}: read from the environment, which is how exported flows carry secrets.</summary>
    private static readonly System.Text.RegularExpressions.Regex EnvReference =
        new(@"^\s*\{\{\s*env\.([A-Za-z_][A-Za-z0-9_]*)\s*\}\}\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public string? Unprotect(string? value)
    {
        if (value is not null && EnvReference.Match(value) is { Success: true } match)
        {
            return Environment.GetEnvironmentVariable(match.Groups[1].Value) ?? string.Empty;
        }

        if (!IsProtected(value))
        {
            return value;
        }

        if (value!.StartsWith(SentPrefix, StringComparison.Ordinal))
        {
            throw new ProcessorException("This secret was saved for another step. Enter it again.");
        }

        return Decrypt(_protector, value[Prefix.Length..]);
    }

    /// <summary>Reads a secret we're about to send to <paramref name="destination"/>. Refuses one that was saved for somewhere else.</summary>
    public string? UnprotectFor(string? value, string destination)
    {
        if (!IsProtected(value))
        {
            return Unprotect(value);
        }

        return SentProblem(value, destination) is { } problem ? throw new ProcessorException(problem) : ReadSent(value!).Value;
    }

    /// <summary>
    /// Why a stored secret can't be sent to <paramref name="destination"/>, or null. One we can't decrypt has no problem here:
    /// that shows when the step runs, as for passwords.
    /// </summary>
    public string? SentProblem(string? value, string destination)
    {
        if (!IsProtected(value))
        {
            return null;
        }

        if (!value!.StartsWith(SentPrefix, StringComparison.Ordinal))
        {
            return "This secret was saved for another step. Enter it again.";
        }

        try
        {
            return ReadSent(value).To == destination ? null
                : "This step now sends somewhere else than when this secret was saved. Enter the secret again to send it there.";
        }
        catch (ProcessorException)
        {
            return null;
        }
    }

    /// <summary>The value of any stored secret, only for comparing it with another one. Never show or send what this returns.</summary>
    public string? Reveal(string? value) =>
        value?.StartsWith(SentPrefix, StringComparison.Ordinal) == true ? ReadSent(value).Value : Unprotect(value);

    private SentSecret ReadSent(string value) =>
        JsonSerializer.Deserialize<SentSecret>(Decrypt(_sentProtector, value[SentPrefix.Length..])) ?? throw new ProcessorException(CantDecrypt);

    private static string Decrypt(IDataProtector protector, string text)
    {
        try
        {
            return protector.Unprotect(text);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new ProcessorException(CantDecrypt);
        }
    }
}
