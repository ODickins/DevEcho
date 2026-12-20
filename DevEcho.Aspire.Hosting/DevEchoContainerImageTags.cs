using System.Reflection;

namespace Aspire.Hosting;

/// <summary>The container image <see cref="DevEchoBuilderExtensions.AddDevEcho"/> runs by default.</summary>
public static class DevEchoContainerImageTags
{
    /// <summary>ghcr.io</summary>
    public const string Registry = "ghcr.io";

    /// <summary>odickins/devecho</summary>
    public const string Image = "odickins/devecho";

    /// <summary>
    /// The tag matching this package: package 1.2.3 runs image 1.2.3. Builds without a version use "latest".
    /// </summary>
    public static string Tag { get; } =
        typeof(DevEchoContainerImageTags).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DevEchoImageTag")?.Value is { Length: > 0 } tag
            ? tag
            : "latest";
}
