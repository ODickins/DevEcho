using System.Net.Mail;

var builder = WebApplication.CreateBuilder(args);

// Resolves "http://payments" from services__payments__http__0, which Aspire's WithReference sets.
builder.Services.AddServiceDiscovery();
builder.Services.ConfigureHttpClientDefaults(http => http.AddServiceDiscovery());

builder.Services.AddHttpClient("payments", client =>
{
    // In production this setting points at the real provider; under Aspire it points at DevEcho.
    client.BaseAddress = new Uri(builder.Configuration["Payments:BaseUrl"] ?? "http://payments");
    client.DefaultRequestHeaders.Authorization = new("Bearer", builder.Configuration["Payments:ApiKey"] ?? "dev");
});

var app = builder.Build();

app.MapPost("/orders/{reference}/pay", async (string reference, PayRequest pay, IHttpClientFactory factory, IConfiguration config) =>
{
    var client = factory.CreateClient("payments");
    using var response = await client.PostAsJsonAsync("/v1/payments", new
    {
        amount = pay.Amount,
        currency = "GBP",
        reference,
        card = new { number = pay.CardNumber },
    });
    if (!response.IsSuccessStatusCode)
    {
        return Results.Problem(await response.Content.ReadAsStringAsync(), statusCode: 502);
    }

    var payment = await response.Content.ReadFromJsonAsync<Payment>();

    using var smtp = new SmtpClient(config["Smtp:Host"] ?? "localhost", int.Parse(config["Smtp:Port"] ?? "25"));
    await smtp.SendMailAsync("shop@example.test", pay.Email, "Your receipt", $"Payment {payment!.Id} for {reference} succeeded.");

    return Results.Ok(payment);
});

app.Run();

internal sealed record PayRequest(int Amount, string CardNumber, string Email);

internal sealed record Payment(string Id, string Status, int Amount, string Currency, string? Reference);
