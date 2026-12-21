using Microsoft.AspNetCore.DataProtection;

namespace DevEcho.Server.Calls;

/// <summary>Encrypts secrets (such as SMTP passwords) stored in processor settings.</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    public const string Prefix = "enc:";
    private readonly IDataProtector _protector = provider.CreateProtector("DevEcho.ProcessorSecrets");

    public static bool IsProtected(string? value) => value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>Encrypts a plain value. Empty values, already-encrypted values and environment references ({{ env.X }}) are left alone.</summary>
    public string? Protect(string? value) =>
        string.IsNullOrEmpty(value) || IsProtected(value) || IsEnvironmentReference(value)
            ? value
            : Prefix + _protector.Protect(value);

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

        try
        {
            return _protector.Unprotect(value![Prefix.Length..]);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new Processing.ProcessorException("A stored password can't be decrypted (the server's keys changed). Enter it again.");
        }
    }
}
