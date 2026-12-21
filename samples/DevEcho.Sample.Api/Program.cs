using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using Microsoft.Identity.Web;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Base URLs come from the AppHost (WithDevEchoUrl); in production they'd be the real services.
builder.Services.AddHttpClient("twilio", client => client.BaseAddress = new Uri(config["Twilio:BaseUrl"] ?? "https://api.twilio.com"));
builder.Services.AddHttpClient("loyalty", client => client.BaseAddress = new Uri((config["Loyalty:BaseUrl"] ?? "https://loyalty.example.com").TrimEnd('/') + "/"));
builder.Services.AddHttpClient("web");

// Tokens from DevEcho's mock Entra ID. The AppHost fills the AzureAd section (WithDevEchoEntraId), including
// RequireHttpsMetadata=false because DevEcho runs on plain HTTP; in production it'd be the real tenant.
builder.Services.AddAuthentication().AddMicrosoftIdentityWebApi(config.GetSection("AzureAd"));
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "POST /notify with { \"phone\": \"+447700900123\", \"email\": \"someone@example.com\", \"customerId\": \"42\" }");

// Looks up the customer's points, texts them and emails them. Everything lands in DevEcho: the calls on History, the mail in Inbox.
app.MapPost("/notify", async (NotifyRequest request, IHttpClientFactory http, CancellationToken cancellationToken) =>
{
    var loyalty = await http.CreateClient("loyalty")
        .GetFromJsonAsync<LoyaltyBalance>($"customers/{Uri.EscapeDataString(request.CustomerId)}", cancellationToken);
    var message = $"You have {loyalty?.Points ?? 0} points.";

    // Twilio: form post with Basic auth (account SID and auth token).
    var sid = config["Twilio:AccountSid"]!;
    var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{sid}:{config["Twilio:AuthToken"]}"));
    using var sms = new HttpRequestMessage(HttpMethod.Post, $"/2010-04-01/Accounts/{sid}/Messages.json")
    {
        Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["To"] = request.Phone,
            ["From"] = "+15005550006",
            ["Body"] = message,
        }),
    };
    sms.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
    using var smsResponse = await http.CreateClient("twilio").SendAsync(sms, cancellationToken);

    // Mail goes to DevEcho's SMTP inbox (Smtp__Host and Smtp__Port from WithDevEchoSmtp).
    using var smtp = new SmtpClient(config["Smtp:Host"] ?? "localhost", config.GetValue("Smtp:Port", 25));
    using var mail = new MailMessage("shop@example.com", request.Email, "Your points", message);
    await smtp.SendMailAsync(mail, cancellationToken);

    return Results.Ok(new { message, sms = (int)smsResponse.StatusCode });
});

// Any other outgoing call goes through DevEcho's proxy (WithDevEchoProxy) and shows on the Traffic page.
app.MapGet("/outbound", async (IHttpClientFactory http, CancellationToken cancellationToken) =>
{
    using var response = await http.CreateClient("web").GetAsync("http://example.com/", cancellationToken);
    return Results.Ok(new { status = (int)response.StatusCode });
});

// Who called: needs an access token for the API from DevEcho's mock Entra ID. On DevEcho's Identity page, open
// the provider, Try sign-in as "Sample API", and send the access token as a Bearer header.
app.MapGet("/me", (System.Security.Claims.ClaimsPrincipal user) => Results.Ok(new
{
    name = user.FindFirst("name")?.Value,
    objectId = user.GetObjectId(),
    roles = user.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value),
    groups = user.FindAll("groups").Select(c => c.Value),
})).RequireAuthorization();

app.Run();

internal sealed record NotifyRequest(string Phone, string Email, string CustomerId);

internal sealed record LoyaltyBalance(string CustomerId, int Points, string Tier);
