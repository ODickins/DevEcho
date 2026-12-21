---
title: Test and Debug
group: Flows
---
# Test and Debug

Both run the flow **as it is in the editor**, unsaved changes included. Neither is recorded in History or counted on the Dashboard.

## Test

**Test** opens a request editor: query, headers and a body (JSON, text or form). The method is fixed by the flow. Press **Send** to see the status, headers, body and a **Trace** of every step.

From a request on History, **Replay** opens the same dialog filled in with that request.

**Copy as cURL** copies the request as a cURL command, to run in a terminal or import into Postman (Import, Raw text).

## Example request

A flow can keep an **example request**: one that works against it. Test and Debug open with it filled in, and **Use example** fills it in again. Set it on the flow page under **Example request**, or build a request in Test and press **Save as example**. Then save the flow.

Any value in the example can be a template, so `{{ fake.email }}` or `{{ fake.uuid }}` gives new data every time the example is used. In the example editor, **Fill with fake data** swaps well-known JSON fields (email, name, subject, city and so on) for fake data for you. The example travels with the flow when you export it.

## Debug

**Debug** runs one processor at a time so you can watch the state that passes between them.

1. Build the request and press **Start debugging**.
2. Press **Step** to run the next processor. The right side shows the state the next step will see, in tabs: `vars`, `response`, `request`, `steps` and `store`. Lines that changed in the last step are highlighted.
3. Click the dot beside a step to **pause before it**, then press **Run to next pause**.
4. Click a finished step to see the state it left behind.
5. Press **Edit state** to change `vars` or the response before the next step runs, for example to try what happens when a webhook returns an error.

**Fake outside calls** (on by default) stops webhooks, emails, proxies and callbacks from really going out while you debug; each returns a stand-in reply instead.
