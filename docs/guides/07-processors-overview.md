---
title: How processors work
group: Processors
---
# How processors work

A branch runs its processors from top to bottom. Each one can change the response and save values for the ones after it.

## Groups

| Group | Processors |
| --- | --- |
| Body writers | Scriban body, Static body, File download, Proxy to real upstream, Record and replay, Sequence, Static file, Redirect, Slow stream, Server-sent events, Async job, Multipart response |
| Protocols | GraphQL, SOAP / XML, WebSocket, gRPC, OAuth / OIDC server |
| Response tweaks | Set cookie, Compress |
| Calls | Webhook, Webhook signature, Send email (SMTP), Publish message, Callback later |
| Checks | Validate request, Auth check, Verify signature, Idempotency key, Weighted random, Rate limit, CORS, Fault injection, Conditional response |
| Data | Set variables, Fake data, Transform JSON, Log, Paginate, Issue token, Stateful store, Store transaction, Capture upload, Expectations |
| Timing | Delay, Latency profile, Cold start, Load latency, Time window, Freeze clock |
| Other | Note |

## Adding a processor

**Add processor** opens a picker. Pick a group on the left, then a processor on the right, or type in the search box to look across every group by name or description. Processors marked **Body writer** write the response body.

**A branch has one body writer.** Once it has one, the others are greyed out in the picker; remove it to pick another. GraphQL, WebSocket, gRPC and OAuth / OIDC server write the answer themselves, so they count as the body writer too. SOAP / XML only reads the request (and answers faults), so it goes alongside a body writer.

## Passing values along

- `previous` is what the step before produced, so Scriban bodies can build on each other.
- Steps with **Save result as** keep their result in `vars.<name>`. Each needs its own name inside a branch, so two webhooks can be `vars.carrier` and `vars.crm`.
- A check that fails (Auth check, Verify signature, Validate request, Rate limit, Fault injection) stops the branch; the steps after it don't run. Conditional response stops it too, with 304 Not Modified.
- If a step hits an error, we answer `500` with `{ "errorMessage": "...", "flow": "...", "processor": "..." }` and an `X-DevEcho-Error` header, and History shows which step failed.
- If something fails outside a step (say, while sending the response), we still answer `500` when nothing was sent yet, and History keeps the request with the error. **Show technical details** on the request shows the stack trace.
- Response setup takes status codes 200 to 599. A 204 or 304 never carries a body, even if a body writer made one.

## Notes

A **Note** step does nothing when the flow runs. Use it to leave a comment in the branch: why a step is there, what the client expects, or a ticket to follow up. You can add as many as you like, anywhere after Response setup, and they don't count as a body writer. The text is plain (up to 4000 characters), so `{{ }}` stays as written and never reaches the response. It does appear as a step in History and the debugger, so the step numbers there match the editor.

## Secrets

Passwords and secrets (SMTP, JWT) are encrypted when you save and never shown again; the card shows **Saved (encrypted)**. You can also write `{{ env.SMTP_PASSWORD }}` to read an environment variable.
