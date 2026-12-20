var builder = DistributedApplication.CreateBuilder(args);

// DevEcho stands in for the real payments provider. Name the resource after the upstream it replaces, so service
// discovery hands Shop.Api "http://payments" just as it would in an environment with the real thing.
var payments = builder
    .AddContainer("payments", "ghcr.io/odickins/devecho", "latest")
    .WithHttpEndpoint(targetPort: 8080, name: "http")               // mocks on every path, admin UI at /admin
    .WithEndpoint(targetPort: 2525, name: "smtp", scheme: "tcp")    // SMTP inbox: mail sent here shows on the Inbox page
    .WithBindMount("./mocks/flows.json", "/seed/flows.json", isReadOnly: true)
    .WithEnvironment("DevEcho__SeedFile", "/seed/flows.json")
    .WithEnvironment("DevEcho__SeedMode", "replace")                // the file wins on every start
    .WithHttpHealthCheck("/admin/health/ready");

var smtp = payments.GetEndpoint("smtp");

builder.AddDotnetProject("shop-api", "../Shop.Api/Shop.Api.csproj")
    // Service discovery: sets services__payments__http__0, so "http://payments" resolves to DevEcho.
    .WithReference(payments.GetEndpoint("http"))
    // Or plain configuration, for apps that read a base URL setting instead.
    .WithEnvironment("Payments__BaseUrl", payments.GetEndpoint("http"))
    .WithEnvironment("Smtp__Host", smtp.Property(EndpointProperty.Host))
    .WithEnvironment("Smtp__Port", smtp.Property(EndpointProperty.Port))
    .WaitFor(payments);

builder.Build().Run();
