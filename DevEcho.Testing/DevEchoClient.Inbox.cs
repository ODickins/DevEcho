namespace DevEcho.Testing;

public sealed partial class DevEchoClient
{
    private static readonly TimeSpan InboxWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Waits for an email your app sent to DevEcho's SMTP inbox and returns it, such as
    /// <c>await devEcho.WaitForEmailAsync(recipient: "sam@example.com", subject: "Receipt")</c>.
    /// </summary>
    /// <remarks>Each filter matches part of the text, in any letter case, and all of them must match. With more than one match you get the newest.</remarks>
    /// <param name="recipient">In To, Cc or Bcc.</param>
    /// <param name="subject">In the subject.</param>
    /// <param name="sender">In the From address.</param>
    /// <param name="body">In the text or HTML body.</param>
    /// <param name="within">How long to wait; 10 seconds when left out.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <exception cref="DevEchoVerificationException">No such email arrived in time. The message lists the latest ones that did.</exception>
    public async Task<DevEchoEmail> WaitForEmailAsync(string? recipient = null, string? subject = null, string? sender = null, string? body = null,
        TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        var limit = Within(within, InboxWait);
        var found = await PollAsync(limit, () => GetEmailsAsync(recipient, subject, sender, body, cancellationToken), e => e.Count > 0, cancellationToken).ConfigureAwait(false);
        if (found.Count > 0)
        {
            return await GetEmailAsync(found[0].Id, cancellationToken).ConfigureAwait(false);
        }

        var latest = await GetAsync<Page<DevEchoEmailSummary>>($"api/mail{Query(("take", CallsShown))}", cancellationToken).ConfigureAwait(false);
        throw new DevEchoVerificationException(
            $"No email{Describe(("to", recipient), ("with subject", subject), ("from", sender), ("containing", body))} arrived{After(limit)}."
            + (latest.Items.Count == 0
                ? " The Inbox is empty: is your app's SMTP host and port pointing at DevEcho?"
                : " The latest in the Inbox:" + List(latest.Items.Select(m => $"to {Clean(m.Recipients)}: \"{Clean(m.Subject)}\""), null)));
    }

    /// <summary>Checks that no matching email is in the Inbox right now.</summary>
    /// <param name="recipient">In To, Cc or Bcc.</param>
    /// <param name="subject">In the subject.</param>
    /// <param name="sender">In the From address.</param>
    /// <param name="body">In the text or HTML body.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="DevEchoVerificationException">There is one.</exception>
    public async Task VerifyNoEmailAsync(string? recipient = null, string? subject = null, string? sender = null, string? body = null,
        CancellationToken cancellationToken = default)
    {
        var found = await GetEmailsAsync(recipient, subject, sender, body, cancellationToken).ConfigureAwait(false);
        if (found.Count > 0)
        {
            throw new DevEchoVerificationException(
                $"Expected no email{Describe(("to", recipient), ("with subject", subject), ("from", sender), ("containing", body))}, but found {found.Count}:"
                + List(found.Select(m => $"to {Clean(m.Recipients)}: \"{Clean(m.Subject)}\""), found.Count));
        }
    }

    /// <summary>Emails in the Inbox, newest first. Filters work as in <see cref="WaitForEmailAsync"/>; with none, every email.</summary>
    /// <param name="recipient">In To, Cc or Bcc.</param>
    /// <param name="subject">In the subject.</param>
    /// <param name="sender">In the From address.</param>
    /// <param name="body">In the text or HTML body.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<IReadOnlyList<DevEchoEmailSummary>> GetEmailsAsync(string? recipient = null, string? subject = null, string? sender = null,
        string? body = null, CancellationToken cancellationToken = default)
    {
        // DevEcho searches one field at a time, so ask once per filter and keep the emails in every answer.
        IReadOnlyList<DevEchoEmailSummary>? found = null;
        foreach (var (field, text) in new[] { ("recipient", recipient), ("subject", subject), ("sender", sender), ("body", body) })
        {
            if (Filter(text, field) is not { } term)
            {
                continue;
            }

            var matches = await Search(field, term).ConfigureAwait(false);
            found = found is null ? matches : found.IntersectBy(matches.Select(m => m.Id), m => m.Id).ToList();
            if (found.Count == 0)
            {
                return found;
            }
        }

        return found ?? await Search(null, null).ConfigureAwait(false);

        Task<IReadOnlyList<DevEchoEmailSummary>> Search(string? field, string? text) =>
            GetPagesAsync<DevEchoEmailSummary>("api/mail", m => m.Id, cancellationToken, ("search", text), ("field", field));
    }

    /// <summary>A whole email. Reading it marks it as read on the Inbox page.</summary>
    /// <param name="id">The email's id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<DevEchoEmail> GetEmailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var mail = await GetAsync<EmailAnswer>($"api/mail/{id}", cancellationToken).ConfigureAwait(false);
        string? html = null;
        if (mail.HasHtml)
        {
            using var response = await SendAsync(HttpMethod.Get, $"api/mail/{id}/html", null, cancellationToken).ConfigureAwait(false);
            html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        return new DevEchoEmail(mail.Id, mail.ReceivedAt, mail.From, mail.To, mail.Cc, mail.Recipients, mail.Subject, mail.TextBody, html, mail.Headers, mail.Attachments);
    }

    /// <summary>An attachment's bytes.</summary>
    /// <param name="emailId">The email's id.</param>
    /// <param name="index">The attachment's <see cref="DevEchoAttachment.Index"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<byte[]> GetEmailAttachmentAsync(Guid emailId, int index, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        using var response = await SendAsync(HttpMethod.Get, $"api/mail/{emailId}/attachments/{index}", null, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes every email in the Inbox.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task ClearEmailsAsync(CancellationToken cancellationToken = default) => DeleteAsync("api/mail", cancellationToken);

    /// <summary>
    /// Waits for a message a flow posted to the Inbox (a <b>Post to inbox</b> step, or <b>Publish message</b> delivering to
    /// our Inbox) and returns it, such as <c>await devEcho.WaitForMessageAsync("SMS", "+447700900123")</c>.
    /// </summary>
    /// <param name="channel">The channel's exact name. Left out, any channel.</param>
    /// <param name="search">Part of the title, sender, recipient, flow name or body, in any letter case.</param>
    /// <param name="within">How long to wait; 10 seconds when left out.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The newest match.</returns>
    /// <exception cref="DevEchoVerificationException">No such message arrived in time.</exception>
    public async Task<DevEchoMessage> WaitForMessageAsync(string? channel = null, string? search = null, TimeSpan? within = null,
        CancellationToken cancellationToken = default)
    {
        var limit = Within(within, InboxWait);
        var found = await PollAsync(limit, () => GetMessagesAsync(channel, search, cancellationToken), m => m.Count > 0, cancellationToken).ConfigureAwait(false);
        if (found.Count > 0)
        {
            return await GetMessageAsync(found[0].Id, cancellationToken).ConfigureAwait(false);
        }

        var latest = await GetAsync<Page<DevEchoMessageSummary>>($"api/messages{Query(("take", CallsShown))}", cancellationToken).ConfigureAwait(false);
        throw new DevEchoVerificationException(
            $"No message{Describe(("in channel", channel), ("containing", search))} arrived{After(limit)}."
            + (latest.Items.Count == 0
                ? " There are no messages in the Inbox."
                : " The latest in the Inbox:" + List(latest.Items.Select(m => $"[{Clean(m.Channel)}] to {Clean(m.To)}: \"{Clean(m.Title ?? m.Preview)}\""), null)));
    }

    /// <summary>Messages flows posted to the Inbox, newest first.</summary>
    /// <param name="channel">The channel's exact name. Left out, every channel.</param>
    /// <param name="search">Part of the title, sender, recipient, flow name or body, in any letter case.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<IReadOnlyList<DevEchoMessageSummary>> GetMessagesAsync(string? channel = null, string? search = null, CancellationToken cancellationToken = default) =>
        GetPagesAsync<DevEchoMessageSummary>("api/messages", m => m.Id, cancellationToken,
            ("channel", Filter(channel, nameof(channel))), ("search", Filter(search, nameof(search))));

    /// <summary>A whole message. Reading it marks it as read on the Inbox page.</summary>
    /// <param name="id">The message's id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<DevEchoMessage> GetMessageAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync<DevEchoMessage>($"api/messages/{id}", cancellationToken);

    /// <summary>Deletes every message in the Inbox.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task ClearMessagesAsync(CancellationToken cancellationToken = default) => DeleteAsync("api/messages", cancellationToken);

    /// <summary>
    /// A filter, or null when it was left out. An empty one is refused: DevEcho would ignore it, and a test whose
    /// variable happened to be empty would pass on someone else's email.
    /// </summary>
    private static string? Filter(string? text, string name) =>
        text is null || !string.IsNullOrWhiteSpace(text) ? text : throw new ArgumentException($"The {name} filter is empty. Leave it out to match anything.", name);

    private static string Describe(params (string Label, string? Value)[] filters) =>
        string.Concat(filters.Where(f => f.Value is not null).Select(f => $" {f.Label} \"{Clean(f.Value)}\""));

    private sealed record EmailAnswer(
        Guid Id, DateTime ReceivedAt, string? From, string? To, string? Cc, string Recipients, string Subject, string? TextBody, bool HasHtml,
        IReadOnlyList<DevEchoField> Headers, IReadOnlyList<DevEchoAttachment> Attachments);
}
