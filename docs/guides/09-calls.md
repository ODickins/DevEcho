---
title: Calling other systems
group: Processors
---
# Calling other systems

## Webhook
Calls a URL while the request is being answered. The reply is saved as `vars.<name>` with `status_code`, `headers`, `body` and `json`, so a later Scriban body can use it:

```
{ "carrier": "{{ vars.carrier.json.name }}", "status": {{ vars.carrier.status_code }} }
```

**If it fails** can carry on (the error is saved) or stop with a 502. Turn off **Wait for response** to fire and forget.

## Send email (SMTP)
Sends a message. **Deliver to** picks where it goes:

- **Our Inbox (built in)**, the default for new steps: the message appears on the [Inbox](/guides/inbox) page straight away and nothing leaves this server.
- **An SMTP server**: host, port, security (None, STARTTLS or SSL/TLS) and an optional sign-in.

Every message field can use templates. Cc, Bcc and Reply-to are optional.

**Attachments** is a template that renders a JSON array of files. Each file needs a name (`filename` or `name`) and base64 `content`, and can have a `type`, a `disposition` (`attachment` or `inline`) and a `content_id`. Names are matched without caring about case or underscores, so a mock of an email API can pass the API's own list straight through, for example `{{ request.json.attachments | to_json }}` for SendGrid or Resend, or `{{ request.json.Attachments | to_json }}` for Postmark. A template that renders nothing or `null` attaches nothing.

Press **Send test email** on the card to check the settings. The result is saved as `vars.email` (`sent`, `message_id`, `to`, `error`).

## Callback later
Calls another system **after** the response has gone out, for example a delivery receipt a few seconds after an SMS is accepted. Set the delay, a random margin, and retries (1 s, 2 s, 4 s…). Each callback appears on History marked **Callback**, with a link to the request that caused it.

## Webhook signature

Signs a payload the way the real provider would, so a Webhook step can send something your app's signature check accepts. Styles: Stripe (`Stripe-Signature: t=<time>,v1=<hex>`), GitHub (`X-Hub-Signature-256: sha256=<hex>`), Standard Webhooks (`webhook-id`, `webhook-timestamp`, `webhook-signature`), or a custom header, algorithm, encoding and prefix. It saves `vars.<name>.payload`, `.header`, `.signature`, `.timestamp` and `.headers` (every header to add). In the Webhook step, send `{{ vars.signed.payload }}` as the body and add the headers. It's the pair to Verify signature.
