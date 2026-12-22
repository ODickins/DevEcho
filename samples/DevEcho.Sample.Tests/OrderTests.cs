using System.Net.Http.Json;
using System.Net.Mail;
using DevEcho.Testing;

namespace DevEcho.Sample.Tests;

/// <summary>What DevEcho.Testing can check. Each test uses its own order id, so they can run side by side.</summary>
public sealed class OrderTests
{
    private readonly DevEchoFixture _fixture;
    private readonly DevEchoClient _devEcho;
    private readonly string _orderId = $"order-{Guid.NewGuid():N}";

    public OrderTests(DevEchoFixture fixture)
    {
        fixture.SkipUnlessRunning();
        _fixture = fixture;
        _devEcho = fixture.DevEcho;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task PlaceOrderAsync(int quantity = 1)
    {
        using var response = await _fixture.App.PostAsJsonAsync("/sample-tests/orders", new { id = _orderId, quantity, phone = "+447700900123" }, Token);
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_order_is_sent_once()
    {
        await PlaceOrderAsync();

        // Change times to 2 to see what a failed check looks like.
        await _devEcho.VerifyCalledAsync("sample-place-order", times: 1, value: _orderId, cancellationToken: Token);
    }

    [Fact]
    public async Task The_order_has_the_right_quantity()
    {
        await PlaceOrderAsync(quantity: 3);

        var requests = await _devEcho.VerifyRequestedAsync(HttpMethod.Post, "/sample-tests/orders", atLeast: 1, cancellationToken: Token);
        var sent = await _devEcho.GetStoredAsync<StoredOrder>("sample_orders", _orderId, Token);

        Assert.NotEmpty(requests);
        Assert.Equal(3, sent?.Quantity);
    }

    [Fact]
    public async Task The_customer_gets_a_text()
    {
        await PlaceOrderAsync();

        var text = await _devEcho.WaitForMessageAsync(channel: "SMS", search: _orderId, cancellationToken: Token);

        Assert.Equal("+447700900123", text.To);
        Assert.Equal($"Order {_orderId} is on its way.", text.Body);
    }

    [Fact]
    public async Task The_customer_gets_a_receipt_by_email()
    {
        using var smtp = new SmtpClient(DevEchoFixture.Url.Host, DevEchoFixture.SmtpPort);
        using var receipt = new MailMessage("shop@example.com", "sam@example.com", $"Receipt for {_orderId}", "Thanks for your order.");
        await smtp.SendMailAsync(receipt, Token);

        var email = await _devEcho.WaitForEmailAsync(recipient: "sam@example.com", subject: _orderId, cancellationToken: Token);

        Assert.Contains("Thanks for your order.", email.Text);
    }

    private sealed record StoredOrder(int Quantity);
}
