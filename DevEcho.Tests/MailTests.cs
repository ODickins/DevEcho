using System.Net;
using System.Net.Http.Json;
using DevEcho.Server.Mail;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

public sealed class MailTests : IDisposable
{
    private readonly DevEchoFactory _factory = new() { SmtpEnabled = true };
    private readonly HttpClient _client;

    public MailTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task SendAsync(MimeMessage message, string? username = null, bool startTls = false)
    {
        using var smtp = new SmtpClient();
        // Our certificate is self-signed, so the test client accepts it.
        smtp.ServerCertificateValidationCallback = (_, _, _, _) => true;
        await ConnectAsync(smtp, startTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None);
        Assert.Equal(startTls, smtp.IsSecure);
        if (username is not null)
        {
            await smtp.AuthenticateAsync(username, "anything");
        }

        await smtp.SendAsync(new MailKit.SendRequest(message));
        await smtp.DisconnectAsync(true);
    }

    private Task ConnectAsync(SmtpClient smtp, SecureSocketOptions options) => ConnectWithAsync(smtp, "127.0.0.1", options);

    /// <summary>The listener binds its port just after the host starts; retry briefly instead of racing it.</summary>
    private async Task ConnectWithAsync(SmtpClient smtp, string host, SecureSocketOptions options)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await smtp.ConnectAsync(host, _factory.SmtpPort, options);
                return;
            }
            catch (System.Net.Sockets.SocketException) when (attempt < 30)
            {
                await Task.Delay(100);
            }
        }
    }

    private static MimeMessage Message(string to, string subject, string text, string? html = null, params (string Name, byte[] Data, string? ContentId)[] attachments)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse("Sender <sender@example.test>"));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        var builder = new BodyBuilder { TextBody = text, HtmlBody = html };
        foreach (var (name, data, cid) in attachments)
        {
            if (cid is null)
            {
                builder.Attachments.Add(name, data);
            }
            else
            {
                var part = builder.LinkedResources.Add(name, data);
                part.ContentId = cid;
            }
        }

        message.Body = builder.ToMessageBody();
        return message;
    }

    private async Task<MailPageDto> WaitForMailAsync(int count, string query = "")
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var page = (await _client.GetFromJsonAsync<MailPageDto>($"/admin/api/mail{query}"))!;
            if (page.Items.Count >= count)
            {
                return page;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"The inbox never reached {count} messages.");
    }

    [Fact]
    public async Task Numbered_pages_hold_still_while_mail_arrives()
    {
        for (var i = 0; i < 3; i++)
        {
            await _client.PostAsync("/admin/api/mail/sample", null, TestContext.Current.CancellationToken);
        }

        var all = (await WaitForMailAsync(3)).Items;
        await _client.PostAsync("/admin/api/mail/sample", null, TestContext.Current.CancellationToken);
        await WaitForMailAsync(4);

        var second = await WaitForMailAsync(1, $"?page=2&take=2&upToId={all[0].Id}");
        Assert.Equal([all[2].Id], second.Items.Select(m => m.Id));
        Assert.Equal((3, 2), (second.Total, second.Page));
    }

    [Fact]
    public async Task Listener_accepts_any_mail_and_the_inbox_searches_it()
    {
        var info = (await _client.GetFromJsonAsync<MailInfoDto>("/admin/api/mail/info", cancellationToken: TestContext.Current.CancellationToken))!;
        for (var attempt = 0; !info.Listening && info.Error is null && attempt < 30; attempt++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            info = (await _client.GetFromJsonAsync<MailInfoDto>("/admin/api/mail/info", cancellationToken: TestContext.Current.CancellationToken))!;
        }

        Assert.True(info.Listening, info.Error);
        Assert.Equal(_factory.SmtpPort, info.Port);

        await SendAsync(Message("Ada <ada@example.test>", "Your code is 4321", "Hello Ada, your code is 4321."));
        // Clients that sign in are let in with any credentials.
        await SendAsync(Message("grace@example.test", "Invoice ready", "See the attached invoice.", "<p>See the <b>invoice</b></p>"), username: "someone");

        var all = await WaitForMailAsync(2);
        Assert.Equal(2, all.Total);
        Assert.Equal(2, all.Unread);
        Assert.Equal("Invoice ready", all.Items[0].Subject); // newest first

        Assert.Equal("Your code is 4321", Assert.Single((await WaitForMailAsync(1, "?search=ada@&field=recipient")).Items).Subject);
        Assert.Equal("Invoice ready", Assert.Single((await WaitForMailAsync(1, "?search=INVOICE&field=subject")).Items).Subject);
        Assert.Equal("Your code is 4321", Assert.Single((await WaitForMailAsync(1, "?search=code is 4321&field=body")).Items).Subject);
        Assert.Equal(2, (await WaitForMailAsync(2, "?search=sender@example&field=sender")).Total);
        Assert.Equal(0, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail?search=ada@&field=subject", cancellationToken: TestContext.Current.CancellationToken))!.Total);
        Assert.Equal(1, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail?search=grace", cancellationToken: TestContext.Current.CancellationToken))!.Total);

        var badField = await _client.GetAsync("/admin/api/mail?search=x&field=nope", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, badField.StatusCode);
        Assert.Contains("errorMessage", await badField.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Clients_may_upgrade_with_starttls_using_a_generated_certificate()
    {
        var info = (await _client.GetFromJsonAsync<MailInfoDto>("/admin/api/mail/info", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.True(info.StartTls, info.TlsError);
        Assert.Equal(SmtpCertificate.CaSource, info.Certificate!.Source);
        Assert.NotNull(info.Certificate.Ca);
        Assert.Contains("localhost", info.Certificate.Names);
        Assert.Equal(_factory.SmtpPort, info.PublicPort);

        // The CA and the certificate it issued are kept next to the database, so they survive restarts.
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, SmtpCertificate.CaFileName)));
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, SmtpCertificate.GeneratedFileName)));

        // A client that trusts only the downloaded CA accepts our certificate.
        var caResponse = await _client.GetAsync("/admin/api/mail/ca.crt", TestContext.Current.CancellationToken);
        Assert.Equal("devecho-ca.crt", caResponse.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        using var ca = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(await caResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(info.Certificate.Ca!.Thumbprint, ca.Thumbprint);
        using (var strict = new SmtpClient())
        {
            strict.ServerCertificateValidationCallback = (_, certificate, _, _) =>
            {
                using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
                chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
                return chain.Build(new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate!));
            };
            await ConnectWithAsync(strict, "localhost", SecureSocketOptions.StartTls);
            Assert.True(strict.IsSecure);
            await strict.DisconnectAsync(true, TestContext.Current.CancellationToken);
        }

        using (var probe = new SmtpClient())
        {
            await ConnectAsync(probe, SecureSocketOptions.None);
            Assert.True(probe.Capabilities.Contains(MailKit.Net.Smtp.SmtpCapability.StartTLS));
            await probe.DisconnectAsync(true, TestContext.Current.CancellationToken);
        }

        await SendAsync(Message("secure@example.test", "Over TLS", "Encrypted on the way in"), username: "someone", startTls: true);
        await SendAsync(Message("plain@example.test", "In plain text", "Not encrypted"));
        var page = await WaitForMailAsync(2);
        var secure = (await _client.GetFromJsonAsync<MailDetailDto>($"/admin/api/mail/{page.Items.Single(i => i.Subject == "Over TLS").Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.EndsWith(SmtpListenerService.TlsSuffix, secure.Source);
        var plain = (await _client.GetFromJsonAsync<MailDetailDto>($"/admin/api/mail/{page.Items.Single(i => i.Subject == "In plain text").Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.DoesNotContain("STARTTLS", plain.Source);
    }

    [Fact]
    public void A_mounted_pfx_certificate_is_used_instead_of_a_generated_one()
    {
        var directory = Path.Combine(Path.GetTempPath(), "devecho-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var mine = SmtpCertificate.CreateSelfSigned("mail.example.test");
            var pfx = Path.Combine(directory, "mine.pfx");
            File.WriteAllBytes(pfx, mine.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12, "pw"));

            var loaded = SmtpCertificate.Load(
                new MailOptions { CertificatePath = pfx, CertificatePassword = "pw" }, directory, Path.Combine(directory, "devecho.db"));
            Assert.Equal(mine.Thumbprint, loaded.Certificate.Thumbprint);
            Assert.Equal(pfx, loaded.Info.Source);
            Assert.Null(loaded.CaPem);
            Assert.False(File.Exists(Path.Combine(directory, SmtpCertificate.GeneratedFileName)));
            Assert.False(File.Exists(Path.Combine(directory, SmtpCertificate.CaFileName)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_ca_is_kept_and_the_certificate_is_reissued_when_the_public_host_changes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "devecho-ca-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "devecho.db");
        try
        {
            // An older install left a plain self-signed certificate behind: it is replaced by one our CA issues.
            using (var old = SmtpCertificate.CreateSelfSigned("devecho"))
            {
                File.WriteAllBytes(Path.Combine(directory, SmtpCertificate.GeneratedFileName), old.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12));
            }

            var first = SmtpCertificate.Load(new MailOptions(), directory, database);
            Assert.Equal(SmtpCertificate.CaSource, first.Info.Source);
            Assert.StartsWith("CN=" + SmtpCertificate.CaCommonName, first.Certificate.Issuer);
            Assert.True(File.Exists(Path.Combine(directory, SmtpCertificate.CaPemFileName)));

            // Same settings: the same certificate comes back.
            var again = SmtpCertificate.Load(new MailOptions(), directory, database);
            Assert.Equal(first.Certificate.Thumbprint, again.Certificate.Thumbprint);

            // A public host (Kubernetes LoadBalancer, say): a new certificate with that name, from the same CA.
            var withHost = SmtpCertificate.Load(new MailOptions { PublicHost = "10.20.30.40" }, directory, database);
            Assert.NotEqual(first.Certificate.Thumbprint, withHost.Certificate.Thumbprint);
            Assert.Equal(first.Info.Ca!.Thumbprint, withHost.Info.Ca!.Thumbprint);
            Assert.Contains("10.20.30.40", withHost.Info.Names);
            Assert.Contains("localhost", withHost.Info.Names);

            var named = SmtpCertificate.Load(new MailOptions { PublicHost = "mail.dev.example.test" }, directory, database);
            Assert.Contains("mail.dev.example.test", named.Info.Names);
            Assert.Equal(first.CaPem, named.CaPem);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Opening_a_message_shows_its_parts_and_marks_it_read()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        await SendAsync(Message("bob@example.test", "Report", "Plain text body",
            "<p>Logo <img src=\"cid:logo123\"></p><script>alert(1)</script>",
            ("report.csv", "a,b;1,2"u8.ToArray(), null), ("logo.png", png, "logo123")));
        var id = (await WaitForMailAsync(1)).Items[0].Id;

        var detail = (await _client.GetFromJsonAsync<MailDetailDto>($"/admin/api/mail/{id}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("Report", detail.Subject);
        Assert.Equal("Plain text body", detail.TextBody?.Trim());
        Assert.True(detail.HasHtml);
        Assert.Contains("bob@example.test", detail.Recipients);
        Assert.Contains(detail.Headers, h => h.Name == "Subject" && h.Value == "Report");
        var csv = Assert.Single(detail.Attachments, a => a.FileName == "report.csv");
        Assert.Equal("text/csv", csv.ContentType);
        Assert.Contains(detail.Attachments, a => a.ContentId == "logo123" && a.Inline);
        Assert.Equal(0, (await _client.GetFromJsonAsync<MailUnreadDto>("/admin/api/mail/unread", cancellationToken: TestContext.Current.CancellationToken))!.Unread);

        var download = await _client.GetAsync($"/admin/api/mail/{id}/attachments/{csv.Index}", TestContext.Current.CancellationToken);
        Assert.Equal("a,b;1,2", await download.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("report.csv", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        // HTML is served under a CSP sandbox; cid: images point back at the message's own parts.
        var html = await _client.GetAsync($"/admin/api/mail/{id}/html", TestContext.Current.CancellationToken);
        Assert.StartsWith("sandbox", html.Headers.GetValues("Content-Security-Policy").Single());
        var htmlText = await html.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"/admin/api/mail/{id}/cid/logo123", htmlText);
        var image = await _client.GetAsync($"/admin/api/mail/{id}/cid/logo123", TestContext.Current.CancellationToken);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await image.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var raw = await _client.GetAsync($"/admin/api/mail/{id}/raw?download=true", TestContext.Current.CancellationToken);
        Assert.Equal("message/rfc822", raw.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Subject: Report", await raw.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync($"/admin/api/mail/{id}/unread", null, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1, (await _client.GetFromJsonAsync<MailUnreadDto>("/admin/api/mail/unread", cancellationToken: TestContext.Current.CancellationToken))!.Unread);

        var missing = await _client.GetAsync($"/admin/api/mail/{Guid.CreateVersion7()}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("errorMessage", await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_sample_message_can_be_dropped_in()
    {
        var response = await _client.PostAsync("/admin/api/mail/sample", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);
        var mail = Assert.Single((await WaitForMailAsync(1)).Items);
        Assert.True(mail.HasHtml);
        Assert.Equal(1, mail.AttachmentCount);
    }

    [Fact]
    public async Task Delete_and_clear_remove_mail()
    {
        await SendAsync(Message("a@example.test", "One", "1"));
        await SendAsync(Message("b@example.test", "Two", "2"));
        var page = await WaitForMailAsync(2);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/admin/api/mail/{page.Items[0].Id}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail", cancellationToken: TestContext.Current.CancellationToken))!.Total);

        Assert.True((await _client.DeleteAsync("/admin/api/mail", TestContext.Current.CancellationToken)).IsSuccessStatusCode);
        Assert.Equal(0, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail", cancellationToken: TestContext.Current.CancellationToken))!.Total);
    }

    [Fact]
    public async Task Send_email_step_delivers_to_the_built_in_inbox()
    {
        await _client.CreateFlowAsync(Flow("Notify", "POST", "/notify", CatchAll(Status(),
            Step("send-email", new
            {
                deliverTo = "inbox", from = "App <app@example.test>", to = "{{ request.json.to }}",
                subject = "Welcome {{ request.json.name }}", body = "Hi {{ request.json.name }}",
            }))));

        var response = await _client.PostAsJsonAsync("/notify", new { to = "new.user@example.test", name = "Ada" }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        var mail = Assert.Single((await WaitForMailAsync(1, "?search=new.user@example.test&field=recipient")).Items);
        Assert.Equal("Welcome Ada", mail.Subject);
        Assert.Equal("Hi Ada", mail.Preview);
    }

    [Fact]
    public async Task Cleanup_deletes_mail_past_retention()
    {
        await SendAsync(Message("old@example.test", "Old", "old"));
        await WaitForMailAsync(1);

        var cleaner = new MailCleaner(
            _factory.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<MailDbContext>>(),
            new StaticOptionsMonitor<MailOptions>(new MailOptions { Retention = TimeSpan.FromMinutes(1) }),
            new ShiftedTime(TimeSpan.FromMinutes(5)));
        Assert.Equal(1, await cleaner.CleanupAsync(CancellationToken.None));
        Assert.Equal(0, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail", cancellationToken: TestContext.Current.CancellationToken))!.Total);
    }

    internal sealed class ShiftedTime(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + offset;
    }

    internal sealed class StaticOptionsMonitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
