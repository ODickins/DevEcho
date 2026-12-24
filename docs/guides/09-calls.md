---
title: Calling other systems
group: Processors
---
# Calling other systems

To run the steps of another flow here, see [Reusing steps with Call flow](/guides/call-flow).

## Webhook
Calls a URL while the request is being answered. The reply is saved as `vars.<name>` with `status_code`, `headers`, `body` and `json`, so a later Scriban body can use it:

```
{ "carrier": "{{ vars.carrier.json.name }}", "status": {{ vars.carrier.status_code }} }
```

**If it fails** can carry on (the error is saved) or stop with a 502. It covers no connection and no reply in time; an error status such as 500 is still a reply, so check `status_code` for those. Turn off **Wait for response** to fire and forget.

For a worked example, see [Add fake data to a real API's reply](/guides/example-inject-fake-data).

## Send email (SMTP)
Sends a message. **Deliver to** picks where it goes:

- **Our Inbox (built in)**, the default for new steps: the message appears on the [Inbox](/guides/inbox) page straight away and nothing leaves this server.
- **An SMTP server**: host, port, security (None, STARTTLS or SSL/TLS) and an optional sign-in.

Every message field can use templates. Cc, Bcc and Reply-to are optional.

**Attachments** is a template that renders a JSON array of files. Each file needs a name (`filename` or `name`) and base64 `content`, and can have a `type`, a `disposition` (`attachment` or `inline`) and a `content_id`. Names are matched without caring about case or underscores, so a mock of an email API can pass the API's own list straight through, for example `{{ request.json.attachments | to_json }}` for SendGrid or Resend, or `{{ request.json.Attachments | to_json }}` for Postmark. A template that renders nothing or `null` attaches nothing.

Press **Send test email** on the card to check the settings. The result is saved as `vars.email` (`sent`, `message_id`, `to`, `error`).

## Post to inbox
Posts a message to the **Messages** tab of our [Inbox](/guides/inbox): a fake SMS, a push notification, a queue message or any event. Use it when you mock an API that sends something, so you can see what it was asked to send.

- **Channel** says what kind of message it is, such as `SMS`. The Inbox filters by it.
- **Body** is the message, as text, JSON or XML.
- **Title**, **From** and **To** are optional. Without a title, the message shows its channel and who it went to.
- **Details** are extra values to show beside it, such as the credits it cost. A detail that renders empty is left out.

Every field can use templates. The result is saved as `vars.posted` (`id`, `channel`, `faked`), so the response can answer with the message's ID: `{ "messageId": "{{ vars.posted.id }}" }`. Nothing leaves this server, so the step still posts when **Fake outside calls** is on in the debugger.

## Publish message
Publishes a message to a queue or topic while the request is answered, so you can mock an API that hands work to a queue: take the order over HTTP, answer `202`, and put an `order.created` event where your worker listens.

**Deliver to** picks where it goes:

- **Our Inbox (built in)**, the default for new steps: the message appears on the Messages tab of the [Inbox](/guides/inbox) straight away, under its queue, topic or routing key. No broker or connection string is needed.
- **The broker**: the real one, or an emulator. Steps saved before this choice existed keep publishing to their broker.

| Broker | What you give it |
| --- | --- |
| RabbitMQ | AMQP URI, exchange (empty for the default exchange) and routing key. On the default exchange the routing key is the queue name. |
| Kafka | Bootstrap servers, topic and an optional key. Redpanda, Confluent Cloud (TLS + SASL PLAIN with an API key) and Event Hubs' Kafka endpoint (username `$ConnectionString`) work too. |
| Azure Service Bus | Connection string and queue or topic, with optional subject and session ID. The local emulator's connection string works. |
| Amazon SQS | Queue URL and region. Set Service URL for LocalStack (`http://localhost:4566`) or ElasticMQ (`http://localhost:9324`); they take any access key. Leave the access key empty to use the default AWS sign-in. FIFO queues need a message group ID. |

The body is Scriban, so you can reshape the request:

```
{ "event": "order.created", "orderId": {{ request.json.id }}, "at": "{{ date.now }}" }
```

**Headers and properties** become Kafka and RabbitMQ headers, Service Bus application properties or SQS message attributes (SQS takes at most 10). Values are templates.

The result is saved as `vars.message` (change it with **Save result as**): `published`, `broker`, `destination`, `message_id` and `error`, plus `partition` and `offset` for Kafka and `sequence_number` for SQS FIFO queues. If the broker is down, the step saves the error and carries on, or answers `502` when **If it fails** is set to stop. Turn off **Wait until sent** to publish in the background.

We tell you when a message goes nowhere: RabbitMQ publishes with confirms, so a routing key no queue is bound to fails with "No queue took the message", and Service Bus names a queue or topic that doesn't exist.

Connection strings, the AMQP URI and passwords are stored encrypted, or write `{{ env.NAME }}` to read them from an environment variable. We keep one connection per broker setting open between requests. Like webhooks, we never connect to cloud metadata addresses (`DevEcho__BlockedOutboundNetworks`). For Kafka we check the bootstrap servers; the brokers they point to are whatever the cluster advertises.

In the debugger, **Fake outside calls** skips publishing to a broker and saves `faked: true`. Our Inbox still gets its messages.

## Callback later
Calls another system **after** the response has gone out, for example a delivery receipt a few seconds after an SMS is accepted. Set the delay, a random margin, and retries (1 s, 2 s, 4 s…). Each callback appears on History marked **Callback**, with a link to the request that caused it.

## Keeping secrets out of sight

Webhook, Callback later, Publish message, Proxy and Record and replay can send values nobody should see again, such as an API key for the real service. There are two ways:

- **A whole header:** switch on **Secret** beside it. The value is used exactly as you typed it, so `{{ }}` isn't filled in.
- **Part of a URL, header or body** (Webhook, Callback later and Publish message): add it under **Secret values** and write its name in the template, such as `https://api.example.com/hooks/{{ secrets.path }}` or `Bearer {{ secrets.token }}`. We escape it for the URL, JSON, XML or form it goes into. Functions such as `string.upcase` or `base64` don't work on it, because templates only get a stand-in.

Once saved, a secret is encrypted and can only be replaced. It shows as dots (`••••••`) in Test, Debug, History, the Inbox and logs, and exports carry `{{ env.DEVECHO_<FLOW>_<NAME> }}` in its place. You can type `{{ env.NAME }}` as the value yourself, to read it from an environment variable.

Good to know:

- **A secret stays with the host it was saved for.** Point the step at another host or broker and you're asked to enter it again, so a hidden value can't be sent somewhere new. When a template decides the host, such as `{{ request.json.callbackUrl }}`, the secret goes wherever that request says. Avoid secrets there.
- If the other side sends a secret of 8 characters or more back in its reply, we hide it there too.
- When you mark an existing header secret, we hide it in the flow's earlier versions as well. Requests already in History keep what they recorded until they expire.
- A system that receives the secret can show it. That includes other flows here: a flow you call through its URL records the headers it got.

This keeps secrets out of view. It isn't a vault: anyone with the database and its `keys` folder can decrypt them.

## Webhook signature

Signs a payload the way the real provider would, so a Webhook step can send something your app's signature check accepts. Styles: Stripe (`Stripe-Signature: t=<time>,v1=<hex>`), GitHub (`X-Hub-Signature-256: sha256=<hex>`), Standard Webhooks (`webhook-id`, `webhook-timestamp`, `webhook-signature`), or a custom header, algorithm, encoding and prefix. It saves `vars.<name>.payload`, `.header`, `.signature`, `.timestamp` and `.headers` (every header to add). In the Webhook step, send `{{ vars.signed.payload }}` as the body and add the headers. It's the pair to Verify signature.
