using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>Adds DevEcho (mock HTTP server, SMTP inbox, debugging HTTP proxy) to an Aspire app.</summary>
public static class DevEchoBuilderExtensions
{
    /// <summary>
    /// Adds the DevEcho container. Its admin UI is linked from the Aspire dashboard; the mock, SMTP and proxy
    /// endpoints are on <see cref="DevEchoResource"/> for other resources to use.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="name">The resource name. Other containers reach DevEcho by it.</param>
    /// <param name="httpPort">Host port for mocks and the admin UI. Null picks a free port on each run.</param>
    /// <param name="smtpPort">Host port for the SMTP inbox. Null picks a free port on each run.</param>
    /// <param name="proxyPort">Host port for the debugging HTTP proxy. Null picks a free port on each run.</param>
    /// <param name="adminPath">Path the admin UI and its API are served under. Mocks can't use paths below it.</param>
    /// <example>
    /// <code language="csharp">
    /// var devEcho = builder.AddDevEcho()
    ///     .WithTemplates(DevEchoTemplates.Payments.Stripe.All)
    ///     .WithFlows("mocks/flows.json");
    ///
    /// builder.AddDotnetProject("api", "../Shop.Api/Shop.Api.csproj")
    ///     .WithEnvironment("Stripe__BaseUrl", devEcho.Resource.BaseUrl)
    ///     .WithDevEchoSmtp(devEcho)
    ///     .WaitFor(devEcho);
    /// </code>
    /// </example>
    public static IResourceBuilder<DevEchoResource> AddDevEcho(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name = "devecho",
        int? httpPort = null,
        int? smtpPort = null,
        int? proxyPort = null,
        string adminPath = "/admin")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var resource = new DevEchoResource(name, adminPath);
        var seed = new DevEchoSeedAnnotation();

        return builder.AddResource(resource)
            .WithAnnotation(seed)
            .WithImage(DevEchoContainerImageTags.Image, DevEchoContainerImageTags.Tag)
            .WithImageRegistry(DevEchoContainerImageTags.Registry)
            .WithHttpEndpoint(port: httpPort, targetPort: DevEchoResource.HttpTargetPort, name: DevEchoResource.HttpEndpointName)
            .WithEndpoint(port: smtpPort, targetPort: DevEchoResource.SmtpTargetPort, name: DevEchoResource.SmtpEndpointName, scheme: "tcp")
            .WithEndpoint(port: proxyPort, targetPort: DevEchoResource.ProxyTargetPort, name: DevEchoResource.ProxyEndpointName, scheme: "tcp")
            .WithEnvironment("DevEcho__AdminPath", resource.AdminPath)
            // Other containers reach DevEcho by its resource name; the admin API only answers host names it knows.
            .WithEnvironment("DevEcho__AdminHosts__0", name)
            .WithEnvironment(context =>
            {
                var identity = resource.Annotations.OfType<DevEchoIdentityAnnotation>().FirstOrDefault();
                if (seed.Sources.Count > 0)
                {
                    context.EnvironmentVariables["DevEcho__SeedFile"] = DevEchoSeedFile.ContainerPath;
                }

                if (identity is { Providers.Count: > 0 })
                {
                    context.EnvironmentVariables["DevEcho__IdentitySeedFile"] = DevEchoIdentityAnnotation.ContainerPath;
                }

                if (seed.Sources.Count > 0 || identity is { Providers.Count: > 0 })
                {
                    context.EnvironmentVariables["DevEcho__SeedMode"] = seed.Mode == DevEchoSeedMode.Add ? "add" : "replace";
                }
            })
            .WithContainerFiles(DevEchoSeedFile.ContainerFolder, async (_, cancellationToken) =>
            {
                const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                var files = new List<ContainerFileSystemItem>();
                if (seed.Sources.Count > 0)
                {
                    files.Add(new ContainerFile
                    {
                        Name = DevEchoSeedFile.FileName,
                        Contents = await DevEchoSeedFile.BuildAsync(seed.Sources, cancellationToken).ConfigureAwait(false),
                        Mode = mode,
                    });
                }

                var identity = resource.Annotations.OfType<DevEchoIdentityAnnotation>().FirstOrDefault();
                if (identity is { Providers.Count: > 0 })
                {
                    // The address browsers use becomes the issuer, so apps in containers still see the browser's one.
                    var hostUrl = await resource.HttpEndpoint.GetValueAsync(cancellationToken).ConfigureAwait(false);
                    files.Add(new ContainerFile
                    {
                        Name = DevEchoIdentityAnnotation.FileName,
                        Contents = await identity.BuildAsync(hostUrl?.TrimEnd('/'), cancellationToken).ConfigureAwait(false),
                        Mode = mode,
                    });
                }

                return files;
            })
            .WithHttpHealthCheck(resource.AdminPath + "/health/ready", endpointName: DevEchoResource.HttpEndpointName)
            .WithUrls(context =>
            {
                foreach (var url in context.Urls)
                {
                    switch (url.Endpoint?.EndpointName)
                    {
                        case DevEchoResource.HttpEndpointName:
                            url.Url = url.Url.TrimEnd('/') + resource.AdminPath;
                            url.DisplayText = "Admin UI";
                            break;
                        case DevEchoResource.SmtpEndpointName:
                            url.DisplayText = "SMTP inbox";
                            url.DisplayLocation = UrlDisplayLocation.DetailsOnly;
                            break;
                        case DevEchoResource.ProxyEndpointName:
                            url.DisplayText = "HTTP proxy";
                            url.DisplayLocation = UrlDisplayLocation.DetailsOnly;
                            break;
                    }
                }
            });
    }

    /// <summary>
    /// Loads ready-made flow templates when DevEcho starts:
    /// <c>.WithTemplates(DevEchoTemplates.Email.SendGrid, DevEchoTemplates.Sms.Twilio)</c>.
    /// </summary>
    public static IResourceBuilder<DevEchoResource> WithTemplates(this IResourceBuilder<DevEchoResource> builder, params DevEchoTemplate[] templates) =>
        builder.WithTemplates((IEnumerable<DevEchoTemplate>)templates);

    /// <summary>
    /// Loads ready-made flow templates when DevEcho starts: a whole group, such as
    /// <c>DevEchoTemplates.Payments.All</c>, or every one with <c>DevEchoTemplates.All</c>.
    /// </summary>
    public static IResourceBuilder<DevEchoResource> WithTemplates(this IResourceBuilder<DevEchoResource> builder, IEnumerable<DevEchoTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(templates);

        var seed = Seed(builder);
        foreach (var template in templates)
        {
            ArgumentNullException.ThrowIfNull(template, nameof(templates));
            seed.Sources.Add(DevEchoSeedSource.FromTemplate(template));
        }

        return builder;
    }

    /// <summary>
    /// Loads ready-made flow templates by id ("email/sendgrid", see <see cref="DevEchoTemplateIds"/>) when DevEcho starts.
    /// </summary>
    /// <exception cref="ArgumentException">An id doesn't name a template.</exception>
    public static IResourceBuilder<DevEchoResource> WithTemplates(this IResourceBuilder<DevEchoResource> builder, params string[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var templates = new List<DevEchoTemplate>(ids.Length);
        foreach (var id in ids)
        {
            templates.Add(DevEchoTemplate.Find(id)
                ?? throw new ArgumentException($"There's no DevEcho template with the id '{id}'. DevEchoTemplateIds lists them.", nameof(ids)));
        }

        return builder.WithTemplates(templates);
    }

    /// <summary>
    /// Loads flows from a JSON file when DevEcho starts: what <b>Export selected</b> on the Flows page saves.
    /// The file is read each time the AppHost starts DevEcho, so export, save over it and restart.
    /// </summary>
    /// <param name="builder">The DevEcho resource.</param>
    /// <param name="path">The file, relative to the AppHost project's folder unless it's absolute.</param>
    /// <remarks>
    /// Flows are merged in the order you add them. A flow with the same method and path as an earlier one (a template,
    /// say) replaces it. Secrets in an exported file are written as <c>{{ env.DEVECHO_... }}</c>: set those variables
    /// on DevEcho with <c>WithEnvironment</c>, from a secret parameter.
    /// </remarks>
    public static IResourceBuilder<DevEchoResource> WithFlows(this IResourceBuilder<DevEchoResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path, builder.ApplicationBuilder.AppHostDirectory);
        Seed(builder).Sources.Add(DevEchoSeedSource.FromFile(fullPath));
        return builder;
    }

    /// <summary>Loads flows from JSON text (an array of flows, in the Export format) when DevEcho starts.</summary>
    public static IResourceBuilder<DevEchoResource> WithFlowsJson(this IResourceBuilder<DevEchoResource> builder, string json)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        Seed(builder).Sources.Add(DevEchoSeedSource.FromJson(json));
        return builder;
    }

    /// <summary>
    /// What happens to a seeded flow that's already in DevEcho's database (only possible with a data volume):
    /// <see cref="DevEchoSeedMode.Replace"/> (default) overwrites it, <see cref="DevEchoSeedMode.Add"/> keeps your UI edits.
    /// </summary>
    public static IResourceBuilder<DevEchoResource> WithSeedMode(this IResourceBuilder<DevEchoResource> builder, DevEchoSeedMode mode)
    {
        ArgumentNullException.ThrowIfNull(builder);
        Seed(builder).Mode = mode;
        return builder;
    }

    /// <summary>
    /// Keeps DevEcho's database (flows, history, inbox, captured traffic) in a named volume, so it survives restarts.
    /// Without one, every run starts empty apart from the flows you seed.
    /// </summary>
    /// <param name="builder">The DevEcho resource.</param>
    /// <param name="name">Volume name. Null makes one from the app and resource names.</param>
    public static IResourceBuilder<DevEchoResource> WithDataVolume(this IResourceBuilder<DevEchoResource> builder, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithVolume(name ?? VolumeNameGenerator.Generate(builder, "data"), "/data");
    }

    /// <summary>Keeps DevEcho's database in a folder on the AppHost machine, so it survives restarts.</summary>
    /// <param name="builder">The DevEcho resource.</param>
    /// <param name="source">The folder, relative to the AppHost project's folder unless it's absolute.</param>
    public static IResourceBuilder<DevEchoResource> WithDataBindMount(this IResourceBuilder<DevEchoResource> builder, string source)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return builder.WithBindMount(source, "/data");
    }

    /// <summary>
    /// Serves files to Static file steps from a folder on the AppHost machine (DevEcho's fixtures folder).
    /// </summary>
    /// <param name="builder">The DevEcho resource.</param>
    /// <param name="source">The folder, relative to the AppHost project's folder unless it's absolute.</param>
    /// <param name="isReadOnly">Mounts it read-only. Uploading fixtures from the admin UI then fails.</param>
    public static IResourceBuilder<DevEchoResource> WithFixtures(this IResourceBuilder<DevEchoResource> builder, string source, bool isReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return builder
            .WithBindMount(source, "/fixtures", isReadOnly)
            .WithEnvironment("DevEcho__FixturesPath", "/fixtures");
    }

    /// <summary>
    /// Sets a DevEcho setting, by its configuration key: <c>.WithSetting("HistoryRetention", "1.00:00:00")</c> sets
    /// <c>DevEcho__HistoryRetention</c>. Nested keys use ":" or "__", such as "Smtp:MaxMessageSize".
    /// </summary>
    public static IResourceBuilder<DevEchoResource> WithSetting(this IResourceBuilder<DevEchoResource> builder, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var name = key.Replace(":", "__", StringComparison.Ordinal);
        if (!name.StartsWith("DevEcho__", StringComparison.OrdinalIgnoreCase))
        {
            name = "DevEcho__" + name;
        }

        return builder.WithEnvironment(name, value);
    }

    private static DevEchoSeedAnnotation Seed(IResourceBuilder<DevEchoResource> builder)
    {
        var seed = builder.Resource.Annotations.OfType<DevEchoSeedAnnotation>().FirstOrDefault();
        if (seed is null)
        {
            seed = new DevEchoSeedAnnotation();
            builder.WithAnnotation(seed);
        }

        return seed;
    }
}
