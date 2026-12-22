# DevEcho.Testing

Check what your app did from an automated test. [DevEcho](https://github.com/ODickins/DevEcho) stands in for the APIs and mail server your app talks to; this package asks it which calls were made, waits for the emails and messages your app sent, and puts everything back between tests.

```csharp
using DevEcho.Testing;

using var devEcho = new DevEchoClient("http://localhost:5080");
await devEcho.ResetAsync();

// ... run your app ...

await devEcho.VerifyCalledAsync("send-sms", times: 1);
```

A check that fails throws, so any test framework (xUnit, NUnit, MSTest, TUnit) reports it, and says what happened instead:

```
Expected "send-sms" to be called exactly 2 times, but it was called once.
  21:48:32.357 POST /api/sms (value "+447700900123")
```

## Install

```powershell
dotnet add package DevEcho.Testing
```

Needs .NET 10 or later. It has no dependencies. Use the same version as your DevEcho image; `ResetAsync()` needs DevEcho 0.3 or later.

## Connect

```csharp
new DevEchoClient("http://localhost:5080");                          // Docker
new DevEchoClient("http://localhost:5080", adminPath: "/manage");    // when DevEcho__AdminPath isn't /admin
new DevEchoClient(app.CreateHttpClient("devecho", "http"));          // Aspire.Hosting.Testing
```

`await devEcho.WaitUntilReadyAsync()` waits for a container that is still starting.

## Verify calls

Add an **Expectations** step to the branch you care about and give it a name. **Also record** keeps one value per call, such as `{{ request.json.to }}`.

```csharp
await devEcho.VerifyCalledAsync("send-sms");                                    // at least once
await devEcho.VerifyCalledAsync("send-sms", times: 2);
await devEcho.VerifyCalledAsync("send-sms", atLeast: 1, atMost: 3);
await devEcho.VerifyCalledAsync("send-sms", times: 1, value: "+447700900123");  // only calls with this value
await devEcho.VerifyNotCalledAsync("refund");
```

Work that happens in the background? `within` keeps checking until the count is right or the time is up:

```csharp
await devEcho.VerifyCalledAsync("send-sms", times: 1, within: TimeSpan.FromSeconds(10));
```

Without an Expectations step, check History by method and path. It also gives you the headers and body:

```csharp
var requests = await devEcho.VerifyRequestedAsync(HttpMethod.Post, "/api/sms", times: 1);
var sent = await devEcho.GetRequestAsync(requests[0].Id);
Assert.Equal("Hello", sent.RequestBody.Json<Sms>()!.Text);
```

History is written just after DevEcho answers, so prefer an Expectations step for "never" and exact counts.

## Read the Inbox

```csharp
// Email your app sent to DevEcho's SMTP port. Filters match part of the text, in any case.
var email = await devEcho.WaitForEmailAsync(recipient: "sam@example.com", subject: "Receipt");
Assert.Contains("Total: 10", email.Text);
byte[] pdf = await devEcho.GetEmailAttachmentAsync(email.Id, email.Attachments[0].Index);

await devEcho.VerifyNoEmailAsync(recipient: "sam@example.com", subject: "Overdue");

// Messages from Post to inbox and Publish message steps.
var sms = await devEcho.WaitForMessageAsync(channel: "SMS", search: "+447700900123");
```

`WaitFor...` waits up to 10 seconds unless you pass `within`.

## Stores and flows

```csharp
var order = await devEcho.GetStoredAsync<Order>("orders", "42");     // a record from a Stateful store
await devEcho.ImportFlowsFromFileAsync("mocks/orders.json");         // a file from Export on the Flows page
```

## Reset between tests

`ResetAsync()` clears call counts, stores, emails, messages, uploads and history, and starts sequences, rate limits, idempotency keys and other steps with a memory again. Flows and identity providers stay.

**It clears them for everyone using that DevEcho.** Give your tests their own, or clear only what you need:

```csharp
await devEcho.ResetAsync(DevEchoReset.Calls | DevEchoReset.Emails);
await devEcho.ResetCallsAsync("send-sms");
```

Tests that run in parallel shouldn't reset. Give each its own order number or recipient, record it with **Also record**, and pass it as `value`.

## Keep it private

DevEcho's admin API has no sign-in by design: run it where only you and your tests can reach it. Failed checks print recorded paths, values, recipients and subjects, which can end up in CI logs, so use made-up data in tests.

## Licence

MIT
