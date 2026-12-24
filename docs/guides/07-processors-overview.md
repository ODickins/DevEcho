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
| Calls | [Call flow](/guides/call-flow), Webhook, Webhook signature, Send email (SMTP), Post to inbox, Publish message, Callback later |
| Checks | Validate request, Check response, Auth check, Verify signature, Idempotency key, Weighted random, Rate limit, CORS, Fault injection, Conditional response |
| Data | Set variables, Fake data, Transform JSON, Log, Paginate, Issue token, Stateful store, Store transaction, Capture upload, Expectations |
| Timing | Delay, Latency profile, Cold start, Load latency, Time window, Freeze clock |
| Other | Note, To do, Link, Section, Breakpoint, Tag request, Snapshot |

## Adding a processor

**Add processor** opens a picker. Pick a group on the left, then a processor on the right, or type in the search box to look across every group by name or description. Processors marked **Body writer** write the response body.

**A branch has one body writer.** Once it has one, the others are greyed out in the picker; remove it to pick another. GraphQL, WebSocket, gRPC and OAuth / OIDC server write the answer themselves, so they count as the body writer too. SOAP / XML only reads the request (and answers faults), so it goes alongside a body writer.

## Passing values along

- `previous` is what the step before produced, so Scriban bodies can build on each other.
- Steps with **Save result as** keep their result in `vars.<name>`. Each needs its own name inside a branch, so two webhooks can be `vars.carrier` and `vars.crm`.
- A check that fails (Auth check, Verify signature, Validate request, Rate limit, Fault injection) stops the branch; the steps after it don't run. Conditional response stops it too, with 304 Not Modified. Check response is the exception: it always runs, so it can hold any answer against the spec.
- If a step hits an error, we answer `500` with `{ "errorMessage": "...", "flow": "...", "processor": "..." }` and an `X-DevEcho-Error` header, and History shows which step failed.
- If something fails outside a step (say, while sending the response), we still answer `500` when nothing was sent yet, and History keeps the request with the error. **Show technical details** on the request shows the stack trace.
- Response setup takes status codes 200 to 599. A 204 or 304 never carries a body, even if a body writer made one.

## Other

The **Other** group holds steps that help you work on a flow rather than shape the response. None of them is a body writer, you can add as many as you like anywhere after Response setup, and each still shows as a step in History and the debugger, so the step numbers there match the editor.

- **Note** leaves a comment in the branch: why a step is there, what the client expects, or a ticket to follow up. The text is plain (up to 4000 characters), so `{{ }}` stays as written and never reaches the response.
- **To do** is a note for unfinished work. Its pill is amber, and the flow shows a **to do** badge on the Flows page (hover it to read what's left) until you remove the step. History shows the text on the step too.
- **Link** keeps a link to a spec, ticket or the real API's docs. Open the step and press **Open link**. The address must be a plain `http://` or `https://` URL, not a template.
- **Section** puts a heading in the row of pills. The steps after it, up to the next section, belong to it; the arrow beside the section's pill folds them away so long branches are easier to read. Folding only changes what you see, not the flow.
- **Breakpoint** does nothing for real requests or in Test. In **Debug**, **Run to next pause** stops straight after it, so you can look at the state there without clicking a red dot every time. Fill in **Only when** (an expression such as `request.json.amount > 100`) to pause only for some requests.
- **Tag request** adds labels such as `happy path` or `{{ request.json.kind }}` to the request in History. Click a tag in History to see only the requests with it; the address (`/history?tag=...`) can be bookmarked. Tags are separated by commas, matched in any case, up to 10 per request and 40 characters each.
- **Snapshot** saves `vars`, the response so far and, unless you switch it off, the store into History at that point. Open the step in History to see it. It changes nothing, so it's a cheap way to see what a long branch looked like halfway through a real request. Snapshots over 256 KB are left out, with a note saying so.

## Secrets

Passwords and secrets (SMTP, JWT) are encrypted when you save and never shown again; the card shows **Saved (encrypted)**. You can also write `{{ env.SMTP_PASSWORD }}` to read an environment variable.

Headers and values you send to other systems can be secret too: see [Keeping secrets out of sight](/guides/calls).
