---
title: Your first flow
group: Getting started
---
# Your first flow

Say your app calls `POST /api/sms/send` with an `X-ApiKey` header, and you want a 200 for the right key and a 401 for anything else.

1. On **Flows**, press **New flow**. Name it *Send SMS*, pick **POST** and enter the path `/api/sms/send`.
2. The flow starts with one branch, the **Catch-all**. Set its Response setup status to `401`.
3. Press **Add branch**. Name it *Valid API key*, and add a condition: **Header** `X-ApiKey` **equals** `123`.
4. In its Response setup, leave the status at `200`. Press **Add processor**, choose **Scriban body** and write:

```
{ "id": "{{ guid }}", "to": "{{ request.json.to }}", "status": "queued" }
```

5. Press **Test**, add the header `X-ApiKey: 123` and a JSON body, and press **Send**. Try again without the header to see the 401.
6. Press **Save**. Your app can now call `http://localhost:5080/api/sms/send`.

Every request it makes appears on **History**.

## Or start from a request

You don't have to know the path up front. Point your app at us and let it call: what no flow answers shows up on **History** as **No flow matched**.

1. Press **+** beside the request, or open it and press **Create flow from this**.
2. Check the path. If it holds an id, such as `/api/orders/42`, switch on **Match any id** to get `/api/orders/{id}`.
3. Press **Create flow**. It answers `200` with a small JSON body, and opens so you can write the real one.

It works for requests a flow did answer, too. There you can choose **The same answer**, which copies the status, content type and body that were sent, for example to pin down one reply from a Proxy step. If another flow also matches the request, we tell you which of the two goes first.

The request is kept as the flow's example, so **Test** opens with it filled in. A flow outlives History and gets exported, so we leave secrets out of it:

- **Headers** keep their value only when we know them to be harmless, such as `Accept` and `Content-Type`. `Authorization`, `Cookie` and headers we don't know keep their name, with `REDACTED` as the value.
- **Query values and JSON, XML and form fields** are replaced when their name (`password`, `access_token`) or their value (a JWT, a long random string) looks like a secret. In the path, such a part becomes a route value: `/reset/{value}`.
- **Other bodies** are left out, as we can't tell what's in them.

We can't recognise every secret, and names, email addresses and other personal data stay as they were sent. Read the example before you share the flow, or switch off **Keep the request as the flow's example**. An answer you copy is never changed; we warn you when it looks like it holds secrets.
