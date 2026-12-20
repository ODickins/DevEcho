var builder = DistributedApplication.CreateBuilder(args);

// DevEcho stands in for Twilio and for a loyalty API we don't run locally, catches the API's mail in its Inbox, and
// records its outgoing calls on the Traffic page. The admin UI is linked from the Aspire dashboard.
var devEcho = builder.AddDevEcho(httpPort: 5080)
    // A ready-made mock: DevEchoTemplates lists them all, grouped like the "New from template" picker.
    .WithTemplates(DevEchoTemplates.Sms.Twilio)
    // Our own flows, exported from the Flows page (Select, Export selected) and saved next to the AppHost.
    .WithFlows("mocks/flows.json");

builder.AddDotnetProject("api", "../DevEcho.Sample.Api/DevEcho.Sample.Api.csproj")
    // Base URLs for the mocked services.
    .WithDevEchoUrl(devEcho, "Twilio__BaseUrl")
    .WithDevEchoUrl(devEcho, "Loyalty__BaseUrl", "/loyalty")
    .WithEnvironment("Twilio__AccountSid", "ACtest00000000000000000000000000")
    .WithEnvironment("Twilio__AuthToken", "not-a-real-token")
    // Smtp__Host and Smtp__Port point at DevEcho's SMTP inbox.
    .WithDevEchoSmtp(devEcho)
    // Other outgoing HTTP calls go through DevEcho's proxy and show on the Traffic page.
    .WithDevEchoProxy(devEcho)
    .WaitFor(devEcho);

builder.Build().Run();
