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
