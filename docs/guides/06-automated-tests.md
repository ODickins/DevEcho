---
title: Automated tests
group: Flows
---
# Automated tests

The `DevEcho.Testing` NuGet package lets .NET tests ask us what your app did: which calls it made, which emails and messages it sent, and what is in a store. It works with xUnit, NUnit, MSTest and TUnit, on .NET 10 or later.

```powershell
dotnet add package DevEcho.Testing
```

```csharp
using DevEcho.Testing;

using var devEcho = new DevEchoClient("http://localhost:5080");
await devEcho.ResetAsync();

// ... run your app ...

await devEcho.VerifyCalledAsync("send-sms", times: 1);
```

## Set up a flow to check

1. Open the flow and add an **Expectations** step to the branch your app should reach.
2. Set **Record as** to a name, such as `send-sms`.
3. To tell calls apart, set **Also record** to something from the request, such as `{{ request.json.to }}`.

## What you can check

| Method | What it does |
| --- | --- |
| `VerifyCalledAsync("send-sms", times: 1)` | Passes when the Expectations step ran exactly once. Also `atLeast`, `atMost` and `value`. |
| `VerifyNotCalledAsync("refund")` | Passes when it never ran. |
| `VerifyRequestedAsync(HttpMethod.Post, "/api/sms")` | The same from History, with no Expectations step. Sees requests no flow matched. |
| `WaitForEmailAsync(recipient: "...", subject: "...")` | Waits for an email in the Inbox and returns it with its text, HTML and attachments. |
| `VerifyNoEmailAsync(recipient: "...")` | Passes when no such email is there. |
| `WaitForMessageAsync("SMS", "...")` | Waits for a message a flow posted to the Inbox. |
| `GetStoredAsync<Order>("orders", "42")` | Reads a record from a store as your own type. |
| `ImportFlowsFromFileAsync("mocks/orders.json")` | Loads flows exported from the Flows page. |

A failed check throws, and the message lists the calls or emails we did see.

If your app does the work in the background, pass `within: TimeSpan.FromSeconds(10)` to keep checking for a while. Waiting for an email or message does that anyway.

## Reset between tests

`ResetAsync()` clears call counts, stores, the Inbox, uploads and history, and starts sequences, rate limits, idempotency keys, async jobs, "every Nth" faults and cold starts again. Your flows and identity providers stay.

It does this for everyone using this server. Give your tests a server of their own, or clear one part: `ResetAsync(DevEchoReset.Calls)`.

Tests that run at the same time shouldn't reset. Give each test its own order number or phone number, and pass it as `value`.

## Pick which mocks answer

Put each scenario's flows in a [group](/guides/flows-and-branches), and have your app's HTTP client send that group's name:

```csharp
httpClient.DefaultRequestHeaders.Add("X-DevEcho-Group-Name", "Orders are down");
```

Two groups can then answer the same route differently, without switching flows on and off between tests.

## Without .NET

The package calls the admin API, and so can anything else. See **Expectations** under [Data](/guides/data) and **Messages from your flows** under [Inbox](/guides/inbox). `POST /admin/api/steps/reset` starts the steps that remember something again.
