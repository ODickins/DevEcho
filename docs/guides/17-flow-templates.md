---
title: Flow templates
group: Flows
---
# Flow templates

> **Not verified against the real services.** These templates were written by an AI (Claude) from each service's public documentation. Nobody has checked them against the real services, because we don't have accounts for most of them. Paths, fields, status codes and error bodies should be close, but they may not be exact. If one differs from the real service, please open an issue or a pull request.

DevEcho ships with ready-made flows that mock common third-party APIs: email and SMS senders, payment providers, SOAP services, identity servers, AI APIs, UK government and postal services, and more. Each one checks requests the way the real service does (auth headers, required fields, formats) and answers with the service's own success and error bodies, so your error handling gets exercised too, not just the happy path.

## Add one

On the **Flows** page, click **New from template**. Pick a category on the left and a service on the right, or search across all of them by name, path or category. We create the flow and open it, so you can read through its branches and change anything.

Each template has an **example request** that works, with fake data where it helps. Press **Test** and it's already filled in, or use **Copy as cURL** under Example request to take it to Postman. The example shows the headers and body the service needs, so you don't have to read its docs first.

The first branch is always the working request, and the **Catch-all** answers bad credentials (the "invalid API key" reply). The branches in between cover the service's other answers, such as validation errors, declined cards and unknown ids.

If a flow already answers the same method and path, we say which one and offer to open it or keep both. With both, the first one in the list answers, so change one of them before you rely on the copy.

Each template is also a plain file in the repository's `seeds/` folder (one flow per file, in the same format as Export), so you can grab one from GitHub and bring it in with **Import** instead.

The Docker image keeps the templates in `/app/seeds`. To add your own, mount a folder there or point `DevEcho__TemplatesPath` at another folder. Sub-folders become categories, and each `*.json` file holds one flow (or an array with one flow).

## What they check

Every template:

- Requires the service's auth header or key and answers like the service when it's missing or malformed.
- Validates the body with a JSON schema (or form fields), answering with the service's error shape and status code, such as Stripe's `{ error: { type, code, param, message } }` with 400, Postmark's 422 or Vonage's 200 with a status in the body.
- Answers good requests with a realistic body. Ids and made-up data are repeatable where it helps: the same DVLA registration always gives the same vehicle.
- Never answers 500 for junk input. Our tests send empty, wrong-type and non-JSON bodies to every template.
- Takes a realistic moment to answer. Every branch, errors included, has a **Delay** step of 80 ms with a 25% random margin (60 to 100 ms). Change it to try a slower service, or switch it off for an instant answer.

Some go further:

- **Email senders** (SendGrid, Mailgun, Postmark, SES, Resend, Brevo) deliver the email to our **Inbox** with a Send email step.
- **SMS senders** (Twilio, Vonage, Plivo, Bird, SNS) post the message to the **Messages** tab of our Inbox with a Post to inbox step, with the message ID we answered with, so you can match it to your logs.
- **Stateful ones** remember what you made for a day with the Stateful store: a Stripe PaymentIntent you create can be retrieved and confirmed, a PayPal order can be captured once, and GitHub, Jira and Zendesk ids count up.
- **Token endpoints** (Auth0, Entra ID, Okta, PayPal) issue real signed JWTs, which the matching userinfo templates read.
- **AI APIs** (OpenAI chat, Anthropic messages) stream with server-sent events when you send `"stream": true`.
- **Magic test values** from the services' sandboxes work where they exist, such as Stripe's `pm_card_chargeDeclined` and Twilio's `+15005550001`. Each flow's description lists them.

Each flow's description links the docs page it follows and says how to point the SDK at DevEcho.

## Point your SDK at DevEcho

Most SDKs let you change the base URL. Use DevEcho's address (`http://localhost:5080` with the default compose file) in place of the service's host. A few examples in C#:

```csharp
// Stripe.net
var stripe = new StripeClient("sk_test_anything", apiBase: "http://localhost:5080");

// SendGrid
var sendGrid = new SendGridClient(new SendGridClientOptions { ApiKey = "SG.anything", Host = "http://localhost:5080" });

// Postmark
var postmark = new PostmarkClient("server-token", "http://localhost:5080");

// AWS SDK (SES v2, S3, SQS, SNS): set ServiceURL; S3 also needs path-style addressing.
var ses = new AmazonSimpleEmailServiceV2Client("key", "secret", new AmazonSimpleEmailServiceV2Config { ServiceURL = "http://localhost:5080" });
var s3 = new AmazonS3Client("key", "secret", new AmazonS3Config { ServiceURL = "http://localhost:5080", ForcePathStyle = true });
var sqs = new AmazonSQSClient("key", "secret", new AmazonSQSConfig { ServiceURL = "http://localhost:5080/aws/sqs" });

// OpenAI .NET
var openAi = new OpenAIClient(new ApiKeyCredential("sk-anything"),
    new OpenAIClientOptions { Endpoint = new Uri("http://localhost:5080/v1") });

// Azure Blob Storage (the template uses the Azurite-style account name devstoreaccount1)
var blobs = new BlobServiceClient(new Uri("http://localhost:5080/devstoreaccount1"),
    new StorageSharedKeyCredential("devstoreaccount1", Convert.ToBase64String(new byte[32])));
```

When an SDK takes an `HttpClient` but has no base URL setting, send its requests to DevEcho with a small handler:

```csharp
sealed class SendToDevEcho(Uri devEcho) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = new UriBuilder(request.RequestUri!) { Scheme = devEcho.Scheme, Host = devEcho.Host, Port = devEcho.Port }.Uri;
        return base.SendAsync(request, cancellationToken);
    }
}

// For example Twilio:
var twilio = new TwilioRestClient("ACxxxxxxxx", "token",
    httpClient: new SystemNetHttpClient(new HttpClient(new SendToDevEcho(new Uri("http://localhost:5080")))));
```

SDK option names change between versions, so check your SDK's docs if one of these doesn't compile.

### Things to know

- **Prefixed paths.** Some services share a path, or use one DevEcho needs, so a few templates add a prefix you put in the base URL: Checkout.com is under `/checkout-com` (GoCardless also uses `/payments`), Shopify under `/shopify` (its `/admin/...` paths clash with the admin UI), and SNS and SQS under `/aws/sns` and `/aws/sqs` (both post to `/`, which goes to the admin UI by default).
- **S3** answers `PUT /{bucket}/{*key}` at a low priority, and its Catch-all is off, so it never hides your other PUT flows.
- **Octokit** treats any address other than api.github.com as GitHub Enterprise and adds `/api/v3`. Add that to the GitHub flows' paths if you use it.
- **Firebase Admin** has no base URL setting. Call the FCM REST API with `HttpClient` to use the FCM template.
- **MSAL** reads the tenant's discovery document before it asks for a token, and the Entra ID template doesn't mock that. Turn off authority validation or call the token endpoint directly.
- **DPD's** tracking API isn't public, so that template is a best guess at its shape.
- The **credit check** is a generic Experian-style API, not a copy of any one bureau's.

## Use them from .NET Aspire

The `DevEcho.Aspire.Hosting` package has every template as a property, grouped like the picker, so an AppHost can load them when DevEcho starts:

```csharp
builder.AddDevEcho()
    .WithTemplates(DevEchoTemplates.Email.SendGrid, DevEchoTemplates.Payments.Stripe.All);
```

`.WithTemplates("email/sendgrid")` takes the ids in the table below. See the "Seed flows and use with Aspire" guide.

## All templates

### AI

| Template | Name | Route |
| --- | --- | --- |
| `ai/anthropic-messages` | Anthropic: messages | `POST /v1/messages` |
| `ai/azure-openai-chat-completions` | Azure OpenAI: chat completions | `POST /openai/deployments/{deployment}/chat/completions` |
| `ai/openai-chat-completions` | OpenAI: chat completions | `POST /v1/chat/completions` |
| `ai/openai-embeddings` | OpenAI: embeddings | `POST /v1/embeddings` |

### Address and maps

| Template | Name | Route |
| --- | --- | --- |
| `geo/getaddress-autocomplete` | getAddress.io: autocomplete | `GET /autocomplete/{term}` |
| `geo/google-geocoding` | Google Maps: geocode an address | `GET /maps/api/geocode/json` |
| `geo/google-places-text-search` | Google Places: text search (New) | `POST /v1/places:searchText` |
| `geo/loqate-find` | Loqate: address capture find | `GET /Capture/Interactive/Find/v1.10/json3.ws` |
| `geo/mapbox-geocoding` | Mapbox: forward geocoding (v6) | `GET /search/geocode/v6/forward` |

### CRM and support

| Template | Name | Route |
| --- | --- | --- |
| `crm/hubspot-create-contact` | HubSpot: create a contact | `POST /crm/v3/objects/contacts` |
| `crm/salesforce-create-contact` | Salesforce: create a Contact | `POST /services/data/{version}/sobjects/Contact/` |
| `crm/zendesk-create-ticket` | Zendesk: create a ticket | `POST /api/v2/tickets.json` |

### Chat webhooks

| Template | Name | Route |
| --- | --- | --- |
| `chat/discord-webhook` | Discord: execute a webhook | `POST /api/webhooks/{webhookId}/{token}` |
| `chat/slack-webhook` | Slack: incoming webhook | `POST /services/{teamId}/{botId}/{token}` |
| `chat/teams-webhook` | Microsoft Teams: Workflows webhook | `POST /workflows/{workflowId}/triggers/manual/paths/invoke` |

### Commerce

| Template | Name | Route |
| --- | --- | --- |
| `commerce/shopify-products` | Shopify Admin: list products | `GET /shopify/admin/api/{version}/products.json` |

### Developer tools

| Template | Name | Route |
| --- | --- | --- |
| `devtools/github-create-issue` | GitHub: create an issue | `POST /repos/{owner}/{repo}/issues` |
| `devtools/github-create-webhook` | GitHub: create a repository webhook | `POST /repos/{owner}/{repo}/hooks` |
| `devtools/jira-create-issue` | Jira Cloud: create an issue | `POST /rest/api/3/issue` |
| `devtools/sentry-envelope` | Sentry: ingest an envelope | `POST /api/{projectId}/envelope/` |

### Email

| Template | Name | Route |
| --- | --- | --- |
| `email/aws-ses` | AWS SES v2: send email | `POST /v2/email/outbound-emails` |
| `email/brevo` | Brevo: send a transactional email | `POST /v3/smtp/email` |
| `email/mailgun` | Mailgun: send a message | `POST /v3/{domain}/messages` |
| `email/postmark` | Postmark: send a single email | `POST /email` |
| `email/resend` | Resend: send email | `POST /emails` |
| `email/sendgrid` | SendGrid: send mail | `POST /v3/mail/send` |

### Identity

| Template | Name | Route |
| --- | --- | --- |
| `identity/auth0/token` | Auth0: get a token | `POST /oauth/token` |
| `identity/auth0/userinfo` | Auth0: get user info | `GET /userinfo` |
| `identity/entra-id/token` | Microsoft Entra ID: get a token | `POST /{tenant}/oauth2/v2.0/token` |
| `identity/entra-id/userinfo` | Microsoft Entra ID: get user info | `GET /oidc/userinfo` |
| `identity/okta/token` | Okta: get a token | `POST /oauth2/{authServerId}/v1/token` |
| `identity/okta/userinfo` | Okta: get user info | `GET /oauth2/{authServerId}/v1/userinfo` |

### Other

| Template | Name | Route |
| --- | --- | --- |
| `other/exchange-rates-latest` | Open Exchange Rates: latest rates | `GET /api/latest.json` |
| `other/hcaptcha-verify` | hCaptcha: verify a token | `POST /siteverify` |
| `other/openweather-current` | OpenWeather: current weather | `GET /data/2.5/weather` |
| `other/recaptcha-verify` | Google reCAPTCHA: verify a token | `POST /recaptcha/api/siteverify` |

### Payments

| Template | Name | Route |
| --- | --- | --- |
| `payments/adyen/payments` | Adyen: make a payment | `POST /v{version}/payments` |
| `payments/checkout-com/request-payment` | Checkout.com: request a payment | `POST /checkout-com/payments` |
| `payments/gocardless/create-payment` | GoCardless: create a payment | `POST /payments` |
| `payments/klarna/create-session` | Klarna: create a payment session | `POST /payments/v1/sessions` |
| `payments/paypal/capture-order` | PayPal: capture an order | `POST /v2/checkout/orders/{id}/capture` |
| `payments/paypal/create-order` | PayPal: create an order | `POST /v2/checkout/orders` |
| `payments/paypal/oauth-token` | PayPal: get an access token | `POST /v1/oauth2/token` |
| `payments/square/create-payment` | Square: create a payment | `POST /v2/payments` |
| `payments/stripe/confirm-payment-intent` | Stripe: confirm a PaymentIntent | `POST /v1/payment_intents/{id}/confirm` |
| `payments/stripe/create-payment-intent` | Stripe: create a PaymentIntent | `POST /v1/payment_intents` |
| `payments/stripe/retrieve-payment-intent` | Stripe: retrieve a PaymentIntent | `GET /v1/payment_intents/{id}` |

### Push notifications

| Template | Name | Route |
| --- | --- | --- |
| `push/fcm` | Firebase Cloud Messaging: send a message | `POST /v1/projects/{projectId}/messages:send` |
| `push/onesignal` | OneSignal: send a push notification | `POST /notifications` |

### SMS

| Template | Name | Route |
| --- | --- | --- |
| `sms/aws-sns` | AWS SNS: publish an SMS | `POST /aws/sns` |
| `sms/bird` | Bird: send an SMS | `POST /v1/sms/messages` |
| `sms/plivo` | Plivo: send a message | `POST /v1/Account/{auth_id}/Message/` |
| `sms/twilio` | Twilio: send an SMS | `POST /2010-04-01/Accounts/{AccountSid}/Messages.json` |
| `sms/vonage` | Vonage: send an SMS | `POST /sms/json` |

### SOAP services

| Template | Name | Route |
| --- | --- | --- |
| `soap/any-operation` | Any SOAP service: echo the operation | `POST /soap/{**service}` |
| `soap/calculator-asmx` | Calculator web service (SOAP, .asmx) | `POST /calculator.asmx` |
| `soap/eu-vies-check-vat` | EU VIES: check a VAT number (SOAP) | `POST /taxation_customs/vies/services/checkVatService` |

SOAP templates answer faults with status 500, as SOAP services do. See [XML and SOAP](/guides/xml-and-soap) for how they're built.

### Storage and cloud

| Template | Name | Route |
| --- | --- | --- |
| `cloud/aws-s3-put-object` | AWS S3: upload an object (presigned or signed) | `PUT /{bucket}/{*key}` |
| `cloud/aws-sqs-send-message` | AWS SQS: send a message | `POST /aws/sqs` |
| `cloud/azure-blob-put` | Azure Blob Storage: upload a block blob | `PUT /devstoreaccount1/{container}/{*blob}` |

### UK services

| Template | Name | Route |
| --- | --- | --- |
| `uk/companies-house` | Companies House: company profile | `GET /company/{companyNumber}` |
| `uk/credit-check` | Credit check (Experian-style, generic) | `POST /credit-check/v1/consumer` |
| `uk/dpd-tracking` | DPD UK: parcel tracking | `GET /parcels/{parcelCode}` |
| `uk/dvla-vehicle-enquiry` | DVLA: Vehicle Enquiry Service | `POST /vehicle-enquiry/v1/vehicles` |
| `uk/hmrc-vat-check` | HMRC: check a VAT number | `GET /organisations/vat/check-vat-number/lookup/{targetVrn}` |
| `uk/postcodes-io` | postcodes.io: look up a postcode | `GET /postcodes/{postcode}` |
| `uk/royal-mail-tracking` | Royal Mail: tracking events | `GET /mailpieces/v2/{mailPieceId}/events` |
| `uk/truelayer-accounts` | TrueLayer: list bank accounts | `GET /data/v1/accounts` |
