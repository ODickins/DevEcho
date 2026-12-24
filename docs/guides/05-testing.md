---
title: Test and Debug
group: Flows
---
# Test and Debug

Both send a request the way your app would. It does everything a real call does (webhooks, emails, callbacks, stores, captured files, expectation counts, delays), is recorded in **History** and counts on the Dashboard.

The one difference is that your flow runs **as it is in the editor**, so you can try changes before you save them. Real requests keep getting the saved version.

- **Only your flow can answer**, even when another one matches the same request. We ask for it by id, with the [`X-DevEcho-Flow-Id` header](/guides/flows-and-branches). If real requests go to another flow first (a higher priority, or a more exact path), we tell you which one.
- **A flow that is switched off** still runs in Test and Debug, though real requests don't reach it.

## Test

**Test** opens a request editor: query, headers and a body (JSON, text or form). The method is fixed by the flow. Press **Send** to see the status, headers and body the caller receives, and a **Trace** of every step. **View in History** opens the recorded request.

Two things end early so you aren't left waiting: a **Fault injection** hang with no time limit, and an event stream that is held open after its last event.

From a request on History, **Replay** opens the same dialog filled in with that request.

**Copy as cURL** copies the request as a cURL command, to run in a terminal or import into Postman (Import, Raw text). For a saved flow it includes the `X-DevEcho-Flow-Id` header, so it reaches the same flow. Take that line out to see where a request without it goes.

## Example request

A flow can keep an **example request**: one that works against it. Test and Debug open with it filled in, and **Use example** fills it in again. Set it on the flow page under **Example request**, or build a request in Test and press **Save as example**. Then save the flow.

Any value in the example can be a template, so `{{ fake.email }}` or `{{ fake.uuid }}` gives new data every time the example is used. In the example editor, **Fill with fake data** swaps well-known JSON fields (email, name, subject, city and so on) for fake data for you. The example travels with the flow when you export it.

## Debug

**Debug** runs one processor at a time so you can watch the state that passes between them. The request is recorded in History when the last step has run; if you close the dialog before that, nothing is recorded, as when a caller hangs up.

1. Build the request and press **Start debugging**.
2. Press **Step** to run the next processor. Beside the steps you see how the next one is configured, and the state it will see, in tabs: `vars`, `response`, `request`, `steps` and `store`. Lines that changed in the last step are highlighted.
3. Click the dot beside a step to **pause before it**, then press **Run to next pause**.
4. Click a finished step to see its settings and the state it left behind.
5. Press **Edit state** to change `vars` or the response before the next step runs, for example to try what happens when a webhook returns an error.
6. When the last step has run, you see the whole **request** and the **response** the caller receives, with their headers and bodies. Click a step to go back to its settings and state, and **Request and response** at the end of the list to return.

Webhooks, emails, proxies and callbacks really go out while you debug. Switch on **Fake outside calls** to stop them; each returns a stand-in reply instead.
